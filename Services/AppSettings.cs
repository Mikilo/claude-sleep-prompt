using System.IO;
using System.Text.Json;

namespace SleepPrompt.Services;

/// <summary>User-editable settings (Data/settings.json). Defaults match the original Python scripts.</summary>
public sealed class AppSettings
{
	/// <summary>Claude organization id used in the usage API URL.</summary>
	public string OrgId { get; set; } = "";

	/// <summary>Executable used to run prompts. Resolved on PATH if not absolute.</summary>
	public string ClaudePath { get; set; } = "claude";

	/// <summary>Firefox "Profiles" directory. Empty = autodetect under %AppData%\Mozilla\Firefox\Profiles.</summary>
	public string FirefoxProfilesPath { get; set; } = "";

	/// <summary>Chrome "User Data" directory. Empty = autodetect under %LocalAppData%\Google\Chrome\User Data.</summary>
	public string ChromeUserDataPath { get; set; } = "";

	/// <summary>Edge "User Data" directory. Empty = autodetect under %LocalAppData%\Microsoft\Edge\User Data.</summary>
	public string EdgeUserDataPath { get; set; } = "";

	/// <summary>Manual claude.ai sessionKey override. When set, browser cookie extraction is skipped.</summary>
	public string ManualSessionKey { get; set; } = "";

	/// <summary>Claude Desktop sessions root. Empty = ~/AppData/Roaming/Claude/claude-code-sessions.</summary>
	public string SessionsDir { get; set; } = "";

	/// <summary>Claude CLI transcripts root (jsonl per session). Empty = ~/.claude/projects.</summary>
	public string TranscriptsDir { get; set; } = "";

	/// <summary>Scheduler poll interval.</summary>
	public int SchedulerIntervalSeconds { get; set; } = 60;

	/// <summary>0 = "resets at HH:mm", 1 = "resets in Xh Ym". Persists the user's last toggle choice.</summary>
	public int QuotaResetMode { get; set; } = 0;

	public static AppSettings Load()
	{
		AppPaths.EnsureDataDir();

		if (File.Exists(AppPaths.SettingsFile))
		{
			try
			{
				var json = File.ReadAllText(AppPaths.SettingsFile);
				var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonConfig.Options);
				if (loaded is not null)
					return loaded;
			}
			catch (Exception ex)
			{
				throw new InvalidOperationException($"Failed to read {AppPaths.SettingsFile}: {ex.Message}", ex);
			}
		}

		var fresh = new AppSettings();
		File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(fresh, JsonConfig.Options));
		return fresh;
	}

	public void Save()
	{
		AppPaths.EnsureDataDir();
		File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this, JsonConfig.Options));
	}
}
