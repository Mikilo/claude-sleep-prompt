using System.IO;
using System.Text.Json;
using SleepPrompt.Models;

namespace SleepPrompt.Services;

/// <summary>
/// C# port of extract-sessions.py: walks the Claude Desktop sessions tree and lists session metadata.
/// Read-only; used to populate the editor's session picker.
/// </summary>
public sealed class ClaudeSessionService(AppSettings settings)
{
	public static string DefaultSessionsRoot => Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude-code-sessions");

	public static string DefaultTranscriptsRoot => Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

	private string SessionsRoot => string.IsNullOrWhiteSpace(settings.SessionsDir)
		? DefaultSessionsRoot : settings.SessionsDir;

	private readonly JsonSerializerOptions options = new() { WriteIndented = true };

	public IReadOnlyList<SessionInfo> GetSessions()
	{
		var root = SessionsRoot;
		if (!Directory.Exists(root))
			return [];

		var records = new List<SessionInfo>();

		// root/<workspace>/<session>/local_*.json
		foreach (var workspace in Directory.EnumerateDirectories(root))
		{
			foreach (var session in Directory.EnumerateDirectories(workspace))
			{
				foreach (var file in Directory.EnumerateFiles(session, "local_*.json"))
				{
					var info = TryRead(file);
					if (info is not null)
						records.Add(info);
				}
			}
		}

		return [.. records.OrderByDescending(r => r.CreatedAt)];
	}

	private static SessionInfo? TryRead(string file)
	{
		try
		{
			using var doc = JsonDocument.Parse(File.ReadAllText(file));
			var root = doc.RootElement;

			long created = GetLong(root, "createdAt");
			var model = NormalizeModel(GetString(root, "model") ?? "");
			var effort = GetString(root, "effort");
			return new SessionInfo(
				CliSessionId: GetString(root, "cliSessionId") ?? GetString(root, "sessionId"),
				SessionName: GetString(root, "title") ?? "(unnamed)",
				Project: GetString(root, "originCwd"),
				Model: model,
				Effort: effort,
				CreatedAt: created,
				CreatedDate: created > 0
					? DateTimeOffset.FromUnixTimeMilliseconds(created).LocalDateTime.ToString("yyyy-MM-dd HH:mm")
					: null);
		}
		catch (Exception ex) when (ex is JsonException or IOException)
		{
			return null;
		}
	}

	private static string NormalizeModel(string model)
	{
		if (string.IsNullOrEmpty(model))
			return model;
		// Match base model names and strip version suffixes
		var baseParts = new[] { "claude-fable-5", "claude-opus-4-8", "claude-sonnet-4-6", "claude-haiku-4-5" };
		foreach (var base_model in baseParts)
		{
			if (model.StartsWith(base_model))
				return base_model;
		}
		return model;
	}

	private string TranscriptsRoot => string.IsNullOrWhiteSpace(settings.TranscriptsDir)
		? DefaultTranscriptsRoot : settings.TranscriptsDir;

	/// <summary>
	/// Folders the user has granted Claude Desktop access to — the keys of
	/// <c>preferences.epitaxyPrefs.epitaxy-folder-permission-mode.&lt;accountId&gt;</c> in
	/// <c>%APPDATA%/Claude/claude_desktop_config.json</c>. The account id comes from
	/// <c>cowork-enabled-cli-ops.json</c>. Used to populate the editor's working-directory picker.
	/// </summary>
	private static string ClaudeAppDataDir => Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude");

	/// <summary>The Desktop owner account id (from <c>cowork-enabled-cli-ops.json</c>), or null.</summary>
	private static string? ReadOwnerAccountId()
	{
		var opsFile = Path.Combine(ClaudeAppDataDir, "cowork-enabled-cli-ops.json");
		if (!File.Exists(opsFile))
			return null;
		try
		{
			using var ops = JsonDocument.Parse(File.ReadAllText(opsFile));
			return GetString(ops.RootElement, "ownerAccountId");
		}
		catch (Exception ex) when (ex is IOException or JsonException)
		{
			return null;
		}
	}

	/// <summary>
	/// Writes a Desktop session-metadata file (<c>local_*.json</c>) so a headless CLI run shows up in Claude
	/// Desktop's sidebar. The CLI only writes the transcript under <c>~/.claude/projects</c>; Desktop lists
	/// sessions from its own store (<c>claude-code-sessions/&lt;account&gt;/&lt;workspace&gt;/local_*.json</c>),
	/// which a CLI run never creates. Best-effort: returns false (no throw) when the store layout is absent.
	/// </summary>
	public bool RegisterDesktopSession(string cliSessionId, string cwd, string model, string effort, string title)
	{
		if (string.IsNullOrWhiteSpace(cliSessionId) || string.IsNullOrWhiteSpace(cwd))
			return false;

		var accountId = ReadOwnerAccountId();
		if (string.IsNullOrWhiteSpace(accountId))
			return false;

		var accountDir = Path.Combine(SessionsRoot, accountId);
		if (!Directory.Exists(accountDir))
			return false;

		// One workspace folder per device; pick the most recently used.
		var workspaceDir = Directory.EnumerateDirectories(accountDir)
			.OrderByDescending(Directory.GetLastWriteTimeUtc)
			.FirstOrDefault();
		if (workspaceDir is null)
			return false;

		var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
		var localId = "local_" + Guid.NewGuid();
		var meta = new Dictionary<string, object?>
		{
			["sessionId"] = localId,
			["cliSessionId"] = cliSessionId,
			["cwd"] = cwd,
			["originCwd"] = cwd,
			["lastFocusedAt"] = now,
			["createdAt"] = now,
			["lastActivityAt"] = now,
			["model"] = model,
			["isArchived"] = false,
			["title"] = string.IsNullOrWhiteSpace(title) ? "(SleepPrompt task)" : title,
			["titleSource"] = "auto",
			["permissionMode"] = "auto",
			["enabledMcpTools"] = new Dictionary<string, object?>(),
			["remoteMcpServersConfig"] = Array.Empty<object>(),
			["chromePermissionMode"] = "skip_all_permission_checks",
			["completedTurns"] = 1,
			["alwaysAllowedReasons"] = Array.Empty<object>(),
			["sessionPermissionUpdates"] = Array.Empty<object>(),
		};

		if (effort is not null)
			meta["effort"] = effort;

		try
		{
			var json = JsonSerializer.Serialize(meta, options);
			File.WriteAllText(Path.Combine(workspaceDir, localId + ".json"), json);
			return true;
		}
		catch (Exception ex) when (ex is IOException or JsonException)
		{
			return false;
		}
	}

	public static IReadOnlyList<string> GetRecentWorkingDirectories()
	{
		try
		{
			var configFile = Path.Combine(ClaudeAppDataDir, "claude_desktop_config.json");
			var accountId = ReadOwnerAccountId();
			if (string.IsNullOrWhiteSpace(accountId) || !File.Exists(configFile))
				return [];

			using var cfg = JsonDocument.Parse(File.ReadAllText(configFile));
			if (!cfg.RootElement.TryGetProperty("preferences", out var prefs)
				|| !prefs.TryGetProperty("epitaxyPrefs", out var epitaxy)
				|| !epitaxy.TryGetProperty($"epitaxy-folder-permission-mode.{accountId}", out var folders)
				|| folders.ValueKind != JsonValueKind.Object)
				return [];

			return [.. folders.EnumerateObject().Select(p => p.Name).Where(Directory.Exists)];
		}
		catch (Exception ex) when (ex is IOException or JsonException)
		{
			return [];
		}
	}

	/// <summary>
	/// Best-effort last <paramref name="count"/> messages of a session as one markdown string, read from the
	/// CLI transcript (~/.claude/projects/&lt;munged-path&gt;/&lt;sessionId&gt;.jsonl). Newlines are preserved so the
	/// markdown renderer can format lists/code; messages are separated by a horizontal rule. Null when no
	/// transcript is found.
	/// </summary>
	public string? GetLastMessages(string? cliSessionId, int count = 3)
	{
		if (string.IsNullOrWhiteSpace(cliSessionId))
			return null;

		var root = TranscriptsRoot;
		if (!Directory.Exists(root))
			return null;

		string? file = null;
		foreach (var dir in Directory.EnumerateDirectories(root))
		{
			var candidate = Path.Combine(dir, cliSessionId + ".jsonl");
			if (File.Exists(candidate))
			{
				file = candidate;
				break;
			}
		}
		if (file is null)
			return null;

		try
		{
			// Keep only the tail; transcripts can be large.
			var tail = new Queue<string>(capacity: 400);
			foreach (var line in File.ReadLines(file))
			{
				if (tail.Count == 400)
					tail.Dequeue();
				tail.Enqueue(line);
			}

			// Collect the last <count> messages, then restore chronological order. Full text — not capped.
			var recent = new List<string>(count);
			foreach (var line in tail.Reverse())
			{
				var text = ExtractMessageText(line);
				if (string.IsNullOrWhiteSpace(text))
					continue;
				recent.Add(text!.Replace("\r", "").Trim());
				if (recent.Count == count)
					break;
			}
			if (recent.Count == 0)
				return null;
			recent.Reverse();
			return string.Join("\n\n---\n\n", recent);
		}
		catch (Exception ex) when (ex is IOException or JsonException)
		{
			return null;
		}
	}

	private static string? ExtractMessageText(string line)
	{
		if (string.IsNullOrWhiteSpace(line))
			return null;
		try
		{
			using var doc = JsonDocument.Parse(line);
			var root = doc.RootElement;
			var type = GetString(root, "type");
			if (type is not ("assistant" or "user") || !root.TryGetProperty("message", out var msg))
				return null;
			if (!msg.TryGetProperty("content", out var content))
				return null;

			// content is either a plain string (user) or an array of blocks (assistant).
			if (content.ValueKind == JsonValueKind.String)
				return content.GetString();
			if (content.ValueKind == JsonValueKind.Array)
			{
				foreach (var block in content.EnumerateArray())
				{
					if (GetString(block, "type") == "text")
						return GetString(block, "text");
				}
			}
			return null;
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static string? GetString(JsonElement e, string name)
		=> e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

	private static long GetLong(JsonElement e, string name)
		=> e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
}
