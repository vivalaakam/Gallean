using System.ComponentModel;
using System.Threading.Channels;
using Avalonia.Threading;
using Gallean.Client.Protocol;
using Grpc.Core;

namespace Gallean.Client;

internal sealed partial class GameControlServer
{
    private readonly HashSet<ChangeSubscription> subscriptions = [];
    private GameSnapshot? observedState;
    private AbstractScreenViewModel? observedPrompt;
    private int observedPromptPage;
    private ulong changeRevision;
    private ulong publishedLogSequence;

    private sealed class ChangeSubscription(AgentConnection agent)
    {
        public AgentConnection Agent { get; } = agent;
        public Channel<GameChange> Changes { get; } = Channel.CreateBounded<GameChange>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    }

    private ChangeSubscription SubscribeChanges(SignedCommand request)
    {
        if (request.Command?.Tool != ToolKind.Observe)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Subscribe with an Observe command."));
        }
        AgentConnection? agent = Authenticate(request, null);
        if (connectionGame is null || agent is null || !connections.TryGetValue(agent.Id, out var connected) ||
            !ReferenceEquals(agent, connected))
        {
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Connect before subscribing."));
        }
        if (!agent.Allowed.Contains(connectionGame.Snapshot.ViewPlayerId))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Player approval is required."));
        }
        ChangeSubscription subscription = new(agent);
        subscriptions.Add(subscription);
        subscription.Changes.Writer.TryWrite(CreateChange(
            [GameChangeSet.Command(ToolKind.Observe), GameChangeSet.Command(ToolKind.Logs)]));
        return subscription;
    }

    private void UnsubscribeChanges(ChangeSubscription subscription)
    {
        subscriptions.Remove(subscription);
        subscription.Changes.Writer.TryComplete();
    }

    private void StartChanges()
    {
        observedState = connectionGame?.Snapshot;
        AbstractScreenViewModel? prompt = GetDecisionScreen();
        observedPrompt = prompt is { CanContinue: true } or LeaderUpgradeViewModel ? prompt : null;
        observedPromptPage = (observedPrompt as ScenarioEventPopupViewModel)?.Messages.Count ?? 0;
        publishedLogSequence = connectionGame?.EventLog.LatestSequence ?? 0;
        if (observedPrompt is not null) observedPrompt.PropertyChanged += OnPromptChanged;
        if (connectionGame is not null) connectionGame.PropertyChanged += OnObservedGameChanged;
    }

    private void StopChanges()
    {
        if (connectionGame is not null) connectionGame.PropertyChanged -= OnObservedGameChanged;
        foreach (var subscription in subscriptions) subscription.Changes.Writer.TryComplete();
        subscriptions.Clear();
        observedState = null;
        if (observedPrompt is not null) observedPrompt.PropertyChanged -= OnPromptChanged;
        observedPrompt = null;
        observedPromptPage = 0;
        publishedLogSequence = 0;
    }

    private void OnObservedGameChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(GameModel.Snapshot)) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnObservedGameChanged(sender, args));
            return;
        }
        if (!ReferenceEquals(sender, connectionGame)) return;
        GameSnapshot? previous = observedState;
        GameSnapshot? next = connectionGame?.Snapshot;
        if (next is null || (previous is not null &&
            next.WorldState == previous.WorldState && next.BattleState == previous.BattleState &&
            next.ViewPlayerId == previous.ViewPlayerId &&
            next.ViewPlayerIsExternal == previous.ViewPlayerIsExternal)) return;
        observedState = next;
        PublishChanges(GameChangeSet.Build(previous, next));
    }

    private void PublishPromptChange()
    {
        AbstractScreenViewModel? next = GetDecisionScreen();
        next = next is { CanContinue: true } or LeaderUpgradeViewModel ? next : null;
        int page = (next as ScenarioEventPopupViewModel)?.Messages.Count ?? 0;
        if (ReferenceEquals(next, observedPrompt) && page == observedPromptPage) return;
        if (observedPrompt is not null) observedPrompt.PropertyChanged -= OnPromptChanged;
        observedPrompt = next;
        observedPromptPage = page;
        if (observedPrompt is not null) observedPrompt.PropertyChanged += OnPromptChanged;
        PublishChanges([GameChangeSet.Command(ToolKind.Observe)]);
    }

    private void OnPromptChanged(object? sender, PropertyChangedEventArgs args) => PublishPromptChange();

    private void PublishChanges(List<ControlCommand> commands)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => PublishChanges(commands));
            return;
        }
        ++changeRevision;
        if (connectionGame?.EventLog is { } eventLog && eventLog.LatestSequence > publishedLogSequence)
        {
            publishedLogSequence = eventLog.LatestSequence;
            commands.Add(GameChangeSet.Command(ToolKind.Logs));
        }
        foreach (var subscription in subscriptions.ToArray())
        {
            if (connectionGame is null || !subscription.Agent.Allowed.Contains(connectionGame.Snapshot.ViewPlayerId))
            {
                subscription.Changes.Writer.TryComplete(new RpcException(
                    new Status(StatusCode.PermissionDenied, "Player approval is required.")));
                subscriptions.Remove(subscription);
                continue;
            }
            subscription.Changes.Writer.TryWrite(CreateChange(commands));
        }
    }

    private GameChange CreateChange(IReadOnlyList<ControlCommand> commands)
    {
        GameChange change = new() { Revision = changeRevision };
        foreach (ControlCommand command in commands)
        {
            change.Commands.Add(command);
        }

        return change;
    }

    private ControlResult Logs(ControlArguments args)
    {
        if (connectionGame is null)
        {
            return Status(ControlStatus.Unavailable);
        }

        ulong after = args.HasLogAfter ? args.LogAfter : 0;
        (List<LogLine> lines, ulong sequence) = connectionGame.EventLog.Since(after);
        ControlResult result = new() { Status = ControlStatus.Ready, LogSequence = sequence };
        result.Logs.Add(lines);
        SetPlayId(result);
        return result;
    }
}
