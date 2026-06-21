using CommunityToolkit.Mvvm.ComponentModel;

namespace SleepPrompt.Models;

public partial class TaskState : ObservableObject
{
	[ObservableProperty] private int _runCount;
	[ObservableProperty] private DateTime? _lastRunAt;
	[ObservableProperty] private TaskRunStatus _lastStatus = TaskRunStatus.Idle;

	/// <summary>Short snippet of the last run's result text (full output goes to runs.log).</summary>
	[ObservableProperty] private string? _lastOutput;

	/// <summary>Human-readable status shown in the sidebar (e.g. "at 14:30", "quota resets 16:40").</summary>
	[ObservableProperty] private string _statusLabel = "";
}
