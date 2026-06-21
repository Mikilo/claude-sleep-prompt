using System.Globalization;
using System.Windows.Data;

namespace SleepPrompt.Views;

/// <summary>
/// Turns [AlternationIndex, total count] into a reversed one-based "#N" label: entries are listed
/// newest-first, so the oldest entry shows #1 and the newest shows the highest number.
/// </summary>
public sealed class OneBasedIndexConverter : IMultiValueConverter
{
	public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
		=> values is [int index, int count] ? $"#{count - index}" : "";

	public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture)
		=> throw new NotSupportedException();
}
