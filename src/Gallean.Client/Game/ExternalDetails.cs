using System.Text;
using Gallean.Client.Protocol;
using Gallean.Engine;

namespace Gallean.Client;

/// <summary>
/// The unit and item cards the current player can open. Bags on the map stay
/// "unknown treasure", and enemy inventories stay closed.
/// </summary>
internal static class ExternalDetails
{
    private const int MaxCardChars = 4096;

    internal static ControlResult Inspect(
        GameModel model,
        string? unitId,
        string? itemId,
        string? stackId = null,
        string? cityId = null)
    {
        GameSnapshot snapshot = model.Snapshot;

        if (stackId is not null)
        {
            Card? stackCard = StackCard(model, snapshot, stackId);

            return stackCard is null ? Hidden() : Ready([], [], stacks: [stackCard]);
        }

        if (cityId is not null)
        {
            Card? cityCard = CityCard(model, snapshot, cityId);

            return cityCard is null ? Hidden() : Ready([], [], cities: [cityCard]);
        }

        List<Card> units = [];
        List<Card> items = [];

        if (snapshot.BattleState is { } battle)
        {
            CollectBattle(model, snapshot, battle, units, items);
        }
        else
        {
            CollectWorld(model, snapshot, units, items);
        }

        if (unitId is not null)
        {
            Card? card = units.FirstOrDefault(candidate => candidate.Id == unitId);

            return card is null ? Hidden() : Ready([card], []);
        }

        if (itemId is not null)
        {
            Card? card = items.FirstOrDefault(candidate => candidate.Id == itemId);

            return card is null ? Hidden() : Ready([], [card]);
        }

        return Ready(units, items);
    }

    private static void CollectBattle(
        GameModel model,
        GameSnapshot snapshot,
        BattleState battle,
        List<Card> units,
        List<Card> items)
    {
        foreach ((BattleUnit unit, GridPosition _) in battle.AttackerGrid.GetUnits().Concat(battle.DefenderGrid.GetUnits()))
        {
            WorldPlayer? owner = Owner(model, snapshot, unit);
            UnitDetailsViewModel details = UnitDetailsViewModel.CreateFromBattle(
                battle, unit.Id, owner, model.Definitions, model.Texts, model.Stats);
            units.Add(new Card(unit.Id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), FormatUnit(details)));
        }

        AddBattleItems(model, snapshot, battle, items);
    }

    /// <summary>
    /// The battle item bar, and the card opened from it, exist only on the viewer's own turn.
    /// Enemy item names stay on the enemy leader card.
    /// </summary>
    private static void AddBattleItems(GameModel model, GameSnapshot snapshot, BattleState battle, List<Card> items)
    {
        if (battle.Outcome is not null || model.ActiveBattle is not { } active)
        {
            return;
        }

        BattleSide? viewer = active.ViewerSide switch
        {
            BattleViewerSide.Attacker => BattleSide.Attacker,
            BattleViewerSide.Defender => BattleSide.Defender,
            _ => null
        };

        if (viewer is null || battle.CurrentUnit.Side != viewer)
        {
            return;
        }

        ICommandResult<BattleCommandError, BattleEvent, BattleGetItemInfoCommand.Result> info =
            active.DryRunCommand(new BattleGetItemInfoCommand(battle.CurrentUnitId));

        if (info.Failed)
        {
            return;
        }

        WorldResourceSet resources = Resources(snapshot.WorldState, snapshot.ViewPlayerId);

        foreach (BattleGetItemInfoCommand.SlotInfo slot in info.Data.Slots)
        {
            BattleItem? item = null;

            foreach (BattleItem candidate in battle.Items)
            {
                if (candidate.Side == viewer && candidate.Slot == slot.Slot)
                {
                    item = candidate;
                    break;
                }
            }

            if (item is not null)
            {
                items.Add(new Card(
                    $"battle:{SideName(item.Side)}:{item.Slot}",
                    FormatItem(item.ItemId, item.Charges, resources, model)));
            }
        }
    }

    private static void CollectWorld(GameModel model, GameSnapshot snapshot, List<Card> units, List<Card> items)
    {
        WorldState world = snapshot.WorldState;
        WorldPlayer player = world.Players[snapshot.ViewPlayerId];
        WorldResourceSet resources = player.Resources;

        foreach (WorldStack stack in world.Stacks.Values)
        {
            bool own = stack.OwnerId == player.Id;

            if (!own && (stack.Concealed || !Sees(world, player, stack.Position)))
            {
                continue;
            }

            WorldPlayer? owner = world.Players.TryGetValue(stack.OwnerId, out WorldPlayer? stackOwner) ? stackOwner : null;

            foreach ((WorldUnit unit, GridPosition _) in stack.Units.GetUnits())
            {
                UnitDetailsViewModel details = UnitDetailsViewModel.CreateFromWorld(
                    unit, owner, model.Definitions, model.Texts, model.Stats);
                units.Add(new Card(unit.Id.Value, FormatUnit(details)));
            }

            if (own)
            {
                AddItems(items, stack.Equipment.Items.Select(pair => (pair.Value, pair.Key.ToString())), resources, model);
                AddItems(items, stack.Inventory.Items.Select(item => (item, "inventory")), resources, model);
            }
        }

        foreach (WorldFortification fortification in world.Fortifications.Values)
        {
            if (fortification is not (WorldCity or WorldCapital))
            {
                continue;
            }

            WorldPlayerId? ownerId = fortification switch
            {
                WorldCity city => city.OwnerId,
                WorldCapital capital => capital.OwnerId,
                _ => null
            };

            if (ownerId != player.Id)
            {
                continue;
            }

            WorldPlayer? owner = world.Players.TryGetValue(player.Id, out WorldPlayer? cityOwner) ? cityOwner : null;

            foreach ((WorldUnit unit, GridPosition _) in fortification.Garrison.GetUnits())
            {
                UnitDetailsViewModel details = UnitDetailsViewModel.CreateFromWorld(
                    unit, owner, model.Definitions, model.Texts, model.Stats);
                units.Add(new Card(unit.Id.Value, FormatUnit(details)));
            }

            AddItems(items, fortification.Inventory.Items.Select(item => (item, "inventory")), resources, model);
        }
    }

    private static void AddItems(
        List<Card> items,
        IEnumerable<(WorldItem Item, string Place)> entries,
        WorldResourceSet resources,
        GameModel model)
    {
        foreach ((WorldItem item, string place) in entries)
        {
            string text = FormatItem(item.DefinitionId, item.Charges, resources, model);
            items.Add(new Card(item.Id.Value, $"{text}\nplace {place}"));
        }
    }

    private static string FormatItem(
        ItemDefinitionId definitionId,
        int? charges,
        WorldResourceSet resources,
        GameModel model)
    {
        ItemDefinition definition = model.Definitions.GetItem(definitionId);
        ItemDetailsViewModel details = ItemDetailsViewModel.Create(
            definitionId, charges, resources, model.Definitions, model.Texts);
        StringBuilder text = new();
        text.Append(details.Name.Text);
        text.Append(" (");
        text.Append(details.CategoryText);
        text.Append(')');

        if (details.Description.Text.Length > 0)
        {
            text.Append('\n');
            text.Append(details.Description.Text);
        }

        foreach (TextSpans effect in details.Effects)
        {
            if (effect.Text.Length > 0)
            {
                text.Append('\n');
                text.Append(effect.Text);
            }
        }

        if (details.Attack is { } attack)
        {
            text.Append('\n');

            if (attack.Amount is not null)
            {
                text.Append(attack.Amount);
                text.Append(' ');
            }

            AppendAttackBody(attack.Attack, text);
        }

        foreach (SummonViewModel summon in details.Summons)
        {
            text.Append("\nsummon ");
            text.Append(summon.Name);
            text.Append(" level ");
            text.Append(summon.Level);
            text.Append('\n');

            if (summon.Attack.Amount is not null)
            {
                text.Append(summon.Attack.Amount);
                text.Append(' ');
            }

            AppendAttackBody(summon.Attack.Attack, text);

            foreach (StatRowViewModel row in summon.Stats)
            {
                text.Append('\n');
                text.Append(FormatRow(row));
            }
        }

        foreach (StatRowViewModel row in details.Stats)
        {
            text.Append('\n');
            text.Append(FormatRow(row));
        }

        if (details.SpellEffect is { Length: > 0 } spell)
        {
            text.Append('\n');
            text.Append(spell);
        }

        if (details.CastingCost is { } cost)
        {
            text.Append("\ncasting cost");

            foreach (OfferPriceItemViewModel price in cost.Items)
            {
                text.Append(' ');
                text.Append(price.Resource.Value);
                text.Append(' ');
                text.Append(price.Resource.Name);

                if (price.IsUnaffordable)
                {
                    text.Append(" unaffordable");
                }
            }
        }

        if (definition.Value != WorldResourceSet.Empty)
        {
            text.Append("\nvalue ");
            text.Append(WorldResourceFormatter.Format(definition.Value));
        }

        return Clamp(text.ToString());
    }

    private static string FormatUnit(UnitDetailsViewModel details)
    {
        StringBuilder text = new();
        text.Append(details.Name);
        text.Append(" level ");
        text.Append(details.Level);
        text.Append(" hp ");
        text.Append(details.Hitpoints);
        text.Append('/');
        text.Append(details.MaxHitpoints);
        text.Append('\n');
        text.Append(details.Description.Text);
        text.Append('\n');

        if (details.IsMaxLevel)
        {
            text.Append("experience maximum");
        }
        else
        {
            text.Append("experience ");
            text.Append(details.Experience);
            text.Append('/');
            text.Append(details.NextLevelExperience);
        }

        if (details.IsPendingUpgrade)
        {
            text.Append("\nupgrade available");
        }

        if (details.IsTypeLocked)
        {
            text.Append("\nunit type locked");
        }

        if (details.IsUpgradeBlocked)
        {
            text.Append("\nneeds a building in the capital to upgrade");
        }

        text.Append('\n');
        AppendAttackBody(details.Attack, text);
        text.Append("\ndamage ");
        text.Append(FormatValue(details.Damage));

        if (details.IsMaxDamage)
        {
            text.Append(" maximum");
        }

        AppendAttack("secondary", details.SecondaryAttack, text);
        AppendAttack("alternative", details.AlternativeAttack, text);

        if (details.DamageOverTime is { } overTime)
        {
            text.Append('\n');
            text.Append(overTime.Status.Name);
            text.Append(' ');
            text.Append(overTime.Text);
        }

        foreach (StatRowViewModel row in details.Stats)
        {
            text.Append('\n');
            text.Append(FormatRow(row));
        }

        if (details.Leadership is { } leadership)
        {
            text.Append('\n');
            text.Append(FormatRow(leadership));
        }

        AppendWards("immunities", details.Immunities, text);
        AppendWards("wards", details.Wards, text);
        AppendWards("granted wards", details.GrantedWards, text);

        foreach (UnitStatusViewModel status in details.Statuses)
        {
            text.Append("\nstatus ");
            text.Append(status.Name);

            if (status.Description.Text.Length > 0)
            {
                text.Append(": ");
                text.Append(status.Description.Text);
            }
        }

        foreach (UnitPermanentModifierViewModel modifier in details.PermanentModifiers.Modifiers)
        {
            text.Append("\nmodifier ");
            text.Append(modifier.Name);

            if (modifier.Effects is { Length: > 0 } effects)
            {
                text.Append(": ");
                text.Append(effects);
            }
        }

        if (details.Summons is { } summons)
        {
            text.Append('\n');
            text.Append(summons.Title);

            foreach (SummonViewModel summon in summons.Items)
            {
                text.Append(' ');
                text.Append(summon.Name);
                text.Append(" level ");
                text.Append(summon.Level);
            }
        }

        foreach (UnitBattleItemViewModel item in details.BattleItems)
        {
            text.Append("\nbattle item ");
            text.Append(item.Name);
            text.Append(" (");
            text.Append(item.CategoryText);
            text.Append(')');
        }

        return Clamp(text.ToString());
    }

    private static void AppendAttack(string label, UnitAttackViewModel? attack, StringBuilder text)
    {
        if (attack is null)
        {
            return;
        }

        text.Append('\n');
        text.Append(label);
        text.Append(' ');
        AppendAttackBody(attack, text);
    }

    private static void AppendAttackBody(UnitAttackViewModel attack, StringBuilder text)
    {
        text.Append(attack.Text);
        List<string> details = [];

        if (attack.Source.Text.Length > 0)
        {
            details.Add(attack.Source.Text);
        }

        if (attack.Drain is { } drain)
        {
            details.Add(FormatValue(drain));
        }

        if (attack.CriticalHit is { } critical)
        {
            details.Add(FormatValue(critical));
        }

        if (details.Count > 0)
        {
            text.Append(" (");
            text.Append(string.Join(", ", details));
            text.Append(')');
        }

        if (attack.AttacksTwice)
        {
            text.Append(" strikes twice");
        }
    }

    private static void AppendWards(string label, UnitWardGridViewModel? grid, StringBuilder text)
    {
        if (grid is null)
        {
            return;
        }

        List<string> active = [];

        foreach (UnitWardItemViewModel ward in grid.CommonWards.Concat(grid.ExtraWards))
        {
            if (ward.IsActive && ward.Text.Length > 0)
            {
                active.Add(ward.Text);
            }
        }

        if (active.Count == 0)
        {
            return;
        }

        text.Append('\n');
        text.Append(label);
        text.Append(' ');
        text.Append(string.Join(", ", active));
    }

    private static string FormatRow(StatRowViewModel row)
    {
        string line = $"{row.Label} {FormatValue(row.Value)}";

        if (row.SecondaryValue is { } secondary)
        {
            line = $"{line} / {FormatValue(secondary)}";
        }

        if (row.Note is { Length: > 0 } note)
        {
            line = $"{line} ({note})";
        }

        return line;
    }

    private static string FormatValue(StatValueViewModel value)
    {
        if (value.Change == 0)
        {
            return value.Text.Text;
        }

        string sign = value.Change > 0 ? "+" : "";

        return $"{value.Text.Text} ({sign}{value.Change})";
    }

    private static Card? StackCard(GameModel model, GameSnapshot snapshot, string stackId)
    {
        WorldState world = snapshot.WorldState;
        WorldPlayer viewer = world.Players[snapshot.ViewPlayerId];
        WorldStack? stack = null;

        foreach (WorldStack candidate in world.Stacks.Values)
        {
            if (string.Equals(candidate.Id.Value, stackId, StringComparison.OrdinalIgnoreCase))
            {
                stack = candidate;
                break;
            }
        }

        if (stack is null)
        {
            return null;
        }

        bool own = stack.OwnerId == viewer.Id;

        if (!own && (stack.Concealed || !Sees(world, viewer, stack.Position)))
        {
            return null;
        }

        StringBuilder text = new();

        AppendStack(text, model, world, stack, own, includeLeaderDetails: true);

        return new Card(stack.Id.Value, Clamp($"stack {stack.Id.Value}\n{text}"));
    }

    private static Card? CityCard(GameModel model, GameSnapshot snapshot, string cityId)
    {
        WorldState world = snapshot.WorldState;
        WorldPlayer viewer = world.Players[snapshot.ViewPlayerId];
        WorldFortification? fortification = null;

        foreach (WorldFortification candidate in world.Fortifications.Values)
        {
            if (candidate is (WorldCity or WorldCapital) &&
                string.Equals(candidate.Id.Value, cityId, StringComparison.OrdinalIgnoreCase))
            {
                fortification = candidate;
                break;
            }
        }

        if (fortification is null)
        {
            return null;
        }

        WorldPlayerId? ownerId = fortification switch
        {
            WorldCity city => city.OwnerId,
            WorldCapital capital => capital.OwnerId,
            _ => null
        };

        if (ownerId is not WorldPlayerId ownerValue)
        {
            return null;
        }

        bool own = ownerValue == viewer.Id;

        if (!own && !fortification.Footprint.EnumerateTiles().Any(tile => Sees(world, viewer, tile)))
        {
            return null;
        }

        StringBuilder text = new();

        AppendCity(text, model, snapshot, world, viewer, fortification, ownerValue, own);

        return new Card(fortification.Id.Value, Clamp(text.ToString()));
    }

    private static void AppendCity(
        StringBuilder text,
        GameModel model,
        GameSnapshot snapshot,
        WorldState world,
        WorldPlayer viewer,
        WorldFortification fortification,
        WorldPlayerId ownerId,
        bool own)
    {
        IGameDefinitionProvider definitions = model.Definitions;
        IGameTextProvider texts = model.Texts;
        WorldPlayer owner = world.Players[ownerId];
        string name = texts.GetScenarioText(fortification.NameTextId);

        if (fortification is WorldCity { RiotTurns: > 0 })
        {
            text.Append(name).Append(" (RIOT)");
        }
        else
        {
            text.Append(name);
        }

        if (fortification is WorldCity city)
        {
            WorldCityDefinition definition = definitions.GetCity(city.DefinitionId);
            text.Append("\ncity level ").Append(definition.Level);
        }
        else
        {
            text.Append("\ncapital");
        }

        text.Append("\nowner ").Append(WorldPlayerFormatter.FormatRaceName(definitions, texts, owner));

        ICommandResult<WorldCommandError, WorldEvent, WorldGetCityInfoCommand.Result> cityInfo =
            model.World.DryRunCommand(new WorldGetCityInfoCommand(fortification.Id));

        if (!cityInfo.Failed)
        {
            text.Append("\narmor ").Append(cityInfo.Data.ArmorBonus.ToString("+0;-0;0"));
            text.Append("\nregeneration ").Append(cityInfo.Data.Regeneration).Append('%');
        }

        if (!WorldVisibility.KnowsPlayerContents(world, viewer.Id, owner.Id))
        {
            text.Append("\ncontents hidden: a thief must spy on this city to gain information about it.");

            return;
        }

        ICommandResult<WorldCommandError, WorldEvent, WorldGetGarrisonInfoCommand.Result> garrisonInfo =
            model.World.DryRunCommand(new WorldGetGarrisonInfoCommand(fortification.Id));

        if (!garrisonInfo.Failed)
        {
            text.Append("\ngarrison ").Append(garrisonInfo.Data.OccupiedCapacity).Append('/')
                .Append(garrisonInfo.Data.TotalCapacity);
        }

        text.Append("\ngarrison units:");
        AppendUnits(text, fortification.Garrison, definitions, texts, model.Stats);

        WorldStack? visiting = WorldPlan.For(world).GetStackAt(fortification.Entrance);

        if (visiting is not null && visiting.OwnerId == viewer.Id)
        {
            text.Append("\nvisiting stack:");
            AppendStack(text, model, world, visiting, own: true, includeLeaderDetails: false);
        }
        else
        {
            text.Append("\nvisiting stack: none");
        }

        if (own)
        {
            AppendInventory(text, "city inventory", fortification.Inventory, model);
        }
        else
        {
            text.Append("\ncity inventory: hidden");
        }
    }

    private static void AppendStack(
        StringBuilder text,
        GameModel model,
        WorldState world,
        WorldStack stack,
        bool own,
        bool includeLeaderDetails)
    {
        IGameDefinitionProvider definitions = model.Definitions;
        IGameTextProvider texts = model.Texts;
        WorldPlayer owner = world.Players[stack.OwnerId];
        (WorldUnit leader, GridPosition _, UnitDefinition _) = stack.GetLeader(definitions);
        string leaderName = UnitNameResolver.Resolve(leader, definitions, texts);
        UnitStats leaderStats = model.Stats.GetWorldUnitStats(leader);
        StackStats stackStats = model.Stats.GetWorldStackStats(stack);

        ICommandResult<WorldCommandError, WorldEvent, WorldGetStackInfoCommand.Result> info =
            model.World.DryRunCommand(new WorldGetStackInfoCommand(stack.Id));
        int occupied = info.Failed ? 0 : info.Data.OccupiedLeadership;
        int total = info.Failed ? 0 : info.Data.TotalLeadership;

        text.Append(leaderName).Append("'s party");
        text.Append("\nstack ").Append(stack.Id.Value);
        text.Append("\nowner ").Append(WorldPlayerFormatter.FormatRaceName(definitions, texts, owner));
        text.Append("\nleader ").Append(leaderName).Append(" (").Append(leader.Id.Value).Append(')');
        text.Append("\nhit points ").Append(leader.Hitpoints).Append('/').Append(leaderStats.MaxHitpoints);
        text.Append("\nmovement ").Append(stack.MovementPoints).Append('/').Append(stackStats.MaxMovementPoints);
        text.Append("\nunits ").Append(occupied).Append('/').Append(total);

        if (includeLeaderDetails)
        {
            UnitDetailsViewModel details = UnitDetailsViewModel.CreateFromWorld(
                leader, owner, definitions, texts, model.Stats);
            text.Append("\nleader details\n").Append(FormatUnit(details));
        }

        text.Append("\nunits:");
        AppendUnits(text, stack.Units, definitions, texts, model.Stats);

        if (own)
        {
            text.Append("\nequipment:");
            AppendEquipment(text, stack.Equipment, model);
            AppendInventory(text, "inventory", stack.Inventory, model);
        }
        else
        {
            text.Append("\nequipment: hidden\ninventory: hidden");
        }
    }

    private static void AppendUnits(
        StringBuilder text,
        UnitGrid<WorldUnit> units,
        IGameDefinitionProvider definitions,
        IGameTextProvider texts,
        IUnitStatsProvider stats)
    {
        bool any = false;

        foreach ((WorldUnit unit, GridPosition position) in units.GetUnits())
        {
            UnitStats unitStats = stats.GetWorldUnitStats(unit);
            string name = UnitNameResolver.Resolve(unit, definitions, texts);
            text.Append("\n  unit ").Append(unit.Id.Value).Append(' ').Append(name);
            text.Append(' ').Append(FormatSlot(position));
            text.Append(" hp ").Append(unit.Hitpoints).Append('/').Append(unitStats.MaxHitpoints);
            text.Append(" lvl ").Append(unit.Level);
            any = true;
        }

        if (!any)
        {
            text.Append("\n  none");
        }
    }

    private static void AppendEquipment(StringBuilder text, LeaderEquipment equipment, GameModel model)
    {
        if (equipment.Items.IsEmpty)
        {
            text.Append("\n  none");

            return;
        }

        foreach ((LeaderEquipmentSlot slot, WorldItem item) in equipment.Items)
        {
            AppendItemLine(text, "  item ", item, model);
            text.Append(" [").Append(slot).Append(']');
        }
    }

    private static void AppendInventory(
        StringBuilder text,
        string label,
        WorldInventory inventory,
        GameModel model)
    {
        text.Append('\n').Append(label).Append(':');

        if (inventory.Items.IsEmpty)
        {
            text.Append("\n  none");

            return;
        }

        foreach (WorldItem item in inventory.Items)
        {
            AppendItemLine(text, "  item ", item, model);
        }
    }

    private static void AppendItemLine(StringBuilder text, string prefix, WorldItem item, GameModel model)
    {
        ItemDefinition definition = model.Definitions.GetItem(item.DefinitionId);
        string name = ItemFormatter.FormatName(model.Definitions, model.Texts, item.DefinitionId, item.Charges);
        text.Append('\n').Append(prefix).Append(item.Id.Value).Append(": ").Append(name)
            .Append(" (").Append(ItemFormatter.FormatCategory(definition.Category)).Append(')');
    }

    private static string FormatSlot(GridPosition position)
    {
        string line = position.Line switch
        {
            GridPosition.FrontLine => "front",
            GridPosition.BackLine => "back",
            _ => position.Line.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        string flank = position.Flank switch
        {
            0 => "bottom",
            1 => "center",
            2 => "top",
            _ => position.Flank.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

        return $"{line} {flank}";
    }

    private static WorldPlayer? Owner(GameModel model, GameSnapshot snapshot, BattleUnit unit)
    {
        BattleViewerSide? side = model.ActiveBattle?.ViewerSide;
        bool viewer = side == BattleViewerSide.Attacker && unit.Side == BattleSide.Attacker ||
                      side == BattleViewerSide.Defender && unit.Side == BattleSide.Defender;

        if (viewer && snapshot.WorldState.Players.TryGetValue(snapshot.ViewPlayerId, out WorldPlayer? player))
        {
            return player;
        }

        return null;
    }

    private static WorldResourceSet Resources(WorldState world, WorldPlayerId playerId)
    {
        return world.Players.TryGetValue(playerId, out WorldPlayer? player) ? player.Resources : WorldResourceSet.Empty;
    }

    private static bool Sees(WorldState state, WorldPlayer player, WorldPosition position)
    {
        return state.Map.IsValidPosition(position) && player.FogOfWar.Get(position.X, position.Y);
    }

    private static string SideName(BattleSide side)
    {
        return side == BattleSide.Attacker ? "attacker" : "defender";
    }

    private static string Clamp(string text)
    {
        if (text.Length <= MaxCardChars)
        {
            return text;
        }

        return text[..MaxCardChars];
    }

    private static ControlResult Hidden() => new() { Status = ControlStatus.Hidden };

    private static ControlResult Ready(
        IReadOnlyList<Card> units,
        IReadOnlyList<Card> items,
        IReadOnlyList<Card>? stacks = null,
        IReadOnlyList<Card>? cities = null)
    {
        ControlResult result = new() { Status = ControlStatus.Ready };
        result.Units.AddRange(units.Select(card => new InspectionCard { Id = card.Id, Text = card.Text }));
        result.Items.AddRange(items.Select(card => new InspectionCard { Id = card.Id, Text = card.Text }));

        if (stacks is not null)
        {
            result.Stacks.AddRange(stacks.Select(card => new InspectionCard { Id = card.Id, Text = card.Text }));
        }

        if (cities is not null)
        {
            result.Cities.AddRange(cities.Select(card => new InspectionCard { Id = card.Id, Text = card.Text }));
        }

        return result;
    }

    private sealed record Card(string Id, string Text);
}
