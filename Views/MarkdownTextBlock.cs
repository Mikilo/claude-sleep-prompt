using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SleepPrompt.Views;

/// <summary>
/// Lightweight markdown renderer for transcript snippets (session last message, task output).
/// Supports headings, bullet/numbered lists, fenced code blocks, and inline bold/italic/code/links.
/// Anything it does not recognize falls back to a plain wrapped paragraph.
/// </summary>
public sealed class MarkdownTextBlock : ContentControl
{
	public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
		nameof(Markdown), typeof(string), typeof(MarkdownTextBlock),
		new PropertyMetadata(null, (d, _) => ((MarkdownTextBlock)d).Render()));

	public string? Markdown
	{
		get => (string?)GetValue(MarkdownProperty);
		set => SetValue(MarkdownProperty, value);
	}

	private static readonly Regex InlinePattern = new(
		@"(\*\*(?<bold>.+?)\*\*)|(\*(?<italic>[^*]+?)\*)|(`(?<code>[^`]+?)`)|(\[(?<linktext>[^\]]+)\]\((?<linkurl>[^)\s]+)\))",
		RegexOptions.Compiled);

	public MarkdownTextBlock()
	{
		IsTabStop = false;
		Focusable = false;
	}

	private void Render()
	{
		if (string.IsNullOrWhiteSpace(Markdown))
		{
			Content = null;
			return;
		}

		var panel = new StackPanel();
		var lines = Markdown.Replace("\r\n", "\n").Split('\n');
		var paragraph = new List<string>();
		List<string>? codeBlock = null;

		void FlushParagraph()
		{
			if (paragraph.Count == 0)
				return;
			panel.Children.Add(MakeTextBlock(string.Join(" ", paragraph), FontSize, FontWeights.Normal));
			paragraph.Clear();
		}

		foreach (var raw in lines)
		{
			var line = raw.TrimEnd();

			if (codeBlock is not null)
			{
				if (line.TrimStart().StartsWith("```"))
				{
					panel.Children.Add(MakeCodeBlock(string.Join("\n", codeBlock)));
					codeBlock = null;
				}
				else
					codeBlock.Add(raw);
				continue;
			}

			if (line.TrimStart().StartsWith("```"))
			{
				FlushParagraph();
				codeBlock = [];
				continue;
			}

			if (string.IsNullOrWhiteSpace(line))
			{
				FlushParagraph();
				continue;
			}

			if (Regex.IsMatch(line.Trim(), @"^([-*_])\1{2,}$"))
			{
				FlushParagraph();
				panel.Children.Add(new Border
				{
					Height = 1,
					Background = TryFindResource("BorderBrush") as Brush,
					Margin = new Thickness(0, 6, 0, 6),
				});
				continue;
			}

			var headingMatch = Regex.Match(line, @"^(#{1,4})\s+(.*)$");
			if (headingMatch.Success)
			{
				FlushParagraph();
				int level = headingMatch.Groups[1].Value.Length;
				var heading = MakeTextBlock(headingMatch.Groups[2].Value, FontSize + (5 - level), FontWeights.SemiBold);
				heading.Margin = new Thickness(0, 4, 0, 2);
				panel.Children.Add(heading);
				continue;
			}

			var bulletMatch = Regex.Match(line, @"^\s*([-*]|\d+\.)\s+(.*)$");
			if (bulletMatch.Success)
			{
				FlushParagraph();
				string marker = bulletMatch.Groups[1].Value;
				var item = new DockPanel { Margin = new Thickness(8, 1, 0, 1) };
				var bullet = MakeTextBlock(marker is "-" or "*" ? "•" : marker, FontSize, FontWeights.Normal);
				bullet.Margin = new Thickness(0, 0, 6, 0);
				DockPanel.SetDock(bullet, Dock.Left);
				bullet.VerticalAlignment = VerticalAlignment.Top;
				item.Children.Add(bullet);
				item.Children.Add(MakeTextBlock(bulletMatch.Groups[2].Value, FontSize, FontWeights.Normal));
				panel.Children.Add(item);
				continue;
			}

			paragraph.Add(line.Trim());
		}

		if (codeBlock is not null)
			panel.Children.Add(MakeCodeBlock(string.Join("\n", codeBlock)));
		FlushParagraph();

		Content = panel;
	}

	private TextBlock MakeTextBlock(string text, double fontSize, FontWeight weight)
	{
		var block = new TextBlock
		{
			TextWrapping = TextWrapping.Wrap,
			FontSize = fontSize,
			FontWeight = weight,
			Foreground = Foreground,
			Margin = new Thickness(0, 1, 0, 1),
		};
		AppendInlines(block.Inlines, text);
		return block;
	}

	private void AppendInlines(InlineCollection inlines, string text)
	{
		int pos = 0;
		foreach (Match match in InlinePattern.Matches(text))
		{
			if (match.Index > pos)
				inlines.Add(new Run(text[pos..match.Index]));

			if (match.Groups["bold"].Success)
				inlines.Add(new Run(match.Groups["bold"].Value) { FontWeight = FontWeights.Bold });
			else if (match.Groups["italic"].Success)
				inlines.Add(new Run(match.Groups["italic"].Value) { FontStyle = FontStyles.Italic });
			else if (match.Groups["code"].Success)
				inlines.Add(new Run(match.Groups["code"].Value)
				{
					FontFamily = new FontFamily("Consolas"),
					Background = TryFindResource("CardBrush") as Brush,
				});
			else if (match.Groups["linktext"].Success)
			{
				var link = new Hyperlink(new Run(match.Groups["linktext"].Value))
				{
					Foreground = TryFindResource("AccentBrush") as Brush ?? Foreground,
					ToolTip = match.Groups["linkurl"].Value,
				};
				string url = match.Groups["linkurl"].Value;
				link.Click += (_, _) =>
				{
					if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
						Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
				};
				inlines.Add(link);
			}

			pos = match.Index + match.Length;
		}
		if (pos < text.Length)
			inlines.Add(new Run(text[pos..]));
	}

	private Border MakeCodeBlock(string code)
	{
		return new Border
		{
			Background = TryFindResource("CardBrush") as Brush,
			BorderBrush = TryFindResource("BorderBrush") as Brush,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(4),
			Padding = new Thickness(8, 6, 8, 6),
			Margin = new Thickness(0, 3, 0, 3),
			Child = new TextBlock
			{
				Text = code,
				TextWrapping = TextWrapping.Wrap,
				FontFamily = new FontFamily("Consolas"),
				FontSize = FontSize - 1,
				Foreground = Foreground,
			},
		};
	}
}
