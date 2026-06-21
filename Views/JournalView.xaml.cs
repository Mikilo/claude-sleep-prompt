using System.Windows.Controls;
using System.Windows.Input;
using SleepPrompt.ViewModels;

namespace SleepPrompt.Views;

public partial class JournalView : UserControl
{
	public JournalView()
	{
		InitializeComponent();
	}

	private void OnJournalEntryMouseEnter(object sender, MouseEventArgs e)
	{
		if (sender is System.Windows.FrameworkElement elem && elem.DataContext is JournalEntryViewModel entry)
			entry.MarkSeenCommand.Execute(null);
	}
}
