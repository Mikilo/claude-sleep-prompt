using System.IO;
using System.Text.Json;
using System.Collections.Generic;

namespace SleepPrompt.Services;

public sealed record JournalEntry(
	DateTimeOffset Timestamp,
	string TaskId,
	string TaskName,
	string Status,
	int ExitCode,
	string Snippet,
	string RawLine,
	string Model = "",
	string Effort = "",
	string Prompt = "",
	bool Seen = false);

/// <summary>
/// Owns Data/runs.log (jsonl, append-only): every run attempt — success, CLI failure, or scheduler
/// exception — lands here so the UI journal can show what actually happened.
/// </summary>
public sealed class JournalService
{
	private HashSet<string> _seenEntries = [];

	/// <summary>Raised after an entry is appended so an open journal view can refresh.</summary>
	public event EventHandler? Appended;

	/// <summary>Raised after an entry is marked as seen so counters can update.</summary>
	public event EventHandler? SeenStatusChanged;

	public JournalService()
	{
		LoadSeenEntries();
	}

	public void Append(string taskId, string taskName, string status, int exitCode,
		IEnumerable<string> args, string stdout, string stderr,
		string model = "", string effort = "", string prompt = "")
	{
		try
		{
			AppPaths.EnsureDataDir();
			var entry = new
			{
				timestamp = DateTimeOffset.Now.ToString("o"),
				taskId,
				taskName,
				status,
				exitCode,
				model,
				effort,
				prompt,
				args,
				stdout,
				stderr,
			};
			var line = JsonSerializer.Serialize(entry, JsonConfig.Options).Replace("\r", "").Replace("\n", " ");
			File.AppendAllText(AppPaths.RunsLog, line + Environment.NewLine);
			Appended?.Invoke(this, EventArgs.Empty);
		}
		catch
		{
			// Logging must never break a run.
		}
	}

	/// <summary>Total number of recorded entries (non-blank log lines).</summary>
	public int Count()
		=> File.Exists(AppPaths.RunsLog) ? File.ReadLines(AppPaths.RunsLog).Count(l => !string.IsNullOrWhiteSpace(l)) : 0;

	/// <summary>Number of unseen entries.</summary>
	public int UnseenCount()
	{
		if (!File.Exists(AppPaths.RunsLog))
			return 0;
		int count = 0;
		foreach (var line in File.ReadLines(AppPaths.RunsLog))
		{
			if (!string.IsNullOrWhiteSpace(line))
			{
				var parsed = TryParse(line);
				if (parsed is not null && !_seenEntries.Contains(GetEntryKey(parsed)))
					count++;
			}
		}
		return count;
	}

	/// <summary>Number of recorded entries whose status is "failed" — drives the journal error badge.</summary>
	public int FailedCount()
		=> File.Exists(AppPaths.RunsLog)
			? File.ReadLines(AppPaths.RunsLog).Count(l => TryParse(l)?.Status == "failed")
			: 0;

	/// <summary>Number of unseen failed entries.</summary>
	public int UnseenFailedCount()
	{
		if (!File.Exists(AppPaths.RunsLog))
			return 0;
		int count = 0;
		foreach (var line in File.ReadLines(AppPaths.RunsLog))
		{
			if (!string.IsNullOrWhiteSpace(line))
			{
				var parsed = TryParse(line);
				if (parsed is not null && parsed.Status == "failed" && !_seenEntries.Contains(GetEntryKey(parsed)))
					count++;
			}
		}
		return count;
	}

	/// <summary>Last <paramref name="max"/> entries, newest first.</summary>
	public IReadOnlyList<JournalEntry> Read(int max = 200)
	{
		if (!File.Exists(AppPaths.RunsLog))
			return [];

		var lines = File.ReadAllLines(AppPaths.RunsLog);
		var entries = new List<JournalEntry>();
		foreach (var line in lines.Reverse())
		{
			if (entries.Count >= max)
				break;
			var parsed = TryParse(line);
			if (parsed is not null)
			{
				var seen = _seenEntries.Contains(GetEntryKey(parsed));
				entries.Add(parsed with { Seen = seen });
			}
		}
		return entries;
	}

	/// <summary>Mark an entry as seen.</summary>
	public void MarkSeen(JournalEntry entry)
	{
		var key = GetEntryKey(entry);
		if (_seenEntries.Add(key))
		{
			SaveSeenEntries();
			SeenStatusChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	private static string GetEntryKey(JournalEntry entry)
		=> $"{entry.TaskId}:{entry.Timestamp:O}";

	private void LoadSeenEntries()
	{
		try
		{
			var path = Path.Combine(AppPaths.DataDir, "journal-seen.json");
			if (File.Exists(path))
			{
				var json = File.ReadAllText(path);
				var doc = JsonDocument.Parse(json);
				foreach (var item in doc.RootElement.EnumerateArray())
				{
					if (item.GetString() is { } key)
						_seenEntries.Add(key);
				}
			}
		}
		catch
		{
			// Silently ignore load errors
		}
	}

	private void SaveSeenEntries()
	{
		try
		{
			AppPaths.EnsureDataDir();
			var path = Path.Combine(AppPaths.DataDir, "journal-seen.json");
			var json = JsonSerializer.Serialize(_seenEntries.ToList(), JsonConfig.Options);
			File.WriteAllText(path, json);
		}
		catch
		{
			// Silently ignore save errors
		}
	}

	private static JournalEntry? TryParse(string line)
	{
		if (string.IsNullOrWhiteSpace(line))
			return null;
		try
		{
			using var doc = JsonDocument.Parse(line);
			var root = doc.RootElement;
			var ts = root.TryGetProperty("timestamp", out var t) && DateTimeOffset.TryParse(t.GetString(), out var d)
				? d : DateTimeOffset.MinValue;
			string status = Get(root, "status") ?? "unknown";
			int exit = root.TryGetProperty("exitCode", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : 0;
			string stdout = Get(root, "stdout") ?? "";
			string stderr = Get(root, "stderr") ?? "";
			var snippet = (status == "failed" && stderr.Length > 0 ? stderr : stdout).Trim();
			if (snippet.Length > 240)
				snippet = snippet[..240] + "…";
			return new JournalEntry(ts, Get(root, "taskId") ?? "", Get(root, "taskName") ?? "", status, exit, snippet, line,
				Model: Get(root, "model") ?? "",
				Effort: Get(root, "effort") ?? "",
				Prompt: Get(root, "prompt") ?? "");
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static string? Get(JsonElement e, string name)
		=> e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
