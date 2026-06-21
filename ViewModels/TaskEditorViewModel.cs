using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleepPrompt.Models;
using SleepPrompt.Services;

namespace SleepPrompt.ViewModels;

/// <summary>
/// Detail/edit pane for one task, shown when a session or task is selected.
/// Save re-arms the task: state (runCount/lastStatus/output) is reset and the task is persisted.
/// </summary>
public partial class TaskEditorViewModel : ObservableObject
{
	private static readonly Dictionary<string, string[]> EffortsByModel = new()
	{
		["claude-fable-5"] = ["low", "medium", "high", "xhigh", "max"],
		["claude-opus-4-8"] = ["low", "medium", "high", "xhigh", "max"],
		["claude-sonnet-4-6"] = ["low", "medium", "high", "max"],
		["claude-haiku-4-5"] = [], // Haiku has no effort parameter — flag omitted at execution.
	};

	private readonly Action _onSave;
	private readonly Action _onDelete;
	private readonly Func<QuotaSnapshot?> _getSnapshot;

	public TaskDefinition Task { get; }

	/// <summary>True when this task already exists in the store (drives the Delete button).</summary>
	public bool IsExistingTask { get; }

	/// <summary>Empty-prompt warning is suppressed until a save is attempted.</summary>
	[ObservableProperty]
	public partial bool ShowPromptWarning { get; set; }

	/// <summary>Missing-working-directory warning (new tasks only); suppressed until a save is attempted.</summary>
	[ObservableProperty]
	public partial bool ShowWorkingDirWarning { get; set; }

	/// <summary>Session context shown above the form (null when the task has no session yet).</summary>
	public string? SessionTitle { get; }
	public string? SessionProject { get; }
	public string? SessionProjectName => SessionProject is null ? null : Path.GetFileName(SessionProject.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
	public string? LastMessage { get; }
	public bool HasSessionContext => SessionTitle is not null;

	public string[] Models { get; } = [.. EffortsByModel.Keys];

	/// <summary>Working directories offered in the picker (Desktop-granted folders + any the user browses to).</summary>
	public ObservableCollection<string> RecentDirectories { get; }

	public TaskEditorViewModel(TaskDefinition task, SessionInfo? session, ClaudeSessionService sessions,
		bool isExistingTask, Action onSave, Func<QuotaSnapshot?> getSnapshot, Action onDelete)
	{
		Task = task;
		IsExistingTask = isExistingTask;
		_onSave = onSave;
		_onDelete = onDelete;
		_getSnapshot = getSnapshot;
		RecentDirectories = [string.Empty, .. ClaudeSessionService.GetRecentWorkingDirectories()];
		// A task may already point at a directory not in the granted list — keep it selectable.
		if (!string.IsNullOrWhiteSpace(Task.Content.WorkingDirectory) && !RecentDirectories.Contains(Task.Content.WorkingDirectory))
			RecentDirectories.Insert(0, Task.Content.WorkingDirectory);
		if (session is not null)
		{
			SessionTitle = session.SessionName;
			SessionProject = session.Project;
			LastMessage = sessions.GetLastMessages(session.CliSessionId) ?? "(no transcript found)";
			// Pre-populate effort from session if task doesn't have one
			if (!string.IsNullOrWhiteSpace(session.Effort))
				Task.Content.Effort = session.Effort;
		}
	}

	// --- Trigger ---

	public bool IsAtTime
	{
		get => Task.Trigger.Type == TriggerType.AtTime;
		set
		{
			if (value)
				Task.Trigger.Type = TriggerType.AtTime;
			RaiseTriggerChanged();
		}
	}

	public bool IsQuotaTrigger
	{
		get => Task.Trigger.Type == TriggerType.QuotaAvailable;
		set
		{
			if (value)
				Task.Trigger.Type = TriggerType.QuotaAvailable;
			RaiseTriggerChanged();
		}
	}

	/// <summary>"HH:mm" mirror of the trigger time; rejects unparseable input.</summary>
	public string TimeText
	{
		get => Task.Trigger.Time;
		set
		{
			if (TimeOnly.TryParse(value, out var t))
				Task.Trigger.Time = t.ToString("HH:mm");
			OnPropertyChanged();
		}
	}

	private void RaiseTriggerChanged()
	{
		OnPropertyChanged(nameof(IsAtTime));
		OnPropertyChanged(nameof(IsQuotaTrigger));
	}

	/// <summary>Number of times the task fires. >1 surfaces the follow-up-instructions warning.</summary>
	public int RepeatCount
	{
		get => Task.Trigger.RepeatCount;
		set
		{
			if (Task.Trigger.RepeatCount == value)
				return;
			Task.Trigger.RepeatCount = value;
			OnPropertyChanged();
			OnPropertyChanged(nameof(RepeatWarningVisible));
		}
	}

	public bool RepeatWarningVisible => Task.Trigger.RepeatCount > 1;

	// --- Session actions (Claude-Desktop-style header menu) ---

	[RelayCommand]
	private void ShowInExplorer()
	{
		if (Directory.Exists(SessionProject))
			Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SessionProject}\"") { UseShellExecute = true });
	}

	[RelayCommand]
	private void CopyPath()
	{
		if (!string.IsNullOrWhiteSpace(SessionProject))
			Clipboard.SetText(SessionProject);
	}

	[RelayCommand]
	private void CopyBranch()
	{
		var branch = ReadGitBranch(SessionProject);
		if (!string.IsNullOrEmpty(branch))
			Clipboard.SetText(branch);
	}

	/// <summary>Reads the current git branch from a working tree's HEAD (handles worktree .git files). Null if not a repo or detached.</summary>
	private static string? ReadGitBranch(string? dir)
	{
		if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
			return null;
		try
		{
			var gitPath = Path.Combine(dir, ".git");
			string headFile;
			if (File.Exists(gitPath))
			{
				// Worktree/submodule: ".git" is a file "gitdir: <path>".
				var line = File.ReadAllText(gitPath).Trim();
				const string marker = "gitdir:";
				if (!line.StartsWith(marker))
					return null;
				headFile = Path.Combine(line[marker.Length..].Trim(), "HEAD");
			}
			else if (Directory.Exists(gitPath))
				headFile = Path.Combine(gitPath, "HEAD");
			else
				return null;

			if (!File.Exists(headFile))
				return null;
			var head = File.ReadAllText(headFile).Trim();
			const string refPrefix = "ref: refs/heads/";
			return head.StartsWith(refPrefix) ? head[refPrefix.Length..] : null;
		}
		catch (IOException)
		{
			return null;
		}
	}

	// --- Content ---

	public string Model
	{
		get => Task.Content.Model;
		set
		{
			if (Task.Content.Model == value)
				return;
			Task.Content.Model = value;
			var efforts = Efforts;
			if (!efforts.Contains(Task.Content.Effort))
				Task.Content.Effort = efforts.Length > 0 ? "medium" : "";
			OnPropertyChanged();
			OnPropertyChanged(nameof(Efforts));
			OnPropertyChanged(nameof(HasEffort));
		}
	}

	/// <summary>Valid effort levels for the selected model; empty = model has no effort parameter.</summary>
	public string[] Efforts => EffortsByModel.TryGetValue(Task.Content.Model, out var e) ? e : ["low", "medium", "high"];

	public bool HasEffort => Efforts.Length > 0;

	/// <summary>Working directory the CLI runs in; determines which project the session is filed under.</summary>
	public string WorkingDirectoryText
	{
		get => Task.Content.WorkingDirectory;
		set
		{
			if (Task.Content.WorkingDirectory == value)
				return;
			Task.Content.WorkingDirectory = value;
			if (!string.IsNullOrWhiteSpace(value))
				ShowWorkingDirWarning = false;
			OnPropertyChanged();
		}
	}

	[RelayCommand]
	private void BrowseWorkingDirectory()
	{
		var dialog = new OpenFolderDialog { Title = "Select working directory" };
		if (Directory.Exists(WorkingDirectoryText))
			dialog.InitialDirectory = WorkingDirectoryText;
		if (dialog.ShowDialog() != true)
			return;
		if (!RecentDirectories.Contains(dialog.FolderName))
			RecentDirectories.Insert(0, dialog.FolderName);
		WorkingDirectoryText = dialog.FolderName;
	}

	public bool UseWorktree
	{
		get => Task.Content.UseWorktree;
		set
		{
			if (Task.Content.UseWorktree == value)
				return;
			Task.Content.UseWorktree = value;
			OnPropertyChanged();
		}
	}

	public string WorktreeName
	{
		get => Task.Content.WorktreeName;
		set
		{
			if (Task.Content.WorktreeName == value)
				return;
			Task.Content.WorktreeName = value;
			OnPropertyChanged();
		}
	}

	/// <summary>Hint shown when no explicit worktree name is set — the name derived from the title.</summary>
	public string WorktreeNamePlaceholder => ClaudeExecutionService.Slugify(Task.Name);

	public bool PromptIsEmpty => string.IsNullOrWhiteSpace(Task.Content.Prompt);

	/// <summary>Re-raised on prompt edits so the warning border updates live.</summary>
	public string PromptText
	{
		get => Task.Content.Prompt;
		set
		{
			Task.Content.Prompt = value;
			if (!string.IsNullOrWhiteSpace(value))
				ShowPromptWarning = false;
			OnPropertyChanged();
			OnPropertyChanged(nameof(PromptIsEmpty));
		}
	}

	// --- State line ---

	public string StateLine
	{
		get
		{
			var s = Task.State;
			var status = s.LastStatus switch
			{
				TaskRunStatus.Idle              => "idle",
				TaskRunStatus.WaitingForSchedule => s.StatusLabel.Length > 0 ? s.StatusLabel : "waiting",
				TaskRunStatus.WaitingForQuota   => s.StatusLabel.Length > 0 ? s.StatusLabel : "waiting for quota",
				TaskRunStatus.Running           => "running…",
				TaskRunStatus.Completed         => "completed",
				TaskRunStatus.Failed            => "failed",
				_                               => s.LastStatus.ToString().ToLower(),
			};
			var line = $"{status}  ·  {s.RunCount}/{Task.Trigger.RepeatCount} run(s)";
			if (s.LastRunAt is { } at && s.LastStatus is TaskRunStatus.Completed or TaskRunStatus.Failed)
				line += $"  ·  last {at:HH:mm}";
			return line;
		}
	}

	public string? LastOutput => Task.State.LastOutput;

	/// <summary>First line of <see cref="LastOutput"/>, capped at 64 chars, for the compact state line (full text in the tooltip).</summary>
	public string? LastOutputOneLine
	{
		get
		{
			var line = LastOutput?.Split('\r', '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } parts
				? parts[0] : null;
			if (line is null)
				return null;
			return line.Length <= 64 ? line : line[..64] + "…";
		}
	}

	[RelayCommand]
	private void Save()
	{
		if (PromptIsEmpty)
		{
			ShowPromptWarning = true;
			return;
		}
		ShowPromptWarning = false;

		// Working directory is mandatory for new (non-session) tasks; a resumed session already has its cwd.
		if (!HasSessionContext && string.IsNullOrWhiteSpace(WorkingDirectoryText))
		{
			ShowWorkingDirWarning = true;
			return;
		}
		ShowWorkingDirWarning = false;

		if (Task.Trigger.Type == TriggerType.QuotaAvailable)
		{
			var snap = _getSnapshot();
			if (snap is not null && snap.FiveHourUtilizationPercent < Task.Trigger.QuotaBelowPercent)
			{
				var result = MessageBox.Show(
					$"Current quota usage is {snap.FiveHourUtilizationPercent:0}%, which is already below your threshold of {Task.Trigger.QuotaBelowPercent:0}%.\n\nThis prompt will execute immediately. Continue?",
					"Task will run immediately",
					MessageBoxButton.OKCancel,
					MessageBoxImage.Warning);
				if (result != MessageBoxResult.OK)
					return;
			}
		}

		// Saving re-arms the task: a completed/failed task edited here is expected to run again.
		Task.State.RunCount = 0;
		Task.State.LastStatus = TaskRunStatus.Idle;
		Task.State.LastRunAt = DateTime.Now;   // "armed at" — prevents firing on a past time-of-day
		Task.State.LastOutput = null;
		_onSave();
		OnPropertyChanged(nameof(StateLine));
		OnPropertyChanged(nameof(LastOutput));
		OnPropertyChanged(nameof(LastOutputOneLine));
	}

	[RelayCommand]
	private void Delete()
	{
		var result = MessageBox.Show(
			$"Delete \"{Task.Name}\"? This cannot be undone.",
			"Delete task",
			MessageBoxButton.OKCancel,
			MessageBoxImage.Warning);
		if (result == MessageBoxResult.OK)
			_onDelete();
	}
}
