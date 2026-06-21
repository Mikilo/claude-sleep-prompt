using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleepPrompt.Services;

namespace SleepPrompt.ViewModels;

/// <summary>Editable app settings pane. Persists to Data/settings.json on Save.</summary>
public partial class SettingsViewModel : ObservableObject
{
	private readonly AppSettings _settings;
	private readonly Action _onSaved;

	[ObservableProperty] private string _orgId;
	[ObservableProperty] private string _claudePath;
	[ObservableProperty] private string _manualSessionKey;
	[ObservableProperty] private string _firefoxProfilesPath;
	[ObservableProperty] private string _chromeUserDataPath;
	[ObservableProperty] private string _edgeUserDataPath;

	public string DefaultFirefoxPath => BrowserCookieService.DefaultFirefoxUserData;
	public string DefaultChromePath => BrowserCookieService.DefaultChromeUserData;
	public string DefaultEdgePath => BrowserCookieService.DefaultEdgeUserData;
	public string DefaultSessionsPath => ClaudeSessionService.DefaultSessionsRoot;
	public string DefaultTranscriptsPath => ClaudeSessionService.DefaultTranscriptsRoot;
	[ObservableProperty] private string _sessionsDir;
	[ObservableProperty] private string _transcriptsDir;
	[ObservableProperty] private int _schedulerIntervalSeconds;
	[ObservableProperty] private string _statusLine = "";
	[ObservableProperty] private string _sessionKeyStatus = "";
	[ObservableProperty] private string _orgIdStatus = "";

	public SettingsViewModel(AppSettings settings, Action onSaved)
	{
		_settings = settings;
		_onSaved = onSaved;
		_orgId = settings.OrgId;
		_claudePath = settings.ClaudePath;
		_manualSessionKey = settings.ManualSessionKey;
		_firefoxProfilesPath = settings.FirefoxProfilesPath;
		_chromeUserDataPath = settings.ChromeUserDataPath;
		_edgeUserDataPath = settings.EdgeUserDataPath;
		_sessionsDir = settings.SessionsDir;
		_transcriptsDir = settings.TranscriptsDir;
		_schedulerIntervalSeconds = settings.SchedulerIntervalSeconds;
	}

	[RelayCommand]
	private void Save()
	{
		_settings.OrgId = OrgId.Trim();
		_settings.ClaudePath = ClaudePath.Trim();
		_settings.ManualSessionKey = ManualSessionKey.Trim();
		_settings.FirefoxProfilesPath = FirefoxProfilesPath.Trim();
		_settings.ChromeUserDataPath = ChromeUserDataPath.Trim();
		_settings.EdgeUserDataPath = EdgeUserDataPath.Trim();
		_settings.SessionsDir = SessionsDir.Trim();
		_settings.TranscriptsDir = TranscriptsDir.Trim();
		_settings.SchedulerIntervalSeconds = SchedulerIntervalSeconds;
		_settings.Save();
		StatusLine = $"Saved at {DateTime.Now:HH:mm:ss}.";
		_onSaved();
	}

	/// <summary>Probes the configured browsers for a claude.ai sessionKey and reports the result.</summary>
	[RelayCommand]
	private void TestSessionKey()
	{
		try
		{
			var probe = new AppSettings
			{
				ManualSessionKey = ManualSessionKey.Trim(),
				FirefoxProfilesPath = FirefoxProfilesPath.Trim(),
				ChromeUserDataPath = ChromeUserDataPath.Trim(),
				EdgeUserDataPath = EdgeUserDataPath.Trim(),
			};
			var key = new BrowserCookieService(probe).GetSessionKey();
			SessionKeyStatus = $"Found: {key}";
		}
		catch (SessionKeyNotFoundException ex)
		{
			SessionKeyStatus = ex.Message;
		}
	}

	[RelayCommand] private void OpenFirefoxDir() => OpenDir(FirefoxProfilesPath, DefaultFirefoxPath);
	[RelayCommand] private void OpenChromeDir() => OpenDir(ChromeUserDataPath, DefaultChromePath);
	[RelayCommand] private void OpenEdgeDir() => OpenDir(EdgeUserDataPath, DefaultEdgePath);
	[RelayCommand] private void OpenSessionsDir() => OpenDir(SessionsDir, DefaultSessionsPath);
	[RelayCommand] private void OpenTranscriptsDir() => OpenDir(TranscriptsDir, DefaultTranscriptsPath);

	private static void OpenDir(string value, string defaultPath)
	{
		var path = string.IsNullOrWhiteSpace(value) ? defaultPath : value;
		if (Directory.Exists(path))
			Process.Start("explorer.exe", path);
	}

	/// <summary>Probes the configured browsers for the lastActiveOrg cookie and reports the result.</summary>
	[RelayCommand]
	private void TestOrgId()
	{
		// OrgId field blank = try extraction; non-blank = manual override (no extraction needed).
		var probe = new AppSettings
		{
			OrgId = "",  // force extraction even if field has a value, so user can verify what the cookie holds
			FirefoxProfilesPath = FirefoxProfilesPath.Trim(),
			ChromeUserDataPath = ChromeUserDataPath.Trim(),
			EdgeUserDataPath = EdgeUserDataPath.Trim(),
		};
		var orgId = new BrowserCookieService(probe).GetOrgId();
		OrgIdStatus = string.IsNullOrWhiteSpace(orgId)
			? "Not found in any browser. Log in to claude.ai or set OrgId manually."
			: $"Found: {orgId}";
	}
}
