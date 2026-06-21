using System.Windows.Threading;
using SleepPrompt.Models;

namespace SleepPrompt.Services;

/// <summary>
/// Background engine: on each tick, evaluates enabled tasks and dispatches those that are due.
/// A per-task in-memory lock prevents a long-running execution from being re-fired by the next tick.
/// </summary>
public sealed class TaskSchedulerService
{
	private readonly TaskStoreService _store;
	private readonly ClaudeQuotaService _quota;
	private readonly ClaudeExecutionService _exec;
	private readonly JournalService _journal;
	private readonly DispatcherTimer _timer;
	private readonly HashSet<string> _running = [];

	public bool IsPaused { get; set; }

	/// <summary>Raised after each tick so the UI can refresh derived indicators.</summary>
	public event EventHandler? Ticked;

	/// <summary>Raised after a task finishes running (success or failure).</summary>
	public event EventHandler? TaskCompleted;

	public TaskSchedulerService(TaskStoreService store, ClaudeQuotaService quota, ClaudeExecutionService exec,
		JournalService journal, AppSettings settings)
	{
		_store = store;
		_quota = quota;
		_exec = exec;
		_journal = journal;
		var seconds = Math.Max(5, settings.SchedulerIntervalSeconds);
		_timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
		_timer.Tick += async (_, _) => await TickAsync();
	}

	public void Start() => _timer.Start();

	public void Stop() => _timer.Stop();

	/// <summary>Manual "run tasks now" — same evaluation as an automatic tick.</summary>
	public Task RunDueNowAsync() => TickAsync();

	/// <summary>Next fire moment for an AtTime task: today at HH:mm, or tomorrow if already past.</summary>
	public static DateTime? NextFire(TaskTrigger trigger, DateTime now)
	{
		if (trigger.Type != TriggerType.AtTime || !TimeOnly.TryParse(trigger.Time, out var t))
			return null;
		var today = now.Date + t.ToTimeSpan();
		return now <= today ? today : today.AddDays(1);
	}

	private async Task TickAsync()
	{
		if (IsPaused)
			return;

		var now = DateTime.Now;
		foreach (var task in _store.Tasks.ToList())
		{
			if (!task.Enabled || _running.Contains(task.Id))
				continue;

			if (task.State.RunCount >= task.Trigger.RepeatCount)
			{
				if (task.State.LastStatus is not (TaskRunStatus.Completed or TaskRunStatus.Failed))
				{
					task.State.LastStatus = TaskRunStatus.Completed;
					task.State.StatusLabel = "completed";
				}
				continue;
			}

			if (await IsDueAsync(task, now))
				_ = RunTaskAsync(task);
			else if (task.Trigger.Type == TriggerType.QuotaAvailable)
			{
				task.State.LastStatus = TaskRunStatus.WaitingForQuota;
				var resetsAt = _quota.LoadCached()?.Snapshot.FiveHourResetsAt;
				task.State.StatusLabel = resetsAt is { } r && r > DateTimeOffset.Now
					? $"quota resets {r.LocalDateTime:HH:mm}"
					: "waiting for quota";
			}
			else
			{
				task.State.LastStatus = TaskRunStatus.WaitingForSchedule;
				task.State.StatusLabel = NextFire(task.Trigger, now) is { } fire
					? (fire.Date > now.Date ? $"tomorrow at {fire:HH:mm}" : $"at {fire:HH:mm}")
					: "waiting";
			}
		}

		Ticked?.Invoke(this, EventArgs.Empty);
	}

	private async Task<bool> IsDueAsync(TaskDefinition task, DateTime now)
	{
		switch (task.Trigger.Type)
		{
			case TriggerType.AtTime:
			{
				if (!TimeOnly.TryParse(task.Trigger.Time, out var t))
					return false;
				var fireToday = now.Date + t.ToTimeSpan();
				// Fire only when we've crossed the scheduled moment AND that moment is after
				// the task was last armed (LastRunAt = DateTime.Now on save), so a past
				// time-of-day doesn't trigger immediately on save.
				return now >= fireToday
					&& (task.State.LastRunAt is null || fireToday > task.State.LastRunAt.Value);
			}

			case TriggerType.QuotaAvailable:
				try
				{
					var snapshot = await _quota.GetAsync();
					return snapshot.FiveHourUtilizationPercent < task.Trigger.QuotaBelowPercent;
				}
				catch
				{
					// Quota unavailable (cookie/API issue) — not due this tick.
					return false;
				}

			default:
				return false;
		}
	}

	private async Task RunTaskAsync(TaskDefinition task)
	{
		_running.Add(task.Id);
		task.State.LastStatus = TaskRunStatus.Running;
		task.State.StatusLabel = "running…";
		try
		{
			var result = await _exec.RunAsync(task);

			if (result.Success && string.IsNullOrWhiteSpace(task.Content.SessionId) && !string.IsNullOrWhiteSpace(result.SessionId))
				task.Content.SessionId = result.SessionId;

			task.State.LastStatus = result.Success ? TaskRunStatus.Completed : TaskRunStatus.Failed;
			task.State.StatusLabel = result.Success ? "completed" : "failed";
			task.State.LastOutput = result.OutputSnippet;
		}
		catch (Exception ex)
		{
			task.State.LastStatus = TaskRunStatus.Failed;
			task.State.StatusLabel = "failed";
			task.State.LastOutput = ex.Message;
			_journal.Append(task.Id, task.Name, "failed", -1, [], "", ex.ToString());
		}
		finally
		{
			task.State.RunCount++;
			task.State.LastRunAt = DateTime.Now;
			_running.Remove(task.Id);
			_store.Save();
			Ticked?.Invoke(this, EventArgs.Empty);
			TaskCompleted?.Invoke(this, EventArgs.Empty);
		}

		// Sleep request: honor only once nothing else is mid-run, so a parallel task isn't cut off.
		if (task.SleepAfterRun && _running.Count == 0)
		{
			_journal.Append(task.Id, task.Name, "sleep-requested", 0, [], "Computer suspend requested by task.", "");
			SleepService.Suspend();
		}
	}
}
