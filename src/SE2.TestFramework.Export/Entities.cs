using SE2.TestFramework.Protocol;

namespace SE2.TestFramework.Export;

/// <summary>
/// What the recording tells about each entity id. Ids change every time a world loads, so the test names an entity
/// another way: the variable it came from, its name, player:local, or its grid and cell.
/// </summary>
internal sealed class Entities(Script script)
{
    private sealed class Entity
    {
        /// <summary>Selectors find grids and characters by name, nothing else.</summary>
        public string? Name;
        public bool LocalPlayer;
        public bool Deleted;
        public string? Grid;
        public int[]? Cell;
        /// <summary>A block's own name, when it is sure that no other block of the grid has it.</summary>
        public string? BlockName;
        /// <summary>Code for the id: from the call that made the entity.</summary>
        public string? Made;
        /// <summary>Code for the id: from a call that answered with just this entity.</summary>
        public string? Found;
    }

    private readonly Dictionary<string, Entity> _all = new();

    /// <summary>For another world: the same ids are other entities there.</summary>
    public void Clear() => _all.Clear();

    // ---- code for an id ----

    /// <summary>The id in a text like id:45:1 or 45:1, or null.</summary>
    private static string? IdIn(string? text) =>
        text != null && EntitySelector.TryParse(text, out var s) && s!.Kind == SelectorKind.Id ? s.Value : null;

    /// <summary>Code for a selector. Ones that aren't ids stay as they are.</summary>
    public string Selector(string text)
    {
        if (IdIn(text) is not { } id)
            return Code.Text(text);
        return _all.GetValueOrDefault(id) is { } e && (e.Made ?? ByName(e) ?? e.Found ?? Lookup(e)) is { } code ? code : Unknown(id, text);
    }

    /// <summary>Code for the bare id, for a plugin's own methods: they need not know selectors. Null when it is no known id.</summary>
    public string? Id(string text)
    {
        if (IdIn(text) is not { } id || _all.GetValueOrDefault(id) is not { } e)
            return null;
        if ((e.Made ?? e.Found) is { } code)
            return code;
        return ByName(e) is { } name ? Ask(e, "entity", $"Game.GetEntityAsync({name})") : Lookup(e);
    }

    /// <summary>Code for the properties that name a block: its id if a call of the test made it, else grid and cell or name.</summary>
    public Dictionary<string, string> Block(string text)
    {
        string? id = IdIn(text);
        if (id != null && _all.GetValueOrDefault(id) is { } e)
        {
            if (e.Made == null && Place(e) is { } place)
                return place;
            if ((e.Made ?? e.Found) is { } code)
                return new() { ["Block"] = code };
        }
        return new() { ["Block"] = Unknown(id, text) };
    }

    /// <summary>Whether <see cref="Block"/> would name it by its grid.</summary>
    public bool IsBlock(string text) => IdIn(text) is { } id && _all.GetValueOrDefault(id) is { Made: null } e && HasPlace(e);

    private string? ByName(Entity e)
    {
        if (e.LocalPlayer)
            return Code.Text(EntitySelector.LocalPlayer.ToString());
        if (e.Name == null || _all.Values.Any(o => o != e && !o.Deleted && string.Equals(o.Name, e.Name, StringComparison.OrdinalIgnoreCase)))
            return null;
        // Some names don't survive as a selector, e.g. with quotes or spaces at the ends.
        string selector = $"name:{e.Name}";
        return EntitySelector.TryParse(selector, out var s) && s!.Value == e.Name ? Code.Text(selector) : null;
    }

    private bool HasPlace(Entity e) => (e.Cell != null || e.BlockName != null) && e.Grid != null
        && _all.GetValueOrDefault(e.Grid) is { } g && (g.Made ?? ByName(g) ?? g.Found) != null;

    private Dictionary<string, string>? Place(Entity e) => !HasPlace(e) ? null
        : e.BlockName != null ? new() { ["Grid"] = Selector(e.Grid!), ["Name"] = Code.Text(e.BlockName) }
        : new() { ["Grid"] = Selector(e.Grid!), ["Cell"] = $"[{Code.Cells(e.Cell!)}]" };

    /// <summary>A block where only an id will do.</summary>
    private string? Lookup(Entity e) => Place(e) is not { } place ? null
        : Ask(e, "block", $"Game.GetBlockAsync(new BlockRef {{ {string.Join(", ", place.Select(p => $"{p.Key} = {p.Value}"))} }})");

    /// <summary>Adds a call that gets the id first.</summary>
    private string Ask(Entity e, string name, string call)
    {
        Variable v = script.NewVariable(name);
        script.Add(new Statement { Call = call, Variable = v });
        return e.Found = $"{v.Token}.Id";
    }

    private string Unknown(string? id, string text)
    {
        string todo = $"{Script.TodoMark}{id} is an id from the recorded session, and ids change with every world load. Name this entity some other way.";
        if (id != null && !script.Pending.Contains(todo))
            script.Pending.Add(todo);
        return Code.Text(text);
    }

    // ---- learning from results ----

    /// <summary>Takes in a result. <paramref name="r"/> is the code for it.</summary>
    public void Learn(object result, object parameters, string r)
    {
        switch (result)
        {
            case EntitiesQueryResult q:
                q.Entities.ForEach(e => Info(e, q.Entities.Count == 1 ? $"{r}.Entities[0].Id" : null));
                break;
            case EntityInfo e:
                Info(e, $"{r}.Id");
                if (IsLocal(((EntitySelectorParams)parameters).Selector))
                    Player(e.Id);
                break;
            case DeleteResult d:
                d.Ids.ForEach(Delete);
                break;
            case PlayerInfo p:
                Info(p.Controlled, $"{r}.Controlled!.Id");
                Info(p.SeatGrid, $"{r}.SeatGrid!.Id");
                Player(p.Character?.Id);
                break;
            case CharacterState c:
                Grid(c.Id, c.Name, $"{r}.Id");
                if (((parameters as CharacterParams)?.Character ?? (parameters as CharacterSetParams)?.Character) is not { } asked || IsLocal(asked))
                    Player(c.Id);
                Block(c.SeatId, null, null, $"{r}.SeatId!");
                break;
            case PlayerRespawnResult p:
                Player(p.Character.Id);
                break;
            case SpawnResult s:
                for (int i = 0; i < s.Grids.Count; i++)
                    Info(s.Grids[i], made: $"{r}.Grids[{i}].Id");
                break;
            case BlocksListResult l:
                Grid(l.GridId, l.GridName, $"{r}.GridId");
                Listed(l, (BlocksListParams)parameters);
                break;
            case BlockDetails b:
                Grid(b.GridId, null, $"{r}.GridId");
                Block(b.Id, b.GridId, b.Cell, $"{r}.Id");
                Renamed(b);
                break;
            case BlockPlaceResult p:
                Grid(p.Block.GridId, null, $"{r}.Block.GridId");
                Block(p.Block.Id, p.Block.GridId, p.Block.Cell, made: $"{r}.Block.Id");
                break;
            case BlockRemoveResult x:
                Aftermath(x.Grid, $"{r}.Grid");
                Delete(x.BlockId);
                break;
            case BlockDamageResult x:
                Aftermath(x.Grid, $"{r}.Grid!");
                break;
            case GridPowerResult g:
                Grid(g.GridId, g.GridName, $"{r}.GridId");
                g.Storage.ForEach(s => Block(s.BlockId, s.GridId, null));
                break;
            case GridVelocityResult g: Grid(g.GridId, g.GridName, $"{r}.GridId"); break;
            case GridStaticResult g: Grid(g.GridId, g.GridName, $"{r}.GridId"); break;
            case ShipControlResult s: Grid(s.GridId, s.GridName, $"{r}.GridId"); break;
            case ShipStopResult s: Grid(s.GridId, s.GridName, $"{r}.GridId"); break;
            case ShipDampenersResult s: Grid(s.GridId, s.GridName, $"{r}.GridId"); break;
            case ShipStateResult s:
                Grid(s.GridId, s.GridName, $"{r}.GridId");
                Block(s.Pilot?.SeatId, s.GridId, null, $"{r}.Pilot!.SeatId");
                Grid(s.Pilot?.PilotId, s.Pilot?.PilotName, $"{r}.Pilot!.PilotId!");
                break;
            case EnvRaycastResult h:
                Grid(h.EntityId, HasName(h.Kind) ? h.Name : null, $"{r}.EntityId!");
                Block(h.Block?.Id, h.EntityId, h.Block?.Cell, $"{r}.Block!.Id");
                break;
            case EnvPlanetsResult p:
                for (int i = 0; i < p.Planets.Count; i++)
                    Grid(p.Planets[i].Id, null, $"{r}.Planets[{i}].Id");
                break;
            case EnvSurfaceResult s: Grid(s.PlanetId, null, $"{r}.PlanetId"); break;
            case EnvAirResult a: Grid(a.EntityId, null, $"{r}.EntityId"); break;
            case EventsReadResult e: e.Events.ForEach(x => Event(x, null)); break;
            case GameEvent e: Event(e, r); break;
        }
    }

    private static bool IsLocal(string selector) =>
        EntitySelector.TryParse(selector, out var s) && s!.Kind == SelectorKind.LocalPlayer;

    private static bool HasName(string? type) =>
        type != null && (type.Contains("Grid", StringComparison.OrdinalIgnoreCase) || type.Contains("Character", StringComparison.OrdinalIgnoreCase));

    private Entity? Get(string? id)
    {
        if (IdIn(id) is not { } key)
            return null;
        if (!_all.TryGetValue(key, out Entity? e))
            _all[key] = e = new Entity();
        e.Deleted = false;
        return e;
    }

    private void Delete(string id)
    {
        if (Get(id) is { } e)
            e.Deleted = true;
    }

    /// <summary>A grid, or anything else that is not a block.</summary>
    private void Grid(string? id, string? name, string? found = null, string? made = null)
    {
        if (Get(id) is not { } e)
            return;
        e.Name = string.IsNullOrEmpty(name) ? e.Name : name;
        e.Found ??= found;
        e.Made = made ?? e.Made;
    }

    private void Block(string? id, string? grid, int[]? cell, string? found = null, string? made = null)
    {
        if (Get(id) is not { } e)
            return;
        // It broke off: the name may be there twice on the new grid.
        if (IdIn(grid) is { } on && on != e.Grid)
            (e.Grid, e.BlockName, e.Cell) = (on, null, null);
        e.Cell = cell is { Length: 3 } ? cell : e.Cell;
        e.Found ??= found;
        e.Made = made ?? e.Made;
    }

    private void Player(string? id)
    {
        if (Get(id) is not { } e)
            return;
        // There is one at a time. The body of a dead one is not it any more.
        foreach (Entity other in _all.Values)
            other.LocalPlayer = false;
        e.LocalPlayer = true;
    }

    private void Info(EntityInfo? e, string? found = null, string? made = null) =>
        Grid(e?.Id, HasName(e?.TypeName) ? e!.DisplayName : null, found, made);

    private void Listed(BlocksListResult l, BlocksListParams asked)
    {
        Dictionary<string, int> names = l.Blocks.GroupBy(b => b.CustomName ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        foreach (BlockInfo b in l.Blocks)
        {
            Block(b.Id, l.GridId, b.Cell);
            // Only when the list has every block with that name, and the name is not just the localized type.
            if (Get(b.Id) is { } e)
                e.BlockName = !l.Truncated && asked.TypeContains == null && !string.IsNullOrWhiteSpace(b.CustomName) && b.CustomName != b.TypeName
                    && (asked.NameContains == null || b.CustomName.Contains(asked.NameContains, StringComparison.OrdinalIgnoreCase))
                    && names[b.CustomName] == 1 ? b.CustomName : null;
        }
    }

    /// <summary>A block can get another name, or the name of another block.</summary>
    private void Renamed(BlockDetails b)
    {
        Entity? block = Get(b.Id);
        foreach (Entity e in _all.Values)
            if (e.BlockName != null && string.Equals(e.BlockName, b.CustomName, StringComparison.OrdinalIgnoreCase) != (e == block))
                e.BlockName = null;
    }

    private void Aftermath(GridAftermath? g, string r)
    {
        if (g == null)
            return;
        Grid(g.GridId, g.GridName, $"{r}.GridId");
        if (g.Gone)
            Delete(g.GridId);
        for (int i = 0; i < g.SplitOff.Count; i++)
            Grid(g.SplitOff[i].Id, g.SplitOff[i].Name, made: $"{r}.SplitOff[{i}].Id");
    }

    /// <summary><paramref name="r"/> is null for one of several events.</summary>
    private void Event(GameEvent e, string? r)
    {
        string? Path(string property) => r == null ? null : $"{r}.{property}";
        bool seat = e.Type is EventTypes.PlayerSeated or EventTypes.PlayerUnseated;
        Grid(e.GridId, e.GridName, Path("GridId!"));
        if (seat || e.GridId == null)
            Grid(e.EntityId, HasName(e.Kind) ? e.Name : null, Path("EntityId"));
        if (e.GridId != null)
            Block(seat ? e.SeatId : e.EntityId, e.GridId, e.Cell, Path(seat ? "SeatId!" : "EntityId"));
        if (e.Type is EventTypes.EntityRemoved or EventTypes.BlockDestroyed)
            Delete(e.EntityId);
    }
}
