using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SleepPrompt.Services;

namespace SleepPrompt.ViewModels;

public partial class JournalEntryViewModel(JournalEntry entry, Action<JournalEntry> onMarkSeen) : ObservableObject
{
	private static readonly System.Text.Json.JsonSerializerOptions options = new() { WriteIndented = true };

	private readonly Action<JournalEntry> _onMarkSeen = onMarkSeen;

	public DateTimeOffset Timestamp => entry.Timestamp;
	public string TaskName => entry.TaskName;
	public string Status   => entry.Status;
	public string Snippet  => entry.Snippet;
	public string Model    => entry.Model;
	public string Effort   => entry.Effort;
	public string Prompt   => entry.Prompt;
	public string FullOutput { get; } = ParseFullOutput(entry.RawLine);

	[ObservableProperty]
	public partial bool IsExpanded { get; set; }

	[ObservableProperty]
	public partial bool Seen { get; set; } = entry.Seen;

	[RelayCommand]
	private void Toggle() => IsExpanded = !IsExpanded;

	[RelayCommand]
	private void MarkSeen()
	{
		if (!Seen)
		{
			Seen = true;
			_onMarkSeen(entry with { Seen = true });
		}
	}

	/// <summary>Copies the run result to the clipboard, pretty-printed when it parses as JSON (else verbatim).</summary>
	[RelayCommand]
	private void CopyResultJson()
	{
		var text = FullOutput;
		try
		{
			using var doc = System.Text.Json.JsonDocument.Parse(text);
			text = System.Text.Json.JsonSerializer.Serialize(doc.RootElement,
				options);
		}
		catch (System.Text.Json.JsonException) { /* not JSON — copy raw */ }
		System.Windows.Clipboard.SetText(text);
	}

	private static string ParseFullOutput(string rawLine)
	{
		try
		{
			using var doc = System.Text.Json.JsonDocument.Parse(rawLine);
			var root = doc.RootElement;
			var stdout = root.TryGetProperty("stdout", out var s) && s.ValueKind == System.Text.Json.JsonValueKind.String
				? s.GetString() ?? "" : "";
			var stderr = root.TryGetProperty("stderr", out var e) && e.ValueKind == System.Text.Json.JsonValueKind.String
				? e.GetString() ?? "" : "";
			return (stdout.Length > 0 ? stdout : stderr).Trim();
		}
		catch
		{
			return "";
		}
	}
}
