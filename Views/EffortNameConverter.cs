using System.Globalization;
using System.Windows.Data;

namespace SleepPrompt.Views;

/// <summary>Maps a Claude effort id to a display label (display only — the id stays the value).</summary>
public sealed class EffortNameConverter : IValueConverter
{
	private static readonly Dictionary<string, string> Labels = new()
	{
		["low"] = "Low",
		["medium"] = "Medium",
		["high"] = "High",
		["xhigh"] = "Extra High",
		["max"] = "Max",
	};

	public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> value is string id && Labels.TryGetValue(id, out var label) ? label : value ?? "";

	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> throw new NotSupportedException();
}
