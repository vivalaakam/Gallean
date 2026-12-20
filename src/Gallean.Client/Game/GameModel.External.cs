using Gallean.Configuration;
using Gallean.Common;
using Gallean.Engine;

namespace Gallean.Client;

internal sealed partial class GameModel
{
    private readonly ExternalPlayers externalPlayers = new();

    public SavedAgentKey[]? AgentKeys { get; set; }

    public bool CanObserveExternalTurn(GameSnapshot snapshot)
    {
        if (snapshot.BattleState is not { } battle)
        {
            return true;
        }

        return battle.Outcome is null && battle.TryGetUnit(battle.CurrentUnitId) is BattleUnit unit &&
               ExternalObservation.OwnerOf(snapshot.WorldState, battle, unit) == snapshot.ViewPlayerId;
    }

    public PreparedAct<IWorldCommand<Empty>> PrepareExternalWorldTurn(GameSnapshot snapshot)
    {
        return ExternalObservation.PrepareWorld(snapshot.WorldState, Session.EngineContext, Texts, snapshot.ViewPlayerId);
    }

    public PreparedAct<IWorldCommand<Empty>> PrepareExternalLeaderUpgradeTurn(GameSnapshot snapshot, WorldStackId stackId)
    {
        return ExternalObservation.PrepareLeaderUpgrade(snapshot.WorldState, Session.EngineContext, Texts, snapshot.ViewPlayerId, stackId);
    }

    public PreparedAct<IWorldCommand<Empty>> PrepareExternalHotseatTurn(GameSnapshot snapshot, WorldPlayerId playerId, string lordName, string raceName)
    {
        return ExternalObservation.PrepareHotseatTurn(
            snapshot.WorldState,
            Session.EngineContext,
            Texts,
            snapshot.ViewPlayerId,
            new ExternalHotseatTurn(playerId.Value, lordName, raceName));
    }

    public PreparedAct<IBattleCommand<Empty>> PrepareExternalBattleTurn(GameSnapshot snapshot)
    {
        return ExternalObservation.PrepareBattle(snapshot.WorldState, snapshot.BattleState!, Session.EngineContext, Texts, snapshot.ViewPlayerId);
    }

    public PreparedAct<ExternalCommand> PrepareExternalBattleResult(GameSnapshot snapshot)
    {
        return ExternalObservation.PrepareBattleResult(snapshot.WorldState, snapshot.BattleState!,
            Session.EngineContext, Texts, snapshot.ViewPlayerId);
    }

    public PreparedAct<ExternalCommand> PrepareExternalReward(GameSnapshot snapshot, string reward)
    {
        return ExternalObservation.PrepareConfirm(snapshot.WorldState, snapshot.ViewPlayerId, reward);
    }

    public PreparedAct<ExternalCommand> PrepareExternalDialog(GameSnapshot snapshot, ExternalDialog dialog)
    {
        return ExternalObservation.PrepareConfirm(snapshot.WorldState, snapshot.ViewPlayerId, dialog: dialog);
    }

    public PreparedAct<ExternalCommand> PrepareExternalIncome(GameSnapshot snapshot, ExternalTurnIncome income)
    {
        return ExternalObservation.PrepareConfirm(snapshot.WorldState, snapshot.ViewPlayerId, income: income);
    }

    public bool IsExternal(WorldPlayerId playerId)
    {
        return externalPlayers.IsAssigned(playerId);
    }

    public bool IsExternalBattleTurn(BattleState battle)
    {
        return externalPlayers.ControlsBattle(World.State, battle);
    }

    public void AssignExternal(WorldPlayerId playerId, Uri endpoint)
    {
        AssignExternal(playerId, new ExternalSeat((act, _) => ExternalPlayerClient.DecideAsync(endpoint, act)));
    }

    public void AssignExternal(WorldPlayerId playerId, ExternalSeat seat)
    {
        externalPlayers.Assign(playerId, seat);
        PublishSnapshot();
    }

    public void ReleaseExternal(WorldPlayerId playerId)
    {
        externalPlayers.Release(playerId);
        PublishSnapshot();
    }

    public void ReleaseExternalBattlePlayer(BattleState battle)
    {
        if (battle.TryGetUnit(battle.CurrentUnitId) is BattleUnit unit &&
            ExternalObservation.OwnerOf(World.State, battle, unit) is WorldPlayerId owner)
        {
            ReleaseExternal(owner);
        }
    }

    public async Task<bool> ExecuteExternalWorldActionAsync()
    {
        WorldPlayerId playerId = World.State.TurnInfo.CurrentPlayerId;

        if (!externalPlayers.TryGet(playerId, out ExternalSeat seat))
        {
            return false;
        }

        PreparedAct<IWorldCommand<Empty>> prepared = await RunAsync(() =>
            ExternalObservation.PrepareWorld(World.State, Session.EngineContext, Texts, playerId,
                offerOpenLeaderUpgrade: false));
        int index = await seat.Decide(prepared.Act, null);

        if (!externalPlayers.TryGet(playerId, out ExternalSeat current) || !ReferenceEquals(current, seat))
        {
            return false;
        }

        WorldCommandResult result = await World.DispatchCommandAsync(prepared.CommandAt(index));

        if (result.Failed)
        {
            throw new ExternalPlayerException($"The engine rejected the external command ({result.Error}).");
        }

        return true;
    }

    public async Task<IBattleCommand<Empty>?> ChooseExternalBattleCommandAsync(BattleState battle)
    {
        if (battle.TryGetUnit(battle.CurrentUnitId) is not BattleUnit unit ||
            ExternalObservation.OwnerOf(World.State, battle, unit) is not WorldPlayerId playerId ||
            !externalPlayers.TryGet(playerId, out ExternalSeat seat))
        {
            return null;
        }

        PreparedAct<IBattleCommand<Empty>> prepared = await RunAsync(() =>
            ExternalObservation.PrepareBattle(World.State, battle, Session.EngineContext, Texts, playerId));
        int index = await seat.Decide(prepared.Act, null);

        if (!externalPlayers.TryGet(playerId, out ExternalSeat current) || !ReferenceEquals(current, seat))
        {
            return null;
        }

        return prepared.CommandAt(index);
    }

    public async Task<bool> ChooseExternalLeaderUpgradeAsync(WorldStackId stackId)
    {
        WorldPlayerId playerId = Snapshot.ViewPlayerId;

        if (!externalPlayers.TryGet(playerId, out ExternalSeat seat))
        {
            return false;
        }

        PreparedAct<IWorldCommand<Empty>> prepared = await RunAsync(() =>
            ExternalObservation.PrepareLeaderUpgrade(World.State, Session.EngineContext, Texts, playerId, stackId));
        int index = await seat.Decide(prepared.Act, null);

        if (!externalPlayers.TryGet(playerId, out ExternalSeat current) || !ReferenceEquals(current, seat))
        {
            return false;
        }

        WorldCommandResult result = await World.DispatchCommandAsync(prepared.CommandAt(index));

        if (result.Failed)
        {
            throw new ExternalPlayerException($"The engine rejected the external command ({result.Error}).");
        }

        return true;
    }

    public async Task<bool> ConfirmExternalBattleOutcomeAsync(BattleState battle, WorldPlayerId playerId, string title, string detail)
    {
        if (!externalPlayers.TryGet(playerId, out ExternalSeat seat))
        {
            return false;
        }

        string report = await RunAsync(() =>
            ExternalObservation.DescribeBattleResult(World.State, battle, Session.EngineContext, Texts, playerId, title, detail));

        PreparedAct<ExternalCommand> prepared = await RunAsync(() =>
            ExternalObservation.PrepareBattleResult(World.State, battle, Session.EngineContext, Texts, playerId));
        int index = await seat.Decide(prepared.Act, report);

        if (!externalPlayers.TryGet(playerId, out ExternalSeat current) || !ReferenceEquals(current, seat))
        {
            return false;
        }

        prepared.CommandAt(index);

        return true;
    }

    public async Task<bool> ConfirmExternalDialogAsync(WorldPlayerId playerId, ExternalDialog dialog)
    {
        return await ConfirmExternalTurnIncomeCoreAsync(playerId, dialog, null);
    }

    public async Task<bool> ConfirmExternalIncomeAsync(WorldPlayerId playerId, ExternalTurnIncome income)
    {
        return await ConfirmExternalTurnIncomeCoreAsync(playerId, null, income);
    }

    private async Task<bool> ConfirmExternalTurnIncomeCoreAsync(
        WorldPlayerId playerId,
        ExternalDialog? dialog,
        ExternalTurnIncome? income)
    {
        if (!externalPlayers.TryGet(playerId, out ExternalSeat seat))
        {
            return false;
        }

        PreparedAct<ExternalCommand> prepared = await RunAsync(() =>
            ExternalObservation.PrepareConfirm(World.State, playerId, dialog: dialog, income: income));
        int index = await seat.Decide(prepared.Act, null);

        if (!externalPlayers.TryGet(playerId, out ExternalSeat current) || !ReferenceEquals(current, seat))
        {
            return false;
        }

        prepared.CommandAt(index);

        return true;
    }

    public async Task<bool> ConfirmExternalLootAsync(WorldPlayerId playerId, string report)
    {
        if (!externalPlayers.TryGet(playerId, out ExternalSeat seat))
        {
            return false;
        }

        PreparedAct<ExternalCommand> prepared = await RunAsync(() =>
            ExternalObservation.PrepareConfirm(World.State, playerId, report));
        int index = await seat.Decide(prepared.Act, report);

        if (!externalPlayers.TryGet(playerId, out ExternalSeat current) || !ReferenceEquals(current, seat))
        {
            return false;
        }

        prepared.CommandAt(index);

        return true;
    }
}
