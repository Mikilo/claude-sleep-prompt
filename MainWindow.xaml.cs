using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SleepPrompt.ViewModels;

namespace SleepPrompt;

public partial class MainWindow : Window
{
	/// <summary>When false (default), closing the window hides it to the tray instead of exiting.</summary>
	public bool AllowClose { get; set; }

	public MainWindow()
	{
		InitializeComponent();
	}

	/// <summary>
	/// A click on a list item always restores its editor — even when the item is already selected
	/// (no SelectionChanged) and a Timeline/Journal/Settings view is currently overlaying the pane.
	/// </summary>
	private void OnListItemClicked(object sender, System.Windows.Input.MouseButtonEventArgs e)
	{
		if (DataContext is not MainViewModel vm)
			return;
		var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
		if (item?.DataContext is { } data)
			vm.ReopenItem(data);
	}

	private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
	{
		while (node is not null and not T)
			node = VisualTreeHelper.GetParent(node);
		return node as T;
	}

	private void OnMinimizeClicked(object sender, RoutedEventArgs e) => Hide();

	private void OnMaximizeClicked(object sender, RoutedEventArgs e)
	{
		WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
		max_button.Content = WindowState == WindowState.Maximized ? "❐" : "▢";
	}

	private void OnCloseClicked(object sender, RoutedEventArgs e)
	{
		AllowClose = true;
		Close();
	}

	protected override void OnClosing(CancelEventArgs e)
	{
		if (!AllowClose)
		{
			e.Cancel = true;
			Hide();
		}
		base.OnClosing(e);
	}
}
