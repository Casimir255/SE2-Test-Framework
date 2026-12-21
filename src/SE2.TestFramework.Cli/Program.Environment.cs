using System.CommandLine;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>M3 commands: gravity, rays, planets, terrain and air.</summary>
internal static partial class Program
{
    private static async Task<int> EnvGravity(ParseResult args)
    {
        var p = EnvironmentArgs.Place(args);
        using var client = Connect(args);
        var r = await client.GetGravityAsync(p);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"at       {r.Point}{(r.EntityId is { } id ? $" ({id})" : "")}");
        Console.WriteLine($"gravity  {r.Gravity} m/s2");
        Console.WriteLine($"strength {Number(r.Strength)} m/s2, {Number(r.G)} g");
        if (r.Applied is { } applied)
            Console.WriteLine($"applied  {applied} m/s2");
        foreach (var s in r.Sources)
            Console.WriteLine($"from     {s.Id} {(s.Planet is { } planet ? $"\"{planet}\"" : "generator")}: {s.Gravity}");
        return 0;
    }

    private static async Task<int> EnvRay(ParseResult args)
    {
        var p = EnvironmentArgs.Ray(args);
        using var client = Connect(args);
        var r = await client.RaycastAsync(p);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"from     {r.From} to {r.To}");
        if (r.Hit)
        {
            Console.WriteLine($"hit      {r.EntityId} {r.Kind}{(r.Name is { } name ? $" \"{name}\"" : "")}");
            if (r.Block is { } b)
                Console.WriteLine($"block    {b.Id} {b.TypeName} ({b.TypeId}) at {string.Join(',', b.Cell)}");
            if (r.Material is { } material)
                Console.WriteLine($"material {material}");
            Console.WriteLine($"position {r.Position}");
            Console.WriteLine($"normal   {r.Normal}");
            Console.WriteLine($"distance {Number(r.Distance ?? 0)} m");
        }
        else
            Console.WriteLine("hit      nothing");
        if (r.Note != null)
            Console.WriteLine($"note: {r.Note}");
        return 0;
    }

    private static async Task<int> EnvPlanets(ParseResult args)
    {
        using var client = Connect(args);
        var r = await client.ListPlanetsAsync();
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        foreach (var p in r.Planets)
            Console.WriteLine($"{p.Id} \"{p.Name}\" center {p.Center}, radius {Number(p.Radius)} m, highest hill {Number(p.HighestHillRadius)} m, zero level {Number(p.ZeroLevelRadius)} m");
        Console.WriteLine($"{r.Planets.Count} planet(s)");
        return 0;
    }

    private static async Task<int> EnvSurface(ParseResult args)
    {
        var p = EnvironmentArgs.Place(args);
        using var client = Connect(args);
        var r = await client.GetSurfaceAsync(p);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"at       {r.Point}{(r.EntityId is { } id ? $" ({id})" : "")}");
        Console.WriteLine($"planet   {r.PlanetId} \"{r.PlanetName}\"");
        Console.WriteLine($"altitude {(r.Altitude is { } altitude ? $"{Number(altitude)} m" : "unknown")} ({Number(r.ZeroLevelAltitude)} m above zero level)");
        if (r.Surface is { } surface)
            Console.WriteLine($"surface  {surface}");
        Console.WriteLine($"up       {r.Up}");
        if (r.Loaded)
        {
            Console.WriteLine($"material {r.Material ?? "unknown"}");
            Console.WriteLine($"biome    {r.Biome ?? "unknown"}");
        }
        if (r.Note != null)
            Console.WriteLine($"note: {r.Note}");
        return 0;
    }

    private static async Task<int> EnvAir(ParseResult args)
    {
        string? who = EnvironmentArgs.Entity(args);
        using var client = Connect(args);
        var r = await client.GetAirAsync(who);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"{r.EntityId}{(r.Name is { } name ? $" \"{name}\"" : "")} at {r.Point}: air density {Number(r.Density)}{(r.Resource is { } resource ? $" ({resource})" : "")}");
        return 0;
    }
}
