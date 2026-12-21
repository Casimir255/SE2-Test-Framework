using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Platform.CrashReporting;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Core.Project;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Loader;

/// <summary>
/// The plugin in Steam's Launch Options. It does nothing unless se2test left a request a moment ago. Then it loads the
/// agent and the plugins under test, and sets what se2test otherwise passes as arguments. Without a request it only adds the
/// plugins of a second -plugins: argument, which the game leaves out. No Harmony, no hooks.
/// </summary>
public sealed class LoaderPlugin : IPlugin
{
    public LoaderPlugin(PluginHost host)
    {
        try { Start(host); }
        catch (Exception) { /* the game shows no error for this, it just closes */ }
    }

    // On its own, so that a type a game update removed is an exception in the try above.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Start(PluginHost host) =>
        LoaderRun.Start(LaunchFiles.Default, new LoaderGame(host), host.Args, Environment.GetEnvironmentVariable, () => DateTimeOffset.UtcNow);
}

/// <summary>
/// Verified against 4.1.1.97 by decompile. GameApp's constructor makes the PluginHost, which loads the plugins, and only then
/// builds the engine. Right before that it raises OnBeforeEngineInstantiated with the EngineBuilder, whose Configure gives
/// the builders of the core configurations. The game's own switches set the same properties a moment later
/// (CoreConfiguration.PostInit, [ArgSwitch]). Autosave stays as it is, because that setting is for the whole process, also for
/// a world the player opens later: the agent keeps its own worlds from autosaving.
/// </summary>
internal sealed class LoaderGame(PluginHost host) : ILoaderGame
{
    private Action<EngineBuilder>? _apply;

    public void Prepare(LaunchRequest request, Action<string> problem)
    {
        // Compiles them now: a game build without these fields fails here, before anything is loaded.
        foreach (string step in new[] { nameof(CrashReportsOff), nameof(AddModDirs) })
            RuntimeHelpers.PrepareMethod(typeof(LoaderGame).GetMethod(step, BindingFlags.NonPublic | BindingFlags.Static)!.MethodHandle);
        _apply = engine =>
        {
            Step(!request.CrashReports, "Reports to Keen could not be switched off", () => CrashReportsOff(engine));
            Step(request.ModDirs.Count > 0, "The game did not take the mod folders", () => AddModDirs(engine, request.ModDirs));
        };
        host.OnBeforeEngineInstantiated += _apply;

        void Step(bool wanted, string failed, Action step)
        {
            if (!wanted)
                return;
            try { step(); }
            catch (Exception ex) { problem($"{failed}: {ex.GetType().Name}: {ex.Message}"); }
        }
    }

    public void Cancel()
    {
        host.OnBeforeEngineInstantiated -= _apply;
        _apply = null;
    }

    public void AddPlugin(string dll)
    {
        // TryAddFromAssembly swallows a file that doesn't load, and the game then shows a message box and closes.
        Assembly.LoadFrom(dll);
        if (host.TryAddFromAssembly(dll) == null)
            throw new InvalidOperationException("It has no class that implements Keen.VRage.Core.Plugins.IPlugin.");
    }

    public void AddFromArgument(string entry) => host.TryAddFromAssembly(entry);

    /// <summary>-forceDisableCrashReporting</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CrashReportsOff(EngineBuilder engine) =>
        engine.Configure<CrashHandlerCoreConfigurationObjectBuilder>().EnableCrashReportingOverride = false;

    /// <summary>
    /// -globalProjectDirs: The game has made its locator already, but asks it only once the engine runs. The folders come
    /// after those of the VRage Hub's list, not before: ModLaunch makes sure that no other folder has the same mod.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AddModDirs(EngineBuilder engine, List<string> dirs)
    {
        var projects = engine.EntityBuilder.Components!.Select(c => c.ObjectBuilder).OfType<ProjectManagerEngineComponent.ObjectBuilder>().Single();
        var locator = (LocalProjectLocator)projects.ProjectLocators[""];
        locator.GlobalSearchPaths = [.. dirs, .. locator.GlobalSearchPaths ?? []];
        foreach (string dir in dirs)
            locator.AddSearchPath(dir);
    }
}
