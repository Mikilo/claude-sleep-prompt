using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace SleepPrompt.Views;

/// <summary>0 → Collapsed, >0 → Visible. Used to hide counters when count is zero.</summary>
public sealed class IntToVisibilityConverter : IValueConverter
{
	public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> value is int i && i > 0 ? Visibility.Visible : Visibility.Collapsed;

	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> Visibility.Visible.Equals(value) ? 1 : 0;
}
