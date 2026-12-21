using System.CommandLine;
using System.CommandLine.Help;
using static SE2.TestFramework.Cli.CommandLine;

namespace SE2.TestFramework.Cli;

/// <summary>Every command with its options and help text.</summary>
internal static partial class Program
{
    private const string About = """
        Drive a Space Engineers 2 client running the SE2.TestFramework agent plugin.

        Selectors: id:45:1 (or bare 45:1), name:"Blue Ship" (grid or player name), player:local.
        Entity ids change every time a world loads; names and player:local don't.

        Exit codes: 0 ok, 1 agent/game error, 2 usage error.
        """;

    internal static RootCommand Commands()
    {
        var root = new RootCommand(About) { HelpName = "se2test", Options = { Json, Endpoint, CommandLine.Timeout } };
        foreach (Command command in (Command[])[.. SessionCommands(), .. EntityCommands(), .. LogCommands(), .. BlockCommands(), .. ShipCommands(), .. EnvironmentCommands(), .. EventCommands(), .. RecordCommands()])
            root.Subcommands.Add(command);
        // Without a command: the help, but as a usage error.
        root.SetAction(args =>
        {
            new HelpAction().Invoke(args);
            return 2;
        });
        return root;
    }

    private static Command[] SessionCommands() =>
    [
        Command("launch", "Build and deploy the agent and start SE2 with it", Launch,
            SessionArgs.Plugin, SessionArgs.Scenario, SessionArgs.World, SessionArgs.Mod, SessionArgs.SkipLint, SessionArgs.WaitFor, SessionArgs.NoBuild, SessionArgs.AgentDir, SessionArgs.CrashReports, SessionArgs.Direct),
        Command("setup", "Once: install the loader, so that Steam doesn't ask at every launch", Setup,
            SessionArgs.Check, SessionArgs.Remove, SessionArgs.Confirmed, SessionArgs.NoBuild, SessionArgs.AgentDir),
        Command("ping", "Agent and game status", Ping),
        Command("sim", "Show, pause, step or resume the simulation", a => Sim(a, c => c.GetSimStateAsync()),
            Command("state", "Paused or running, and the tick (default)", a => Sim(a, c => c.GetSimStateAsync())),
            Command("pause", "Pause the simulation", a => Sim(a, c => c.PauseAsync())),
            Command("resume", "Resume the simulation", a => Sim(a, c => c.ResumeAsync())),
            Command("step", "Step server ticks while paused", SimStep, WordsArgument("frames", "How many ticks (default 1)"))),
        Command("world", "Show, list, load, create or unload worlds, or set the mode", WorldState,
            Command("state", "The current world (default)", WorldState),
            Command("list", "Saves and scenarios", WorldList),
            Command("load", "Load a save, autosave off", WorldLoad, WordsArgument("save", "Key from world list"), WorldSetupArgs.Mode, WorldSetupArgs.Mod),
            Command("create", "Create a world from a scenario", WorldCreate, WordsArgument("scenario", "Key from world list"), SessionArgs.WorldName, WorldSetupArgs.Mode, WorldSetupArgs.Mod),
            Command("mode", "Show the mode of the whole world, or set it", WorldMode, WordsArgument("mode", "creative or survival, to set it"), WorldSetupArgs.Force),
            Command("unload", "Back to the menu; never saves", WorldUnload, SessionArgs.Force)),
        Command("mods", "Content mods on this computer, and those active in the loaded world", ModsCmd),
        ModCommand(),
    ];

    private static Command[] EntityCommands() =>
    [
        Command("entities", "List world entities (server session)", Entities,
            EntityArgs.Type, EntityArgs.Select, EntityArgs.Near, EntityArgs.Radius, EntityArgs.Limit, EntityArgs.Components, EntityArgs.Children),
        Command("teleport", "Teleport the local player to x y z (world metres) or to an entity", Teleport,
            WordsArgument("x y z", "World position"), EntityArgs.To, EntityArgs.Offset),
        Command("player", "The local player: name, character, seat", Player,
            Command("sit", "Sit down in a cockpit or seat", PlayerSit, WordsArgument("block", BlockArgs.TargetHelp), BlockArgs.Cell, BlockArgs.Name),
            Command("stand", "Leave the seat", PlayerStand),
            Command("respawn", "Respawn the dead player and wait until the new character is controlled", PlayerRespawn, CharacterArgs.At, CharacterArgs.Force)),
        Command("character", "Health, energy, oxygen, hydrogen, movement, jetpack, dampeners, seat", CharacterGet, Character(),
            Command("set", "Change its health, energy, oxygen or hydrogen, in creative too", CharacterSet, Character(),
                CharacterArgs.Health, CharacterArgs.Energy, CharacterArgs.Oxygen, CharacterArgs.Hydrogen),
            Command("kill", "Kill it", CharacterKill, Character()),
            Command("jetpack", "Show it, or switch it with on or off", CharacterJetpack,
                WordsArgument("character", CharacterArgs.WhoHelp + ", then on or off to switch it"))),
        Command("get", "One entity with orientation and velocity", Get, WordsArgument("selector", "The entity"), EntityArgs.Components),
        Command("delete", "Delete a grid and the grids attached to it", Delete, WordsArgument("selector", "The grid")),
        Command("wait", "Block until a condition holds; exit code 1 if it doesn't in time", Wait,
            WordsArgument("condition", "exists, gone, near (--point, --radius), slow (--max) or fast (--min), then the entity's selector"),
            EntityArgs.Point, EntityArgs.Radius, EntityArgs.Max, EntityArgs.Min, EntityArgs.For),
        Command("blueprints", "Blueprints that spawn can use: local, and subscribed Workshop ones that are downloaded", BlueprintsList,
            Command("list", "List them (default)", BlueprintsList),
            Command("create", "Save a grid as a new local blueprint", BlueprintsCreate, WordsArgument("selector", "The grid"), EntityArgs.NewBlueprint)),
        Command("spawn", "Paste a blueprint as new grids, built, or make a grid of one block", Spawn,
            WordsArgument("blueprint", "Blueprint name, instead of --blueprint"), EntityArgs.Blueprint, EntityArgs.OneBlock, EntityArgs.Station, EntityArgs.At, EntityArgs.GridName),
    ];

    private static Command[] LogCommands() =>
    [
        Command("plugins", "Plugins the game was started with, whether they loaded, their test methods", PluginsCmd),
        Command("patches", "Methods patched with Harmony, and where two plugins patch the same one", PatchesCmd,
            PatchArgs.Plugin, PatchArgs.Conflicts, PatchArgs.Dll),
        Command("call", "Call a plugin's own [TestRpc] method", Call, WordsArgument("method", "The method, then its parameters as name=value")),
        Command("mark", "Print a mark (a position in the logs)", Mark, WordsArgument("label", "Text to log with it")),
        Command("log", "Game, agent and plugin log lines", LogCmd, SessionArgs.Since, SessionArgs.Lines, SessionArgs.Contains, SessionArgs.Source),
        Command("errors", "Exceptions, failed assertions and error lines; exit code 1 if any", Errors, SessionArgs.Since, SessionArgs.Thrown),
    ];

    private static Command[] BlockCommands() =>
    [
        Command("blocks", "A grid's blocks: type, cell, health, on/off, name", BlocksCmd,
            WordsArgument("grid", "The grid's selector"), BlockArgs.Type, BlockArgs.NameContains, BlockArgs.Limit),
        Command("block", "One block with its settings", BlockGet,
            WordsArgument("block", BlockArgs.TargetHelp), BlockArgs.Cell, BlockArgs.Name,
            Command("types", "The block catalogue: stable name, size in cells, health, display name", BlockTypes,
                WordsArgument("name", "Part of the name"), BuildArgs.Limit),
            Command("place", "Add a block to a grid", BlockPlace,
                WordsArgument("grid", "The grid's selector"), BuildArgs.Type, BuildArgs.Cell, BuildArgs.Forward, BuildArgs.Up, BuildArgs.SkipChecks),
            Command("remove", "Remove a block; says what is left of the grid", BlockRemove,
                WordsArgument("block", BlockArgs.TargetHelp), BlockArgs.Cell, BlockArgs.Name),
            Command("damage", "Damage a block", BlockDamage,
                WordsArgument("block", BlockArgs.TargetHelp), BlockArgs.Cell, BlockArgs.Name, BuildArgs.Amount, BuildArgs.Fraction),
            Command("repair", "Repair and finish a block, no items needed", BlockRepair,
                WordsArgument("block", BlockArgs.TargetHelp), BlockArgs.Cell, BlockArgs.Name, BuildArgs.Ratio),
            Command("set", "Switch a block, rename it, change its settings", BlockSet,
                WordsArgument("block", BlockArgs.TargetHelp), BlockArgs.Cell, BlockArgs.Name,
                BlockArgs.On, BlockArgs.Off, BlockArgs.Rename, BlockArgs.Setting)),
        Command("power", "Grid switch, resource totals, batteries and tanks", PowerCmd,
            WordsArgument("grid", "The grid's selector, then on or off to switch it")),
        Command("velocity", "A grid's velocity in world space; set it with --linear or --angular", VelocityCmd,
            WordsArgument("grid", "The grid's selector"), BuildArgs.Linear, BuildArgs.Angular),
        Command("static", "Whether a grid is static (a station), or change it with on or off", StaticCmd,
            WordsArgument("grid", "The grid's selector, then on or off to change it")),
        Command("items", "The item catalogue: stable name, display name, mass of one unit", ItemsCmd,
            WordsArgument("name", "Part of the name"), InventoryArgs.Limit),
        Command("inventory", "A character's or block's inventories", InventoryGet,
            Target(), InventoryArgs.Cell, InventoryArgs.Name, InventoryArgs.Index,
            Command("add", "Put items in", InventoryAdd,
                Target(), InventoryArgs.Cell, InventoryArgs.Name, InventoryArgs.Index, InventoryArgs.Item, InventoryArgs.Amount, InventoryArgs.AllOrNothing),
            Command("remove", "Take items out", InventoryRemove,
                Target(), InventoryArgs.Cell, InventoryArgs.Name, InventoryArgs.Index, InventoryArgs.Item, InventoryArgs.AmountOrAll, InventoryArgs.Everything, InventoryArgs.AllOrNothing),
            Command("move", "Move items to another inventory", InventoryMove,
                Target(), InventoryArgs.Cell, InventoryArgs.Name, InventoryArgs.Index,
                InventoryArgs.To, InventoryArgs.ToCell, InventoryArgs.ToName, InventoryArgs.ToIndex,
                InventoryArgs.Item, InventoryArgs.AmountOrAll, InventoryArgs.Conveyors, InventoryArgs.AllOrNothing)),
    ];

    private static Command[] ShipCommands() =>
    [
        Command("ship", "A ship's mass, motion, dampeners, pilot and thrust", ShipState, Ship(),
            Command("move", "Fly it without a pilot, along the grid's own axes, and wait until it is done", ShipMove, Ship(),
                ShipArgs.Forward, ShipArgs.Backward, ShipArgs.Left, ShipArgs.Right, ShipArgs.Up, ShipArgs.Down,
                ShipArgs.Pitch, ShipArgs.Yaw, ShipArgs.Roll, ShipArgs.Ticks),
            Command("rotate", "Only turn it", ShipRotate, Ship(), ShipArgs.Pitch, ShipArgs.Yaw, ShipArgs.Roll, ShipArgs.Ticks),
            Command("stop", "End a running move or rotate; the ship keeps its speed unless dampeners are on", ShipStop, Ship()),
            Command("dampeners", "Show them, or switch them with on or off", ShipDampeners, WordsArgument("grid", "The grid's selector, then on or off to switch them"))),
    ];

    private static Command[] EnvironmentCommands() =>
    [
        Command("env", "Gravity, rays, planets, terrain and air", _ => throw new FormatException("env needs gravity, ray, planets, surface or air."),
            Command("gravity", "Gravity at an entity or a point", EnvGravity, Where(), EnvironmentArgs.At),
            Command("ray", "What a ray from an entity or a point hits first; the start entity itself is ignored", EnvRay, Where(), EnvironmentArgs.At,
                EnvironmentArgs.Point, EnvironmentArgs.To, EnvironmentArgs.Direction, EnvironmentArgs.Length, EnvironmentArgs.Ignore),
            Command("planets", "Every planet: center, radius, highest hill", EnvPlanets),
            Command("surface", "Altitude above the nearest planet's terrain (as generated, without digging), its material and biome", EnvSurface, Where(), EnvironmentArgs.At),
            Command("air", "Air density at a character, grid or floating object (the game has none for a point)", EnvAir, Where())),
    ];

    private static Command[] EventCommands() =>
    [
        Command("events", "What happened: entities added or removed, blocks damaged or destroyed, players seated or unseated", EventsCmd,
            EventArgsParser.Type, EventArgsParser.Entity, SessionArgs.Since, EventArgsParser.Limit,
            Command("mark", "Print a mark (a position in the events, not in the logs)", EventsMark),
            Command("wait", "Wait for the next event of a type; exit code 1 if none comes in time", EventsWait,
                EventArgsParser.Type, EventArgsParser.Entity, SessionArgs.Since, EventArgsParser.For)),
        Command("screenshot", "Save the game view as a new .png or .jpg file", Screenshot,
            WordsArgument("path", @"The new file (default: a new one in %LOCALAPPDATA%\se2-test-framework\screenshots)"), EventArgsParser.NoUi),
    ];

    private static Command[] RecordCommands() =>
    [
        Command("record", "Record what the game is asked to do, and make a C# test of it",
            _ => throw new FormatException("record needs start, stop, state, save or export."),
            Command("start", "Record every call from now on, whoever sends it", RecordStart, WordsArgument("name", "For the file and the test (default: the time)"), RecordArgs.All, RecordArgs.Discard),
            Command("stop", "End the recording and save it", RecordStop, RecordArgs.Out),
            Command("state", "Whether a recording runs, and how many calls it has", RecordState),
            Command("save", "Save the running recording so far, or the last one again", RecordSave, RecordArgs.Out),
            Command("export", "Make a C# test of a saved recording; needs no game", RecordExport,
                WordsArgument("file", "The recording"), RecordArgs.Format, RecordArgs.TestOut, RecordArgs.Class)),
    ];

    private static Argument<string[]> Target() => WordsArgument("target", InventoryArgs.TargetHelp);

    private static Argument<string[]> Ship() => WordsArgument("grid", "The grid's selector");

    private static Argument<string[]> Character() => WordsArgument("character", CharacterArgs.WhoHelp);

    private static Argument<string[]> Where() => WordsArgument("entity", EnvironmentArgs.WhereHelp);
}
