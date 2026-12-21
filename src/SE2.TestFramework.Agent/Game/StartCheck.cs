using System.Runtime.CompilerServices;
using Keen.VRage.Core.Platform.CrashReporting;
using Keen.VRage.Library.Utils;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Whether a game that the loader started may load worlds. Verified against 4.1.1.97 by decompile: what saves by itself
/// are the timers and the cockpit entry of SaveSessionComponent, all through AutosaveGame, which the guard skips. One of them
/// is the startup autosave that copies a scenario into SaveGames (WorldSessionComponent sets StartupAutosave).
/// CrashHandler.Initialize takes -forceDisableCrashReporting into what IsProcessingCrashReports returns.
/// </summary>
internal static class StartCheck
{
    /// <summary>Null: all is as asked for. Anything unknown is a problem.</summary>
    public static string? Problem(LoaderStart start)
    {
        if (start.Problem != null)
            return start.Problem;
        try
        {
            if (!Hooks.AutosaveGuard.On)
                return $"The agent can't keep its worlds from autosaving in this game build ({Hooks.AutosaveGuard.OffReason}).";
            if (!start.Request.CrashReports && ReportsOn())
                return "The game did not switch its reports to Keen off, so it may send one when it closes.";
            return null;
        }
        catch (Exception ex) { return $"Can't tell whether the reports to Keen are off: {ex.Message}"; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ReportsOn() => Singleton<CrashHandler>.Instance.IsProcessingCrashReports();
}
