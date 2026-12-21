using System.CommandLine;
using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Cli;

/// <summary>M3 commands: a character's stats, death, respawn and jetpack.</summary>
internal static partial class Program
{
    private static async Task<int> CharacterGet(ParseResult args)
    {
        string? who = CharacterArgs.Who(args);
        using var client = Connect(args);
        return PrintCharacter(args, await client.GetCharacterAsync(who));
    }

    private static async Task<int> CharacterSet(ParseResult args)
    {
        var p = CharacterArgs.Set(args);
        using var client = Connect(args);
        return PrintCharacter(args, await client.SetCharacterAsync(p));
    }

    private static async Task<int> CharacterKill(ParseResult args)
    {
        string? who = CharacterArgs.Who(args);
        using var client = Connect(args);
        return PrintCharacter(args, await client.KillCharacterAsync(who));
    }

    private static async Task<int> CharacterJetpack(ParseResult args)
    {
        var p = CharacterArgs.Jetpack(args);
        using var client = Connect(args);
        var r = await client.CharacterJetpackAsync(p.On, p.Character);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"{r.Id} \"{r.Name}\": jetpack {(r.Jetpack ? "on" : "off")}{(p.On != null && !r.Changed ? " already" : "")}, movement {r.Movement}");
        if (r.Note != null)
            Console.WriteLine($"note: {r.Note}");
        return 0;
    }

    private static async Task<int> PlayerRespawn(ParseResult args)
    {
        var p = CharacterArgs.Respawn(args);
        using var client = Connect(args);
        var r = await client.RespawnPlayerAsync(p.Position, p.Force);
        if (args.GetValue(CommandLine.Json)) { PrintJson(r); return 0; }
        Console.WriteLine($"respawned{(r.PreviousId is { } old ? $" after {(r.Killed ? "killing" : "the death of")} {old}" : "")}");
        PrintCharacter(args, r.Character);
        if (r.Note != null)
            Console.WriteLine($"note: {r.Note}");
        return 0;
    }

    private static int PrintCharacter(ParseResult args, CharacterState c)
    {
        if (args.GetValue(CommandLine.Json)) { PrintJson(c); return 0; }
        Console.WriteLine($"character {c.Id} \"{c.Name}\": {(c.Alive ? "alive" : "dead")}{(c.Creative ? ", creative" : "")}{(c.Invulnerable ? ", invulnerable" : "")}");
        if (c.Position is { } position)
            Console.WriteLine($"position  {position}");
        Console.WriteLine($"health    {Stat(c.Health)}");
        Console.WriteLine($"energy    {Stat(c.Energy)}");
        Console.WriteLine($"oxygen    {Stat(c.Oxygen)}");
        Console.WriteLine($"hydrogen  {Stat(c.Hydrogen)}");
        Console.WriteLine($"movement  {c.Movement}{(c.SeatId is { } seat ? $" in {seat}" : "")}");
        Console.WriteLine($"jetpack   {(c.Jetpack ? "on" : "off")}");
        Console.WriteLine($"dampeners {c.Dampeners}");
        return 0;
    }

    private static string Stat(StatValue s) => $"{Number(s.Value)} / {Number(s.Max)}";
}
