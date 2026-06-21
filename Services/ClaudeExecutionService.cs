using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using SleepPrompt.Models;

namespace SleepPrompt.Services;

public sealed record ExecutionResult(bool Success, string? SessionId, string OutputSnippet, string RawOutput);

/// <summary>
/// Runs a prompt through the <c>claude</c> CLI and records the result in the journal.
/// Command shape: <c>claude [-r sessionId] --model M [--effort E] --output-format json --dangerously-skip-permissions</c>,
/// with the prompt fed on <c>stdin</c>. The CLI runs non-interactively because stdout is redirected (non-TTY);
/// closing stdin signals EOF, so the process completes the single turn and exits on its own. (Replaces the
/// removed <c>-p</c>/<c>--print</c> flag — stdin + redirected stdout is the supported pipe path.)
/// Empty sessionId omits <c>-r</c> so the CLI creates a new session; its id is parsed back out.
/// Empty effort omits <c>--effort</c> (Haiku has no effort parameter).
/// </summary>
public sealed class ClaudeExecutionService(AppSettings settings, JournalService journal, ClaudeSessionService sessions)
{
	public async Task<ExecutionResult> RunAsync(TaskDefinition task, CancellationToken ct = default)
	{
		var args = BuildArgs(task);
		var (file, prefix) = ResolveLauncher(settings.ClaudePath);

		var workingDir = NormalizeDir(task.Content.WorkingDirectory);
		if (!string.IsNullOrWhiteSpace(workingDir) && !Directory.Exists(workingDir))
			throw new DirectoryNotFoundException($"Task working directory does not exist: {workingDir}");

		var psi = new ProcessStartInfo
		{
			FileName = file,
			// Sets the project the CLI files its session under, so it appears in Claude Desktop.
			// Empty string is ignored by ProcessStartInfo, leaving the app's own cwd in effect.
			WorkingDirectory = workingDir,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true,
			StandardOutputEncoding = Encoding.UTF8,
		};
		foreach (var p in prefix)
			psi.ArgumentList.Add(p);
		foreach (var a in args)
			psi.ArgumentList.Add(a);

		using var proc = new Process { StartInfo = psi };
		proc.Start();

		try
		{
			// Feed the prompt on stdin, then close it so the CLI sees EOF and runs the single turn.
			await proc.StandardInput.WriteAsync(task.Content.Prompt.AsMemory(), ct);
			proc.StandardInput.Close();

			var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
			var stderrTask = proc.StandardError.ReadToEndAsync(ct);
			await proc.WaitForExitAsync(ct);
			var stdout = await stdoutTask;
			var stderr = await stderrTask;

			var (sessionId, resultText) = ParseOutput(stdout);
			bool success = proc.ExitCode == 0;

			journal.Append(task.Id, task.Name, success ? "completed" : "failed", proc.ExitCode,
				prefix.Concat(args), stdout, stderr,
				model: task.Content.Model,
				effort: task.Content.Effort,
				prompt: task.Content.Prompt);

			// New session that completed: register it in Desktop's store so it shows in the sidebar.
			// (Resumed sessions already have an entry.)
			if (success && !string.IsNullOrWhiteSpace(sessionId)
				&& string.IsNullOrWhiteSpace(task.Content.SessionId) && !string.IsNullOrWhiteSpace(workingDir))
			{
				sessions.RegisterDesktopSession(sessionId!, workingDir, task.Content.Model, task.Content.Effort, task.Name);
			}

			var snippet = Truncate((success ? resultText : stderr).Trim(), 500);
			return new ExecutionResult(success, sessionId, snippet, stdout);
		}
		finally
		{
			// Safety net: if the run was cancelled or the CLI hung, never leave a stray process behind.
			if (!proc.HasExited)
			{
				try
				{
					proc.Kill(entireProcessTree: true);
				}
				catch { /* already gone */ }
			}
		}
	}

	/// <summary>Converts a title to a git-safe lowercase slug (alphanumerics kept, runs of others → single '-').</summary>
	public static string Slugify(string title)
	{
		var sb = new StringBuilder(title.Length);
		bool lastDash = false;
		foreach (var c in title.Trim().ToLowerInvariant())
		{
			if (char.IsLetterOrDigit(c))
			{
				sb.Append(c);
				lastDash = false;
			}
			else if (!lastDash && sb.Length > 0)
			{
				sb.Append('-');
				lastDash = true;
			}
		}
		var slug = sb.ToString().Trim('-');
		return slug.Length > 0 ? slug : "task";
	}

	/// <summary>
	/// Canonicalizes a working-directory path and uppercases the drive letter. Claude Desktop slugs sessions
	/// with an upper-case drive (<c>C--...</c>); a lower-case drive (<c>c:\</c>) would file the transcript under
	/// a different slug, hiding it from Desktop. Empty stays empty.
	/// </summary>
	private static string NormalizeDir(string dir)
	{
		if (string.IsNullOrWhiteSpace(dir))
			return dir;
		var full = Path.GetFullPath(dir);
		if (full.Length >= 2 && full[1] == ':' && char.IsLetter(full[0]))
			full = char.ToUpperInvariant(full[0]) + full[1..];
		return full;
	}

	private static List<string> BuildArgs(TaskDefinition task)
	{
		var a = new List<string>();
		if (!string.IsNullOrWhiteSpace(task.Content.SessionId))
		{
			a.Add("-r");
			a.Add(task.Content.SessionId!);
		}
		a.Add("--model");
		a.Add(task.Content.Model);
		if (!string.IsNullOrWhiteSpace(task.Content.Effort))
		{
			a.Add("--effort");
			a.Add(task.Content.Effort);
		}
		if (task.Content.UseWorktree)
		{
			a.Add("--worktree");
			a.Add(string.IsNullOrWhiteSpace(task.Content.WorktreeName) ? Slugify(task.Name) : task.Content.WorktreeName);
		}
		a.Add("--output-format");
		a.Add("json");
		a.Add("--dangerously-skip-permissions");
		return a;
	}

	/// <summary>
	/// Resolves how to launch the CLI. A native .exe is run directly (clean argument escaping);
	/// a .cmd/.bat shim must go through cmd.exe. Returns (fileName, prefixArgs).
	/// </summary>
	private static (string File, string[] Prefix) ResolveLauncher(string claudePath)
	{
		var resolved = ResolveOnPath(claudePath);
		var ext = Path.GetExtension(resolved).ToLowerInvariant();
		if (ext is ".cmd" or ".bat")
			return ("cmd.exe", ["/c", resolved]);
		return (resolved, []);
	}

	private static string ResolveOnPath(string command)
	{
		if (Path.IsPathRooted(command) && File.Exists(command))
			return command;

		var hasExt = Path.HasExtension(command);
		var exts = hasExt ? [""] : new[] { ".exe", ".cmd", ".bat", "" };
		var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);

		foreach (var dir in dirs)
		{
			if (string.IsNullOrWhiteSpace(dir))
				continue;
			foreach (var ext in exts)
			{
				var candidate = Path.Combine(dir, command + ext);
				if (File.Exists(candidate))
					return candidate;
			}
		}

		// Not found on PATH; hand the bare name to the OS and let it fail loudly at start.
		return command;
	}

	private static (string? SessionId, string ResultText) ParseOutput(string stdout)
	{
		try
		{
			using var doc = JsonDocument.Parse(stdout);
			var root = doc.RootElement;
			string? sessionId = root.TryGetProperty("session_id", out var s) && s.ValueKind == JsonValueKind.String
				? s.GetString()
				: null;
			string result = root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String
				? r.GetString() ?? stdout
				: stdout;
			return (sessionId, result);
		}
		catch (JsonException)
		{
			return (null, stdout);
		}
	}

	private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
