using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleepPrompt.Models;
using SleepPrompt.Services;

namespace SleepPrompt.ViewModels;

/// <summary>Kind of marker on the timeline — drives its colour in the view.</summary>
public enum TimelineKind { Task, DueNow, FiveHourReset, WeeklyReset }

public sealed record TimelineItem(string Name, string Label, double Y, TimelineKind Kind, TaskDefinition? Task = null);
public sealed record TimelineTick(string Label, double Y, bool IsDayChange = false);

/// <summary>
/// Vertical timeline of upcoming events. The axis starts at the current hour (minutes dropped) and
/// graduates one tick per hour with no gaps, spanning a fixed 24-hour window. Scheduled at-time tasks
/// falling inside that window are shown alongside the five-hour and weekly quota resets when known.
/// </summary>
public sealed partial class TimelineViewModel : ObservableObject
{
	/// <summary>Pixels per hour on the vertical axis.</summary>
	public const double HourPx = 46;

	/// <summary>Length of the timeline window in hours.</summary>
	private const int WindowHours = 24;

	/// <summary>Minimum vertical gap between markers; closer ones are nudged down so labels don't overlap.</summary>
	private const double MinGap = 34;

	public ObservableCollection<TimelineItem> Items { get; } = [];
	public ObservableCollection<TimelineTick> Ticks { get; } = [];
	public ObservableCollection<string> QuotaWaiters { get; } = [];

	/// <summary>Invoked when a task marker is clicked — wired by MainViewModel to open the task editor.</summary>
	public Action<TaskDefinition>? OpenTaskRequested { get; set; }

	/// <summary>Y of the "now" line, measured from the top (the current hour).</summary>
	[ObservableProperty] private double _nowY;

	/// <summary>Total height of the axis canvas in pixels.</summary>
	[ObservableProperty] private double _axisHeight = HourPx * WindowHours;

	/// <summary>True when there are quota waiters to display.</summary>
	[ObservableProperty] private bool _hasQuotaWaiters;

	[RelayCommand]
	private void OpenItem(TimelineItem? item)
	{
		if (item?.Task is { } task)
			OpenTaskRequested?.Invoke(task);
	}

	public void Refresh(IEnumerable<TaskDefinition> tasks, QuotaSnapshot? quota = null)
	{
		var now = DateTime.Now;
		var top = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0); // current hour, minutes dropped
		var end = top.AddHours(WindowHours); // fixed 24-hour window

		double Y(DateTime t) => (t - top).TotalHours * HourPx;
		// Day name prefixes the time once the marker falls on a later calendar day.
		string TimeLabel(DateTime t) => t.Date == now.Date ? t.ToString("HH:mm") : t.ToString("ddd HH:mm");

		Items.Clear();
		QuotaWaiters.Clear();
		HasQuotaWaiters = false;

		// 1) Collect raw events (tasks + quota resets), keeping each task's source for click-to-open.
		var raw = new List<(DateTime When, string Name, TimelineKind Kind, TaskDefinition? Task)>();

		foreach (var task in tasks)
		{
			if (!task.Enabled || task.State.RunCount >= task.Trigger.RepeatCount)
				continue;

			if (task.Trigger.Type == TriggerType.QuotaAvailable)
			{
				QuotaWaiters.Add($"{task.Name} — when quota < {task.Trigger.QuotaBelowPercent:0.#}%");
				HasQuotaWaiters = true;
				continue;
			}

			var next = TaskSchedulerService.NextFire(task.Trigger, now);
			if (next is not { } fire || fire > end)
				continue;

			bool dueNow = (fire - now).TotalMinutes <= 1;
			raw.Add((fire, task.Name, dueNow ? TimelineKind.DueNow : TimelineKind.Task, task));
		}

		if (quota?.FiveHourResetsAt is { } fiveHour && fiveHour.LocalDateTime > top && fiveHour.LocalDateTime <= end)
			raw.Add((fiveHour.LocalDateTime, "5-hour quota reset", TimelineKind.FiveHourReset, null));
		if (quota?.SevenDayResetsAt is { } weekly && weekly.LocalDateTime > top && weekly.LocalDateTime <= end)
			raw.Add((weekly.LocalDateTime, "Weekly quota reset", TimelineKind.WeeklyReset, null));

		// 2) Lay out: sort by time, nudge overlapping markers down so their labels stay readable.
		double lastY = double.NegativeInfinity;
		double maxY = 0;
		foreach (var e in raw.OrderBy(e => e.When))
		{
			double y = Math.Max(Y(e.When), lastY + MinGap);
			lastY = y;
			maxY = Math.Max(maxY, y);
			Items.Add(new TimelineItem(e.Name, TimeLabel(e.When), y, e.Kind, e.Task));
		}

		// 3) Hour ticks: every hour across the fixed 24-hour window.
		//    Prefix the day name on the first tick of each new calendar day; mark it as a day-change for brighter line.
		int hours = WindowHours;
		Ticks.Clear();
		var lastTickDay = top.Date;
		for (int h = 0; h <= hours; h++)
		{
			var t = top.AddHours(h);
			bool isDayChange = h > 0 && t.Date != lastTickDay;
			string label = isDayChange ? t.ToString("ddd HH:mm") : t.ToString("HH:mm");
			lastTickDay = t.Date;
			Ticks.Add(new TimelineTick(label, h * HourPx, isDayChange));
		}

		NowY = Y(now);
		// Cover both the hour grid and any markers nudged past the last tick.
		AxisHeight = Math.Max(hours * HourPx, maxY + HourPx);
	}
}
