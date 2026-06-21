using CommunityToolkit.Mvvm.ComponentModel;
using SleepPrompt.Models;

namespace SleepPrompt.ViewModels;

/// <summary>One session row in the sidebar. Marked when a scheduled task is attached to it.</summary>
public partial class SessionItemViewModel(SessionInfo info) : ObservableObject
{
	public SessionInfo Info { get; } = info;

	public string Title => string.IsNullOrWhiteSpace(Info.SessionName) ? "(unnamed)" : Info.SessionName;

	public string Subtitle
	{
		get
		{
			var project = Info.Project;
			if (string.IsNullOrWhiteSpace(project))
				return Info.CreatedDate ?? "";
			var tail = project!.Replace('/', '\\').TrimEnd('\\');
			var idx = tail.LastIndexOf('\\');
			return idx >= 0 ? tail[(idx + 1)..] : tail;
		}
	}

	public string? ToolTip
	{
		get
		{
			return Info.CliSessionId;
		}
	}

	/// <summary>True when a scheduled task targets this session — shows the badge.</summary>
	[ObservableProperty] private bool _hasTask;
}
