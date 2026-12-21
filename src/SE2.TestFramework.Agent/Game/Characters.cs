using System.Diagnostics;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.GameSystems.Respawn;
using Keen.Game2.Client.UI.Death;
using Keen.Game2.Simulation.GameSystems.Control;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.GameSystems.Respawn;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.Characters.Stats;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer.Replications.InProcess;
using SE2.TestFramework.Protocol;
using RespawnChoice = Keen.VRage.Library.Threading.TaskCompletionSource<Keen.Game2.Simulation.GameSystems.Respawn.RespawnRequestType>;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Character stats, death, respawn and jetpack. Server tick unless noted. Verified against 4.1.1.97 by decompile:
///   StatCollectionComponent.TrySetValue clamps, raises the change signals and syncs to the client; no damage is involved.
///   It refuses without ignoreCreative in creative, and refuses to lower a locked stat. Health at its minimum is death.
///   CharacterLifeComponent.RequestDeath is what EntityAdmin.KillCharacter calls on the server.
///   After a death the CLIENT runs ClientRespawnSessionComponent.RequestRespawnAfterDeathAsync by itself: death screen (3 s),
///   then the respawn screen if there is a choice, blackout, RequestRespawn on the server (the new character), wait for
///   camera and resources, control, OnClientRespawn. Spawning a character next to that would leave two of them, so
///   player.respawn lets it run and only answers the respawn screen.
///   ControlPerPlayerData.LastControlledEntity stays on the dead body until the new character is possessed.
/// </summary>
internal static class Characters
{
    private static readonly Guid HealthStat = new("3a40976e-7f57-46ea-a1a3-4d8124722e04");
    private static readonly Guid EnergyStat = new("675206d7-7a7a-445c-946c-e0a74bbcd862");
    private static readonly Guid OxygenStat = new("c162f32f-75ab-4d17-8a49-696dc6caf1ff");
    private static readonly Guid HydrogenStat = new("fec470a5-43de-4c0d-a712-1bcffd731373");

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan DeathTimeout = TimeSpan.FromSeconds(3);
    /// <summary>Death screen, blackout and spawning take about 5 s.</summary>
    private static readonly TimeSpan SpawnTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ControlTimeout = TimeSpan.FromSeconds(20);
    /// <summary>How long the respawn screen gets to load its list before it is answered anyway.</summary>
    private static readonly TimeSpan ScreenLoadTimeout = TimeSpan.FromSeconds(3);

    // ---------------- finding characters ----------------

    /// <summary>Null or player:local is the local player's character, dead or alive.</summary>
    private static Entity Resolve(Session server, string? selector)
    {
        EntitySelector parsed;
        try { parsed = string.IsNullOrWhiteSpace(selector) ? EntitySelector.LocalPlayer : EntitySelector.Parse(selector); }
        catch (FormatException ex) { throw new RpcException(ErrorCodes.InvalidParams, ex.Message); }
        if (parsed.Kind == SelectorKind.LocalPlayer)
            return LocalBody(server) ?? throw new RpcException(ErrorCodes.NotFound, $"The player has no character. {Methods.PlayerRespawn} waits for a dead player's new one.");
        Entity e = World.ResolveOrThrow(server, parsed.ToString());
        return World.IsCharacter(e) ? e : throw new RpcException(ErrorCodes.InvalidParams, $"{parsed} is not a character.");
    }

    /// <summary>
    /// Stricter than World.ServerLocalCharacter, which falls back to the nearest character: that could be an NPC once the
    /// player's body is gone, and these methods kill.
    /// </summary>
    private static Entity? LocalBody(Session server)
    {
        if (World.LocalPlayer is not { } player)
            return null;
        if (LastControlled(server, player.Identity) is { } last && World.IsCharacter(last))
            return last;
        Entity? body = null;
        foreach (Entity e in server.Entities)
        {
            if (!World.IsCharacter(e) || World.Find<OwnershipComponent>(e) is not { } owned || !owned.Owner.Equals(player.Identity))
                continue;
            if (IsAlive(e))
                return e;
            body = e;
        }
        return body;
    }

    private static Entity? LastControlled(Session server, IdentityId identity) =>
        server.Get<IPerPlayerData>().GetPerPlayerData<ControlPerPlayerData>(identity).LastControlledEntity is { } last && World.InScene(server, last) ? last : null;

    private static bool IsAlive(Entity e) => World.Find<CharacterLifeComponent>(e) is { IsAlive: true };

    private static T Need<T>(Entity e) where T : class =>
        World.Find<T>(e) ?? throw new RpcException(ErrorCodes.InvalidParams, $"Character {e.DEntity} has no {typeof(T).Name}.");

    private static string Label(Entity e) => World.NameOf(e) is { } name ? $"\"{name}\" ({e.DEntity})" : $"Character {e.DEntity}";

    // ---------------- character.get ----------------

    public static CharacterState State(Session server, string? selector) => Describe(server, Resolve(server, selector));

    private static CharacterState Describe(Session server, Entity e)
    {
        var stats = Need<StatCollectionComponent>(e);
        CharacterMovementState movement = Need<CharacterMovementComponent>(e).CurrentMovementState;
        var mode = server.Get<IGameMode>();
        return new CharacterState
        {
            Id = e.DEntity.ToString(),
            Name = World.NameOf(e),
            Alive = IsAlive(e),
            Position = e.Data.TryGet<WorldTransform>(out var wt) ? World.ToVec3(wt.Position) : null,
            Health = Read(stats, HealthStat),
            Energy = Read(stats, EnergyStat),
            Oxygen = Read(stats, OxygenStat),
            Hydrogen = Read(stats, HydrogenStat),
            Movement = MovementName(movement),
            Jetpack = movement == CharacterMovementState.Jetpack,
            Dampeners = Ships.DampenerMode(e),
            SeatId = World.Find<SeatableComponent>(e)?.CurrentSeat?.Entity.DEntity.ToString(),
            Creative = mode.IsCreative(e),
            Invulnerable = mode.IsInvulnerable(e),
        };
    }

    private static string MovementName(CharacterMovementState state) => state switch
    {
        CharacterMovementState.Ground => CharacterMovements.Ground,
        CharacterMovementState.Jetpack => CharacterMovements.Jetpack,
        CharacterMovementState.Sitting => CharacterMovements.Sitting,
        _ => CharacterMovements.None,
    };

    private static StatDefinition Stat(Guid id) => Singleton<DefinitionManager>.Instance.TryGetDefinition<StatDefinition>(id, out var stat)
        ? stat : throw new RpcException(ErrorCodes.FeatureUnavailable, $"This game build has no character stat {id}.");

    /// <summary>GetStat, not TryGetStat: the component only stores stats that were changed, the others are at their maximum.</summary>
    private static StatValue Read(StatCollectionComponent stats, Guid id)
    {
        StatData data = stats.GetStat(Stat(id));
        return new StatValue(Tidy(data.Value), Tidy(data.MaxValue));
    }

    /// <summary>33.3 instead of 33.29999923706055.</summary>
    private static double Tidy(float value) => (double)(decimal)value;

    // ---------------- character.set ----------------

    public static CharacterState Set(Session server, CharacterSetParams p)
    {
        Entity e = Resolve(server, p.Character);
        if (!IsAlive(e))
            throw new RpcException(ErrorCodes.InvalidParams, $"{Label(e)} is dead.");
        var stats = Need<StatCollectionComponent>(e);

        // Check everything first: all or nothing.
        var changes = new List<(string Name, StatDefinition Stat, float Value)>();
        foreach (var (name, id, wanted) in new[] { ("health", HealthStat, p.Health), ("energy", EnergyStat, p.Energy), ("oxygen", OxygenStat, p.Oxygen), ("hydrogen", HydrogenStat, p.Hydrogen) })
        {
            if (wanted is not { } w)
                continue;
            StatDefinition stat = Stat(id);
            float value = (float)w;
            if (value < stat.MinValue || value > stat.MaxValue)
                throw new RpcException(ErrorCodes.InvalidParams, FormattableString.Invariant($"{name} goes from {stat.MinValue} to {stat.MaxValue}. Nothing was changed."));
            if (id == HealthStat && value <= stat.MinValue)
                throw new RpcException(ErrorCodes.InvalidParams, $"That health would kill the character. {Methods.CharacterKill} does that. Nothing was changed.");
            if (value < stats.GetValue(stat) && stats.IsLocked(stat))
                throw new RpcException(ErrorCodes.InvalidParams, $"The game has locked {name} at the moment: it can't go down. Nothing was changed.");
            changes.Add((name, stat, value));
        }
        foreach (var (name, stat, value) in changes)
            if (!stats.TrySetValue(stat, value, ignoreCreative: true))
                throw new RpcException(ErrorCodes.InternalError, $"The game refused to set {name}.");
        return Describe(server, e);
    }

    // ---------------- character.kill ----------------

    /// <summary>Any thread.</summary>
    public static async Task<CharacterState> KillAsync(string? selector)
    {
        Entity victim = await Dispatch.OnServerTick(() =>
        {
            Entity e = Resolve(AgentMethods.Server(), selector);
            Kill(e);
            return e;
        });
        var clock = Stopwatch.StartNew();
        while (true)
        {
            // Null: still alive.
            CharacterState? dead = await Dispatch.OnServerTick(() =>
            {
                Session server = AgentMethods.Server();
                if (!World.InScene(server, victim))
                    throw new RpcException(ErrorCodes.NotFound, "The character disappeared while it was being killed.");
                return IsAlive(victim) ? null : Describe(server, victim);
            });
            if (dead != null)
                return dead;
            if (clock.Elapsed > DeathTimeout)
                throw new RpcException(ErrorCodes.EngineTimeout, "The character is still alive. The game may have locked its health.");
            await Task.Delay(PollInterval);
        }
    }

    private static void Kill(Entity e)
    {
        var life = Need<CharacterLifeComponent>(e);
        if (!life.IsAlive)
            throw new RpcException(ErrorCodes.InvalidParams, $"{Label(e)} is already dead.");
        life.RequestDeath();
    }

    // ---------------- character.jetpack ----------------

    /// <summary>Reads it, or switches it when it isn't that way yet.</summary>
    public static CharacterJetpackResult Jetpack(Session server, string? selector, bool? on)
    {
        Entity e = Resolve(server, selector);
        var movement = Need<CharacterMovementComponent>(e);
        CharacterMovementState current = movement.CurrentMovementState;
        bool change = on is { } wanted && wanted != (current == CharacterMovementState.Jetpack);
        if (change)
        {
            if (!IsAlive(e))
                throw new RpcException(ErrorCodes.InvalidParams, $"{Label(e)} is dead.");
            if (current == CharacterMovementState.Sitting)
                throw new RpcException(ErrorCodes.InvalidParams, $"{Label(e)} is sitting. {Methods.PlayerStand} takes the local player out of the seat.");
            movement.RequestStateToggleInternal();
            if (movement.CurrentMovementState == current)
                throw new RpcException(ErrorCodes.InvalidParams, $"The jetpack can't start: {Label(e)} has no hydrogen left, or crouches where it can't stand up.");
        }
        return new CharacterJetpackResult
        {
            Id = e.DEntity.ToString(),
            Name = World.NameOf(e),
            Jetpack = movement.CurrentMovementState == CharacterMovementState.Jetpack,
            Movement = MovementName(movement.CurrentMovementState),
            Changed = change,
        };
    }

    // ---------------- the respawn screen (client) ----------------

    private sealed record Screen(RespawnScreenViewModel View, RespawnChoice Choice)
    {
        public readonly Stopwatch Open = Stopwatch.StartNew();
    }

    private static volatile Screen? _screen;

    /// <summary>Postfix on the RespawnScreenViewModel constructor.</summary>
    public static void OnRespawnScreen(RespawnScreenViewModel __instance, RespawnChoice optionSelectedTask) =>
        _screen = new Screen(__instance, optionSelectedTask);

    /// <summary>World unloaded.</summary>
    public static void Reset() => _screen = null;

    /// <summary>
    /// Client tick. Does what the screen's button does (RespawnScreenViewModel.ConfirmRespawn), which also closes it.
    /// "Closest" is also what the game takes when there is nothing to choose; it falls back to the world's spawn.
    /// </summary>
    private static bool AnswerRespawnScreen()
    {
        if (_screen is not { } screen)
            return false;
        if (screen.Choice.Task.IsCompleted) // the user was faster
        {
            _screen = null;
            return false;
        }
        // Closing it while it loads would leave its list attached on the server.
        if (screen.View.IsLoadingRespawnPoints && screen.Open.Elapsed < ScreenLoadTimeout)
            return false;
        _screen = null;
        screen.Choice.TrySetResult(RespawnRequestType.Closest);
        return true;
    }

    // ---------------- player.respawn ----------------

    internal sealed record Respawned(Entity Character, string? PreviousId, bool Killed, string? Note);

    /// <summary>Any thread. Returns once the client controls the new character and the game's respawn is over.</summary>
    public static async Task<Respawned> RespawnAsync(bool force)
    {
        if (Sim.Paused)
            throw new RpcException(ErrorCodes.InvalidParams, $"The game is paused, so nobody can respawn. Call {Methods.SimResume} first.");

        // Subscribe before looking at the player, so a respawn that is almost done is not missed.
        var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ClientRespawnSessionComponent.OnClientRespawnSignal.ExternalApi onRespawn = (_, _) => finished.TrySetResult(true);
        Entity clientSession = await Dispatch.OnClientTick(() =>
        {
            Entity e = Client().Get<ClientRespawnSessionComponent>().Entity;
            ClientRespawnSessionComponent.OnClientRespawnSignal.Subscribe(e, onRespawn);
            return e;
        });
        try
        {
            var (old, killed) = await Dispatch.OnServerTick(() => Prepare(AgentMethods.Server(), force));
            string? oldId = old?.DEntity.ToString();
            Entity character = await SpawnedAsync(old);
            string? note = await ControlledAsync(character, finished.Task);
            return new Respawned(character, oldId, killed, note);
        }
        finally
        {
            try
            {
                await Dispatch.OnClientTick(() => ClientRespawnSessionComponent.OnClientRespawnSignal.Unsubscribe(clientSession, onRespawn));
            }
            catch (Exception) { /* the world, and the subscription with it, is gone */ }
        }
    }

    /// <summary>The dead body, or null when it is gone. Kills a living one with force.</summary>
    private static (Entity? Old, bool Killed) Prepare(Session server, bool force)
    {
        if (World.LocalPlayer is not { } player)
            throw new RpcException(ErrorCodes.NotFound, "The game has no local player yet.");
        Entity? body = LocalBody(server);
        if (body != null && IsAlive(body))
        {
            if (!force)
                throw new RpcException(ErrorCodes.InvalidParams, $"The player is alive ({body.DEntity}). After a death the game respawns the player by itself within seconds, unless there is a choice to make. Set force to kill the character first.");
            Kill(body);
            return (body, true);
        }
        // Nothing respawns a spectator: that only starts with a death. With a body it is a death, maybe in a seat.
        if (body == null && LastControlled(server, player.Identity) is { } other && !World.IsCharacter(other))
            throw new RpcException(ErrorCodes.InvalidParams, "The player is a spectator, not a dead character. Leave spectator mode in the game first.");
        return (body, false);
    }

    private static async Task<Entity> SpawnedAsync(Entity? old)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            await Dispatch.OnClientTick(AnswerRespawnScreen);
            Entity? character = await Dispatch.OnServerTick(() =>
                LocalBody(AgentMethods.Server()) is { } body && !ReferenceEquals(body, old) && IsAlive(body) ? body : null);
            if (character != null)
                return character;
            if (clock.Elapsed > SpawnTimeout)
                throw new RpcException(ErrorCodes.EngineTimeout, Sim.Paused
                    ? $"The game was paused before the player had a new character. Call {Methods.SimResume}, then try again."
                    : $"The game did not respawn the player within {SpawnTimeout.TotalSeconds:0}s.");
            await Task.Delay(PollInterval);
        }
    }

    /// <summary>Null when the client controls the character and the blackout is over, else what is missing.</summary>
    private static async Task<string?> ControlledAsync(Entity character, Task finished)
    {
        var clock = Stopwatch.StartNew();
        bool controlled = false;
        while (clock.Elapsed < ControlTimeout)
        {
            if (!controlled)
            {
                await Dispatch.OnServerTick(() => World.InScene(AgentMethods.Server(), character) ? true
                    : throw new RpcException(ErrorCodes.NotFound, "The new character disappeared right after the respawn."));
                controlled = await Dispatch.OnClientTick(() =>
                    Sessions.ClientCopy(character) is { } copy
                        && ReferenceEquals(Client().Get<ClientPlayersSessionComponent>().LocalPlayerController?.GetBottomControllable()?.Entity, copy));
            }
            if (controlled && finished.IsCompleted)
                return null;
            await Task.Delay(PollInterval);
        }
        return controlled ? "The game has not finished its respawn yet (it may still be loading), so the view may still be black."
            : "The player does not control the new character yet.";
    }

    /// <summary>Server tick.</summary>
    public static CharacterState Describe(Entity character)
    {
        Session server = AgentMethods.Server();
        return World.InScene(server, character) ? Describe(server, character)
            : throw new RpcException(ErrorCodes.NotFound, "The new character disappeared right after the respawn.");
    }

    private static Session Client() => Sessions.Client ?? throw new RpcException(ErrorCodes.NoWorldLoaded, "No client session.");
}
