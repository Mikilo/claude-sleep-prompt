using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleepPrompt.Models;
using SleepPrompt.Services;

namespace SleepPrompt.ViewModels;

public partial class MainViewModel : ObservableObject
{
	private readonly TaskStoreService _store;
	private readonly TaskSchedulerService _scheduler;
	private readonly ClaudeQuotaService _quota;
	private readonly ClaudeSessionService _sessions;
	private readonly JournalService _journal;
	private readonly AppSettings _settings;
	private readonly TimelineViewModel _timeline = new();
	private readonly JournalViewModel _journalVm;

	public ObservableCollection<TaskDefinition> Tasks => _store.Tasks;
	public ObservableCollection<SessionItemViewModel> Sessions { get; } = [];

	/// <summary>Filtered Tasks view: a completed task whose session is already listed graduates to SESSIONS.</summary>
	public ICollectionView TasksView { get; }

	/// <summary>Filtered Sessions view, optionally narrowed to sessions that have a task (the toggle).</summary>
	public ICollectionView SessionsView { get; }

	/// <summary>Toggle: when true, SESSIONS lists only sessions that have a task attached.</summary>
	[ObservableProperty] private bool _showOnlyTaskedSessions;

	partial void OnShowOnlyTaskedSessionsChanged(bool value) => SessionsView.Refresh();

	/// <summary>Main pane content: TaskEditorViewModel | TimelineViewModel | JournalViewModel | null.</summary>
	[ObservableProperty] private object? _currentContent;

	[ObservableProperty] private TaskDefinition? _selectedTask;
	[ObservableProperty] private SessionItemViewModel? _selectedSession;
	[ObservableProperty] private bool _isPaused;
	[ObservableProperty] private string _quotaText = "Quota: —";
	[ObservableProperty, NotifyPropertyChangedFor(nameof(HasErrors))] private int _errorCount;
	public bool HasErrors => ErrorCount > 0;

	/// <summary>Filtered task count (shown in TASKS list) — shown next to Tasks header. Hidden if 0.</summary>
	[ObservableProperty] private int _taskCount;

	/// <summary>Total journal entries — shown next to the Journal menu button.</summary>
	[ObservableProperty] private int _journalCount;

	/// <summary>Total sessions — shown next to the Sessions list header.</summary>
	[ObservableProperty] private int _sessionCount;

	/// <summary>True when loading sessions — disables the refresh button.</summary>
	[ObservableProperty] private bool _isLoadingSessions;

	/// <summary>True when the last quota fetch found no claude.ai sessionKey — drives the warning banner.</summary>
	[ObservableProperty] private bool _sessionKeyMissing;

	/// <summary>Hover detail for the quota indicator.</summary>
	[ObservableProperty] private string _quotaTooltip = "";

	private QuotaSnapshot? _quotaSnapshot;
	private DateTimeOffset? _quotaCachedAt;
	private int _quotaResetMode; // 0 = "resets at HH:mm", 1 = "resets in Xh Ym"
	private DispatcherTimer? _countdownTimer;

	public MainViewModel(TaskStoreService store, TaskSchedulerService scheduler, ClaudeQuotaService quota,
		ClaudeSessionService sessions, JournalService journal, AppSettings settings)
	{
		_store = store;
		_scheduler = scheduler;
		_quota = quota;
		_sessions = sessions;
		_journal = journal;
		_settings = settings;
		_journalVm = new JournalViewModel(journal);
		_timeline.OpenTaskRequested = OpenTaskFromTimeline;

		TasksView = new ListCollectionView(_store.Tasks) { Filter = TaskFilter };
		SessionsView = new ListCollectionView(Sessions) { Filter = SessionFilter };

		_scheduler.Ticked += (_, _) =>
		{
			RecomputeCounts();
			TasksView.Refresh();
			TaskCount = TasksView.Cast<object>().Count();
			if (CurrentContent == _timeline)
				_timeline.Refresh(Tasks, _quotaSnapshot);
		};
		_scheduler.TaskCompleted += (_, _) =>
		{
			// A finished run may have created a new Desktop session — surface it in the SESSIONS list.
			LoadSessions();
			_ = RefreshQuota();
		};
		_journal.Appended += (_, _) =>
		{
			JournalCount = _journal.UnseenCount();
			ErrorCount = _journal.UnseenFailedCount();
			if (CurrentContent == _journalVm)
				System.Windows.Application.Current?.Dispatcher.Invoke(_journalVm.Refresh);
		};
		_journal.SeenStatusChanged += (_, _) =>
		{
			JournalCount = _journal.UnseenCount();
			ErrorCount = _journal.UnseenFailedCount();
		};
		_store.ReloadedFromDisk += (_, _) =>
		{
			SelectedTask = null;
			SelectedSession = null;
			CurrentContent = null;
			CanDeleteCurrent = false;
			RefreshSessionMarks();
			RecomputeCounts();
		};

		LoadSessions();
		RecomputeCounts();
		JournalCount = _journal.UnseenCount();
		SessionCount = Sessions.Count;
		TaskCount = TasksView.Cast<object>().Count();

		_quotaResetMode = settings.QuotaResetMode;

		// Restore the last fetched quota across restarts.
		if (_quota.LoadCached() is { } cached)
			ApplyQuota(cached.Snapshot, cached.FetchedAt);

		// Fetch live quota on startup; fire-and-forget.
		_ = RefreshQuota();
	}

	// --- Quota indicator (click to toggle "resets at" / "resets in") ---

	private void ApplyQuota(QuotaSnapshot? snapshot, DateTimeOffset? cachedAt)
	{
		_quotaSnapshot = snapshot;
		_quotaCachedAt = cachedAt;
		UpdateQuotaText();
		if (_quotaResetMode == 1 && snapshot?.FiveHourResetsAt is { } r && r > DateTimeOffset.Now)
			StartCountdown();
		else
			StopCountdown();
	}

	private void UpdateQuotaText()
	{
		if (_quotaSnapshot is not { } s)
		{
			QuotaText = "Quota: —";
			QuotaTooltip = "No quota fetched yet.";
			return;
		}

		var extraSuffix = s.ExtraUsage is { IsEnabled: true } eu1 ? $" · Extra: {eu1.Utilization:0.#}%" : "";
		var basePart = $"5-hour: {s.FiveHourUtilizationPercent:0.#}%{extraSuffix}";

		// "empty if quota not used yet": no reset suffix until some quota has been consumed.
		if (s.FiveHourUtilizationPercent <= 0 || s.FiveHourResetsAt is not { } resetsAt)
		{
			QuotaText = basePart;
			QuotaTooltip = s.FiveHourUtilizationPercent <= 0 ? "Quota not used yet." : basePart;
		}
		else
		{
			var r = resetsAt.LocalDateTime;
			var atStr = $"resets at {r:HH:mm}";
			var inStr = $"resets in {FormatSpan(r - DateTime.Now)}";
			QuotaText = $"{basePart} · {(_quotaResetMode == 0 ? atStr : inStr)}";
			QuotaTooltip = $"{basePart} · {atStr} ({inStr})";
		}

		if (s.ExtraUsage is { IsEnabled: true } eu)
			QuotaTooltip += $"\nExtra: {eu.UsedCredits:0.#} / {eu.MonthlyLimit:0} {eu.Currency} ({eu.Utilization:0.#}%)";

		QuotaTooltip += $"\nWeekly: {s.SevenDayUtilizationPercent:0.#}% · {s.SevenDayResetsAt?.LocalDateTime:ddd HH:mm}";

		if (_quotaCachedAt is { } c)
			QuotaTooltip += $"\nfetched {c.LocalDateTime:HH:mm}";
	}

	private static string FormatSpan(TimeSpan span)
	{
		if (span <= TimeSpan.Zero)
			return "now";
		int h = (int)span.TotalHours, m = span.Minutes;
		return h > 0 ? $"{h}h {m}m" : $"{m}m";
	}

	[RelayCommand]
	private void ToggleQuotaDisplay()
	{
		_quotaResetMode = (_quotaResetMode + 1) % 2;
		_settings.QuotaResetMode = _quotaResetMode;
		_settings.Save();
		UpdateQuotaText();
		if (_quotaResetMode == 1 && _quotaSnapshot?.FiveHourResetsAt is { } r && r > DateTimeOffset.Now)
			StartCountdown();
		else
			StopCountdown();
	}

	private void StartCountdown()
	{
		if (_countdownTimer is not null)
			return;
		_countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
		_countdownTimer.Tick += (_, _) =>
		{
			UpdateQuotaText();
			if (_quotaSnapshot?.FiveHourResetsAt is not { } r || r <= DateTimeOffset.Now)
				StopCountdown();
		};
		_countdownTimer.Start();
	}

	private void StopCountdown()
	{
		_countdownTimer?.Stop();
		_countdownTimer = null;
	}

	private void LoadSessions()
	{
		IsLoadingSessions = true;
		try
		{
			Sessions.Clear();
			IReadOnlyList<SessionInfo> found;
			try
			{
				found = _sessions.GetSessions();
			}
			catch
			{
				found = [];
			}
			foreach (var s in found)
				Sessions.Add(new SessionItemViewModel(s));
			SessionCount = Sessions.Count;
			RefreshSessionMarks();
		}
		finally
		{
			// Delay flag reset to ensure UI shows disabled state for at least 250ms
			_ = Task.Delay(250).ContinueWith(_ => IsLoadingSessions = false, TaskScheduler.FromCurrentSynchronizationContext());
		}
	}

	private void RefreshSessionMarks()
	{
		foreach (var s in Sessions)
			s.HasTask = Tasks.Any(t => t.Content.SessionId == s.Info.CliSessionId && s.Info.CliSessionId is not null);
		TasksView.Refresh();
		SessionsView.Refresh();
		TaskCount = TasksView.Cast<object>().Count();
	}

	/// <summary>
	/// A completed task whose session already appears in the SESSIONS list is hidden from TASKS — it lives
	/// under SESSIONS instead. Pending and still-repeating tasks stay visible.
	/// </summary>
	private bool TaskFilter(object o)
	{
		if (o is not TaskDefinition t)
			return false;
		bool done = t.State.RunCount >= t.Trigger.RepeatCount && t.State.LastStatus == TaskRunStatus.Completed;
		bool listedAsSession = !string.IsNullOrWhiteSpace(t.Content.SessionId)
			&& Sessions.Any(s => s.Info.CliSessionId == t.Content.SessionId);
		return !(done && listedAsSession);
	}

	private bool SessionFilter(object o)
		=> o is SessionItemViewModel s && (!ShowOnlyTaskedSessions || s.HasTask);

	// --- Selection: a task or a session drives the editor; the two lists are mutually exclusive ---

	partial void OnSelectedTaskChanged(TaskDefinition? value)
	{
		if (value is null)
			return;
		SelectedSession = null;
		var session = Sessions.FirstOrDefault(s => s.Info.CliSessionId == value.Content.SessionId)?.Info;
		OpenEditor(value, session);
		TaskCount = TasksView.Cast<object>().Count();
	}

	partial void OnSelectedSessionChanged(SessionItemViewModel? value)
	{
		if (value is null)
			return;
		SelectedTask = null;
		OpenSessionEditor(value);
	}

	/// <summary>
	/// Re-open the editor for a clicked list item. Clicking the already-selected item does not raise
	/// SelectionChanged, so the click handler calls this to restore focus from an overlaying view.
	/// </summary>
	public void ReopenItem(object? item)
	{
		switch (item)
		{
			case TaskDefinition task:
				SelectedSession = null;
				SelectedTask = task;
				OpenEditor(task, Sessions.FirstOrDefault(s => s.Info.CliSessionId == task.Content.SessionId)?.Info);
				break;
			case SessionItemViewModel session:
				SelectedTask = null;
				SelectedSession = session;
				OpenSessionEditor(session);
				break;
		}
	}

	private void OpenSessionEditor(SessionItemViewModel value)
	{
		// Existing task attached to this session → edit it; else stage a new one bound to it.
		var task = Tasks.FirstOrDefault(t => t.Content.SessionId == value.Info.CliSessionId);
		task ??= new TaskDefinition
		{
			Name = value.Title,
			Content = new TaskContent { SessionId = value.Info.CliSessionId, Model = value.Info.Model ?? "claude-sonnet-4-6" },
		};
		OpenEditor(task, value.Info);
	}

	/// <summary>Open a task's editor in response to a click on its timeline marker.</summary>
	private void OpenTaskFromTimeline(TaskDefinition task)
	{
		var session = Sessions.FirstOrDefault(s => s.Info.CliSessionId == task.Content.SessionId)?.Info;
		SelectedSession = null;
		SelectedTask = task;
		OpenEditor(task, session);
	}

	/// <summary>Return the main pane to the selected session (preferred) or task after a view is toggled off.</summary>
	private void RestoreFocus()
	{
		if (SelectedSession is { } s)
			OpenSessionEditor(s);
		else if (SelectedTask is { } t)
			OpenEditor(t, Sessions.FirstOrDefault(x => x.Info.CliSessionId == t.Content.SessionId)?.Info);
		else
		{
			CurrentContent = null;
			CanDeleteCurrent = false;
		}
	}

	/// <summary>True when the current editor is for a task already in the store (drives the Delete button).</summary>
	[ObservableProperty] private bool _canDeleteCurrent;

	private void OpenEditor(TaskDefinition task, SessionInfo? session)
	{
		bool isExisting = Tasks.Contains(task);
		CanDeleteCurrent = isExisting;
		CurrentContent = new TaskEditorViewModel(task, session, _sessions, isExisting,
			getSnapshot: () => _quotaSnapshot,
			onSave: () =>
			{
				bool wasNew = !Tasks.Contains(task);
				if (wasNew)
					Tasks.Add(task);
				_store.Save();
				RefreshSessionMarks();
				RecomputeCounts();
				if (wasNew)
					CanDeleteCurrent = true;
				_ = _scheduler.RunDueNowAsync();
			},
			onDelete: () => DeleteCurrent());
	}

	partial void OnIsPausedChanged(bool value) => _scheduler.IsPaused = value;

	// --- Commands ---

	[RelayCommand]
	private void NewTask()
	{
		SelectedTask = null;
		SelectedSession = null;
		// Staged: lands in the store only when saved.
		OpenEditor(new TaskDefinition(), session: null);
		TaskCount = TasksView.Cast<object>().Count();
	}

	[RelayCommand]
	private void DeleteCurrent()
	{
		if (CurrentContent is not TaskEditorViewModel editor)
			return;
		Tasks.Remove(editor.Task);
		_store.Save();
		SelectedTask = null;
		SelectedSession = null;
		CurrentContent = null;
		CanDeleteCurrent = false;
		RefreshSessionMarks();
		RecomputeCounts();
	}

	[RelayCommand]
	private void ShowTimeline()
	{
		// Toggle: a second click returns focus to the selected session/task.
		if (CurrentContent == _timeline)
		{
			RestoreFocus();
			return;
		}
		CanDeleteCurrent = false;
		_timeline.Refresh(Tasks, _quotaSnapshot);
		CurrentContent = _timeline;
	}

	[RelayCommand]
	private void ShowJournal()
	{
		if (CurrentContent == _journalVm)
		{
			RestoreFocus();
			return;
		}
		CanDeleteCurrent = false;
		_journalVm.Refresh();
		CurrentContent = _journalVm;
	}

	[RelayCommand]
	private async Task RunNow() => await _scheduler.RunDueNowAsync();

	[RelayCommand]
	private void Reload()
	{
		_store.LoadFromDisk();
		LoadSessions();
	}

	[RelayCommand]
	private async Task RefreshQuota()
	{
		try
		{
			var snapshot = await _quota.GetAsync();
			ApplyQuota(snapshot, cachedAt: null);
			SessionKeyMissing = false;
			if (CurrentContent == _timeline)
				_timeline.Refresh(Tasks, snapshot);
		}
		catch (SessionKeyNotFoundException ex)
		{
			SessionKeyMissing = true;
			QuotaText = "Quota: no sessionKey";
			System.Diagnostics.Debug.WriteLine(ex.Message);
		}
		catch (Exception ex)
		{
			QuotaText = $"Quota: error ({ex.Message})";
		}
	}

	[RelayCommand]
	private void ShowSettings()
	{
		if (CurrentContent is SettingsViewModel)
		{
			RestoreFocus();
			return;
		}
		CanDeleteCurrent = false;
		CurrentContent = new SettingsViewModel(_settings, onSaved: () => SessionKeyMissing = false);
	}

	[RelayCommand]
	private void DismissSessionKeyWarning() => ShowSettings();

	[RelayCommand]
	private async Task RefreshSessions()
	{
		var startTime = DateTimeOffset.Now;
		LoadSessions();
		var elapsed = DateTimeOffset.Now - startTime;
		if (elapsed.TotalMilliseconds < 250)
			await Task.Delay(250 - (int)elapsed.TotalMilliseconds);
	}

	private void RecomputeCounts()
	{
		ErrorCount = _journal.UnseenFailedCount();
	}
}
