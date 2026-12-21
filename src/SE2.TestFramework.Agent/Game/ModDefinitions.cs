using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Game.Definitions;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Utils;
using SE2.TestFramework.Protocol;
using SE2Core;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Whether a mod's definitions are in the loaded world. Server tick. Verified against 4.1.1.97 by decompile:
///   DefinitionManager.TryGetDefinition(Guid, out Definition) searches every pushed set. A mod's set is pushed when its
///   world loads, and popped when the world goes away.
///   All projects' lists are merged into one set per name ("World"), so the manager can't say where a definition is from.
///   ContentCache.TryGetProjectIdentifier says which project a GUID's file belongs to: projects are mounted under their
///   id, and the first file with a GUID wins.
///   DefinitionSetManagerEngineComponent.GetDefinitionLocator(set) has the merged list. An override has its own GUID
///   there, and its base names it in PriorityOverrides or PartialDefinitions: DefinitionLoader applies exactly those.
/// </summary>
internal static class ModDefinitions
{
    public static ModsCheckResult Check(ModsCheckParams p)
    {
        var (placeable, clientOnly) = Building.Placeable();
        Guid? project = p.Project == null ? null : Guid.Parse(p.Project);
        var lists = project != null && p.Definitions.Exists(d => d.Override != null) ? Lists() : [];
        return new ModsCheckResult
        {
            Definitions = p.Definitions.Select(d =>
            {
                CheckedDefinition found = Check(d, placeable, clientOnly);
                return found.Loaded && project is { } id ? found with { FromMod = FromMod(d, id, lists) } : found;
            }).ToList(),
        };
    }

    private static bool? FromMod(ExpectedDefinition expected, Guid project, List<DictionaryReader<Guid, DefinitionLoadingData>> lists)
    {
        Guid own = Guid.Parse(expected.Override ?? expected.Id);
        bool? inMod = Singleton<FileSystem>.Instance.ContentCache.TryGetProjectIdentifier(new ResourceHandle(in own), out string? from)
            ? from?.Contains(project.ToString(), StringComparison.OrdinalIgnoreCase) : null;
        if (expected.Override == null || inMod != true)
            return inMod;
        if (lists.Count == 0)
            return null;
        Guid changed = Guid.Parse(expected.Id);
        return lists.Exists(l => l.TryGetValue(changed, out DefinitionLoadingData data) && (data.PriorityOverrides.Contains(own) || data.PartialDefinitions.Contains(own)));
    }

    /// <summary>What each set was loaded from. Empty when this build doesn't say.</summary>
    private static List<DictionaryReader<Guid, DefinitionLoadingData>> Lists()
    {
        var found = new List<DictionaryReader<Guid, DefinitionLoadingData>>();
        try
        {
            var sets = Singleton<VRageCore>.Instance.Engine.Get<ProjectBasedDefinitionSetManagerComponent>();
            foreach (string set in sets.AvailableDefinitionSets)
                // Already done: the list is in memory.
                if (sets.GetDefinitionLocator(set).GetDefinitionsAsync() is { IsCompleted: true } list)
                    found.Add(list.GetAwaiter().GetResult());
        }
        catch (Exception ex)
        {
            Log.Write($"mods.check: can't read the definition sets: {ex.Message}");
            found.Clear();
        }
        return found;
    }

    private static CheckedDefinition Check(ExpectedDefinition expected, HashSet<Guid> placeable, HashSet<Guid> clientOnly)
    {
        var id = Guid.Parse(expected.Id);
        if (!Singleton<DefinitionManager>.Instance.TryGetDefinition(id, out Definition? found))
            return new CheckedDefinition { Id = expected.Id };
        string kind = found switch
        {
            CubeBlockDefinition => ModDefinitionKinds.Block,
            ItemDefinition => ModDefinitionKinds.Item,
            PrefabDefinition => ModDefinitionKinds.Prefab,
            _ => ModDefinitionKinds.Other,
        };
        bool isBlock = kind == ModDefinitionKinds.Block, canPlace = placeable.Contains(id);
        return new CheckedDefinition
        {
            Id = expected.Id,
            Loaded = true,
            Type = found.GetType().FullName,
            Name = found.DebugNameShort,
            Kind = kind,
            Placeable = isBlock ? canPlace : null,
            Note = !isBlock || canPlace ? null
                : clientOnly.Contains(id) ? "only the client's half of a block uses it"
                : "no prefab of a block uses it, or it takes up no cells",
        };
    }
}
