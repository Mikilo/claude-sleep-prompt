namespace SleepPrompt.Models;

public sealed record ExtraUsageInfo(bool IsEnabled, double MonthlyLimit, double UsedCredits, double Utilization, string Currency);

/// <summary>
/// Normalized view of the Claude five-hour usage window.
/// Field mapping is provisional until the live <c>five_hour</c> JSON shape is captured (see ClaudeQuotaService).
/// </summary>
public sealed record QuotaSnapshot(
	double FiveHourUtilizationPercent,
	DateTimeOffset? FiveHourResetsAt,
	double SevenDayUtilizationPercent,
	DateTimeOffset? SevenDayResetsAt,
	int RemainingMinutes,
	string RawJson,
	ExtraUsageInfo? ExtraUsage = null);
