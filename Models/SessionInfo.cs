namespace SleepPrompt.Models;

/// <summary>One Claude Desktop session, surfaced in the editor's session picker.</summary>
public sealed record SessionInfo(
	string? CliSessionId,
	string SessionName,
	string? Project,
	string? Model,
	string? Effort,
	long CreatedAt,
	string? CreatedDate)
{
	public string Display => string.IsNullOrWhiteSpace(SessionName) ? (CliSessionId ?? "(unknown)") : $"{SessionName}  —  {CliSessionId}";
}
