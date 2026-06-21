namespace SleepPrompt.Models;

public enum TaskRunStatus
{
	Idle,
	WaitingForSchedule,
	WaitingForQuota,
	Running,
	Completed,
	Failed,
}
