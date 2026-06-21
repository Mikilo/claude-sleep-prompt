using System.Runtime.InteropServices;

namespace SleepPrompt.Services;

/// <summary>Puts the machine to sleep (suspend, not hibernate) after a task run when requested.</summary>
public static class SleepService
{
	[DllImport("powrprof.dll", SetLastError = true)]
	private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

	public static bool Suspend() => SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);
}
