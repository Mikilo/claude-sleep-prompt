using CommunityToolkit.Mvvm.ComponentModel;

namespace SleepPrompt.Models;

public partial class TaskDefinition : ObservableObject
{
	[ObservableProperty] private string _id = Guid.NewGuid().ToString();
	[ObservableProperty] private string _name = "New task";
	[ObservableProperty] private bool _enabled = true;

	/// <summary>Put the computer to sleep once this task's run finishes (and no other task is running).</summary>
	[ObservableProperty] private bool _sleepAfterRun;

	[ObservableProperty] private TaskTrigger _trigger = new();
	[ObservableProperty] private TaskContent _content = new();
	[ObservableProperty] private TaskState _state = new();
}
