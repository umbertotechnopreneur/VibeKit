using OpenAIUsage;
using System.Globalization;
using System.Text.Json;
using VibeWare.MemoryProtection;

int passed = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); passed++; }
void Near(double? actual, double expected, string name) => Check(actual.HasValue && Math.Abs(actual.Value - expected) < .00001, name);
Check(!WindowsMemoryGuard.IsOverLimit(999_999_999) && !WindowsMemoryGuard.IsOverLimit(1_000_000_000), "Memory guard accepts up to exactly one decimal GB");
Check(WindowsMemoryGuard.IsOverLimit(1_000_000_001), "Memory guard trips above one decimal GB");
Check(WindowsMemoryGuard.Run(["--memory-guard", "invalid"]) == 2, "Invalid watchdog invocation cannot target another process");
var originalUiCulture = CultureInfo.CurrentUICulture;
try
{
    foreach (var (language, restart, apology) in new[]
    {
        ("it-IT", "Riavvia", "Ci scusiamo per l’inconveniente."),
        ("en-US", "Please restart", "We apologize for the inconvenience.")
    })
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        foreach (var (app, limit, expected) in new[]
        {
            ("OpenAI Usage", (long)WindowsMemoryGuard.LimitBytes, "1 GB"),
            ("Nostalgia", 2_000_000_000L, "2 GB")
        })
        {
            var reason = WindowsShutdownNotice.MemoryLimit(app, limit);
            var message = WindowsShutdownNotice.Message(app, reason);
            Check(reason.Contains(expected) && message.StartsWith(reason) &&
                  message.Contains($"{restart} {app}") && message.EndsWith(apology),
                $"{app} memory notice explains the limit, restart and apology in {language}");
        }
    }
}
finally { CultureInfo.CurrentUICulture = originalUiCulture; }
Check(CodexExecutable.Resolve("/explicit/custom/codex") == "/explicit/custom/codex", "Explicit Codex path is preserved");
Check(Analytics.Compact(1000) == "1 K", "Token kilo uses decimal thousands");
Check(Analytics.Compact(1_000_000) == "1 M", "Token mega suffix");
Check(Analytics.Compact(1_000_000_000) == "1 G", "Token giga suffix instead of B");
Check(Analytics.Compact(1_000_000_000_000) == "1 T", "Token tera suffix");
Check(Analytics.Compact(999_999_999) == "1 G", "Rounding promotes the next unit");
Check(Analytics.Compact(0) == "0" && Analytics.Compact(double.NaN) == "—", "Zero and invalid token quantities");
Check(CreditProgress.Percentage(0, 50_000) == 0 && CreditProgress.Percentage(null, 50_000) is null,
    "An empty credit balance is distinct from an unavailable balance");
Check(CreditProgress.Percentage(30_858, 50_000) == 61.716m && CreditProgress.Percentage(30_858, 100_000) == 30.858m,
    "Remaining Credits Percentage uses the configured credit alert threshold as its budget");
Check(CreditProgress.Percentage(60_000, 50_000) == 100 && CreditProgress.Percentage(50_000, 50_000) == 100 &&
      CreditProgress.Percentage(50, 50_000) == .1m,
    "The budget meter is full at or above the budget and handles very low balances");
Check(CreditProgress.Percentage(30_858, null) is null && CreditProgress.Percentage(30_858, 0) is null &&
      CreditProgress.Percentage(-1, 50_000) is null,
    "The meter requires a valid balance and a positive budget");
foreach (var (percentage, active) in new (decimal?, int)[] { (null, 0), (0, 0), (.1m, 1), (12.5m, 2), (12.5001m, 3), (43.75m, 7), (62.5m, 10), (100, 16) })
    Check(CreditProgress.LitLenses(percentage) == active, $"{percentage?.ToString(CultureInfo.InvariantCulture) ?? "Unavailable"}% lights {active} credit lenses");
Check(CreditProgress.Format(.001m, CultureInfo.GetCultureInfo("it-IT")) == "0,1%" &&
      CreditProgress.Format(CreditProgress.Percentage(275, 50_000), CultureInfo.InvariantCulture) == "0.6%" &&
      CreditProgress.Format(99.99m, CultureInfo.InvariantCulture) == "99.9%" &&
      CreditProgress.Format(100, CultureInfo.InvariantCulture) == "100%",
    "A positive balance stays distinguishable from zero and a partial balance from full");
var now = new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero);
var days = new[] { 14d, 17, 22, 16, 20, 19, 18 }.Select((used, i) => new QuotaDay($"2026-10-{26+i:00}", used, 1)).ToArray();
var forecast = Analytics.Predict(42, days, now.AddHours(62).ToUnixTimeSeconds(), now);
Near(forecast.Average, 18, "Seven-day arithmetic average");
Near(forecast.DaysLeft, 56d/24, "42 percentage points at 18 per day lasts 56 hours");
Check(forecast.Detail.Contains("6 hours"), "Exhaustion warning before reset");
Check(Analytics.CompareForecastWithReset(42, forecast, now.AddHours(62).ToUnixTimeSeconds(), now)
    == new ResetForecastDisplay("RUNS OUT 6H BEFORE RESET", true), "Forecast panel uses the computed difference to reset");
Check(Analytics.CompareForecastWithReset(42, forecast, now.AddHours(56).ToUnixTimeSeconds(), now)
    == new ResetForecastDisplay("EXPECTED TO LAST UNTIL RESET", false), "A reset at the projected exhaustion does not warn");
Check(Analytics.CompareForecastWithReset(42, forecast, now.ToUnixTimeSeconds(), now).Message == "WAITING FOR RESET DATA",
    "An expired reset invalidates the forecast panel comparison");
Check(Analytics.Predict(42, days, now.AddHours(1).ToUnixTimeSeconds(), now).Detail.Contains("until reset"), "Reset precedes hypothetical exhaustion");
Check(Analytics.Predict(0, days, null, now).Headline == "Allowance exhausted", "Zero allowance");
Check(Analytics.Predict(42, [], null, now).Average is null, "No history is not zero consumption");
Check(Analytics.Predict(42, [new("2026-11-01", 0, 1)], null, now).DaysLeft is null, "Zero consumption has no finite forecast");
Check(Analytics.Predict(42, days.Take(2).ToArray(), null, now).Detail.Contains("partial"), "Incomplete seven-day window is disclosed");
Check(Analytics.Predict(42, days, now.AddMinutes(-1).ToUnixTimeSeconds(), now).DaysLeft is null, "Expired reset invalidates forecast");

long start = now.AddDays(-1).ToUnixTimeSeconds(), end = now.ToUnixTimeSeconds();
var samples = Enumerable.Range(0, 1441).Select(i => new Sample(start+i*60, i*18d/1440, end+86400, "pro")).ToArray();
var daily = Analytics.DailyQuota(samples, new(2026, 11, 2), TimeZoneInfo.Utc, "pro");
Near(daily[^1].Used, 18, "Continuous full-day quota measurement");
Check(daily.Take(6).All(d => d.Used is null), "Unobserved days remain missing");
var gap = samples.Where((_, i) => i < 100 || i > 110).ToArray();
Check(Analytics.DailyQuota(gap, new(2026, 11, 2), TimeZoneInfo.Utc, "pro")[^1].Used is null, "Long monitoring gap invalidates daily quota");
var resetCrossing = samples.Select((s, i) => i < 700 ? s : s with { Reset = end+2*86400, Used = s.Used-8 }).ToArray();
Check(Analytics.DailyQuota(resetCrossing, new(2026, 11, 2), TimeZoneInfo.Utc, "pro")[^1].Used is null, "Reset crossing is not negative usage");
Check(Analytics.DailyQuota(samples, new(2026, 11, 2), TimeZoneInfo.Utc, "plus")[^1].Used is null, "Plan changes invalidate incomparable quota samples");
var dstZone = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Eastern Standard Time" : "America/New_York");
var dstStart = new DateTimeOffset(2026, 11, 1, 4, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
var dstSamples = Enumerable.Range(0, 1501).Select(i => new Sample(dstStart+i*60, i*20d/1500, dstStart+3*86400, "pro"));
Near(Analytics.DailyQuota(dstSamples, new(2026, 11, 2), dstZone, "pro")[^1].Used, 20, "25-hour daylight-saving calendar day");

var observed = Enumerable.Range(0, 121).Select(i => new Sample(end - 7200 + i * 60, i / 120d * 4, end + 86400, "pro")).ToArray();
var observedForecast = Analytics.PredictObserved(48, observed, "pro", end + 86400, now);
Near(observedForecast.DaysLeft, 1, "Partial observed periods produce a rate-based estimate");
Check(observedForecast.Detail.Contains("observed"), "Partial observation is disclosed");
Check(Analytics.PredictObserved(48, observed.Take(30), "pro", end + 86400, now).DaysLeft is null, "Insufficient observation does not produce a forecast");
var broken = observed.Select((sample, i) => i < 60 ? sample : sample with { At = sample.At + 600 }).ToArray();
Check(Analytics.PredictObserved(48, broken, "other", end + 86400, now).DaysLeft is null, "Different plans cannot create an estimate");
Check(Analytics.CompactDuration(1.5) == "1d 12h", "Compact forecast fits the widget");

var tokenDays = Enumerable.Range(0, 7).Select(i => new TokenDay(new DateOnly(2026, 10, 26).AddDays(i).ToString("yyyy-MM-dd"), 100)).ToList();
Check(Analytics.TokenSummary(tokenDays, new(2026, 10, 26)).Total == "700", "Seven-day token total");
Check(Analytics.TokenSummary(tokenDays.Skip(1), new(2026, 10, 26)).Total.Contains("6/7"), "Missing token date is not an implicit zero");

using var account = JsonDocument.Parse("""{"type":"chatgpt","email":"fixture@example.test","planType":"pro"}""");
using var limits = JsonDocument.Parse("""
{"accountId":"fixture-account","rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":58,"windowDurationMins":10080,"resetsAt":1794000000},"secondary":{"usedPercent":20,"windowDurationMins":300,"resetsAt":1794000000},"credits":{"unlimited":false,"hasCredits":true,"balance":"1250.25"}}}}
""");
using var usage = JsonDocument.Parse("""{"dailyUsageBuckets":[{"startDate":"2026-11-01","tokens":123},{"startDate":"2026-11-01","tokens":456}]}""");
var parsed = CodexClient.Parse(account.RootElement, limits.RootElement, usage.RootElement);
Check(parsed.Windows.Count == 2 && parsed.Windows[0].Minutes == 10080, "Window duration determines weekly bucket, not primary/secondary name");
Check(parsed.Credits == 1250.25m, "Decimal credit balance preserved");
Check(parsed.Tokens[0].Tokens is null, "Conflicting duplicate service dates are unknown");
Check(!parsed.Identity.Contains("fixture"), "Persisted identity is hashed");
using var absent = JsonDocument.Parse("""{"rateLimits":{"primary":null,"secondary":null}}""");
Check(CodexClient.Parse(account.RootElement, absent.RootElement, null).Windows.Count == 0, "Missing allowance windows do not create fake quota");
using var unlimited = JsonDocument.Parse("""{"rateLimits":{"credits":{"unlimited":true}}}""");
Check(CodexClient.Parse(account.RootElement, unlimited.RootElement, null).UnlimitedCredits, "Unlimited credits represented separately from balance");

string temporary = Path.Combine(Path.GetTempPath(), "openai-usage-tests-" + Guid.NewGuid().ToString("N"));
ParserChecks.Run(Check);
try
{
    var store = new Storage(temporary);
    var settings = new WidgetSettings { TimeZoneId = "UTC" };
    store.SaveSettings(settings);
    Check(store.LoadSettings().TimeZoneId == "UTC", "Settings persist atomically");
    var state = new UsageService(store).Build(parsed, settings, now);
    Check(!settings.EnableDetailsBar, "Details bar is opt-in for existing profiles");
    Check(state.FiveHourAllowance?.Remaining == 80 && state.WeeklyAllowance?.Remaining == 42 &&
        state.FiveHourAllowance.ResetsAt == parsed.Windows[1].ResetsAt, "Allowance cards use both authoritative quota windows");
    var weeklyOnly = parsed with { Windows = [parsed.Windows[0], parsed.Windows[1] with { Key = "other:300" }] };
    Check(new UsageService(store).Build(weeklyOnly, settings, now).FiveHourAllowance is null,
        "A missing 5-hour allowance stays unavailable instead of borrowing another limit family");
    settings.EnableDetailsBar = true;
    store.SaveSettings(settings);
    Check(store.LoadSettings().EnableDetailsBar, "The details bar opt-in persists");
    Check(state.CreditsLabel == "1,250", "Credit balance is displayed without decimal places");
    Check(state.CreditsBalance == 1250.25m, "Credits alerts compare the raw balance before display rounding");
    Check(JsonSerializer.SerializeToElement(state, JsonOptions.Compact).GetProperty("creditsBalanceExact").GetString() == "1250.25",
        "GTK receives a culture-independent exact credit balance");
    var withVouchers = parsed with
    {
        ResetVouchers = new(3, [now.AddDays(1).ToUnixTimeSeconds(), now.AddDays(2).ToUnixTimeSeconds(), now.AddDays(3).ToUnixTimeSeconds()])
    };
    var voucherState = new UsageService(store).Build(withVouchers, settings, now);
    Check(voucherState.ResetVoucherCount == 3 && voucherState.ResetVoucherExpirations.Count == 3,
        "All reported voucher expirations are available to the details popup");
    var firstVoucher = voucherState.ResetVoucherExpirations[0];
    Check(firstVoucher.ExpiresAt == now.AddDays(1).ToUnixTimeSeconds() &&
        firstVoucher.Value == now.AddDays(1).ToString("dd/MM HH:mm", System.Globalization.CultureInfo.InvariantCulture),
        "Voucher expiry keeps its own timestamp and compact date in the configured zone");
    Check(new UsageService(store).Build(parsed with { UnlimitedCredits = true }, settings, now).CreditsBalance is null,
        "Unlimited credits do not trigger a balance threshold");
    Check(state.ResetDisplays.Count == 2 && state.ResetDisplays[0].Heading == "First reset" && state.ResetDisplays[1].Heading == "Second reset", "Available reset dates are numbered in chronological order");
    Check(state.ResetDisplays[0].Detail.Contains("UTC"), "Reset tooltip includes the selected system time zone");
    var missingReset = parsed with { Windows=[parsed.Windows[0] with { ResetsAt = null }, parsed.Windows[1]] };
    Check(new UsageService(store).Build(missingReset, settings, now).ResetDisplays.Count == 1, "Missing reset timestamps are not invented");
    var expiredReset = parsed with { Windows=[parsed.Windows[0] with { ResetsAt = now.AddSeconds(-1).ToUnixTimeSeconds() }, parsed.Windows[1]] };
    var expiredList = new UsageService(store).Build(expiredReset, settings, now).ResetDisplays;
    Check(expiredList.Count == 2 && expiredList[0].Detail.Contains("Waiting for an updated reset"), "Expired reported resets remain visible while waiting for refresh");
    var extraReset = parsed with { Windows=[..parsed.Windows, new QuotaWindow("codex:600", "10-hour · codex", 5, 600, now.AddHours(3).ToUnixTimeSeconds())] };
    var resetList = new UsageService(store).Build(extraReset, settings, now).ResetDisplays;
    Check(resetList.Count == 3 && resetList[0].Detail.Contains("10-hour") && resetList[2].Heading == "Third reset", "Additional reset dates are retained and ordered by time");
    Check(!new WidgetSettings().BigSize, "Big size is disabled by default");
    settings.BigSize = true;
    store.SaveSettings(settings);
    Check(store.LoadSettings().BigSize, "Big size persists with settings");
    Check(state.TodayTokensLabel == "—", "Missing current-day bucket is not invented as zero");
    var withToday=parsed with { Tokens=[new TokenDay("2026-11-02",1_000_000)] };
    Check(new UsageService(store).Build(withToday,settings,now).TodayTokensLabel=="1 M", "Today's reported bucket is separate from the completed seven-day average");
    settings.TimeZoneId = OperatingSystem.IsWindows() ? "SE Asia Standard Time" : "Asia/Ho_Chi_Minh";
    long calendarReset = new DateTimeOffset(2026, 12, 10, 19, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
    var calendarUsage = parsed with { Windows = [..parsed.Windows.Select(window => window with { ResetsAt = calendarReset })] };
    var calendar = new UsageService(store).Build(calendarUsage, settings, now);
    Check(calendar.ResetCalendarDate == "FRIDAY 11 DECEMBER 2026" && calendar.SelectedResetCompact == "11/12 02:00" && calendar.ResetsAt == calendarReset,
        "Both calendar formats identify the countdown reset in the selected time zone across midnight");
    var fiveSettings = settings.Copy();
    fiveSettings.SelectedWindow = parsed.Windows[1].Key;
    var splitWindows = calendarUsage with
    {
        Windows = [calendarUsage.Windows[0], calendarUsage.Windows[1] with { ResetsAt = calendarReset - 5 * 3600 }]
    };
    var splitCalendar = new UsageService(store).Build(splitWindows, fiveSettings, now);
    Check(splitCalendar.SelectedResetCompact == "10/12 21:00" &&
        splitCalendar.WeeklyAllowance is { ResetCalendarDate: "FRIDAY 11 DECEMBER 2026", ResetTime: "02:00" },
        "The weekly reset date and clock follow the weekly countdown when the five-hour window is selected");
    var weeklyJson = JsonSerializer.SerializeToElement(splitCalendar, JsonOptions.Compact).GetProperty("weeklyAllowance");
    Check(weeklyJson.GetProperty("resetCalendarDate").GetString() == "FRIDAY 11 DECEMBER 2026" &&
        weeklyJson.GetProperty("resetTime").GetString() == "02:00", "GTK receives the weekly date and time separately");
    var withoutCalendar = parsed with { Windows = [..parsed.Windows.Select(window => window with { ResetsAt = null })] };
    var missingCalendar = new UsageService(store).Build(withoutCalendar, settings, now);
    Check(missingCalendar.ResetCalendarDate is null &&
        missingCalendar.WeeklyAllowance is { ResetCalendarDate: null, ResetTime: null },
        "A missing reset timestamp leaves the calendar display unavailable");
    state = new UsageService(store).Build(parsed, settings, new DateTimeOffset(2026, 11, 1, 21, 0, 0, TimeSpan.Zero));
    Check(state.TokenEndDate == "2026-10-31", "Still-growing current UTC token bucket is excluded even after local midnight");
    var other = store.Record("different-account", parsed.Windows[0], "pro", now.ToUnixTimeSeconds());
    Check(other.Count == 1, "Accounts never share history");
    var duplicate = store.Record("different-account", parsed.Windows[0], "pro", now.ToUnixTimeSeconds());
    Check(duplicate.Count == 1, "Same-timestamp observations do not double count");
    StorageChecks.Run(Check, Path.Combine(temporary, "integrity"), now.ToUnixTimeSeconds());
    await SettingsChecks.RunAsync(Check, Path.Combine(temporary, "settings-recovery"));
}
finally
{
    string checkedPath = Path.GetFullPath(temporary);
    string tempRoot = Path.GetFullPath(Path.GetTempPath());
    if (!checkedPath.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(checkedPath).StartsWith("openai-usage-tests-", StringComparison.Ordinal)) throw new IOException("Unexpected test cleanup path.");
    Directory.Delete(checkedPath, true);
}
Console.WriteLine($"{passed} checks passed.");
