using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using SleepPrompt.Models;

namespace SleepPrompt.Services;

/// <summary>
/// Owns the in-memory task collection and persists it to Data/tasks.json.
/// Watches the file for external edits (auto-reload), suppressing the watcher during its own writes.
/// </summary>
public sealed class TaskStoreService : IDisposable
{
	private readonly FileSystemWatcher _watcher;
	private readonly DispatcherTimer _reloadDebounce;
	private DateTime _suppressWatcherUntil = DateTime.MinValue;

	public ObservableCollection<TaskDefinition> Tasks { get; } = [];

	/// <summary>Raised after an external edit triggered a reload.</summary>
	public event EventHandler? ReloadedFromDisk;

	public TaskStoreService()
	{
		AppPaths.EnsureDataDir();

		_reloadDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
		_reloadDebounce.Tick += (_, _) =>
		{
			_reloadDebounce.Stop();
			LoadFromDisk();
			ReloadedFromDisk?.Invoke(this, EventArgs.Empty);
		};

		_watcher = new FileSystemWatcher(AppPaths.DataDir, "tasks.json")
		{
			NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
		};
		_watcher.Changed += OnFileChanged;
		_watcher.Created += OnFileChanged;
		_watcher.Renamed += OnFileChanged;
		_watcher.EnableRaisingEvents = true;
	}

	public void LoadFromDisk()
	{
		List<TaskDefinition> loaded;
		if (File.Exists(AppPaths.TasksFile))
		{
			var json = File.ReadAllText(AppPaths.TasksFile);
			var doc = JsonSerializer.Deserialize<TasksDocument>(json, JsonConfig.Options);
			loaded = doc?.Tasks ?? [];
		}
		else
		{
			loaded = [];
		}

		// Normalize model strings: strip version suffixes (e.g., "claude-haiku-4-5-20251001" → "claude-haiku-4-5")
		foreach (var t in loaded)
			t.Content.Model = NormalizeModel(t.Content.Model);

		// Repopulate on the UI thread so bound views update safely.
		RunOnUi(() =>
		{
			Tasks.Clear();
			foreach (var t in loaded)
				Tasks.Add(t);
		});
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

	/// <summary>Atomic write (temp + replace). Suppresses the watcher so it does not self-trigger.</summary>
	public void Save()
	{
		AppPaths.EnsureDataDir();
		var doc = new TasksDocument { Tasks = [.. Tasks] };
		var json = JsonSerializer.Serialize(doc, JsonConfig.Options);

		_suppressWatcherUntil = DateTime.UtcNow.AddSeconds(2);
		var tmp = AppPaths.TasksFile + ".tmp";
		File.WriteAllText(tmp, json);
		File.Move(tmp, AppPaths.TasksFile, overwrite: true);
	}

	private void OnFileChanged(object sender, FileSystemEventArgs e)
	{
		if (DateTime.UtcNow < _suppressWatcherUntil)
			return;

		// Coalesce burst events; reload on the UI thread after the debounce.
		RunOnUi(() =>
		{
			_reloadDebounce.Stop();
			_reloadDebounce.Start();
		});
	}

	private static void RunOnUi(Action action)
	{
		var disp = Application.Current?.Dispatcher;
		if (disp is null || disp.CheckAccess())
			action();
		else
			disp.Invoke(action);
	}

	public void Dispose()
	{
		_watcher.Dispose();
		_reloadDebounce.Stop();
	}
}
