using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Globalization;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private readonly WrappingPanel strip = new(TileSpacing);
    private readonly FlipTile credits = new("Credits left", 108, 20, SecondaryText, sizingCharacters: 7, worn: true);
    private readonly CreditPercentageTile creditPercentage = new(SecondaryText);
    private readonly FlipTile vouchers = new("Vouchers", 88, 20, SecondaryText, sizingCharacters: 4, fixedColumns: true);
    private readonly HashSet<int> notifiedThresholds = [];
    private readonly HashSet<int> soundedThresholds = [];
    private string? alertWindow;
    private int? creditsAlertThreshold;
    private bool creditsBelowThreshold;

    private bool CanAnimateWidget => root.IsLoaded && AppWindow.IsVisible && systemSettings.AnimationsEnabled;

    private void UpdateSnapshotMetrics()
    {
        bool animate = CanAnimateWidget;
        credits.Set(state.CreditsLabel == "Unavailable" ? "—" : state.CreditsLabel.ToUpperInvariant(), animate);
        DescribeMetric(credits, $"Credit balance reported by Codex: {state.CreditsLabel}.");
        creditPercentage.Set(CreditProgress.Percentage(state.CreditsBalance, settings.CreditBudget), animate);
        if (settings.CreditBudget is { } budget)
            DescribeMetric(creditPercentage, $"Balance as a percentage of your {budget:N0} credit budget.");
        vouchers.Set(state.ResetVoucherCount switch
        {
            null => "—",
            >= 10000 => "10K+",
            int count => count.ToString(CultureInfo.InvariantCulture)
        }, animate);
        UpdateVoucherExpiry(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    private string? SelectedQuotaName => state.Windows.FirstOrDefault(window => window.Key == state.SelectedWindow)?.Minutes switch
    {
        300 => "Five-hour",
        10080 => "Weekly",
        _ => null
    };

    private void UpdateVoucherExpiry(long now)
    {
        var next = state.ResetVoucherCount > 0
            ? state.ResetVoucherExpirations.Where(item => item.ExpiresAt > now).MinBy(item => item.ExpiresAt)
            : null;
        string expiry = next is not null
            ? "Next voucher expires " + next.Detail
            : state.ResetVoucherCount == 0 ? "No reset vouchers available."
            : "No upcoming voucher expiry reported.";
        string detail = state.ResetVoucherCount is > 0 ? $"{state.ResetVoucherCount} available. {expiry}" : expiry;
        DescribeMetric(vouchers, detail);
        if (voucherDetails is not null && voucherDetails.Text != detail) voucherDetails.Text = detail;
    }

    private static void DescribeMetric(FrameworkElement element, string detail)
    {
        if (ToolTipService.GetToolTip(element) as string == detail) return;
        ToolTipService.SetToolTip(element, detail);
        AutomationProperties.SetHelpText(element, detail);
    }

    private void CheckAlerts()
    {
        double? allowance = state.Connected && state.SelectedWindow is not null ? state.Remaining : null;
        decimal? balance = state.Connected ? state.CreditsBalance : null;
        bool hasCredits = balance.HasValue || (state.Connected && state.CreditsLabel == "Unlimited");

        if (allowance.HasValue && alertWindow != state.SelectedWindow)
        {
            notifiedThresholds.Clear();
            soundedThresholds.Clear();
            alertWindow = state.SelectedWindow;
        }

        int[] enabled = [.. new[] { (Value: 50, Active: settings.Alert50), (Value: 20, Active: settings.Alert20), (Value: 5, Active: settings.Alert5) }
            .Where(threshold => threshold.Active).Select(threshold => threshold.Value)];
        int[] reached = [.. enabled.Where(threshold => allowance <= threshold)];

        if (creditsAlertThreshold != settings.CreditsAlertThreshold)
        {
            creditsAlertThreshold = settings.CreditsAlertThreshold;
            creditsBelowThreshold = false;
        }
        bool creditsLow = creditsAlertThreshold.HasValue && balance <= creditsAlertThreshold.Value;

        notifiedThresholds.IntersectWith(allowance.HasValue ? reached : enabled);
        soundedThresholds.IntersectWith(allowance.HasValue ? reached : enabled);
        bool newlyReachedAllowance = reached.Any(threshold => !soundedThresholds.Contains(threshold));
        bool newlyReachedCredits = creditsLow && !creditsBelowThreshold;
        soundedThresholds.UnionWith(reached);
        if (hasCredits) creditsBelowThreshold = creditsLow;

        if (settings.AlertSound && (newlyReachedAllowance || newlyReachedCredits)) PlayAlertDing();

        int[] pending = [.. reached.Where(threshold => !notifiedThresholds.Contains(threshold))];
        string? allowanceMessage = pending.Length > 0
            ? FormattableString.Invariant($"{state.AllowanceLabel}: {allowance:0.#}% remaining (at or below {pending.Min()}%).")
            : null;
        string? creditsMessage = newlyReachedCredits ? $"Credits left: {state.CreditsLabel} (at or below {settings.CreditsAlertThreshold})." : null;
        if (allowanceMessage is null && creditsMessage is null) return;
        string message = allowanceMessage is null ? creditsMessage! : creditsMessage is null ? allowanceMessage : $"{allowanceMessage}\n{creditsMessage}";
        if (tray?.NotifyQuota(message, includesCredits: creditsMessage is not null) == true)
            notifiedThresholds.UnionWith(pending);
    }

}
