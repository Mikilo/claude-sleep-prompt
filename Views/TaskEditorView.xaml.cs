using System.Windows;
using System.Windows.Controls;

namespace SleepPrompt.Views;

public partial class TaskEditorView : UserControl
{
	private const double PromptLargeFontSize = 18;
	private const double PromptSmallFontSize = 13;
	private const int PromptShrinkLineCount = 4;

	public TaskEditorView()
	{
		InitializeComponent();
	}

	// The session-name header opens its action menu on left-click (Claude-Desktop style).
	private void OnSessionHeaderClick(object sender, RoutedEventArgs e)
	{
		if (sender is Button { ContextMenu: { } menu } button)
		{
			menu.PlacementTarget = button;
			menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
			menu.IsOpen = true;
		}
	}

	private void OnPromptLoaded(object sender, RoutedEventArgs e) => UpdatePromptFontSize();

	private void OnPromptTextChanged(object sender, TextChangedEventArgs e) => UpdatePromptFontSize();

	private void UpdatePromptFontSize()
	{
		// LineCount is -1 until the TextBox has been laid out.
		int lines = prompt_box.LineCount;
		if (lines < 0)
			return;
		// Hysteresis: shrinking rewraps the text into fewer lines, so growing back at the
		// same threshold would oscillate. Grow back only once clearly short again.
		if (prompt_box.FontSize == PromptLargeFontSize && lines >= PromptShrinkLineCount)
			prompt_box.FontSize = PromptSmallFontSize;
		else if (prompt_box.FontSize == PromptSmallFontSize && lines <= PromptShrinkLineCount - 2)
			prompt_box.FontSize = PromptLargeFontSize;
	}
}
