using System.Globalization;
using System.Windows.Data;

namespace SleepPrompt.Views;

/// <summary>true → false, false → true. Used for IsEnabled bindings when flag means "is loading".</summary>
public sealed class InverseBoolConverter : IValueConverter
{
	public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> value is not true;

	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> value is not true;
}
