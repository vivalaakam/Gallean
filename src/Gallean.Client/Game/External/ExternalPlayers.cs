using System.Text;
using Gallean.Common;
using Gallean.Engine;

namespace Gallean.Client;

internal sealed record PreparedAct<TCommand>(ExternalAct Act, IReadOnlyList<TCommand> Commands)
{
    public TCommand CommandAt(int index)
    {
        if ((uint)index >= (uint)Commands.Count)
        {
            throw new ExternalPlayerException($"Command {index} is not one of the {Commands.Count} offered commands.");
        }

        return Commands[index];
    }
}

internal sealed class ExternalPlayers
{
    private readonly Dictionary<WorldPlayerId, ExternalSeat> seats = [];

    public bool IsAssigned(WorldPlayerId playerId)
    {
        return seats.ContainsKey(playerId);
    }

    public void Assign(WorldPlayerId playerId, ExternalSeat seat)
    {
        seats[playerId] = seat;
    }

    public void Release(WorldPlayerId playerId)
    {
        seats.Remove(playerId);
    }

    public bool TryGet(WorldPlayerId playerId, out ExternalSeat seat)
    {
        return seats.TryGetValue(playerId, out seat!);
    }

    public bool ControlsBattle(WorldState world, BattleState battle)
    {
        if (battle.Outcome is not null || battle.TryGetUnit(battle.CurrentUnitId) is not BattleUnit unit)
        {
            return false;
        }

        return ExternalObservation.OwnerOf(world, battle, unit) is WorldPlayerId owner && IsAssigned(owner);
    }
}

internal sealed record OpenLeaderUpgradeCommand(WorldStackId StackId) : IWorldCommand<Empty>
{
    public WorldCommandResult Execute(WorldState state, IEngineContext context)
    {
        throw new InvalidOperationException("The leader upgrade screen is opened by the world screen.");
    }
}

internal sealed record ExternalHotseatTurnCommand : IWorldCommand<Empty>
{
    public WorldCommandResult Execute(WorldState state, IEngineContext context)
    {
        throw new InvalidOperationException("The hotseat turn screen is closed by the game control server.");
    }
}

internal static class ExternalObservation
{
    public static PreparedAct<IWorldCommand<Empty>> PrepareWorld(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayerId playerId,
        bool offerOpenLeaderUpgrade = true)
    {
        return PrepareWorldCore(state, context, texts, playerId,
            leaderUpgradeStackId: null, offerOpenLeaderUpgrade, hotseatTurn: null);
    }

    public static PreparedAct<IWorldCommand<Empty>> PrepareLeaderUpgrade(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayerId playerId,
        WorldStackId stackId)
    {
        return PrepareWorldCore(state, context, texts, playerId,
            stackId, offerOpenLeaderUpgrade: false, hotseatTurn: null);
    }

    public static PreparedAct<IWorldCommand<Empty>> PrepareHotseatTurn(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayerId playerId,
        ExternalHotseatTurn hotseatTurn)
    {
        return PrepareWorldCore(state, context, texts, playerId,
            leaderUpgradeStackId: null, offerOpenLeaderUpgrade: false, hotseatTurn);
    }

    private static PreparedAct<IWorldCommand<Empty>> PrepareWorldCore(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayerId playerId,
        WorldStackId? leaderUpgradeStackId,
        bool offerOpenLeaderUpgrade,
        ExternalHotseatTurn? hotseatTurn)
    {
        WorldPlayer player = state.Players[playerId];
        bool modal = leaderUpgradeStackId is not null || hotseatTurn is not null;
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands = modal
            ? []
            : [(new WorldEndTurnCommand(), new ExternalCommand.EndTurn())];
        List<ExternalStack> stacks = [];
        List<ExternalCity> cities = [];
        List<ExternalMapObject> mapObjects = [];
        ExternalMap map = BuildMap(state, player);

        foreach (WorldFortification fortification in state.Fortifications.Values)
        {
            WorldPlayerId? owner = fortification switch
            {
                WorldCity city => city.OwnerId,
                WorldCapital capital => capital.OwnerId,
                _ => null
            };

            if (owner is not WorldPlayerId ownerId)
            {
                continue;
            }

            bool own = ownerId == player.Id;
            bool visible = own || fortification.Footprint.EnumerateTiles().Any(tile => Sees(state, player, tile));

            if (!visible)
            {
                continue;
            }

            cities.Add(new ExternalCity(
                fortification.Id.Value,
                texts.GetScenarioText(fortification.NameTextId),
                ownerId.Value,
                fortification.Footprint.TopLeft.X,
                fortification.Footprint.TopLeft.Y,
                fortification.Entrance.X,
                fortification.Entrance.Y,
                own,
                own ? DescribeUnits(fortification.Garrison, context, own: true) : []));

            mapObjects.Add(new ExternalMapObject(
                fortification.Id.Value,
                fortification is WorldCapital ? "capital" : "city",
                texts.GetScenarioText(fortification.NameTextId),
                own,
                fortification.Footprint.TopLeft.X,
                fortification.Footprint.TopLeft.Y,
                fortification.Entrance.X,
                fortification.Entrance.Y));

            if (own && !modal)
            {
                WorldUnitGroup garrison = new WorldUnitGroup.Fortification(fortification.Id);
                OfferUnitActions(state, context, garrison, "city", fortification.Id.Value, commands);
                OfferPlacement(state, context, texts, garrison, "city", fortification.Id.Value, fortification.Garrison, commands);
                OfferHires(state, context, texts, player, fortification, commands);
                OfferLeaderHires(state, context, texts, player, fortification, commands);
                OfferCityUpgrade(state, context, texts, fortification, commands);

                if (WorldPlan.For(state).GetStackAt(fortification.Entrance) is { } visiting &&
                    visiting.OwnerId == playerId)
                {
                    OfferInventoryTransfers(state, context, texts, fortification, visiting, commands);
                }
            }
        }

        List<WorldStack> enemies = [];

        foreach (WorldStack stack in state.Stacks.Values)
        {
            if (stack.OwnerId != playerId && !stack.Concealed && Sees(state, player, stack.Position))
            {
                enemies.Add(stack);
            }
        }

        List<WorldRuin> unexploredRuins = [];

        foreach (WorldFortification fortification in state.Fortifications.Values)
        {
            if (fortification is WorldRuin ruin &&
                ruin.LooterId is null &&
                !player.SpiedRuins.Contains(ruin.Id) &&
                ruin.Footprint.EnumerateTiles().Any(tile => Sees(state, player, tile)))
            {
                unexploredRuins.Add(ruin);
            }

            if (fortification is WorldRuin visibleRuin &&
                visibleRuin.Footprint.EnumerateTiles().Any(tile => Sees(state, player, tile)))
            {
                mapObjects.Add(new ExternalMapObject(
                    visibleRuin.Id.Value,
                    "ruin",
                    texts.GetScenarioText(visibleRuin.NameTextId),
                    false,
                    visibleRuin.Footprint.TopLeft.X,
                    visibleRuin.Footprint.TopLeft.Y,
                    visibleRuin.Entrance.X,
                    visibleRuin.Entrance.Y));
            }
        }

        foreach (WorldSite site in state.Sites.Values)
        {
            if (site.Footprint.EnumerateTiles().Any(tile => Sees(state, player, tile)))
            {
                mapObjects.Add(new ExternalMapObject(
                    site.Id.Value,
                    SiteKind(site),
                    texts.GetScenarioText(site.TitleTextId),
                    false,
                    site.Footprint.TopLeft.X,
                    site.Footprint.TopLeft.Y,
                    site.Entrance.X,
                    site.Entrance.Y));
            }
        }

        foreach (WorldBag bag in state.Bags.Values)
        {
            if (Sees(state, player, bag.Position))
            {
                mapObjects.Add(new ExternalMapObject(
                    bag.Id.Value,
                    "bag",
                    bag.Inventory.Items.IsEmpty ? "Empty Bag" : "Bag",
                    false,
                    bag.Position.X,
                    bag.Position.Y,
                    bag.Position.X,
                    bag.Position.Y));
            }
        }

        foreach (WorldStack stack in state.Stacks.Values)
        {
            bool own = stack.OwnerId == playerId;
            if (!own && (stack.Concealed || !Sees(state, player, stack.Position)))
            {
                continue;
            }

            stacks.Add(DescribeStack(stack, own, context));

            if (!own || modal)
            {
                continue;
            }

            if (stack.MovementPoints > 0)
            {
                ICommandResult<WorldCommandError, WorldEvent, WorldGetMoveInfoCommand.Result> moves =
                    new WorldGetMoveInfoCommand(stack.Id, AvoidBattles: false).Execute(state, context);

                if (!moves.Failed)
                {
                    foreach (WorldPosition position in moves.Data.ReachablePositions)
                    {
                        if (enemies.Any(enemy => enemy.Position == position) ||
                            unexploredRuins.Any(ruin => ruin.Entrance == position))
                        {
                            continue;
                        }

                        commands.Add((new WorldMoveStackCommand(stack.Id, position, AvoidBattles: false), new ExternalCommand.MoveStack(stack.Id.Value, position.X, position.Y)));
                    }
                }
            }

            foreach (WorldStack enemy in enemies)
            {
                ICommandResult<WorldCommandError, WorldEvent, WorldGetPathCommand.Result> path =
                    new WorldGetPathCommand(stack.Id, enemy.Position, AvoidBattles: false).Execute(state, context);

                if (path.Failed ||
                    path.Data is not { Encounter: WorldPathEncounter.Battle battle } ||
                    battle.TargetPosition != enemy.Position)
                {
                    continue;
                }

                WorldMoveStackCommand attack = new(stack.Id, enemy.Position, AvoidBattles: false);

                if (!attack.Execute(state, context).Failed)
                {
                    commands.Add((attack, new ExternalCommand.AttackStack(stack.Id.Value, enemy.Id.Value)));
                }
            }

            foreach (WorldRuin ruin in unexploredRuins)
            {
                if (state.Stacks.Values.Any(other => other.Position == ruin.Entrance))
                {
                    continue;
                }

                ICommandResult<WorldCommandError, WorldEvent, WorldGetPathCommand.Result> path =
                    new WorldGetPathCommand(stack.Id, ruin.Entrance, AvoidBattles: false).Execute(state, context);

                if (path.Failed ||
                    path.Data is not { Encounter: WorldPathEncounter.Battle battle } ||
                    battle.TargetPosition != ruin.Entrance)
                {
                    continue;
                }

                WorldMoveStackCommand attack = new(stack.Id, ruin.Entrance, AvoidBattles: false);

                if (!attack.Execute(state, context).Failed)
                {
                    commands.Add((attack, new ExternalCommand.AttackRuin(stack.Id.Value, ruin.Id.Value)));
                }
            }

            foreach (WorldBag bag in state.Bags.Values)
            {
                if (!Sees(state, player, bag.Position))
                {
                    continue;
                }

                WorldPickUpBagCommand pickUp = new(stack.Id, bag.Id);

                if (pickUp.Execute(state, context).Failed)
                {
                    continue;
                }

                commands.Add((pickUp, new ExternalCommand.PickUpBag(
                    stack.Id.Value,
                    bag.Id.Value,
                    bag.Position.X,
                    bag.Position.Y)));
            }

            foreach (WorldSite site in state.Sites.Values)
            {
                if (site.IsEntranceAt(stack.Position) ||
                    !site.Footprint.EnumerateTiles().Any(tile => Sees(state, player, tile)))
                {
                    continue;
                }

                ICommandResult<WorldCommandError, WorldEvent, WorldGetPathCommand.Result> sitePath =
                    new WorldGetPathCommand(stack.Id, site.Entrance, AvoidBattles: false).Execute(state, context);

                if (sitePath.Failed ||
                    sitePath.Data is not { Path.Cost: int movementCost, Encounter: WorldPathEncounter.Site encounter } ||
                    encounter.SiteId != site.Id)
                {
                    continue;
                }

                WorldMoveStackCommand visit = new(stack.Id, site.Entrance, AvoidBattles: false);

                if (visit.Execute(state, context).Failed)
                {
                    continue;
                }

                string siteTitle = texts.GetScenarioText(site.TitleTextId);
                commands.Add((visit, new ExternalCommand.VisitSite(
                    stack.Id.Value,
                    site.Id.Value,
                    $"{siteTitle} [{movementCost} MP]",
                    site.Entrance.X,
                    site.Entrance.Y)));
            }

            WorldCommandResult exit = new WorldExitStackCommand(stack.Id).Execute(state, context);

            if (!exit.Failed)
            {
                commands.Add((new WorldExitStackCommand(stack.Id), new ExternalCommand.ExitStack(stack.Id.Value)));
            }

            WorldUnitGroup squad = new WorldUnitGroup.Stack(stack.Id);
            OfferUnitActions(state, context, squad, "stack", stack.Id.Value, commands);
            OfferPlacement(state, context, texts, squad, "stack", stack.Id.Value, stack.Units, commands);
            OfferTransfersFromStack(state, context, texts, stack, commands);
            OfferMercenaries(state, context, texts, stack, commands);
            OfferRods(state, context, stack, commands);

            if (offerOpenLeaderUpgrade && stack.PendingLeaderUpgrades > 0)
            {
                commands.Add((new OpenLeaderUpgradeCommand(stack.Id), new ExternalCommand.OpenLeaderUpgrade(stack.Id.Value)));
            }
        }

        if (!modal)
        {
            foreach (WorldPlayerBuildingDefinitionId buildingId in player.Buildings.Available)
            {
                WorldConstructBuildingCommand command = new(playerId, buildingId);

                if (command.Execute(state, context).Failed)
                {
                    continue;
                }

                WorldPlayerBuildingDefinition building = context.Definitions.GetPlayerBuilding(buildingId);
                commands.Add((command, new ExternalCommand.Build(
                    buildingId.Value,
                    texts.GetGlobalText(building.NameTextId).Text,
                    WorldResourceFormatter.Format(building.Cost))));
            }

            OfferSpells(state, context, texts, playerId, player, commands);
        }

        ExternalLeaderUpgrade? leaderUpgrade = null;

        if (leaderUpgradeStackId is { } upgradeStackId)
        {
            leaderUpgrade = OfferLeaderUpgrade(state, context, texts, playerId, upgradeStackId, commands);
        }

        if (hotseatTurn is not null)
        {
            commands.Add((new ExternalHotseatTurnCommand(), new ExternalCommand.ContinueHotseatTurn()));
        }

        (string? Objective, string Title, string Briefing, List<ExternalJournalEntry> Entries) journal =
            DescribeJournal(state, context, texts, player);

        ExternalAct act = new(
            Phase: "world",
            PlayerId: playerId.Value,
            Turn: state.TurnInfo.TurnNumber,
            Gold: player.Resources.Gold,
            DeathMana: player.Resources.DeathMana,
            RuneMana: player.Resources.RuneMana,
            LifeMana: player.Resources.LifeMana,
            InfernalMana: player.Resources.InfernalMana,
            GroveMana: player.Resources.GroveMana,
            BattleUnit: null,
            Stacks: stacks,
            Cities: cities,
            Buildings: DescribeBuildings(player, context, texts),
            Ruins: [.. unexploredRuins.Select(ruin => new ExternalRuin(
                ruin.Id.Value,
                texts.GetScenarioText(ruin.NameTextId),
                ruin.Entrance.X,
                ruin.Entrance.Y))],
            Map: map,
            Objects: mapObjects,
            LeaderUpgrade: leaderUpgrade,
            HotseatTurn: hotseatTurn,
            Reward: null,
            Dialog: null,
            Income: null,
            BattleUnits: [],
            Commands: commands.Select(offer => offer.Description).ToArray(),
            Objective: journal.Objective,
            JournalTitle: journal.Title,
            JournalBriefing: journal.Briefing,
            Journal: journal.Entries,
            Goals: DescribeGoals(state, context, texts, player));

        return new(act, commands.Select(offer => offer.Command).ToArray());
    }

    public static PreparedAct<IBattleCommand<Empty>> PrepareBattle(
        WorldState world,
        BattleState battle,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayerId playerId)
    {
        int currentUnit = battle.CurrentUnitId.Value;
        List<(IBattleCommand<Empty> Command, ExternalCommand Description)> commands = [];
        List<ExternalBattleUnit> units = [];

        foreach ((BattleUnit unit, GridPosition position) in battle.AttackerGrid.GetUnits())
        {
            OfferUnit(world, battle, context, texts, playerId, currentUnit, unit, position, commands, units);
        }

        foreach ((BattleUnit unit, GridPosition position) in battle.DefenderGrid.GetUnits())
        {
            OfferUnit(world, battle, context, texts, playerId, currentUnit, unit, position, commands, units);
        }

        foreach (GridPosition position in GridPosition.All)
        {
            OfferTile(battle, context, currentUnit, BattleSide.Attacker, position, commands);
            OfferTile(battle, context, currentUnit, BattleSide.Defender, position, commands);
        }

        Offer(battle, context, new BattleDefendCommand(battle.CurrentUnitId), new ExternalCommand.Defend(currentUnit), commands);
        Offer(battle, context, new BattleWaitCommand(battle.CurrentUnitId), new ExternalCommand.Wait(currentUnit), commands);
        Offer(battle, context, new BattleSkipCommand(battle.CurrentUnitId), new ExternalCommand.Skip(currentUnit), commands);
        Offer(battle, context, new BattleRetreatCommand(battle.CurrentUnitId), new ExternalCommand.Retreat(currentUnit), commands);

        if (commands.Count == 0)
        {
            throw new ExternalPlayerException("The external AI has no legal battle command.");
        }

        WorldPlayer player = world.Players[playerId];
        ExternalAct act = new(
            Phase: "battle",
            PlayerId: playerId.Value,
            Turn: battle.RoundNumber,
            Gold: player.Resources.Gold,
            DeathMana: player.Resources.DeathMana,
            RuneMana: player.Resources.RuneMana,
            LifeMana: player.Resources.LifeMana,
            InfernalMana: player.Resources.InfernalMana,
            GroveMana: player.Resources.GroveMana,
            BattleUnit: currentUnit,
            Stacks: [],
            Cities: [],
            Buildings: [],
            Ruins: [],
            Map: null,
            Objects: [],
            LeaderUpgrade: null,
            HotseatTurn: null,
            Reward: null,
            Dialog: null,
            Income: null,
            BattleUnits: units,
            Commands: commands.Select(offer => offer.Description).ToArray());

        return new(act, commands.Select(offer => offer.Command).ToArray());
    }

    public static PreparedAct<ExternalCommand> PrepareBattleResult(
        WorldState world,
        BattleState battle,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayerId playerId)
    {
        List<ExternalBattleUnit> units = DescribeBattleUnits(world, battle, context, texts, playerId);
        ExternalCommand confirm = new ExternalCommand.Confirm();
        WorldPlayer player = world.Players[playerId];
        ExternalAct act = new(
            Phase: "battle",
            PlayerId: playerId.Value,
            Turn: battle.RoundNumber,
            Gold: player.Resources.Gold,
            DeathMana: player.Resources.DeathMana,
            RuneMana: player.Resources.RuneMana,
            LifeMana: player.Resources.LifeMana,
            InfernalMana: player.Resources.InfernalMana,
            GroveMana: player.Resources.GroveMana,
            BattleUnit: null,
            Stacks: [],
            Cities: [],
            Buildings: [],
            Ruins: [],
            Map: null,
            Objects: [],
            LeaderUpgrade: null,
            HotseatTurn: null,
            Reward: null,
            Dialog: null,
            Income: null,
            BattleUnits: units,
            Commands: [confirm]);

        return new(act, act.Commands);
    }

    public static PreparedAct<ExternalCommand> PrepareConfirm(
        WorldState world,
        WorldPlayerId playerId,
        string? reward = null,
        ExternalDialog? dialog = null,
        ExternalTurnIncome? income = null)
    {
        ExternalCommand confirm = new ExternalCommand.Confirm();
        WorldPlayer player = world.Players[playerId];
        ExternalAct act = new(
            Phase: "world",
            PlayerId: playerId.Value,
            Turn: world.TurnInfo.TurnNumber,
            Gold: player.Resources.Gold,
            DeathMana: player.Resources.DeathMana,
            RuneMana: player.Resources.RuneMana,
            LifeMana: player.Resources.LifeMana,
            InfernalMana: player.Resources.InfernalMana,
            GroveMana: player.Resources.GroveMana,
            BattleUnit: null,
            Stacks: [],
            Cities: [],
            Buildings: [],
            Ruins: [],
            Map: null,
            Objects: [],
            LeaderUpgrade: null,
            HotseatTurn: null,
            Reward: reward,
            Dialog: dialog,
            Income: income,
            BattleUnits: [],
            Commands: [confirm]);

        return new(act, act.Commands);
    }

    public static string DescribeBattleResult(
        WorldState world,
        BattleState battle,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayerId playerId,
        string title,
        string detail)
    {
        List<string> lines = [];

        if (title.Length > 0)
        {
            lines.Add(title);
        }

        if (detail.Length > 0)
        {
            lines.Add(detail);
        }

        foreach (ExternalBattleUnit unit in DescribeBattleUnits(world, battle, context, texts, playerId))
        {
            lines.Add(FormatUnitLine(unit));
        }

        string text = string.Join('\n', lines);

        return text.Length <= 2000 ? text : text[..2000];
    }

    public static WorldPlayerId? OwnerOf(WorldState world, BattleState battle, BattleUnit unit)
    {
        return OwnerOf(world, battle, unit, depth: 0);
    }

    private static void OfferUnit(
        WorldState world,
        BattleState battle,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayerId playerId,
        int currentUnit,
        BattleUnit unit,
        GridPosition position,
        List<(IBattleCommand<Empty> Command, ExternalCommand Description)> commands,
        List<ExternalBattleUnit> units)
    {
        units.Add(DescribeUnit(world, battle, context, texts, playerId, unit, position));
        BattleAttackUnitTarget target = new(unit.Id);
        Offer(
            battle,
            context,
            new BattleAttackCommand(battle.CurrentUnitId, target),
            new ExternalCommand.AttackUnit(currentUnit, unit.Id.Value),
            commands);
    }

    private static void OfferTile(
        BattleState battle,
        IEngineContext context,
        int currentUnit,
        BattleSide side,
        GridPosition position,
        List<(IBattleCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        Offer(
            battle,
            context,
            new BattleAttackCommand(battle.CurrentUnitId, new BattleAttackTileTarget(side, position)),
            new ExternalCommand.AttackTile(currentUnit, SideName(side), position.Line, position.Flank),
            commands);
    }

    private static void Offer(
        BattleState battle,
        IEngineContext context,
        IBattleCommand<Empty> command,
        ExternalCommand describedCommand,
        List<(IBattleCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        BattleCommandResult result = command.Execute(battle, context);

        if (!result.Failed)
        {
            commands.Add((command, describedCommand));
        }
    }

    private static List<ExternalBattleUnit> DescribeBattleUnits(
        WorldState world,
        BattleState battle,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayerId playerId)
    {
        List<ExternalBattleUnit> units = [];

        foreach ((BattleUnit unit, GridPosition position) in battle.AttackerGrid.GetUnits())
        {
            units.Add(DescribeUnit(world, battle, context, texts, playerId, unit, position));
        }

        foreach ((BattleUnit unit, GridPosition position) in battle.DefenderGrid.GetUnits())
        {
            units.Add(DescribeUnit(world, battle, context, texts, playerId, unit, position));
        }

        return units;
    }

    private static ExternalBattleUnit DescribeUnit(
        WorldState world,
        BattleState battle,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayerId playerId,
        BattleUnit unit,
        GridPosition position)
    {
        return new ExternalBattleUnit(
            unit.Id.Value,
            SideName(unit.Side),
            OwnerOf(world, battle, unit) == playerId,
            position.Line,
            position.Flank,
            unit.Hitpoints,
            context.UnitStats.GetBattleUnitStats(battle, unit.Id).MaxHitpoints,
            unit.Level,
            unit.DefinitionId.Value,
            DescribeAttacks(context, battle, unit.Id, texts));
    }

    private static string FormatUnitLine(ExternalBattleUnit unit)
    {
        string who = unit.Own ? "you" : "enemy";

        return $"{who} #{unit.Id} {unit.Side} hp {unit.Hp}/{unit.MaxHp}  {unit.Attack}";
    }

    private static string DescribeAttacks(
        IEngineContext context,
        BattleState battle,
        BattleUnitId unitId,
        IGameTextProvider texts)
    {
        UnitAttacks attacks = context.UnitStats.GetBattleUnitAttacks(battle, unitId);
        List<string> parts = [];
        AddAttack(parts, context, battle, unitId, attacks.Attack, texts);

        if (attacks.SecondaryAttack is { } secondary)
        {
            AddAttack(parts, context, battle, unitId, secondary, texts);
        }

        return string.Join("; ", parts);
    }

    private static void AddAttack(
        List<string> parts,
        IEngineContext context,
        BattleState battle,
        BattleUnitId unitId,
        UnitAttackDefinition attack,
        IGameTextProvider texts)
    {
        parts.Add(DescribeAttack(context, battle, unitId, attack, texts));

        if (attack.AlternativeAttackId is { } alternativeId)
        {
            UnitAttackDefinition alternative = context.Definitions.GetAttack(alternativeId);
            parts.Add(Tr("or {0}", DescribeAttack(context, battle, unitId, alternative, texts)));
        }
    }

    private static string DescribeAttack(
        IEngineContext context,
        BattleState battle,
        BattleUnitId unitId,
        UnitAttackDefinition attack,
        IGameTextProvider texts)
    {
        UnitAttackStats stats = context.UnitStats.GetBattleAttackStats(battle, unitId, attack);
        string type = UnitAttackFormatter.FormatType(attack.Type);
        string reach = DescribeReach(stats.Reach, texts);

        return Tr("{0}: {1}", type, reach);
    }

    private static string DescribeReach(UnitAttackReach reach, IGameTextProvider texts)
    {
        string targets = UnitAttackFormatter.FormatTargets(reach, texts).Text;
        string? name = UnitAttackFormatter.FormatReachName(reach, texts);

        return Tr("{0} {1}", name ?? FallbackReach(reach), targets);
    }

    private static string FallbackReach(UnitAttackReach reach)
    {
        return reach.Area switch
        {
            UnitAttackArea.All => Tr("All units"),
            UnitAttackArea.AllReachable => Tr("Every reachable unit"),
            UnitAttackArea.NearestLineOrAll => Tr("Nearest line, or all"),
            _ => FallbackRange(reach.Range)
        };
    }

    private static string FallbackRange(UnitAttackRange range)
    {
        return range switch
        {
            UnitAttackRange.Any => Tr("Any cell"),
            UnitAttackRange.Adjacent => Tr("One adjacent cell"),
            UnitAttackRange.Uncovered => Tr("An uncovered cell"),
            UnitAttackRange.AdjacentUncovered => Tr("One uncovered adjacent cell"),
            UnitAttackRange.AdjacentFromAnyLine => Tr("An adjacent cell from any line"),
            UnitAttackRange.NearFlank => Tr("A near flank"),
            UnitAttackRange.AnyFromFrontLine => Tr("Any cell from the front line"),
            UnitAttackRange.NearestLineOrAny => Tr("The nearest line, or any cell"),
            UnitAttackRange.AdjacentAndUncovered => Tr("Adjacent and uncovered cells"),
            UnitAttackRange.AdjacentPastSlowerLine => Tr("An adjacent cell past a slower line"),
            UnitAttackRange.AdjacentAndBehind => Tr("An adjacent cell and the one behind"),
            UnitAttackRange.None => Tr("No cell")
        };
    }

    private static ExternalLeaderUpgrade? OfferLeaderUpgrade(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayerId playerId,
        WorldStackId stackId,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        if (!state.Stacks.TryGetValue(stackId, out WorldStack? stack) || stack.OwnerId != playerId)
        {
            return null;
        }

        (WorldUnit leader, GridPosition _, UnitDefinition _) = stack.GetLeader(context.Definitions);
        string leaderName = UnitNameResolver.Resolve(leader, context.Definitions, texts);
        List<ExternalLeaderUpgradeOption> options = [];
        ICommandResult<WorldCommandError, WorldEvent, WorldGetLeaderUpgradeInfoCommand.Result> info =
            new WorldGetLeaderUpgradeInfoCommand(stackId).Execute(state, context);

        if (!info.Failed)
        {
            LeaderUpgradeDefinition? recommended = info.Data.Upgrades
                .Where(upgrade => upgrade.IsPreferred)
                .Select(upgrade => upgrade.Definition)
                .FirstOrDefault(definition =>
                    context.Definitions.GetUnitModifier(definition.ModifierId).Effects.Leadership.Flat > 0);

            foreach (WorldGetLeaderUpgradeInfoCommand.Upgrade upgrade in
                     info.Data.Upgrades.OrderByDescending(upgrade => upgrade.Definition == recommended))
            {
                LeaderUpgradeDefinition definition = upgrade.Definition;
                string name = texts.GetGlobalText(definition.NameTextId).Text;
                string description = texts.GetGlobalText(definition.DescriptionTextId).Text;
                bool isRecommended = definition == recommended;
                options.Add(new ExternalLeaderUpgradeOption(
                    definition.ModifierId.Value,
                    name,
                    description,
                    isRecommended,
                    upgrade.Error is null,
                    upgrade.Error?.ToString() ?? ""));

                if (upgrade.Error is null)
                {
                    commands.Add((new WorldSelectLeaderUpgradeCommand(stackId, definition.ModifierId), new ExternalCommand.LearnLeaderUpgrade(
                        stackId.Value,
                        definition.ModifierId.Value,
                        name)));
                }
            }
        }

        WorldPostponeLeaderUpgradeCommand postpone = new(stackId);

        if (!postpone.Execute(state, context).Failed)
        {
            commands.Add((postpone, new ExternalCommand.PostponeLeaderUpgrade(stackId.Value)));
        }

        return new ExternalLeaderUpgrade(
            stackId.Value,
            leaderName,
            leader.Level,
            stack.PendingLeaderUpgrades,
            options);
    }

    private static ExternalStack DescribeStack(WorldStack stack, bool own, IEngineContext context)
    {
        return new ExternalStack(
            stack.Id.Value,
            stack.OwnerId.Value,
            stack.Position.X,
            stack.Position.Y,
            own ? stack.MovementPoints : 0,
            own,
            DescribeUnits(stack.Units, context, own));
    }

    private static List<ExternalUnit> DescribeUnits(UnitGrid<WorldUnit> units, IEngineContext context, bool own)
    {
        List<ExternalUnit> result = [];

        foreach ((WorldUnit unit, GridPosition position) in units.GetUnits())
        {
            result.Add(new ExternalUnit(
                unit.Id.Value,
                unit.DefinitionId.Value,
                unit.Hitpoints,
                context.UnitStats.GetWorldUnitStats(unit).MaxHitpoints,
                unit.Level,
                own ? position.Line : null,
                own ? position.Flank : null));
        }

        return result;
    }

    private static (string? Objective, string Title, string Briefing, List<ExternalJournalEntry> Entries) DescribeJournal(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayer player)
    {
        ScenarioInfoTexts info = context.Scenario.Definition.InfoTexts;
        ScenarioTextFormatter formatter = new(texts.Names);
        string title = ClampUtf8(texts.GetScenarioText(info.Name), 16384);
        string briefing = info.Briefing is { } briefingId
            ? ClampUtf8(Plain(formatter.Format(ScenarioFormatter.FormatBriefing(texts.GetScenarioText(briefingId)))), 16384)
            : "";
        string? objective = null;

        if (state.ScenarioState.ObjectiveTextId is { } objectiveId)
        {
            string formatted = ScenarioFormatter.FormatObjective(texts.GetScenarioText(objectiveId));

            if (formatted.Length > 0)
            {
                objective = ClampUtf8(formatted, 16384);
            }
        }

        List<ExternalJournalEntry> entries = [];

        foreach (WorldScenarioMessage message in state.ScenarioState.Messages)
        {
            if (!message.Audience.Contains(player.Id))
            {
                continue;
            }

            ScenarioEventPopupMessage popup = ScenarioEventPopupMessage.Create(
                texts,
                context.Definitions,
                formatter,
                context.Scenario.Definition.Id,
                message);
            entries.Add(new ExternalJournalEntry(
                message.TurnNumber,
                popup.PortraitName,
                popup.Emote ?? "",
                ClampUtf8(Plain(popup.Spans), 16384)));
        }

        return (objective, title, briefing, entries);
    }

    private static string Plain(IEnumerable<ScenarioTextSpan> spans)
    {
        return string.Concat(spans.Select(span => span.Text));
    }

    private static List<ExternalMapGoal> DescribeGoals(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayer player)
    {
        WorldVisibility visibility = WorldVisibility.Create(state, player.Id, fogEnabled: true);
        WorldPlan plan = WorldPlan.For(state);
        List<ExternalMapGoal> goals = [];

        foreach (WorldObjective objective in plan.GetObjectives(context.Scenario, player.Id))
        {
            if (!WorldRenderComposer.IsObjectVisible(visibility, objective.Footprint))
            {
                continue;
            }

            WorldFootprint footprint = objective.Footprint;
            string kind = "zone";
            string id = "";
            string name = "";

            if (objective.StackId is { } stackId)
            {
                if (state.Stacks.TryGetValue(stackId, out WorldStack? stack) && Sees(state, player, stack.Position))
                {
                    kind = "stack";
                    id = stackId.Value;
                }
            }
            else if (state.Fortifications.Values.FirstOrDefault(candidate => candidate.Footprint == footprint) is
                     { } fortification &&
                     fortification.Footprint.EnumerateTiles().Any(tile => Sees(state, player, tile)))
            {
                kind = fortification switch
                {
                    WorldCapital => "capital",
                    WorldCity => "city",
                    WorldRuin => "ruin",
                    _ => "fortification"
                };
                id = fortification.Id.Value;
                name = texts.GetScenarioText(fortification.NameTextId);
            }
            else if (state.Sites.Values.FirstOrDefault(candidate => candidate.Footprint == footprint) is { } site &&
                     site.Footprint.EnumerateTiles().Any(tile => Sees(state, player, tile)))
            {
                kind = "site";
                id = site.Id.Value;
                name = texts.GetScenarioText(site.TitleTextId);
            }

            goals.Add(new ExternalMapGoal(
                kind,
                id,
                name,
                footprint.TopLeft.X,
                footprint.TopLeft.Y,
                footprint.Width,
                footprint.Height));
        }

        return goals;
    }

    private static void OfferLeaderHires(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayer player,
        WorldFortification fortification,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        if (fortification is not (WorldCity or WorldCapital))
        {
            return;
        }

        WorldRaceDefinition race;

        try
        {
            race = context.Definitions.GetRace(player.Race);
        }
        catch (KeyNotFoundException)
        {
            return;
        }

        IEngineContext probe = new ProbeContext(context);

        foreach (UnitDefinitionId leaderId in race.Leaders)
        {
            if (commands.Count >= ushort.MaxValue)
            {
                return;
            }

            UnitDefinition? definition = context.Definitions.TryGetUnit(leaderId);

            if (definition is null)
            {
                continue;
            }

            WorldPurchaseLeaderCommand command = new(fortification.Id, leaderId);

            if (command.Execute(state, probe).Failed)
            {
                continue;
            }

            string title = texts.GetGlobalText(definition.NameTextId).Text;
            string description = ClampUtf8(
                texts.GetGlobalText(definition.DescriptionTextId).Text.Replace('\r', ' ').Replace('\n', ' ').Trim(),
                1024);
            commands.Add((command, new ExternalCommand.HireLeader(
                fortification.Id.Value,
                leaderId.Value,
                title,
                description,
                WorldResourceFormatter.Format(definition.PurchaseCost))));
        }
    }

    private static void OfferCityUpgrade(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldFortification fortification,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        if (fortification is not WorldCity city || commands.Count >= ushort.MaxValue)
        {
            return;
        }

        ICommandResult<WorldCommandError, WorldEvent, WorldGetCityInfoCommand.Result> info =
            new WorldGetCityInfoCommand(city.Id).Execute(state, context);

        if (info.Failed || info.Data.Growth is not { Error: null } growth)
        {
            return;
        }

        WorldCityDefinition definition = context.Definitions.GetCity(city.DefinitionId);
        commands.Add((new WorldUpgradeCityCommand(city.Id), new ExternalCommand.UpgradeCity(
            city.Id.Value,
            texts.GetScenarioText(city.NameTextId),
            definition.Level + 1,
            WorldResourceFormatter.Format(growth.Cost))));
    }

    private static void OfferInventoryTransfers(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldFortification fortification,
        WorldStack stack,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        WorldUnitGroup fortificationGroup = new WorldUnitGroup.Fortification(fortification.Id);
        WorldUnitGroup stackGroup = new WorldUnitGroup.Stack(stack.Id);

        OfferInventoryTransfer(
            state,
            context,
            texts,
            fortificationGroup,
            "city",
            fortification.Id.Value,
            fortification.Inventory,
            stackGroup,
            "stack",
            stack.Id.Value,
            commands);
        OfferInventoryTransfer(
            state,
            context,
            texts,
            stackGroup,
            "stack",
            stack.Id.Value,
            stack.Inventory,
            fortificationGroup,
            "city",
            fortification.Id.Value,
            commands);
    }

    private static void OfferInventoryTransfer(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldUnitGroup source,
        string sourceKind,
        string sourceId,
        WorldInventory inventory,
        WorldUnitGroup target,
        string targetKind,
        string targetId,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        if (inventory.Items.IsEmpty || commands.Count >= ushort.MaxValue)
        {
            return;
        }

        WorldTransferInventoryCommand all = new(source, target);

        if (!all.Execute(state, context).Failed)
        {
            commands.Add((all, new ExternalCommand.TransferInventory(sourceKind, sourceId, targetKind, targetId)));
        }

        foreach (WorldItem item in inventory.Items)
        {
            if (commands.Count >= ushort.MaxValue)
            {
                return;
            }

            WorldTransferInventoryItemCommand command = new(source, target, item.Id);

            if (command.Execute(state, context).Failed)
            {
                continue;
            }

            string title = ItemFormatter.FormatName(context.Definitions, texts, item.DefinitionId, item.Charges);
            commands.Add((command, new ExternalCommand.TransferItem(
                item.Id.Value,
                title,
                sourceKind,
                sourceId,
                targetKind,
                targetId)));
        }
    }

    private static void OfferRods(
        WorldState state,
        IEngineContext context,
        WorldStack stack,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        (WorldUnit leader, _, _) = stack.GetLeader(context.Definitions);

        if (!context.UnitStats.GetWorldUnitAbilities(leader).HasFlag(LeaderAbility.Rod))
        {
            return;
        }

        ICommandResult<WorldCommandError, WorldEvent, WorldGetRodInfoCommand.Result> info =
            new WorldGetRodInfoCommand(stack.Id).Execute(state, context);

        if (info.Failed)
        {
            return;
        }

        string cost = WorldResourceFormatter.Format(info.Data.Cost);

        foreach (WorldPosition position in info.Data.PlantPositions)
        {
            if (commands.Count >= ushort.MaxValue)
            {
                return;
            }

            commands.Add((new WorldCreateRodCommand(stack.Id, position), new ExternalCommand.PlantRod(
                stack.Id.Value,
                position.X,
                position.Y,
                cost)));
        }

        foreach (WorldPosition position in info.Data.RemovePositions)
        {
            if (commands.Count >= ushort.MaxValue)
            {
                return;
            }

            commands.Add((new WorldRemoveRodCommand(stack.Id, position), new ExternalCommand.RemoveRod(
                stack.Id.Value,
                position.X,
                position.Y)));
        }
    }

    private static void OfferPlacement(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldUnitGroup group,
        string groupName,
        string groupId,
        UnitGrid<WorldUnit> units,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        foreach ((WorldUnit unit, GridPosition current) in units.GetUnits())
        {
            string title = UnitTitle(unit, context, texts);

            foreach (GridPosition position in GridPosition.All)
            {
                if (position == current || commands.Count >= ushort.MaxValue)
                {
                    continue;
                }

                WorldRepositionUnitCommand command = new(group, unit.Id, position);

                if (command.Execute(state, context).Failed)
                {
                    continue;
                }

                commands.Add((command, new ExternalCommand.SwapUnit(
                    unit.Id.Value,
                    title,
                    groupName,
                    groupId,
                    position.Line,
                    position.Flank)));
            }
        }
    }

    private static void OfferHires(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayer player,
        WorldFortification fortification,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        if (fortification is not (WorldCity or WorldCapital))
        {
            return;
        }

        ICommandResult<WorldCommandError, WorldEvent, WorldGetPlayerInfoCommand.Result> info =
            new WorldGetPlayerInfoCommand(player.Id).Execute(state, context);

        if (info.Failed)
        {
            return;
        }

        IEngineContext probe = new ProbeContext(context);

        foreach (UnitDefinitionId definitionId in info.Data.PurchasableUnitIds)
        {
            UnitDefinition definition = context.Definitions.GetUnit(definitionId);
            string title = texts.GetGlobalText(definition.NameTextId).Text;
            string cost = WorldResourceFormatter.Format(definition.PurchaseCost);

            foreach (GridPosition position in GridPosition.All)
            {
                if (commands.Count >= ushort.MaxValue)
                {
                    return;
                }

                WorldPurchaseUnitCommand command = new(fortification.Id, definitionId, position);

                if (command.Execute(state, probe).Failed)
                {
                    continue;
                }

                commands.Add((command, new ExternalCommand.HireUnit(
                    fortification.Id.Value,
                    definitionId.Value,
                    title,
                    cost,
                    position.Line,
                    position.Flank)));
            }
        }
    }

    private static void OfferTransfersFromStack(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldStack stack,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        WorldPlan plan = WorldPlan.For(state);
        WorldUnitGroup squad = new WorldUnitGroup.Stack(stack.Id);

        if (plan.GetFortificationAt(stack.Position) is WorldFortification fortification &&
            fortification is WorldCity or WorldCapital)
        {
            WorldUnitGroup garrison = new WorldUnitGroup.Fortification(fortification.Id);
            OfferTransfers(state, context, texts, squad, "stack", stack.Id.Value, garrison, "city", fortification.Id.Value, commands);
            OfferTransfers(state, context, texts, garrison, "city", fortification.Id.Value, squad, "stack", stack.Id.Value, commands);
        }

        foreach (WorldStack other in state.Stacks.Values)
        {
            if (other.Id == stack.Id || other.OwnerId != stack.OwnerId || !stack.Position.IsAdjacentTo(other.Position))
            {
                continue;
            }

            OfferTransfers(
                state,
                context,
                texts,
                squad,
                "stack",
                stack.Id.Value,
                new WorldUnitGroup.Stack(other.Id),
                "stack",
                other.Id.Value,
                commands);
        }
    }

    private static void OfferTransfers(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldUnitGroup source,
        string sourceName,
        string sourceId,
        WorldUnitGroup target,
        string targetName,
        string targetId,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        foreach ((WorldUnit unit, GridPosition _) in UnitsOf(state, source).GetUnits())
        {
            string title = UnitTitle(unit, context, texts);

            foreach (GridPosition position in GridPosition.All)
            {
                if (commands.Count >= ushort.MaxValue)
                {
                    return;
                }

                WorldTransferUnitCommand command = new(source, target, unit.Id, position);

                if (command.Execute(state, context).Failed)
                {
                    continue;
                }

                commands.Add((command, new ExternalCommand.TransferUnit(
                    unit.Id.Value,
                    title,
                    sourceName,
                    sourceId,
                    targetName,
                    targetId,
                    position.Line,
                    position.Flank)));
            }
        }
    }

    private static void OfferMercenaries(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldStack stack,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        IEngineContext probe = new ProbeContext(context);

        foreach (WorldSite site in state.Sites.Values)
        {
            if (site is not WorldMercenarySite || !site.IsEntranceAt(stack.Position))
            {
                continue;
            }

            ICommandResult<WorldCommandError, WorldEvent, WorldGetMercenaryInfoCommand.Result> info =
                new WorldGetMercenaryInfoCommand(stack.Id, site.Id).Execute(state, context);

            if (info.Failed)
            {
                continue;
            }

            string siteTitle = texts.GetScenarioText(site.TitleTextId);

            foreach (WorldGetMercenaryInfoCommand.Mercenary mercenary in info.Data.Mercenaries)
            {
                if (mercenary.Error is not null)
                {
                    continue;
                }

                UnitDefinition definition = context.Definitions.GetUnit(mercenary.DefinitionId);
                string title = texts.GetGlobalText(definition.NameTextId).Text;
                string cost = WorldResourceFormatter.Format(mercenary.Cost);

                foreach (GridPosition position in GridPosition.All)
                {
                    if (commands.Count >= ushort.MaxValue)
                    {
                        return;
                    }

                    WorldPurchaseMercenaryCommand command = new(
                        stack.Id,
                        site.Id,
                        mercenary.DefinitionId,
                        mercenary.Level,
                        position);

                    if (command.Execute(state, probe).Failed)
                    {
                        continue;
                    }

                    commands.Add((command, new ExternalCommand.HireMercenary(
                        stack.Id.Value,
                        site.Id.Value,
                        siteTitle,
                        mercenary.DefinitionId.Value,
                        title,
                        mercenary.Level,
                        cost,
                        position.Line,
                        position.Flank)));
                }
            }
        }
    }

    private static UnitGrid<WorldUnit> UnitsOf(WorldState state, WorldUnitGroup group)
    {
        return group switch
        {
            WorldUnitGroup.Stack stack => state.Stacks[stack.StackId].Units,
            WorldUnitGroup.Fortification fortification => state.Fortifications[fortification.FortificationId].Garrison,
            _ => throw new ExternalPlayerException("Unknown unit group.")
        };
    }

    private static string UnitTitle(WorldUnit unit, IEngineContext context, IGameTextProvider texts)
    {
        UnitDefinition definition = context.Definitions.GetUnit(unit.DefinitionId);
        return texts.GetGlobalText(definition.NameTextId).Text;
    }

    private sealed class ProbeContext(IEngineContext inner) : IEngineContext
    {
        public IRandomProvider Random { get; } = new SteadyRandom();
        public IGameDefinitionProvider Definitions => inner.Definitions;
        public IUnitStatsProvider UnitStats => inner.UnitStats;
        public IGameScenarioProvider Scenario => inner.Scenario;
        public GlobalVariables Globals => inner.Globals;
    }

    private sealed class SteadyRandom : IRandomProvider
    {
        public int Next() => 0;

        public int Next(int maxValue) => 0;

        public int Next(int minValue, int maxValue) => minValue;

        public double NextDouble() => 0;

        public void Shuffle<TItem>(TItem[] items)
        {
        }

        public void Shuffle<TItem>(Span<TItem> items)
        {
        }
    }

    private static void OfferUnitActions(
        WorldState state,
        IEngineContext context,
        WorldUnitGroup group,
        string groupName,
        string groupId,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        UnitGrid<WorldUnit> units = group switch
        {
            WorldUnitGroup.Stack stack => state.Stacks[stack.StackId].Units,
            WorldUnitGroup.Fortification fortification => state.Fortifications[fortification.FortificationId].Garrison,
            _ => throw new ExternalPlayerException("Unknown unit group.")
        };

        foreach ((WorldUnit unit, GridPosition _) in units.GetUnits())
        {
            WorldHealUnitCommand heal = new(group, unit.Id);

            if (!heal.Execute(state, context).Failed)
            {
                commands.Add((heal, new ExternalCommand.HealUnit(unit.Id.Value, groupName, groupId)));
            }

            WorldResurrectUnitCommand resurrect = new(group, unit.Id);

            if (!resurrect.Execute(state, context).Failed)
            {
                commands.Add((resurrect, new ExternalCommand.ResurrectUnit(unit.Id.Value, groupName, groupId)));
            }
        }
    }

    private static List<ExternalBuilding> DescribeBuildings(
        WorldPlayer player,
        IEngineContext context,
        IGameTextProvider texts)
    {
        List<ExternalBuilding> buildings = [];

        foreach (WorldPlayerBuildingDefinitionId buildingId in player.Buildings.Available
                     .Concat(player.Buildings.Acquired)
                     .Distinct()
                     .OrderBy(id => context.Definitions.GetPlayerBuilding(id).Category)
                     .ThenBy(id => context.Definitions.GetPlayerBuilding(id).Level)
                     .ThenBy(id => id.Value, StringComparer.Ordinal))
        {
            WorldPlayerBuildingDefinition building = context.Definitions.GetPlayerBuilding(buildingId);
            buildings.Add(new ExternalBuilding(
                buildingId.Value,
                texts.GetGlobalText(building.NameTextId).Text,
                WorldResourceFormatter.Format(building.Cost),
                player.Buildings.Acquired.Contains(buildingId)));
        }

        return buildings;
    }

    private static WorldPlayerId? OwnerOf(WorldState world, BattleState battle, BattleUnit unit, int depth)
    {
        if (depth > 8)
        {
            return null;
        }

        if (unit.WorldUnitId is WorldUnitId worldUnitId)
        {
            return FindWorldUnitOwner(world, worldUnitId);
        }

        if (unit.SummonerId is BattleUnitId summonerId && battle.TryGetUnit(summonerId) is BattleUnit summoner)
        {
            return OwnerOf(world, battle, summoner, depth + 1);
        }

        return null;
    }

    private static WorldPlayerId? FindWorldUnitOwner(WorldState world, WorldUnitId unitId)
    {
        foreach (WorldStack stack in world.Stacks.Values)
        {
            foreach ((WorldUnit unit, _) in stack.Units.GetUnits())
            {
                if (unit.Id == unitId)
                {
                    return stack.OwnerId;
                }
            }
        }

        foreach (WorldFortification fortification in world.Fortifications.Values)
        {
            foreach ((WorldUnit unit, _) in fortification.Garrison.GetUnits())
            {
                if (unit.Id != unitId)
                {
                    continue;
                }

                return fortification switch
                {
                    WorldCity city => city.OwnerId,
                    WorldCapital capital => capital.OwnerId,
                    _ => null
                };
            }
        }

        return null;
    }

    private static ExternalMap BuildMap(WorldState state, WorldPlayer player)
    {
        List<string> rows = [];

        for (int y = 0; y < state.Map.Height; y++)
        {
            char[] row = new char[state.Map.Width];

            for (int x = 0; x < state.Map.Width; x++)
            {
                WorldMapCell cell = state.Map.GetCellAt(new WorldPosition(x, y));
                int code = Sees(state, player, new WorldPosition(x, y))
                    ? (int)cell.Terrain + (int)cell.Feature * 8
                    : 31;
                row[x] = code < 10 ? (char)('0' + code) : (char)('A' + code - 10);
            }

            rows.Add(new string(row));
        }

        return new ExternalMap(state.Map.Width, state.Map.Height, rows);
    }

    private static string SiteKind(WorldSite site)
    {
        return site switch
        {
            WorldMerchantSite => "merchant",
            WorldMageSite => "mage",
            WorldMercenarySite => "mercenary",
            WorldTrainerSite => "trainer",
            WorldMarketSite => "market",
            _ => "site"
        };
    }

    private static void OfferSpells(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayerId playerId,
        WorldPlayer player,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        if (commands.Count >= ushort.MaxValue)
        {
            return;
        }

        ICommandResult<WorldCommandError, WorldEvent, WorldGetSpellbookInfoCommand.Result> spellbook =
            new WorldGetSpellbookInfoCommand(playerId).Execute(state, context);

        if (spellbook.Failed)
        {
            return;
        }

        foreach (WorldGetSpellbookInfoCommand.Research research in spellbook.Data.Available)
        {
            if (research.Error is not null || commands.Count >= ushort.MaxValue)
            {
                continue;
            }

            WorldResearchSpellCommand command = new(playerId, research.SpellId);

            if (command.Execute(state, context).Failed)
            {
                continue;
            }

            WorldSpellDefinition spell = context.Definitions.GetSpell(research.SpellId);
            commands.Add((command, new ExternalCommand.ResearchSpell(
                research.SpellId.Value,
                SpellLine(texts, spell.NameTextId),
                SpellLine(texts, spell.DescriptionTextId),
                WorldResourceFormatter.Format(research.Cost))));
        }

        foreach (WorldGetSpellbookInfoCommand.Cast cast in spellbook.Data.Acquired)
        {
            if (cast.Error is not null || commands.Count >= ushort.MaxValue)
            {
                continue;
            }

            WorldSpellDefinition spell = context.Definitions.GetSpell(cast.SpellId);
            string title = SpellLine(texts, spell.NameTextId);
            string description = SpellLine(texts, spell.DescriptionTextId);
            string cost = WorldResourceFormatter.Format(cast.Cost);

            if (spell.AreaRadius is null)
            {
                OfferCast(state, context, texts, player, spell, title, description, cost, target: null, commands);
                continue;
            }

            for (int y = 0; y < state.Map.Height && commands.Count < ushort.MaxValue; y++)
            {
                for (int x = 0; x < state.Map.Width && commands.Count < ushort.MaxValue; x++)
                {
                    WorldPosition position = new(x, y);

                    if (ShouldTryCast(state, player, spell, position))
                    {
                        OfferCast(state, context, texts, player, spell, title, description, cost, position, commands);
                    }
                }
            }
        }
    }

    private static void OfferCast(
        WorldState state,
        IEngineContext context,
        IGameTextProvider texts,
        WorldPlayer player,
        WorldSpellDefinition spell,
        string title,
        string description,
        string cost,
        WorldPosition? target,
        List<(IWorldCommand<Empty> Command, ExternalCommand Description)> commands)
    {
        if (commands.Count >= ushort.MaxValue)
        {
            return;
        }

        WorldSpellTarget? spellTarget = null;

        if (target is { } position)
        {
            spellTarget = new WorldSpellTarget(position, Radius: 0);
        }

        WorldCastSpellCommand command = new(spell.Id, spellTarget);

        if (command.Execute(state, context).Failed)
        {
            return;
        }

        string affects = "";

        if (target is { } hit)
        {
            affects = DescribeSpellAffects(state, texts, player, spell, hit);
        }

        commands.Add((command, new ExternalCommand.CastSpell(
            spell.Id.Value,
            title,
            description,
            cost,
            target?.X,
            target?.Y,
            affects)));
    }

    private static bool ShouldTryCast(WorldState state, WorldPlayer player, WorldSpellDefinition spell, WorldPosition position)
    {
        if (spell.AreaRadius is not int radius)
        {
            return false;
        }

        bool revealed = Sees(state, player, position);

        if (spell.Effect is WorldUnfogSpellEffect)
        {
            if (revealed)
            {
                return false;
            }
        }
        else if (!revealed)
        {
            return false;
        }

        return SpellAudience(spell) switch
        {
            SpellHit.Ground or SpellHit.Summon => true,
            SpellHit.Rod => RodsInArea(state, player, position, radius).Any(),
            SpellHit.Own or SpellHit.Hostile or SpellHit.Friendly =>
                !IsCityTile(state, position) &&
                StacksInArea(state, position, radius).Any(stack =>
                    StackMatches(state, player, spell, stack) && !IsCityTile(state, stack.Position)),
            _ => false
        };
    }

    private static string DescribeSpellAffects(
        WorldState state,
        IGameTextProvider texts,
        WorldPlayer player,
        WorldSpellDefinition spell,
        WorldPosition center)
    {
        int radius = spell.AreaRadius ?? 0;
        List<string> parts = [];

        switch (SpellAudience(spell))
        {
            case SpellHit.Summon:
                return "";
            case SpellHit.Rod:
                foreach (WorldRod rod in RodsInArea(state, player, center, radius))
                {
                    string side = rod.OwnerId == player.Id ? "own rod" : "enemy rod";
                    parts.Add($"{side} {rod.Id.Value}");
                }

                break;
            default:
                foreach (WorldPosition tile in SpellArea(state.Map, center, radius))
                {
                    WorldStack? stack = StackAt(state, tile);

                    if (stack is null || !IsVisibleStack(state, player, stack) || !StackMatches(state, player, spell, stack))
                    {
                        continue;
                    }

                    if (SpellAudience(spell) is not SpellHit.Ground && IsCityTile(state, tile))
                    {
                        continue;
                    }

                    parts.Add(StackLabel(state, player, stack));
                }

                if (SpellAudience(spell) is SpellHit.Ground)
                {
                    foreach (WorldFortification fortification in state.Fortifications.Values)
                    {
                        if (fortification is not (WorldCity or WorldCapital) ||
                            !fortification.Footprint.EnumerateTiles().Any(tile => Sees(state, player, tile)) ||
                            !fortification.Footprint.EnumerateTiles().Any(tile => InSpellArea(state.Map, center, radius, tile)))
                        {
                            continue;
                        }

                        parts.Add(FortificationLabel(texts, player, fortification));
                    }
                }

                break;
        }

        return ClampUtf8(string.Join(", ", parts), 1024);
    }

    private static bool StackMatches(WorldState state, WorldPlayer player, WorldSpellDefinition spell, WorldStack stack)
    {
        return SpellAudience(spell) switch
        {
            SpellHit.Ground => true,
            SpellHit.Own => stack.OwnerId == player.Id,
            SpellHit.Hostile => IsHostile(state, player.Id, stack.OwnerId),
            SpellHit.Friendly => !IsHostile(state, player.Id, stack.OwnerId),
            _ => false
        };
    }

    private static SpellHit SpellAudience(WorldSpellDefinition spell)
    {
        return spell.Effect switch
        {
            WorldAttackSpellEffect or WorldWeakenSpellEffect => SpellHit.Hostile,
            WorldHealSpellEffect or WorldRestoreMovementSpellEffect or WorldInvisibilitySpellEffect => SpellHit.Own,
            WorldBoostSpellEffect => SpellHit.Friendly,
            WorldRemoveRodSpellEffect => SpellHit.Rod,
            WorldSummonStackSpellEffect => SpellHit.Summon,
            _ => SpellHit.Ground
        };
    }

    private static bool IsHostile(WorldState state, WorldPlayerId playerId, WorldPlayerId otherId)
    {
        if (playerId == otherId)
        {
            return false;
        }

        WorldPlayer player = state.Players[playerId];
        WorldPlayer other = state.Players[otherId];
        WorldRelationId relationId = new(player.Race, other.Race);

        if (state.Relations.TryGetValue(relationId, out WorldRelation? relation))
        {
            return !relation.Alliance;
        }

        return true;
    }

    private static string StackLabel(WorldState state, WorldPlayer player, WorldStack stack)
    {
        if (stack.OwnerId == player.Id)
        {
            return $"own stack {stack.Id.Value}";
        }

        if (IsHostile(state, player.Id, stack.OwnerId))
        {
            return $"enemy stack {stack.Id.Value}";
        }

        return $"stack {stack.Id.Value}";
    }

    private static string FortificationLabel(IGameTextProvider texts, WorldPlayer player, WorldFortification fortification)
    {
        WorldPlayerId? owner = fortification switch
        {
            WorldCity city => city.OwnerId,
            WorldCapital capital => capital.OwnerId,
            _ => null
        };
        string kind = fortification is WorldCapital ? "capital" : "city";
        string side = owner == player.Id ? kind : $"enemy {kind}";
        string name = texts.GetScenarioText(fortification.NameTextId);

        if (name.Length == 0)
        {
            name = fortification.Id.Value;
        }

        return $"{side} {name}";
    }

    private static bool IsVisibleStack(WorldState state, WorldPlayer player, WorldStack stack)
    {
        if (stack.OwnerId == player.Id)
        {
            return true;
        }

        return !stack.Concealed && Sees(state, player, stack.Position);
    }

    private static bool IsCityTile(WorldState state, WorldPosition position)
    {
        foreach (WorldFortification fortification in state.Fortifications.Values)
        {
            if (fortification is WorldCity or WorldCapital && fortification.Footprint.Contains(position))
            {
                return true;
            }
        }

        return false;
    }

    private static WorldStack? StackAt(WorldState state, WorldPosition position)
    {
        foreach (WorldStack stack in state.Stacks.Values)
        {
            if (stack.Position == position)
            {
                return stack;
            }
        }

        return null;
    }

    private static IEnumerable<WorldStack> StacksInArea(WorldState state, WorldPosition center, int radius)
    {
        foreach (WorldStack stack in state.Stacks.Values)
        {
            if (InSpellArea(state.Map, center, radius, stack.Position))
            {
                yield return stack;
            }
        }
    }

    private static IEnumerable<WorldRod> RodsInArea(WorldState state, WorldPlayer player, WorldPosition center, int radius)
    {
        foreach (WorldRod rod in state.Rods.Values)
        {
            if (Sees(state, player, rod.Position) && InSpellArea(state.Map, center, radius, rod.Position))
            {
                yield return rod;
            }
        }
    }

    private static bool InSpellArea(WorldMap map, WorldPosition center, int radius, WorldPosition position)
    {
        return map.IsValidPosition(position) &&
               Math.Max(Math.Abs(position.X - center.X), Math.Abs(position.Y - center.Y)) <= radius;
    }

    private static IEnumerable<WorldPosition> SpellArea(WorldMap map, WorldPosition center, int radius)
    {
        int minY = Math.Max(0, center.Y - radius);
        int maxY = Math.Min(map.Height - 1, center.Y + radius);
        int minX = Math.Max(0, center.X - radius);
        int maxX = Math.Min(map.Width - 1, center.X + radius);

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                yield return new WorldPosition(x, y);
            }
        }
    }

    private static string SpellLine(IGameTextProvider texts, GlobalTextId id)
    {
        string text = texts.GetGlobalText(id).Text.Replace('\r', ' ').Replace('\n', ' ').Trim();

        return ClampUtf8(text, 1024);
    }

    private static string ClampUtf8(string value, int maxBytes)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);

        if (bytes.Length <= maxBytes)
        {
            return value;
        }

        int end = maxBytes;

        while (end > 0 && (bytes[end - 1] & 0b1100_0000) == 0b1000_0000)
        {
            end--;
        }

        if (end > 0 && (bytes[end - 1] & 0b1100_0000) == 0b1100_0000)
        {
            end--;
        }

        return Encoding.UTF8.GetString(bytes, 0, end);
    }

    private enum SpellHit
    {
        Ground,
        Own,
        Hostile,
        Friendly,
        Rod,
        Summon
    }

    private static bool Sees(WorldState state, WorldPlayer player, WorldPosition position)
    {
        return state.Map.IsValidPosition(position) && player.FogOfWar.Get(position.X, position.Y);
    }

    private static string SideName(BattleSide side)
    {
        return side == BattleSide.Attacker ? "attacker" : "defender";
    }
}
