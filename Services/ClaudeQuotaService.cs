using SleepPrompt.Models;
using System.IO;
using System.Text.Json;

namespace SleepPrompt.Services;

/// <summary>
/// Reads the browser's claude.ai cookies and queries the usage API. claude.ai sits behind a Cloudflare
/// JS challenge that a bare HTTP request can't pass, so the fetch runs through an off-screen WebView2
/// (real Chromium) that clears the challenge — see <see cref="WebViewQuotaFetcher"/>. Fails loud (throws)
/// on missing cookie or non-success response — the caller decides how to surface it.
/// </summary>
public sealed class ClaudeQuotaService(AppSettings settings) : IDisposable
{
	private readonly BrowserCookieService _cookies = new(settings);

	// No unmanaged resources held; kept so existing callers' Dispose() still binds.
	public void Dispose() { }

	public async Task<QuotaSnapshot> GetAsync(CancellationToken ct = default)
	{
		var orgId = _cookies.GetOrgId();
		if (string.IsNullOrWhiteSpace(orgId))
			throw new InvalidOperationException("No organization id found. Log in via a browser or set OrgId manually in Settings.");

		var jar = _cookies.GetCookieJar();
		var url = $"https://claude.ai/api/organizations/{orgId}/usage";

		var json = await WebViewQuotaFetcher.FetchAsync(url, jar, ct);

		var snapshot = Parse(json);
		SaveCache(snapshot);
		return snapshot;
	}

	// --- Disk cache: a restart restores the last known quota instead of showing nothing ---

	private sealed record QuotaCacheFile(DateTimeOffset FetchedAt,
		double FiveHourUtilizationPercent, DateTimeOffset? FiveHourResetsAt,
		double SevenDayUtilizationPercent, DateTimeOffset? SevenDayResetsAt,
		int RemainingMinutes,
		string RawJson,
		ExtraUsageInfo? ExtraUsage = null);

	private static string CachePath => Path.Combine(AppPaths.DataDir, "quota.json");

	private static void SaveCache(QuotaSnapshot s)
	{
		try
		{
			AppPaths.EnsureDataDir();
			var dto = new QuotaCacheFile(DateTimeOffset.Now, s.FiveHourUtilizationPercent, s.FiveHourResetsAt, s.SevenDayUtilizationPercent, s.SevenDayResetsAt, s.RemainingMinutes, s.RawJson, s.ExtraUsage);
			File.WriteAllText(CachePath, JsonSerializer.Serialize(dto, JsonConfig.Options));
		}
		catch
		{
			// Cache is best-effort; the live snapshot was already returned.
		}
	}

	public (QuotaSnapshot Snapshot, DateTimeOffset FetchedAt)? LoadCached()
	{
		try
		{
			if (!File.Exists(CachePath) ||
				JsonSerializer.Deserialize<QuotaCacheFile>(File.ReadAllText(CachePath), JsonConfig.Options) is not { } dto)
			{
				return null;
			}

			return (new QuotaSnapshot(dto.FiveHourUtilizationPercent, dto.FiveHourResetsAt, dto.SevenDayUtilizationPercent, dto.SevenDayResetsAt, dto.RemainingMinutes, dto.RawJson, dto.ExtraUsage), dto.FetchedAt);
		}
		catch
		{
			return null;
		}
	}

	/// <summary>
	/// Maps the usage response (confirmed shape: <c>five_hour</c>/<c>seven_day</c> objects with
	/// <c>utilization</c> + <c>resets_at</c>, plus <c>extra_usage</c>) and derives RemainingMinutes from the
	/// five-hour reset time. Parsing stays defensive — missing fields default to 0/null, RawJson is retained.
	/// </summary>
	private static QuotaSnapshot Parse(string json)
	{
		double fiveHourUtil = 0;
		DateTimeOffset? fiveHourResets = null;
		double sevenDaysUtil = 0;
		DateTimeOffset? sevenDaysResets = null;
		ExtraUsageInfo? extra = null;

		try
		{
			using var doc = JsonDocument.Parse(json);
			var rootEl = doc.RootElement;
			if (rootEl.TryGetProperty("five_hour", out var fh) && fh.ValueKind == JsonValueKind.Object)
			{
				if (fh.TryGetProperty("utilization", out var u) && u.ValueKind == JsonValueKind.Number)
					fiveHourUtil = u.GetDouble();
				fiveHourResets = ReadResetsAt(fh);
			}

			if (rootEl.TryGetProperty("seven_day", out var wk) && wk.ValueKind == JsonValueKind.Object)
			{
				if (wk.TryGetProperty("utilization", out var u) && u.ValueKind == JsonValueKind.Number)
					sevenDaysUtil = u.GetDouble();
				sevenDaysResets = ReadResetsAt(wk);
			}

			if (rootEl.TryGetProperty("extra_usage", out var eu) && eu.ValueKind == JsonValueKind.Object)
			{
				bool isEnabled = eu.TryGetProperty("is_enabled", out var ie) && ie.GetBoolean();
				double monthlyLimit = eu.TryGetProperty("monthly_limit", out var ml) && ml.ValueKind == JsonValueKind.Number ? ml.GetDouble() : 0;
				double usedCredits = eu.TryGetProperty("used_credits", out var uc) && uc.ValueKind == JsonValueKind.Number ? uc.GetDouble() : 0;
				double utilExt = eu.TryGetProperty("utilization", out var ue) && ue.ValueKind == JsonValueKind.Number ? ue.GetDouble() : 0;
				string currency = eu.TryGetProperty("currency", out var cur) && cur.ValueKind == JsonValueKind.String ? cur.GetString() ?? "" : "";
				extra = new ExtraUsageInfo(isEnabled, monthlyLimit, usedCredits, utilExt, currency);
			}
		}
		catch (JsonException)
		{
			// Leave defaults; RawJson lets the caller diagnose.
		}

		int remaining = fiveHourResets is { } r ? Math.Max(0, (int)(r - DateTimeOffset.Now).TotalMinutes) : 0;
		return new QuotaSnapshot(fiveHourUtil, fiveHourResets, sevenDaysUtil, sevenDaysResets, remaining, json, extra);
	}

	private static DateTimeOffset? ReadResetsAt(JsonElement window)
		=> window.TryGetProperty("resets_at", out var ra) && ra.ValueKind == JsonValueKind.String
			&& DateTimeOffset.TryParse(ra.GetString(), out var parsed)
			? parsed
			: null;
}
