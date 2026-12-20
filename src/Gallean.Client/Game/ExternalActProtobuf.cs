using Proto = Gallean.Client.Protocol;

namespace Gallean.Client;

internal static class ExternalActProtobuf
{
    public static Proto.Snapshot ToProtocol(ExternalAct value)
    {
        Proto.Snapshot result = new()
        {
            Version = ExternalActCodec.Version,
            Phase = value.Phase switch { "world" => Proto.Phase.World, "battle" => Proto.Phase.Battle, _ => throw new InvalidOperationException("Unknown phase.") },
            PlayerId = value.PlayerId,
            Turn = value.Turn,
            Gold = value.Gold,
            DeathMana = value.DeathMana,
            RuneMana = value.RuneMana,
            LifeMana = value.LifeMana,
            InfernalMana = value.InfernalMana,
            GroveMana = value.GroveMana,
            Journal = new Proto.JournalView { Title = value.JournalTitle, Briefing = value.JournalBriefing },
        };
        if (value.BattleUnit is { } battle_unit)
        {
            result.BattleUnit = battle_unit;
        }
        result.Stacks.AddRange(value.Stacks.Select(ToProtocol));
        result.Cities.AddRange(value.Cities.Select(ToProtocol));
        result.Buildings.AddRange(value.Buildings.Select(ToProtocol));
        result.Ruins.AddRange(value.Ruins.Select(ToProtocol));
        if (value.Map is { } map)
        {
            result.Map = ToProtocol(map);
        }
        result.Objects.AddRange(value.Objects.Select(ToProtocol));
        if (value.LeaderUpgrade is { } leader_upgrade)
        {
            result.LeaderUpgrade = ToProtocol(leader_upgrade);
        }
        if (value.HotseatTurn is { } hotseat_turn)
        {
            result.HotseatTurn = ToProtocol(hotseat_turn);
        }
        if (value.Reward is { } reward)
        {
            result.Reward = reward;
        }
        if (value.Dialog is { } dialog)
        {
            result.Dialog = ToProtocol(dialog);
        }
        if (value.Income is { } income)
        {
            result.Income = ToProtocol(income);
        }
        if (value.Objective is { } objective)
        {
            result.Objective = objective;
        }
        result.Journal.Entries.AddRange((value.Journal ?? []).Select(ToProtocol));
        result.Goals.AddRange((value.Goals ?? []).Select(ToProtocol));
        result.BattleUnits.AddRange(value.BattleUnits.Select(ToProtocol));
        result.Commands.AddRange(value.Commands.Select((command, index) => ToProtocol(command, (uint)index)));
        return result;
    }

    public static Proto.StackView ToProtocol(ExternalStack value)
    {
        Proto.StackView result = new()
        {
            Id = value.Id,
            Owner = value.Owner,
            X = value.X,
            Y = value.Y,
            Movement = value.Movement,
            Own = value.Own,
        };
        result.Units.AddRange(value.Units.Select(ToProtocol));
        return result;
    }

    public static Proto.UnitView ToProtocol(ExternalUnit value)
    {
        Proto.UnitView result = new()
        {
            Id = value.Id,
            Definition = value.Definition,
            Hp = value.Hp,
            MaxHp = value.MaxHp,
            Level = value.Level,
        };
        if (value.Line is { } line)
        {
            result.Line = checked((uint)line);
        }
        if (value.Flank is { } flank)
        {
            result.Flank = checked((uint)flank);
        }
        return result;
    }

    public static Proto.CityView ToProtocol(ExternalCity value)
    {
        Proto.CityView result = new()
        {
            Id = value.Id,
            Name = value.Name,
            Owner = value.Owner,
            X = value.X,
            Y = value.Y,
            EntranceX = value.EntranceX,
            EntranceY = value.EntranceY,
            Own = value.Own,
        };
        result.Units.AddRange(value.Units.Select(ToProtocol));
        return result;
    }

    public static Proto.BuildingView ToProtocol(ExternalBuilding value)
    {
        Proto.BuildingView result = new()
        {
            Id = value.Id,
            Name = value.Name,
            Cost = value.Cost,
            Acquired = value.Acquired,
        };

        return result;
    }

    public static Proto.JournalEntry ToProtocol(ExternalJournalEntry value)
    {
        Proto.JournalEntry result = new()
        {
            Turn = value.Turn,
            Speaker = value.Speaker,
            Emote = value.Emote,
            Text = value.Text,
        };

        return result;
    }

    public static Proto.MapGoalView ToProtocol(ExternalMapGoal value)
    {
        Proto.MapGoalView result = new()
        {
            Kind = value.Kind,
            Id = value.Id,
            Name = value.Name,
            X = value.X,
            Y = value.Y,
            Width = value.Width,
            Height = value.Height,
        };

        return result;
    }

    public static Proto.RuinView ToProtocol(ExternalRuin value)
    {
        Proto.RuinView result = new()
        {
            Id = value.Id,
            Name = value.Name,
            X = value.X,
            Y = value.Y,
        };

        return result;
    }

    public static Proto.MapView ToProtocol(ExternalMap value)
    {
        Proto.MapView result = new()
        {
            Width = value.Width,
            Height = value.Height,
        };
        result.Rows.AddRange(value.Rows);
        return result;
    }

    public static Proto.MapObjectView ToProtocol(ExternalMapObject value)
    {
        Proto.MapObjectView result = new()
        {
            Id = value.Id,
            Kind = value.Kind,
            Name = value.Name,
            Own = value.Own,
            X = value.X,
            Y = value.Y,
            EntranceX = value.EntranceX,
            EntranceY = value.EntranceY,
        };

        return result;
    }

    public static Proto.LeaderUpgradeView ToProtocol(ExternalLeaderUpgrade value)
    {
        Proto.LeaderUpgradeView result = new()
        {
            Stack = value.Stack,
            Leader = value.Leader,
            Level = value.Level,
            Pending = value.Pending,
        };
        result.Options.AddRange(value.Options.Select(ToProtocol));
        return result;
    }

    public static Proto.LeaderUpgradeOptionView ToProtocol(ExternalLeaderUpgradeOption value)
    {
        Proto.LeaderUpgradeOptionView result = new()
        {
            Upgrade = value.Upgrade,
            Name = value.Name,
            Description = value.Description,
            Recommended = value.Recommended,
            Available = value.Available,
            Error = value.Error,
        };

        return result;
    }

    public static Proto.HotseatTurnView ToProtocol(ExternalHotseatTurn value)
    {
        Proto.HotseatTurnView result = new()
        {
            PlayerId = value.PlayerId,
            LordName = value.LordName,
            RaceName = value.RaceName,
        };

        return result;
    }

    public static Proto.DialogView ToProtocol(ExternalDialog value)
    {
        Proto.DialogView result = new()
        {
            Speaker = value.Speaker,
            Text = value.Text,
        };

        return result;
    }

    public static Proto.TurnIncomeView ToProtocol(ExternalTurnIncome value)
    {
        Proto.TurnIncomeView result = new()
        {
            Turn = value.Turn,
            Gold = value.Gold,
            DeathMana = value.DeathMana,
            RuneMana = value.RuneMana,
            LifeMana = value.LifeMana,
            InfernalMana = value.InfernalMana,
            GroveMana = value.GroveMana,
        };

        return result;
    }

    public static Proto.BattleUnitView ToProtocol(ExternalBattleUnit value)
    {
        Proto.BattleUnitView result = new()
        {
            Id = value.Id,
            Side = ToSide(value.Side),
            Own = value.Own,
            Line = value.Line,
            Flank = value.Flank,
            Hp = value.Hp,
            MaxHp = value.MaxHp,
            Level = value.Level,
            Definition = value.Definition,
            Attack = value.Attack,
        };

        return result;
    }

    private static Proto.Side ToSide(string side) => side switch
    {
        "attacker" => Proto.Side.Attacker,
        "defender" => Proto.Side.Defender,
        _ => throw new InvalidOperationException("Unknown battle side."),
    };

    private static Proto.UnitGroup ToGroup(string kind, string id) => new()
    {
        Kind = kind switch
        {
            "stack" => Proto.UnitGroupKind.Stack,
            "city" => Proto.UnitGroupKind.City,
            _ => throw new InvalidOperationException("Unknown unit group."),
        },
        Id = id,
    };

    public static Proto.Command ToProtocol(ExternalCommand command, uint index)
    {
        Proto.Command result = command switch
        {
            ExternalCommand.EndTurn => new()
            {
                Kind = Proto.CommandKind.EndTurn,
            },
            ExternalCommand.QuickSave => new()
            {
                Kind = Proto.CommandKind.QuickSave,
            },
            ExternalCommand.QuickLoad => new()
            {
                Kind = Proto.CommandKind.QuickLoad,
            },
            ExternalCommand.MoveStack value => new()
            {
                Kind = Proto.CommandKind.MoveStack,
                MoveStack = new Proto.MoveStackCommand
                {
                    Stack = value.Stack,
                    X = value.X,
                    Y = value.Y,
                },
            },
            ExternalCommand.ExitStack value => new()
            {
                Kind = Proto.CommandKind.ExitStack,
                ExitStack = new Proto.ExitStackCommand
                {
                    Stack = value.Stack,
                },
            },
            ExternalCommand.HealUnit value => new()
            {
                Kind = Proto.CommandKind.HealUnit,
                HealUnit = new Proto.HealUnitCommand
                {
                    Unit = value.Unit,
                    Group = ToGroup(value.Group, value.GroupId),
                },
            },
            ExternalCommand.ResurrectUnit value => new()
            {
                Kind = Proto.CommandKind.ResurrectUnit,
                ResurrectUnit = new Proto.ResurrectUnitCommand
                {
                    Unit = value.Unit,
                    Group = ToGroup(value.Group, value.GroupId),
                },
            },
            ExternalCommand.Build value => new()
            {
                Kind = Proto.CommandKind.Build,
                Build = new Proto.BuildCommand
                {
                    Building = value.Building,
                    Title = value.Title,
                    Cost = value.Cost,
                },
            },
            ExternalCommand.AttackStack value => new()
            {
                Kind = Proto.CommandKind.AttackStack,
                AttackStack = new Proto.AttackStackCommand
                {
                    Stack = value.Stack,
                    Target = value.Target,
                },
            },
            ExternalCommand.AttackRuin value => new()
            {
                Kind = Proto.CommandKind.AttackRuin,
                AttackRuin = new Proto.AttackRuinCommand
                {
                    Stack = value.Stack,
                    Target = value.Target,
                },
            },
            ExternalCommand.LearnLeaderUpgrade value => new()
            {
                Kind = Proto.CommandKind.LearnLeaderUpgrade,
                LearnLeaderUpgrade = new Proto.LearnLeaderUpgradeCommand
                {
                    Stack = value.Stack,
                    Upgrade = value.Upgrade,
                    Title = value.Title,
                },
            },
            ExternalCommand.PostponeLeaderUpgrade value => new()
            {
                Kind = Proto.CommandKind.PostponeLeaderUpgrade,
                PostponeLeaderUpgrade = new Proto.PostponeLeaderUpgradeCommand
                {
                    Stack = value.Stack,
                },
            },
            ExternalCommand.OpenLeaderUpgrade value => new()
            {
                Kind = Proto.CommandKind.OpenLeaderUpgrade,
                OpenLeaderUpgrade = new Proto.OpenLeaderUpgradeCommand
                {
                    Stack = value.Stack,
                },
            },
            ExternalCommand.ContinueHotseatTurn => new()
            {
                Kind = Proto.CommandKind.ContinueHotseatTurn,
            },
            ExternalCommand.PickUpBag value => new()
            {
                Kind = Proto.CommandKind.PickUpBag,
                PickUpBag = new Proto.PickUpBagCommand
                {
                    Stack = value.Stack,
                    Bag = value.Bag,
                    X = value.X,
                    Y = value.Y,
                },
            },
            ExternalCommand.VisitSite value => new()
            {
                Kind = Proto.CommandKind.VisitSite,
                VisitSite = new Proto.VisitSiteCommand
                {
                    Stack = value.Stack,
                    Site = value.Site,
                    Title = value.Title,
                    X = value.X,
                    Y = value.Y,
                },
            },
            ExternalCommand.ResearchSpell value => new()
            {
                Kind = Proto.CommandKind.ResearchSpell,
                ResearchSpell = new Proto.ResearchSpellCommand
                {
                    Spell = value.Spell,
                    Title = value.Title,
                    Description = value.Description,
                    Cost = value.Cost,
                },
            },
            ExternalCommand.CastSpell value => new()
            {
                Kind = Proto.CommandKind.CastSpell,
                CastSpell = new Proto.CastSpellCommand
                {
                    Spell = value.Spell,
                    Title = value.Title,
                    Description = value.Description,
                    Cost = value.Cost,
                    Affects = value.Affects,
                },
            },
            ExternalCommand.HireUnit value => new()
            {
                Kind = Proto.CommandKind.HireUnit,
                HireUnit = new Proto.HireUnitCommand
                {
                    City = value.City,
                    Unit = value.Unit,
                    Title = value.Title,
                    Cost = value.Cost,
                    Line = checked((uint)value.Line),
                    Flank = checked((uint)value.Flank),
                },
            },
            ExternalCommand.SwapUnit value => new()
            {
                Kind = Proto.CommandKind.SwapUnit,
                SwapUnit = new Proto.SwapUnitCommand
                {
                    Unit = value.Unit,
                    Title = value.Title,
                    Group = ToGroup(value.Group, value.GroupId),
                    Line = checked((uint)value.Line),
                    Flank = checked((uint)value.Flank),
                },
            },
            ExternalCommand.TransferUnit value => new()
            {
                Kind = Proto.CommandKind.TransferUnit,
                TransferUnit = new Proto.TransferUnitCommand
                {
                    Unit = value.Unit,
                    Title = value.Title,
                    Source = ToGroup(value.Source, value.SourceId),
                    Target = ToGroup(value.Target, value.TargetId),
                    Line = checked((uint)value.Line),
                    Flank = checked((uint)value.Flank),
                },
            },
            ExternalCommand.HireMercenary value => new()
            {
                Kind = Proto.CommandKind.HireMercenary,
                HireMercenary = new Proto.HireMercenaryCommand
                {
                    Stack = value.Stack,
                    Site = value.Site,
                    SiteTitle = value.SiteTitle,
                    Unit = value.Unit,
                    Title = value.Title,
                    Level = value.Level,
                    Cost = value.Cost,
                    Line = checked((uint)value.Line),
                    Flank = checked((uint)value.Flank),
                },
            },
            ExternalCommand.HireLeader value => new()
            {
                Kind = Proto.CommandKind.HireLeader,
                HireLeader = new Proto.HireLeaderCommand
                {
                    City = value.City,
                    Leader = value.Leader,
                    Title = value.Title,
                    Description = value.Description,
                    Cost = value.Cost,
                },
            },
            ExternalCommand.UpgradeCity value => new()
            {
                Kind = Proto.CommandKind.UpgradeCity,
                UpgradeCity = new Proto.UpgradeCityCommand
                {
                    City = value.City,
                    Title = value.Title,
                    Level = value.Level,
                    Cost = value.Cost,
                },
            },
            ExternalCommand.PlantRod value => new()
            {
                Kind = Proto.CommandKind.PlantRod,
                PlantRod = new Proto.PlantRodCommand
                {
                    Stack = value.Stack,
                    X = value.X,
                    Y = value.Y,
                    Cost = value.Cost,
                },
            },
            ExternalCommand.RemoveRod value => new()
            {
                Kind = Proto.CommandKind.RemoveRod,
                RemoveRod = new Proto.RemoveRodCommand
                {
                    Stack = value.Stack,
                    X = value.X,
                    Y = value.Y,
                },
            },
            ExternalCommand.TransferItem value => new()
            {
                Kind = Proto.CommandKind.TransferItem,
                TransferItem = new Proto.TransferItemCommand
                {
                    Item = value.Item,
                    Title = value.Title,
                    Source = ToGroup(value.Source, value.SourceId),
                    Target = ToGroup(value.Target, value.TargetId),
                },
            },
            ExternalCommand.TransferInventory value => new()
            {
                Kind = Proto.CommandKind.TransferInventory,
                TransferInventory = new Proto.TransferInventoryCommand
                {
                    Source = ToGroup(value.Source, value.SourceId),
                    Target = ToGroup(value.Target, value.TargetId),
                },
            },
            ExternalCommand.Defend value => new()
            {
                Kind = Proto.CommandKind.Defend,
                Defend = new Proto.DefendCommand
                {
                    Unit = value.Unit,
                },
            },
            ExternalCommand.Wait value => new()
            {
                Kind = Proto.CommandKind.Wait,
                Wait = new Proto.WaitCommand
                {
                    Unit = value.Unit,
                },
            },
            ExternalCommand.Skip value => new()
            {
                Kind = Proto.CommandKind.Skip,
                Skip = new Proto.SkipCommand
                {
                    Unit = value.Unit,
                },
            },
            ExternalCommand.Retreat value => new()
            {
                Kind = Proto.CommandKind.Retreat,
                Retreat = new Proto.RetreatCommand
                {
                    Unit = value.Unit,
                },
            },
            ExternalCommand.AttackUnit value => new()
            {
                Kind = Proto.CommandKind.AttackUnit,
                AttackUnit = new Proto.AttackUnitCommand
                {
                    Attacker = value.Attacker,
                    Target = value.Target,
                },
            },
            ExternalCommand.AttackTile value => new()
            {
                Kind = Proto.CommandKind.AttackTile,
                AttackTile = new Proto.AttackTileCommand
                {
                    Attacker = value.Attacker,
                    Side = ToSide(value.Side),
                    Line = checked((uint)value.Line),
                    Flank = checked((uint)value.Flank),
                },
            },
            ExternalCommand.Confirm => new()
            {
                Kind = Proto.CommandKind.Confirm,
            },
            _ => throw new InvalidOperationException("Unknown external command."),
        };
        result.Index = index;
        if (command is ExternalCommand.CastSpell cast)
        {
            if (cast.X is { } x) result.CastSpell.X = x;
            if (cast.Y is { } y) result.CastSpell.Y = y;
        }
        return result;
    }
}
