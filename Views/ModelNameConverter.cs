using System.Globalization;
using System.Windows.Data;

namespace SleepPrompt.Views;

/// <summary>Maps a Claude model id to a short display name for the model picker (display only — the id stays the value).</summary>
public sealed class ModelNameConverter : IValueConverter
{
	private static readonly Dictionary<string, string> Short = new()
	{
		["claude-fable-5"] = "Fable 5",
		["claude-opus-4-8"] = "Opus 4.8",
		["claude-sonnet-4-6"] = "Sonnet 4.6",
		["claude-haiku-4-5"] = "Haiku 4.5",
	};

	public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> value is string id && Short.TryGetValue(id, out var name) ? name : value ?? "";

	public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
		=> throw new NotSupportedException();
}
