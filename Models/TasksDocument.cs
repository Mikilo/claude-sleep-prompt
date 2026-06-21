namespace SleepPrompt.Models;

/// <summary>Root of tasks.json.</summary>
public sealed class TasksDocument
{
	public List<TaskDefinition> Tasks { get; set; } = [];
}
