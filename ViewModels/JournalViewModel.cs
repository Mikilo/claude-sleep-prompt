using System.Collections.ObjectModel;
using SleepPrompt.Services;

namespace SleepPrompt.ViewModels;

/// <summary>Run history read from Data/runs.log — the place to actually see errors.</summary>
public sealed class JournalViewModel(JournalService journal)
{
	public ObservableCollection<JournalEntryViewModel> Entries { get; } = [];

	public void Refresh()
	{
		Entries.Clear();
		foreach (var e in journal.Read())
			Entries.Add(new JournalEntryViewModel(e, journal.MarkSeen));
	}
}
