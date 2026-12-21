using System.Reflection;
using System.Runtime.Loader;

namespace SampleMod.Build;

/// <summary>dotnet run --project samples\SampleMod.Build -- [mod folder]</summary>
internal static class Program
{
    /// <summary>The assemblies whose types a definition can have.</summary>
    private const string TypesFrom = "VRage.Library;VRage.DCS;VRage.Core;VRage.Core.Game;VRage.Multiplayer;Game2.Simulation;Game2.Client";

    private static int Main(string[] args)
    {
        string game = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "Game2Dir").Value!;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            Path.Combine(game, name.Name + ".dll") is var path && File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        // The game's library would look at this program's own references instead.
        AppContext.SetData("Keen.VRage.Library.DefaultMetadataContextAssemblies", TypesFrom);

        string mod = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine("samples", "SampleMod"));
        try
        {
            Console.WriteLine(ContentBuilder.Build(mod, TypesFrom.Split(';')));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
