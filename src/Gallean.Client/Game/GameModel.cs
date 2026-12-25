using CommunityToolkit.Mvvm.ComponentModel;
using Gallean.Common;
using Gallean.Configuration;
using Gallean.Engine;

namespace Gallean.Client;

internal sealed partial class GameModel : ObservableObject, IDisposable
{
    private static long nextSnapshotNonce;
    private long snapshotNonce = Interlocked.Increment(ref nextSnapshotNonce);
    private readonly IDisposable battleStartedSubscription;
    private ExternalMessageFeed? messages;
    private readonly TaskScheduler scheduler;
    private volatile BattleModel? activeBattle;
    private volatile int activeActions;
    private WorldPlayerId viewPlayerId;

    public GameModel(GameSession session, IGameTextProvider texts, ILog log, TaskScheduler scheduler)
    {
        this.scheduler = scheduler;

        Session = session;
        Definitions = session.EngineContext.Definitions;
        Texts = texts;
        Log = log;
        Stats = session.EngineContext.UnitStats;
        Scenario = session.EngineContext.Scenario;
        Globals = session.EngineContext.Globals;
        World = new WorldModel(this, session.World, log);
        EventLog = new GameEventLog(World, Definitions, Texts);
        Snapshot = BuildSnapshot();

        battleStartedSubscription = session.BattleStarted.Subscribe(OnBattleStarted);
    }

    public IGameDefinitionProvider Definitions { get; }
    public IUnitStatsProvider Stats { get; }
    public IGameScenarioProvider Scenario { get; }
    public GlobalVariables Globals { get; }
    public ILog Log { get; }
    public WorldModel World { get; }
    public GameEventLog EventLog { get; }

    public GameSnapshot Snapshot
    {
        get;
        private set => SetProperty(ref field, value, ReferenceEqualityComparer.Instance);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScenarioName))]
    public partial IGameTextProvider Texts { get; set; }

    public CustomScenarioId? CustomScenarioId { get; init; }
    public ModId? ScenarioModId { get; init; }
    public ModId? ModId => Definitions.ModId;
    public string ScenarioId => Scenario.Definition.Id.Value;
    public string ScenarioName => Texts.GetScenarioText(Scenario.Definition.InfoTexts.Name);
    public BattleModel? ActiveBattle => activeBattle;
    public bool IsBusy => Snapshot.IsBusy;
    public long SnapshotNonce => Interlocked.Read(ref snapshotNonce);

    internal GameSession Session { get; }

    public void Dispose()
    {
        battleStartedSubscription.Dispose();
        messages?.Dispose();
        EventLog.Dispose();
    }

    internal void SetMessageEndpoint(Uri endpoint)
    {
        messages?.Dispose();
        messages = new ExternalMessageFeed(World, Log, endpoint);
    }

    public Task ExecuteAiActionAsync()
    {
        return RunAsync(() =>
        {
            Session.ExecuteAiAction();

            if (Session.Battle is null)
            {
                activeBattle = null;
            }
        });
    }

    public void DismissBattle(BattleModel battle)
    {
        if (ReferenceEquals(activeBattle, battle))
        {
            activeBattle = null;
            PublishSnapshot();
        }
    }

    public void SetViewPlayer(WorldPlayerId playerId)
    {
        viewPlayerId = playerId;
        PublishSnapshot();
    }

    internal async Task<TResult> RunAsync<TResult>(Func<TResult> dispatch)
    {
        using IDisposable action = BeginAction();

        return await Task.Factory.StartNew(dispatch, CancellationToken.None, TaskCreationOptions.DenyChildAttach, scheduler);
    }

    internal async Task RunAsync(Action dispatch)
    {
        using IDisposable action = BeginAction();

        await Task.Factory.StartNew(dispatch, CancellationToken.None, TaskCreationOptions.DenyChildAttach, scheduler);
    }

    private void OnBattleStarted(BattleSession battle)
    {
        BattleModel model = new(this, battle, Log);
        activeBattle = model;
        messages?.WatchBattle(model);
        EventLog.WatchBattle(model);
    }

    private IDisposable BeginAction()
    {
        Interlocked.Increment(ref activeActions);

        return new ActionDisposable(EndAction);
    }

    private void EndAction()
    {
        Interlocked.Decrement(ref activeActions);
        PublishSnapshot();
    }

    private void PublishSnapshot()
    {
        GameSnapshot snapshot = BuildSnapshot();
        if (snapshot != Snapshot)
        {
            Interlocked.Exchange(ref snapshotNonce, Interlocked.Increment(ref nextSnapshotNonce));
            Snapshot = snapshot;
        }
    }

    private GameSnapshot BuildSnapshot()
    {
        WorldState state = World.State;

        viewPlayerId = ResolveViewPlayerId(state, viewPlayerId);

        return new GameSnapshot(state, activeBattle?.State, activeActions, viewPlayerId, externalPlayers.IsAssigned(viewPlayerId));
    }

    private static WorldPlayerId ResolveViewPlayerId(WorldState state, WorldPlayerId current)
    {
        WorldPlayerId turnPlayerId = state.TurnInfo.CurrentPlayerId;

        if (!state.Players[turnPlayerId].IsAi)
        {
            return turnPlayerId;
        }
        else if (state.Players.TryGetValue(current, out WorldPlayer? player) && !player.IsAi)
        {
            return current;
        }
        else
        {
            foreach (WorldPlayer candidate in state.Players.Values)
            {
                if (!candidate.IsAi)
                {
                    return candidate.Id;
                }
            }

            throw new InvalidOperationException("The scenario has no human player.");
        }
    }
}
