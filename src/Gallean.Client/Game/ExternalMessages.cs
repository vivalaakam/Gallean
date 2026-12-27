using Grpc.Net.Client;
using Gallean.Client.Protocol;
using Gallean.Engine;

namespace Gallean.Client;

internal static class ExternalMessageClient
{
    public static async Task PostAsync(Uri endpoint, string text)
    {
        using GrpcChannel channel = GrpcChannel.ForAddress(endpoint);
        Agent.AgentClient client = new(channel);
        await client.NotifyAsync(new AgentMessage { Text = text }, deadline: DateTime.UtcNow.AddSeconds(5));
    }
}

internal sealed class ExternalMessageFeed : IDisposable
{
    private const int MaxText = 2000;

    private readonly ILog log;
    private readonly EventSubscription<EngineStep<WorldState, WorldEvent>> worldSubscription;
    private EventSubscription<EngineStep<BattleState, BattleEvent>>? battleSubscription;
    private Uri endpoint;
    private int failureLogged;

    public ExternalMessageFeed(WorldModel world, ILog log, Uri endpoint)
    {
        this.log = log;
        this.endpoint = endpoint;
        worldSubscription = new EventSubscription<EngineStep<WorldState, WorldEvent>>(world.Events, OnWorld);
    }

    public Uri Endpoint
    {
        get => endpoint;
        set => endpoint = value;
    }

    public void WatchBattle(BattleModel battle)
    {
        battleSubscription?.Dispose();
        battleSubscription = new EventSubscription<EngineStep<BattleState, BattleEvent>>(battle.Events, OnBattle);
    }

    public void Dispose()
    {
        worldSubscription.Dispose();
        battleSubscription?.Dispose();
    }

    private void OnWorld(EngineStep<WorldState, WorldEvent> step)
    {
        Send(step.Event);
    }

    private void OnBattle(EngineStep<BattleState, BattleEvent> step)
    {
        Send(step.Event);
    }

    private void Send(object ev)
    {
        string? text = ev.ToString();

        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (text.Length > MaxText)
        {
            text = text[..MaxText];
        }

        Uri target = endpoint;
        Task.Run(() => PostAsync(target, text));
    }

    private async Task PostAsync(Uri target, string text)
    {
        try
        {
            await ExternalMessageClient.PostAsync(target, text);
        }
        catch (Exception ex) when (ex is Grpc.Core.RpcException or HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            if (Interlocked.Exchange(ref failureLogged, 1) == 0)
            {
                log.Error("The external agent is not receiving messages.", ex);
            }
        }
    }
}
