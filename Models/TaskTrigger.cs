using CommunityToolkit.Mvvm.ComponentModel;

namespace SleepPrompt.Models;

public partial class TaskTrigger : ObservableObject
{
	[ObservableProperty] private TriggerType _type = TriggerType.AtTime;

	/// <summary>Time of day "HH:mm" for <see cref="TriggerType.AtTime"/>. Only the hour matters — no date.</summary>
	[ObservableProperty] private string _time = "23:30";

	/// <summary>For <see cref="TriggerType.QuotaAvailable"/>: fire when utilization% &lt; this. 100 = any capacity free.</summary>
	[ObservableProperty] private double _quotaBelowPercent = 100;

	/// <summary>Max number of executions. 1 = once.</summary>
	[ObservableProperty] private int _repeatCount = 1;
}
