using Mono.Cecil;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Inspect;

/// <summary>Harmony patches and their conflicts, read from plugin files. Never loads or runs them.</summary>
public static class PatchInspector
{
    public const string Note = "Read from the files, without the game. Whether a method exists, is inherited or has overloads is not checked.";

    /// <summary>A file that can't be read is listed under Unknown, and added to <paramref name="unreadable"/>.</summary>
    public static PatchesResult Read(IEnumerable<string> files, PatchesParams? filter = null, List<string>? unreadable = null)
    {
        var patches = new List<FoundPatch>();
        var unknown = new List<PatchUnknown>();
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in files)
        {
            try
            {
                using ModuleDefinition module = ModuleDefinition.ReadModule(file, new ReaderParameters { InMemory = true, AssemblyResolver = new NoResolver() });
                if (module.Assembly == null)
                    throw new BadImageFormatException("It has no assembly.");
                string plugin = module.Assembly.Name.Name;
                if (!seen.TryAdd(plugin, file))
                    unknown.Add(new PatchUnknown { Where = file, Reason = $"It has the same assembly name as {seen[plugin]}. Both count as one plugin, so conflicts between them are not shown." });
                var reader = new PluginReader(module);
                reader.Read();
                patches.AddRange(reader.Patches);
                unknown.AddRange(reader.Unknown);
            }
            // Damaged files make Cecil throw almost anything.
            catch (Exception ex)
            {
                unreadable?.Add(file);
                unknown.Add(new PatchUnknown { Where = file, Reason = ex is BadImageFormatException ? "Not a .NET assembly, or damaged." : $"It can't be read: {ex.Message}" });
            }
        }
        return PatchRules.Result(Group(patches), unknown, filter ?? new PatchesParams(), Note);
    }

    /// <summary>
    /// Which patches are of the same method. A patch that names no overload means the only one, so it belongs to the
    /// one another plugin names. When several are named, there are overloads, and it must be yet another one.
    /// </summary>
    internal static IEnumerable<PatchedMethod> Group(IEnumerable<FoundPatch> patches)
    {
        foreach (var sameName in patches.GroupBy(p => (p.Target.Type, p.Target.Method, p.Target.Suffix)))
        {
            // A type found by name has no assembly: it can be any of them.
            var assemblies = sameName.Select(p => p.Target.Assembly).Where(a => a != null).Distinct().DefaultIfEmpty(null).ToList();
            foreach (string? assembly in assemblies)
            {
                var here = sameName.Where(p => p.Target.Assembly == null || p.Target.Assembly == assembly).ToList();
                var picked = here.Where(p => p.Target.OverloadUnknown).ToList();
                var every = here.Where(p => p.Target.EveryOverload).ToList();
                var open = here.Except(picked).Except(every).Where(p => p.Target.Parameters == null).ToList();
                var named = here.Except(picked).Where(p => p.Target.Parameters != null).GroupBy(p => p.Target.Parameters).ToList();

                if (named.Count == 1)
                {
                    yield return Method([.. named[0], .. open, .. every], assembly);
                }
                else
                {
                    foreach (var overload in named)
                        yield return Method([.. overload, .. every], assembly);
                    if (open.Count > 0 || (named.Count == 0 && every.Count > 0))
                        yield return Method([.. open, .. every], assembly);
                }
                // Listed, but never held against another plugin.
                foreach (var plugin in picked.GroupBy(p => p.Entry.Plugin))
                    yield return Method([.. plugin], assembly);
            }
        }
    }

    private static PatchedMethod Method(List<FoundPatch> patches, string? assembly) =>
        new() { Target = patches[0].Target.Text, Assembly = assembly, Patches = patches.Select(p => p.Entry).Distinct().ToList() };

    /// <summary>Only the given files are opened, never what they reference.</summary>
    private sealed class NoResolver : IAssemblyResolver
    {
        public AssemblyDefinition Resolve(AssemblyNameReference name) => throw new AssemblyResolutionException(name);
        public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters) => throw new AssemblyResolutionException(name);
        public void Dispose() { }
    }
}

/// <summary>One patch of one plugin.</summary>
internal sealed record FoundPatch(Target Target, PatchEntry Entry);
