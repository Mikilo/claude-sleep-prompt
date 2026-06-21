using CommunityToolkit.Mvvm.ComponentModel;

namespace SleepPrompt.Models;

public partial class TaskContent : ObservableObject
{
	[ObservableProperty] private string _prompt = "";

	/// <summary>Existing Claude session to resume. Empty = start a new session and capture its id.</summary>
	[ObservableProperty] private string? _sessionId;

	[ObservableProperty] private string _model = "claude-sonnet-4-6";

	[ObservableProperty] private string _effort = "medium";

	/// <summary>
	/// Working directory the <c>claude</c> CLI runs in. Determines which project the resulting
	/// session is filed under (so it surfaces in Claude Desktop). Empty = inherit the app's cwd.
	/// </summary>
	[ObservableProperty] private string _workingDirectory = "";

	/// <summary>Run the task in a fresh git worktree of <see cref="WorkingDirectory"/> instead of the repo itself.</summary>
	[ObservableProperty] private bool _useWorktree;

	/// <summary>Branch/folder name for the worktree. Empty = derived from the task title at run time.</summary>
	[ObservableProperty] private string _worktreeName = "";
}
