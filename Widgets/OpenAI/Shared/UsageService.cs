using System.Globalization;

namespace OpenAIUsage;

public sealed class UsageService(Storage storage)
{
    public async Task<WidgetState> RefreshAsync(WidgetSettings settings, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            settings.Validate();
            await using var client = new CodexClient(settings.CodexPath);
            var usage = await client.ReadAsync(timeout.Token);
            return Build(usage, settings, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) { return new() { Status = "Codex timed out. Check connection and refresh." }; }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            return new() { Status = "Unexpected Codex response. Update Codex and refresh; no account values were inferred." };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.ComponentModel.Win32Exception or ArgumentException or System.Text.Json.JsonException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return new() { Status = ex is System.ComponentModel.Win32Exception ? "Codex executable not found. Set its path in Settings and sign in with 'codex login'." : ex.Message };
        }
    }

    private static string CalendarDate(DateTimeOffset local) =>
        local.ToString("dddd dd MMMM yyyy", CultureInfo.InvariantCulture).ToUpperInvariant();

    public WidgetState Build(AccountUsage usage, WidgetSettings settings, DateTimeOffset now)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZoneId);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        // The API exposes calendar labels without a timezone. Exclude both today's local and UTC
        // date rather than presenting a potentially still-growing current bucket as a full day.
        var utcToday = DateOnly.FromDateTime(now.UtcDateTime);
        var tokenToday = today < utcToday ? today : utcToday;
        var selected = usage.Windows.FirstOrDefault(w => w.Key == settings.SelectedWindow)
            ?? usage.Windows.FirstOrDefault(w => w.Key.StartsWith("codex:") && w.Minutes == 10080)
            ?? usage.Windows.OrderByDescending(w => w.Minutes).FirstOrDefault();
        var state = new WidgetState
        {
            Connected = true, UpdatedAt = now, Status = "Live · Codex account", Plan = usage.Plan,
            Windows = usage.Windows, SelectedWindow = selected?.Key,
            CreditsLabel = usage.UnlimitedCredits ? "Unlimited" : usage.Credits?.ToString("N0", CultureInfo.InvariantCulture) ?? "Unavailable",
            CreditsBalance = usage.UnlimitedCredits ? null : usage.Credits,
            TokenDays = usage.Tokens.Where(d => string.CompareOrdinal(d.Date, tokenToday.AddDays(-14).ToString("yyyy-MM-dd")) >= 0 && string.CompareOrdinal(d.Date, tokenToday.ToString("yyyy-MM-dd")) < 0).ToList(),
            TokenEndDate = tokenToday.AddDays(-1).ToString("yyyy-MM-dd"),
            AccessNote = usage.SpendBlocked ? "Account spending control reached." : usage.OrdinaryUsageAllowed == false ? "Included usage is currently blocked by the service." : ""
        };
        if (usage.ResetVouchers is { } vouchers)
        {
            state.ResetVoucherCount = vouchers.AvailableCount;
            state.ResetVoucherExpirations = vouchers.Expirations.Select(expiry =>
            {
                if (expiry is null) return new ResetVoucherDisplay("—", "Codex did not provide an expiration date for this voucher.");
                var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(expiry.Value), zone);
                return new ResetVoucherDisplay(local.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture),
                    local.ToString("dddd, MMMM d, yyyy · HH:mm:ss zzz", CultureInfo.InvariantCulture) + " · " + zone.Id, expiry);
            }).ToArray();
        }
        string? limitPrefix = selected?.Key.Split(':')[0];
        var matchingWindows = usage.Windows
            .Where(w => limitPrefix is not null && w.Key.StartsWith(limitPrefix + ":", StringComparison.Ordinal)).ToArray();
        AllowanceDisplay? BuildAllowance(int minutes)
        {
            var window = matchingWindows.FirstOrDefault(w => w.Minutes == minutes);
            if (window is null) return null;
            if (window.ResetsAt is not { } end) return new(100 - window.Used, null, null);
            var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(end), zone);
            return new(100 - window.Used, end, local.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture),
                CalendarDate(local), local.ToString("HH:mm", CultureInfo.InvariantCulture));
        }
        state.FiveHourAllowance = BuildAllowance(300);
        state.WeeklyAllowance = BuildAllowance(10080);
        state.ResetDisplays = matchingWindows
            .Where(w => w.ResetsAt.HasValue)
            .OrderBy(w => w.ResetsAt).ThenBy(w => w.Minutes)
            .Select((w, index) =>
            {
                var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(w.ResetsAt!.Value), zone);
                string heading = index switch { 0 => "First reset", 1 => "Second reset", 2 => "Third reset", 3 => "Fourth reset", _ => $"Reset {index + 1}" };
                return new ResetDisplay(heading, local.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture),
                    w.Label + " resets " + local.ToString("ddd dd MMM yyyy · HH:mm:ss zzz", CultureInfo.InvariantCulture) + " · " + zone.Id +
                    (w.ResetsAt <= now.ToUnixTimeSeconds() ? " · Waiting for an updated reset from Codex." : ""), w.ResetsAt.Value);
            }).ToList();
        var currentTokens = Analytics.TokenSummary(usage.Tokens, tokenToday.AddDays(-7));
        state.TokensLabel = currentTokens.Total;
        state.TokenAverageLabel = currentTokens.Average;
        state.PreviousTokensLabel = Analytics.TokenSummary(usage.Tokens, tokenToday.AddDays(-14)).Total;
        state.TokenNote = usage.TokenError ?? $"OpenAI daily buckets through {state.TokenEndDate}. Current local/UTC dates excluded; the service does not specify a bucket timezone. Tokens do not determine quota percentage.";
        var todayBucket = usage.Tokens.FirstOrDefault(d => d.Date == today.ToString("yyyy-MM-dd"));
        state.TodayTokensLabel = todayBucket?.CompactTokens ?? "—";
        state.TodayTokensNote = $"OpenAI bucket dated {today:yyyy-MM-dd}. Service timezone and publication delay may differ from your local day.";
        foreach (var window in usage.Windows)
        {
            List<Sample> history;
            try { history = storage.Record(usage.Identity, window, usage.Plan, now.ToUnixTimeSeconds()); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                state.Status = "Live · Local history unavailable (file busy, corrupt or not writable)";
                history = [];
            }
            if (window.Key != selected?.Key) continue;
            state.AllowanceLabel = window.Label + " allowance remaining";
            state.Remaining = 100 - window.Used;
            state.ResetsAt = window.ResetsAt;
            if (window.ResetsAt is { } reset)
            {
                var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(reset), zone);
                state.ResetLabel = local.ToString("ddd dd MMM yyyy · HH:mm:ss zzz", CultureInfo.InvariantCulture) + " · " + zone.Id;
                state.SelectedResetCompact = local.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture);
                state.ResetCalendarDate = CalendarDate(local);
            }
            state.QuotaDays = Analytics.DailyQuota(history, today, zone, usage.Plan);
            var forecast = Analytics.Predict(state.Remaining.Value, state.QuotaDays, window.ResetsAt, now);
            if (forecast.Average is null && state.Remaining > 0 && (window.ResetsAt is null || window.ResetsAt > now.ToUnixTimeSeconds()))
                forecast = Analytics.PredictObserved(state.Remaining.Value, history, usage.Plan, window.ResetsAt, now);
            state.ForecastAvailable = forecast.DaysLeft.HasValue;
            state.ForecastCompact = forecast.DaysLeft is { } duration ? Analytics.CompactDuration(duration) : "ⓘ";
            state.ResetForecast = Analytics.CompareForecastWithReset(state.Remaining.Value, forecast, window.ResetsAt, now);
            state.AverageLabel = forecast.Average is { } average ? $"{average:0.##} pp / day" : "Collecting quota history";
            state.ForecastLabel = forecast.Headline;
            state.ForecastDetail = state.Status.Contains("Local history unavailable") ? "Local quota history is unavailable. Check access to the application data folder." : forecast.Detail;
            state.CoverageLabel = $"{forecast.CompleteDays} of 7 complete days";
        }
        return state;
    }
}
