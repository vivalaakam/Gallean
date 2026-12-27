using System.Globalization;
using Gallean.Client.Protocol;

namespace Gallean.Client;

/// <summary>
/// Builds the list of client commands whose results changed between two game snapshots.
/// </summary>
internal static class GameChangeSet
{
    public static List<ControlCommand> Build(GameSnapshot? previous, GameSnapshot next)
    {
        Builder builder = new();
        builder.Add(ToolKind.Observe);
        if (previous is not null && previous.ViewPlayerId == next.ViewPlayerId)
        {
            DiffWorld(previous.WorldState, next.WorldState, next.ViewPlayerId, builder);
            DiffBattle(previous.BattleState, next.BattleState, builder);
        }

        return builder.Commands;
    }

    public static ControlCommand Command(ToolKind tool)
    {
        return new ControlCommand { Tool = tool, Arguments = new ControlArguments() };
    }

    private static void DiffWorld(WorldState oldState, WorldState newState, WorldPlayerId viewerId, Builder builder)
    {
        foreach (WorldStackId id in oldState.Stacks.Keys.Union(newState.Stacks.Keys))
        {
            oldState.Stacks.TryGetValue(id, out WorldStack? oldStack);
            newState.Stacks.TryGetValue(id, out WorldStack? newStack);
            if (Equals(oldStack, newStack))
            {
                continue;
            }

            bool visible = (oldStack is not null && IsStackVisible(oldState, viewerId, oldStack)) ||
                           (newStack is not null && IsStackVisible(newState, viewerId, newStack));
            if (!visible)
            {
                continue;
            }

            builder.Add(ToolKind.Inspect, stack: id.Value);
            DiffUnits(oldStack?.Units, newStack?.Units, builder);
            if (oldStack?.OwnerId == viewerId || newStack?.OwnerId == viewerId)
            {
                DiffItems(StackItems(oldStack), StackItems(newStack), builder);
            }
        }

        foreach (WorldFortificationId id in oldState.Fortifications.Keys.Union(newState.Fortifications.Keys))
        {
            oldState.Fortifications.TryGetValue(id, out WorldFortification? oldFortification);
            newState.Fortifications.TryGetValue(id, out WorldFortification? newFortification);
            if (Equals(oldFortification, newFortification))
            {
                continue;
            }

            WorldFortification? fortification = newFortification ?? oldFortification;
            if (fortification is not (WorldCity or WorldCapital))
            {
                continue;
            }

            WorldState state = newFortification is not null ? newState : oldState;
            WorldPlayerId ownerId = OwnerOf(fortification) ?? viewerId;
            bool visible = ownerId == viewerId ||
                           (state.Players.TryGetValue(viewerId, out WorldPlayer? viewer) &&
                            fortification.Footprint.EnumerateTiles().Any(tile => Sees(state, viewer, tile)));
            if (!visible)
            {
                continue;
            }

            builder.Add(ToolKind.Inspect, city: id.Value);
            bool own = (oldFortification is not null && OwnerOf(oldFortification) == viewerId) ||
                       (newFortification is not null && OwnerOf(newFortification) == viewerId);
            if (own)
            {
                DiffUnits(oldFortification?.Garrison, newFortification?.Garrison, builder);
                DiffItems(ItemsOf(oldFortification), ItemsOf(newFortification), builder);
            }
        }
    }

    private static void DiffBattle(BattleState? oldState, BattleState? newState, Builder builder)
    {
        if (oldState is null && newState is null)
        {
            return;
        }

        Dictionary<string, BattleUnit> oldUnits = BattleUnits(oldState);
        Dictionary<string, BattleUnit> newUnits = BattleUnits(newState);
        foreach (string id in oldUnits.Keys.Union(newUnits.Keys))
        {
            oldUnits.TryGetValue(id, out BattleUnit? oldUnit);
            newUnits.TryGetValue(id, out BattleUnit? newUnit);
            if (!Equals(oldUnit, newUnit))
            {
                builder.Add(ToolKind.Inspect, unit: id);
            }
        }
    }

    private static void DiffUnits(UnitGrid<WorldUnit>? oldGrid, UnitGrid<WorldUnit>? newGrid, Builder builder)
    {
        Dictionary<string, WorldUnit> oldUnits = WorldUnits(oldGrid);
        Dictionary<string, WorldUnit> newUnits = WorldUnits(newGrid);
        foreach (string id in oldUnits.Keys.Union(newUnits.Keys))
        {
            oldUnits.TryGetValue(id, out WorldUnit? oldUnit);
            newUnits.TryGetValue(id, out WorldUnit? newUnit);
            if (!Equals(oldUnit, newUnit))
            {
                builder.Add(ToolKind.Inspect, unit: id);
            }
        }
    }

    private static void DiffItems(IEnumerable<WorldItem> oldItems, IEnumerable<WorldItem> newItems, Builder builder)
    {
        Dictionary<string, WorldItem> oldById = oldItems.ToDictionary(item => item.Id.Value, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, WorldItem> newById = newItems.ToDictionary(item => item.Id.Value, StringComparer.OrdinalIgnoreCase);
        foreach (string id in oldById.Keys.Union(newById.Keys, StringComparer.OrdinalIgnoreCase))
        {
            oldById.TryGetValue(id, out WorldItem? oldItem);
            newById.TryGetValue(id, out WorldItem? newItem);
            if (!Equals(oldItem, newItem))
            {
                builder.Add(ToolKind.Inspect, item: id);
            }
        }
    }

    private static IEnumerable<WorldItem> StackItems(WorldStack? stack)
    {
        if (stack is null)
        {
            return [];
        }

        return stack.Inventory.Items.Concat(stack.Equipment.Items.Values);
    }

    private static IEnumerable<WorldItem> ItemsOf(WorldFortification? fortification)
    {
        return fortification?.Inventory.Items ?? [];
    }

    private static Dictionary<string, WorldUnit> WorldUnits(UnitGrid<WorldUnit>? grid)
    {
        Dictionary<string, WorldUnit> units = new(StringComparer.OrdinalIgnoreCase);
        if (grid is null)
        {
            return units;
        }

        foreach ((WorldUnit unit, GridPosition _) in grid.GetUnits())
        {
            units[unit.Id.Value] = unit;
        }

        return units;
    }

    private static Dictionary<string, BattleUnit> BattleUnits(BattleState? state)
    {
        Dictionary<string, BattleUnit> units = new(StringComparer.OrdinalIgnoreCase);
        if (state is null)
        {
            return units;
        }

        foreach ((BattleUnit unit, GridPosition _) in state.AttackerGrid.GetUnits().Concat(state.DefenderGrid.GetUnits()))
        {
            units[unit.Id.Value.ToString(CultureInfo.InvariantCulture)] = unit;
        }

        return units;
    }

    private static bool IsStackVisible(WorldState state, WorldPlayerId viewerId, WorldStack stack)
    {
        if (stack.OwnerId == viewerId)
        {
            return true;
        }

        return !stack.Concealed && state.Players.TryGetValue(viewerId, out WorldPlayer? viewer) &&
               Sees(state, viewer, stack.Position);
    }

    private static WorldPlayerId? OwnerOf(WorldFortification fortification)
    {
        return fortification switch
        {
            WorldCity city => city.OwnerId,
            WorldCapital capital => capital.OwnerId,
            _ => null,
        };
    }

    private static bool Sees(WorldState state, WorldPlayer player, WorldPosition position)
    {
        return state.Map.IsValidPosition(position) && player.FogOfWar.Get(position.X, position.Y);
    }

    private sealed class Builder
    {
        private readonly HashSet<string> keys = [];

        public List<ControlCommand> Commands { get; } = [];

        public void Add(ToolKind tool, string? unit = null, string? item = null, string? stack = null, string? city = null)
        {
            string key = string.Join(':', tool, unit, item, stack, city);
            if (!keys.Add(key))
            {
                return;
            }

            ControlArguments arguments = new();
            if (unit is not null) arguments.Unit = unit;
            if (item is not null) arguments.Item = item;
            if (stack is not null) arguments.Stack = stack;
            if (city is not null) arguments.City = city;
            Commands.Add(new ControlCommand { Tool = tool, Arguments = arguments });
        }
    }
}
