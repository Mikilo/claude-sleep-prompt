namespace SleepPrompt.Models;

public enum TriggerType
{
	/// <summary>Fire at a time of day (date-less; next occurrence).</summary>
	AtTime,
	/// <summary>Fire when quota utilization drops below a threshold.</summary>
	QuotaAvailable,
}
