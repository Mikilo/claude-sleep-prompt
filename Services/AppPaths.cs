using System.IO;

namespace SleepPrompt.Services;

/// <summary>Resolves on-disk locations next to the executable.</summary>
public static class AppPaths
{
	public static string DataDir { get; } = Path.Combine(AppContext.BaseDirectory, "Data");
	public static string TasksFile => Path.Combine(DataDir, "tasks.json");
	public static string SettingsFile => Path.Combine(DataDir, "settings.json");
	public static string RunsLog => Path.Combine(DataDir, "runs.log");

	public static void EnsureDataDir() => Directory.CreateDirectory(DataDir);
}
