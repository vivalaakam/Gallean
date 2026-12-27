using System.Buffers;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Threading;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Gallean.Client.Protocol;
using Gallean.Engine;
using Gallean.Configuration;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Gallean.Client;

internal sealed partial class GameControlServer(GameViewModel game, ILog log) : IDisposable
{
    private const string Address = "http://127.0.0.1:7421/";
    private const int MaxRequestBytes = 8192;
    private WebApplication? host;
    private readonly Dictionary<string, AgentConnection> connections = [];
    private GameModel? connectionGame;
    private string signingEpoch = RandomNumberGenerator.GetHexString(32, lowercase: true);
    private Pairing? pairing;
    private Control? control;
    private static long nextDecisionNonce = DateTime.UtcNow.Ticks;
    private bool quickActionRunning;

    public static IDisposable Start(GameViewModel game, ILog log, string address = Address)
    {
        GameControlServer server = new(game, log);
        server.SetGame((game.RootScreen as AbstractGameScreenViewModel)?.GameModel);
        try
        {
            Uri endpoint = new(address);
            if (!IPAddress.TryParse(endpoint.Host.Trim('[', ']'), out IPAddress? bind) || !IPAddress.IsLoopback(bind))
            {
                throw new ArgumentException("Game control requires a loopback address.", nameof(address));
            }

            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(bind, endpoint.Port,
                listener => listener.Protocols = HttpProtocols.Http2));
            builder.Services.AddGrpc(options => options.MaxReceiveMessageSize = MaxRequestBytes);
            builder.Services.AddSingleton(new Service(server));
            server.host = builder.Build();
            server.host.MapGrpcService<Service>();
            server.host.StartAsync().GetAwaiter().GetResult();
            game.PropertyChanged += server.OnGameChanged;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            log.Error($"Could not start game control at {address}.", ex);
        }

        return server;
    }

    public void Dispose()
    {
        game.PropertyChanged -= OnGameChanged;
        StopChanges();
        if (host is { } application)
        {
            host = null;
            _ = application.DisposeAsync();
        }
        connections.Clear();
        pairing = null;
        if (control is { } current)
        {
            Release(current);
        }
    }

    public sealed class Service(GameControlServer server) : GameControl.GameControlBase
    {
        public override Task<ControlResult> Challenge(ChallengeRequest request, ServerCallContext context) =>
            Invoke(() => server.Challenge(request.KeyId), context);

        public override Task<ControlResult> Execute(SignedCommand request, ServerCallContext context) =>
            Invoke(() => server.CallTool(request), context);

        public override async Task Watch(SignedCommand request, IServerStreamWriter<GameChange> stream, ServerCallContext context)
        {
            if (context.RequestHeaders.Get("origin") is not null)
            {
                throw new RpcException(new Status(StatusCode.PermissionDenied, "Browser origins are unsupported."));
            }
            ChangeSubscription subscription = await Dispatcher.UIThread.InvokeAsync(
                () => server.SubscribeChanges(request), DispatcherPriority.Normal, context.CancellationToken);
            try
            {
                await foreach (GameChange change in subscription.Changes.Reader.ReadAllAsync(context.CancellationToken))
                {
                    await stream.WriteAsync(change, context.CancellationToken);
                }
            }
            finally
            {
                await Dispatcher.UIThread.InvokeAsync(() => server.UnsubscribeChanges(subscription));
            }
        }

        private static async Task<ControlResult> Invoke(Func<ControlResult> call, ServerCallContext context)
        {
            if (context.RequestHeaders.Get("origin") is not null)
            {
                throw new RpcException(new Status(StatusCode.PermissionDenied, "Browser origins are unsupported."));
            }

            try
            {
                return await Dispatcher.UIThread.InvokeAsync(
                    call,
                    DispatcherPriority.Normal, context.CancellationToken);
            }
            catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or FormatException or
                                       InvalidProtocolBufferException or OverflowException)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
            }
        }
    }

    private ControlResult CallTool(SignedCommand request)
    {
        ControlCommand command = request.Command ?? throw new InvalidOperationException("Missing control command.");
        ControlArguments args = command.Arguments ?? new();
        ToolKind name = command.Tool;
        if (connectionGame is null)
        {
            return Status(ControlStatus.Unavailable);
        }

        AgentConnection? agent = Authenticate(request, name == ToolKind.Connect ? args.PublicKey : null);
        if (name == ToolKind.Connect && agent is not null)
        {
            return Connect(agent);
        }
        if (agent is null)
        {
            return Status(ControlStatus.ConnectionRequired);
        }

        if (name == ToolKind.ReleaseControl)
        {
            return Release(GetControl(args, agent, releasing: true));
        }

        if (!agent.Allowed.Contains(connectionGame.Snapshot.ViewPlayerId))
        {
            return Status(ControlStatus.PlayerApprovalRequired);
        }

        return name switch
        {
            ToolKind.Observe => Observe(args, agent),
            ToolKind.Inspect => Inspect(args),
            ToolKind.TakeControl => TakeControl(args, agent),
            ToolKind.Act => Act(args, agent),
            ToolKind.Logs => Logs(args),
            _ => throw new InvalidOperationException("Unknown game tool."),
        };
    }

    private ControlResult Challenge(string id)
    {
        if (connectionGame is null)
        {
            return Status(ControlStatus.Unavailable);
        }
        long sequence = id is not null && connections.TryGetValue(id, out AgentConnection? agent) ? agent.Sequence : 0;
        return new ControlResult
        {
            Status = ControlStatus.Challenge,
            Epoch = signingEpoch,
            Sequence = (ulong)sequence,
        };
    }

    private AgentConnection? Authenticate(SignedCommand request, string? publicKey)
    {
        string id = request.KeyId;
        if (id.Length != 32 || request.Sequence is 0 or > long.MaxValue || request.Signature.Length != 64)
        {
            return null;
        }

        long sequence = (long)request.Sequence;
        if (!connections.TryGetValue(id, out AgentConnection? agent))
        {
            if (!TryReadPublicKey(id, publicKey, out byte[] key))
            {
                return null;
            }
            agent = new AgentConnection(id, key);
        }

        if (sequence <= agent.Sequence)
        {
            return null;
        }

        string sequenceText = sequence.ToString(CultureInfo.InvariantCulture);
        byte[] prefix = Encoding.ASCII.GetBytes($"{signingEpoch}\n{sequenceText}\n");
        if (!VerifySignature(agent.PublicKey, [.. prefix, .. request.Command.ToByteArray()], request.Signature.Span))
        {
            return null;
        }

        agent.Sequence = sequence;
        agent.LastSeen = DateTimeOffset.UtcNow;
        return agent;
    }

    private static bool VerifySignature(byte[] key, byte[] message, ReadOnlySpan<byte> signature)
    {
        try
        {
            Ed25519Signer verifier = new();
            verifier.Init(false, new Ed25519PublicKeyParameters(key, 0));
            verifier.BlockUpdate(message, 0, message.Length);
            return verifier.VerifySignature(signature.ToArray());
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    private static bool TryReadPublicKey(string id, string? encoded, out byte[] key)
    {
        key = new byte[32];
        return encoded is { Length: 64 } &&
               Convert.FromHexString(encoded, key, out _, out _) == OperationStatus.Done &&
               id == Convert.ToHexStringLower(SHA256.HashData(key).AsSpan(0, 16));
    }

    private ControlResult Connect(AgentConnection agent)
    {
        if (connectionGame is not { } model)
        {
            return Status(ControlStatus.Unavailable);
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (pairing is { } previous &&
            (!game.Screens.Contains(previous.Prompt) || now >= previous.ExpiresAt))
        {
            FinishPairing(previous);
        }

        WorldPlayerId player = model.Snapshot.ViewPlayerId;
        if (agent.Allowed.Contains(player))
        {
            return Status(ControlStatus.Approved);
        }

        if (agent.Denied.Contains(player))
        {
            return Status(ControlStatus.Declined);
        }

        if (pairing is { } pending)
        {
            return ReferenceEquals(pending.Agent, agent)
                ? ConnectionStatus(pending.Phrase)
                : Status(ControlStatus.Unavailable);
        }

        if (GetPlayableScreen() is null)
        {
            return Status(ControlStatus.Unavailable);
        }

        if (!connections.ContainsKey(agent.Id))
        {
            foreach (AgentConnection expired in connections.Values.Where(a => a.Allowed.Count == 0 && now - a.LastSeen > TimeSpan.FromMinutes(10)).ToArray())
            {
                connections.Remove(expired.Id);
            }

            if (connections.Count >= 16)
            {
                return Status(ControlStatus.Unavailable);
            }

            connections.Add(agent.Id, agent);
        }

        AgentConnection requesting = agent;
        string phrase = $"{RandomNumberGenerator.GetInt32(1000):D3}-{RandomNumberGenerator.GetInt32(1000):D3}-{RandomNumberGenerator.GetInt32(1000):D3}";
        string playerName = WorldPlayerFormatter.FormatLordName(model.Texts, model.Snapshot.WorldState.Players[player]);
        DateTimeOffset expiresAt = now.AddMinutes(2);
        ConfirmPromptViewModel prompt = new(
            TrSpans("Allow agent connection?"),
            TrSpans("{0}: an agent wants to read your visible game state and send commands for your player. Verify that your agent shows this same code before allowing access: {1}", playerName, phrase),
            Tr("Allow"),
            ConfirmPromptType.Primary,
            () =>
            {
                if (ReferenceEquals(connectionGame, model) && model.Snapshot.ViewPlayerId == player &&
                    DateTimeOffset.UtcNow < expiresAt)
                {
                    requesting.Allowed.Add(player);
                    model.AgentKeys = connections.Values.Where(a => a.Allowed.Count > 0)
                        .Select(a => new SavedAgentKey(a.Id, Convert.ToHexStringLower(a.PublicKey),
                            a.Allowed.Select(p => p.Value).ToArray())).ToArray();
                }
                return Task.CompletedTask;
            });
        Pairing request = new(requesting, player, phrase, prompt, expiresAt);
        pairing = request;
        game.OpenScreen(prompt);
        _ = ExpirePairingAsync(request);
        return ConnectionStatus(phrase);
    }

    private async Task ExpirePairingAsync(Pairing request)
    {
        await Task.Delay(TimeSpan.FromMinutes(2));
        FinishPairing(request);
    }

    private void FinishPairing(Pairing request)
    {
        if (!ReferenceEquals(pairing, request))
        {
            return;
        }

        pairing = null;
        if (!request.Agent.Allowed.Contains(request.Player))
        {
            request.Agent.Denied.Add(request.Player);
        }

        if (game.Screens.Contains(request.Prompt))
        {
            game.CloseScreen(request.Prompt);
        }
    }

    private static ControlResult ConnectionStatus(string phrase)
    {
        return new ControlResult { Status = ControlStatus.Pending, Phrase = phrase };
    }

    private ControlResult Inspect(ControlArguments args)
    {
        if (GetPlayableScreen() is not { } screen)
        {
            return Status(control is null ? ControlStatus.Unavailable : ControlStatus.Controlled);
        }

        string? unit = string.IsNullOrEmpty(args.Unit) ? null : args.Unit;
        string? item = string.IsNullOrEmpty(args.Item) ? null : args.Item;
        string? stack = string.IsNullOrEmpty(args.Stack) ? null : args.Stack;
        string? city = string.IsNullOrEmpty(args.City) ? null : args.City;

        if ((unit is not null ? 1 : 0) + (item is not null ? 1 : 0) +
            (stack is not null ? 1 : 0) + (city is not null ? 1 : 0) > 1)
        {
            throw new InvalidOperationException("Pass only one of unit, item, stack, or city.");
        }

        return ExternalDetails.Inspect(screen.GameModel, unit, item, stack, city);
    }

    private ControlResult Observe(ControlArguments args, AgentConnection agent)
    {
        if (args.HasSession)
        {
            Decision? decision = GetControl(args, agent).Pending;
            if (decision is null)
            {
                return Status(ControlStatus.Waiting);
            }

            ControlResult controlled = new()
            {
                Status = ControlStatus.Ready,
                Decision = decision.Id,
                Snapshot = ExternalActProtobuf.ToProtocol(decision.Snapshot),
            };
            if (decision.Report is { } report) controlled.Report = report;
            SetPlayId(controlled);

            return controlled;
        }

        if (GetPlayableScreen() is not { } screen)
        {
            return Status(control is null ? ControlStatus.Unavailable : ControlStatus.Controlled);
        }

        GameSnapshot snapshot = screen.GameModel.Snapshot;
        AbstractScreenViewModel? continuation = GetContinuationScreen();
        bool quickActions = continuation is null && screen is WorldScreenViewModel && snapshot.IsSaveAllowed &&
                            args.QuickActions;
        AgentConnection? quickActionAgent = quickActions ? agent : null;
        if (agent.PlayerDecision is not { } offer || !offer.Matches(screen, continuation) || offer.QuickActionAgent != quickActionAgent)
        {
            offer = continuation is not null
                ? CreateContinuationDecision(screen, snapshot, continuation)
                : screen switch
            {
                WorldScreenViewModel world => CreateWorldDecision(world, snapshot, quickActionAgent),
                LeaderUpgradeViewModel upgrade => CreateDecision(upgrade, snapshot,
                    upgrade.GameModel.PrepareExternalLeaderUpgradeTurn(snapshot, upgrade.StackId),
                    upgrade.ExecuteExternalCommandAsync),
                HotseatTurnScreenViewModel hotseat => CreateDecision(hotseat, snapshot,
                    hotseat.GameModel.PrepareExternalHotseatTurn(snapshot, hotseat.PlayerId, hotseat.LordName, hotseat.RaceName),
                    _ =>
                    {
                        hotseat.Close();
                        return Task.CompletedTask;
                    }),
                LootScreenViewModel loot => CreateDecision(loot, snapshot,
                    loot.GameModel.PrepareExternalReward(snapshot, loot.FormatAgentReport()),
                    loot.ExecuteExternalCommandAsync),
                ScenarioEventPopupViewModel popup => CreateDecision(popup, snapshot,
                    popup.GameModel.PrepareExternalDialog(snapshot, popup.FormatAgentDialog()),
                    popup.ExecuteExternalCommandAsync),
                BattleScreenViewModel battle when battle.CanConfirmBattleResult() => CreateDecision(battle, snapshot,
                    battle.GameModel.PrepareExternalBattleResult(snapshot), _ =>
                    {
                        battle.ExitBattleCommand.Execute(null);
                        return Task.CompletedTask;
                    }),
                BattleScreenViewModel battle => CreateDecision(battle, snapshot,
                    battle.GameModel.PrepareExternalBattleTurn(snapshot), battle.ExecutePlayerCommandAsync),
                _ => throw new InvalidOperationException("There is no playable screen."),
            };
            agent.PlayerDecision = offer;
        }

        if (args.HasIfNonce && args.IfNonce.ToString(CultureInfo.InvariantCulture) == offer.Nonce)
        {
            return new ControlResult { Status = ControlStatus.Unchanged, Nonce = ulong.Parse(offer.Nonce, CultureInfo.InvariantCulture) };
        }

        ControlResult ready = new()
        {
            Status = ControlStatus.Ready,
            Nonce = ulong.Parse(offer.Nonce, CultureInfo.InvariantCulture),
            Snapshot = ExternalActProtobuf.ToProtocol(offer.Payload),
        };
        SetPlayId(ready);

        return ready;
    }

    private void SetPlayId(ControlResult result)
    {
        if (connectionGame is { } game && game.Snapshot.WorldState.PlayId != Guid.Empty)
        {
            result.PlayId = game.Snapshot.WorldState.PlayId.ToString("D");
        }
    }

    private PlayerDecision CreateWorldDecision(WorldScreenViewModel world, GameSnapshot snapshot, AgentConnection? quickActionAgent)
    {
        var prepared = world.GameModel.PrepareExternalWorldTurn(snapshot);
        if (quickActionAgent is null || prepared.Act.Commands.Count > ushort.MaxValue - 2)
        {
            return CreateDecision(world, snapshot, prepared, world.ExecuteExternalCommandAsync);
        }

        ExternalCommand[] commands = [.. prepared.Act.Commands, new ExternalCommand.QuickSave(), new ExternalCommand.QuickLoad()];
        return new PlayerDecision(world, snapshot, prepared.Act with { Commands = commands },
            index => commands[index] switch
            {
                ExternalCommand.QuickSave => ExecuteQuickActionAsync(game.QuickSaveCommand),
                ExternalCommand.QuickLoad => ExecuteQuickActionAsync(game.QuickLoadCommand),
                _ => world.ExecuteExternalCommandAsync(prepared.CommandAt(index)),
            }, quickActionAgent);
    }

    private async Task ExecuteQuickActionAsync(CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command)
    {
        if (!command.CanExecute(null))
        {
            return;
        }

        quickActionRunning = true;
        try
        {
            await command.ExecuteAsync(null);
        }
        finally
        {
            quickActionRunning = false;
        }
    }

    private static PlayerDecision CreateDecision<TCommand>(
        AbstractGameScreenViewModel screen, GameSnapshot snapshot, PreparedAct<TCommand> prepared,
        Func<TCommand, Task> execute)
    {
        return new PlayerDecision(screen, snapshot,
            prepared.Act, index => execute(prepared.CommandAt(index)),
            DialogPage: (screen as ScenarioEventPopupViewModel)?.Messages.Count ?? 0);
    }

    private AbstractScreenViewModel? GetDecisionScreen() =>
        game.Screens.LastOrDefault(candidate => candidate.CanContinue || candidate is
            WorldScreenViewModel or BattleScreenViewModel or ManagementScreenViewModel or LeaderUpgradeViewModel);

    private AbstractScreenViewModel? GetContinuationScreen() =>
        GetDecisionScreen() is ObjectiveChangeScreenViewModel or ThiefActionResultScreenViewModel
            ? GetDecisionScreen() : null;

    private PlayerDecision CreateContinuationDecision(
        AbstractGameScreenViewModel screen, GameSnapshot snapshot, AbstractScreenViewModel continuation)
    {
        string message = continuation switch
        {
            ObjectiveChangeScreenViewModel objective => objective.Objective,
            ThiefActionResultScreenViewModel result => result.ActionName + "\n" + result.Text,
            _ => throw new InvalidOperationException("Unknown continuation screen."),
        };
        var prepared = screen.GameModel.PrepareExternalDialog(snapshot, new ExternalDialog("", message));
        return new PlayerDecision(screen, snapshot, prepared.Act, index =>
        {
            prepared.CommandAt(index);
            continuation.Close();
            return Task.CompletedTask;
        }, ContinuationScreen: continuation);
    }

    internal AbstractGameScreenViewModel? GetPlayableScreen()
    {
        AbstractGameScreenViewModel? screen;

        // UI overlays do not change the game phase or hide an underlying decision.
        switch (GetDecisionScreen())
        {
            case WorldScreenViewModel world when world.CanDispatchCommand():
                screen = world;
                break;
            case ObjectiveChangeScreenViewModel or ThiefActionResultScreenViewModel:
                screen = game.RootScreen is WorldScreenViewModel messageWorld
                    ? ResolvePlayableWorldScreen(messageWorld.GameModel) : null;
                break;
            case ManagementScreenViewModel management:
                screen = ResolvePlayableWorldScreen(management.GameModel);
                break;
            case LeaderUpgradeViewModel upgrade:
                screen = ResolvePlayableLeaderUpgrade(upgrade);
                break;
            case HotseatTurnScreenViewModel hotseat:
                screen = ResolvePlayableHotseatTurn(hotseat);
                break;
            case LootScreenViewModel loot:
                screen = ResolvePlayableLoot(loot);
                break;
            case ScenarioEventPopupViewModel popup:
                screen = ResolvePlayableDialog(popup);
                break;
            case BattleScreenViewModel battle when battle.CanTakeTurn() || battle.CanConfirmBattleResult():
                screen = battle;
                break;
            default:
                screen = null;
                break;
        }

        if (control is not null || quickActionRunning || screen is null)
        {
            return null;
        }

        GameSnapshot snapshot = screen.GameModel.Snapshot;

        if (screen is BattleScreenViewModel battleResult && battleResult.CanConfirmBattleResult())
        {
            return snapshot.BattleState?.Outcome is not null ? screen : null;
        }

        return !snapshot.IsGameEnded && (screen is BattleScreenViewModel) == (snapshot.BattleState is not null) &&
               screen.GameModel.CanObserveExternalTurn(snapshot) ? screen : null;
    }

    private WorldScreenViewModel? GetWorldRoot(GameModel model)
    {
        return game.RootScreen is WorldScreenViewModel world && ReferenceEquals(world.GameModel, model) ? world : null;
    }

    private WorldScreenViewModel? ResolvePlayableWorldScreen(GameModel model)
    {
        if (GetWorldRoot(model) is not { } world)
        {
            return null;
        }

        GameSnapshot snapshot = model.Snapshot;

        if (snapshot.IsBusy || snapshot.IsGameEnded || snapshot.BattleState is not null ||
            !snapshot.IsViewPlayerTurn || snapshot.ViewPlayerIsExternal)
        {
            return null;
        }

        return world;
    }

    private LeaderUpgradeViewModel? ResolvePlayableLeaderUpgrade(LeaderUpgradeViewModel upgrade)
    {
        if (GetWorldRoot(upgrade.GameModel) is null)
        {
            return null;
        }

        GameSnapshot snapshot = upgrade.GameModel.Snapshot;

        if (snapshot.IsBusy || snapshot.IsGameEnded || snapshot.BattleState is not null ||
            !snapshot.IsViewPlayerTurn || snapshot.ViewPlayerIsExternal)
        {
            return null;
        }

        if (!upgrade.GameModel.World.State.Stacks.TryGetValue(upgrade.StackId, out WorldStack? stack) ||
            stack.PendingLeaderUpgrades <= 0)
        {
            return null;
        }

        return upgrade;
    }

    private HotseatTurnScreenViewModel? ResolvePlayableHotseatTurn(HotseatTurnScreenViewModel hotseat)
    {
        if (GetWorldRoot(hotseat.GameModel) is null)
        {
            return null;
        }

        GameSnapshot snapshot = hotseat.GameModel.Snapshot;

        if (snapshot.IsBusy || snapshot.IsGameEnded || snapshot.BattleState is not null)
        {
            return null;
        }

        return hotseat;
    }

    private LootScreenViewModel? ResolvePlayableLoot(LootScreenViewModel loot)
    {
        if (GetWorldRoot(loot.GameModel) is null)
        {
            return null;
        }

        GameSnapshot snapshot = loot.GameModel.Snapshot;

        if (snapshot.IsGameEnded || snapshot.BattleState is not null)
        {
            return null;
        }

        return loot;
    }

    private ScenarioEventPopupViewModel? ResolvePlayableDialog(ScenarioEventPopupViewModel popup)
    {
        if (GetWorldRoot(popup.GameModel) is null)
        {
            return null;
        }

        GameSnapshot snapshot = popup.GameModel.Snapshot;

        if (snapshot.BattleState is not null)
        {
            return null;
        }

        return popup;
    }

    private void CloseManagementScreens()
    {
        while (game.TopScreen is ManagementScreenViewModel management)
        {
            game.CloseScreen(management);
        }
    }

    private ControlResult TakeControl(ControlArguments args, AgentConnection agent)
    {
        if (!args.Autoplay)
        {
            throw new InvalidOperationException("Set autoplay to true to request exclusive control.");
        }

        if (GetContinuationScreen() is not null || GetPlayableScreen() is not { } screen)
        {
            return Status(ControlStatus.Unavailable);
        }

        CloseManagementScreens();
        foreach (AgentConnection connected in connections.Values) connected.PlayerDecision = null;
        WorldPlayerId viewPlayer = screen is HotseatTurnScreenViewModel hotseat
            ? hotseat.PlayerId
            : screen.GameModel.Snapshot.ViewPlayerId;
        if (screen is HotseatTurnScreenViewModel turnScreen)
        {
            turnScreen.Close();
        }

        Control current = new(screen.GameModel, viewPlayer, agent);
        control = current;
        current.Model.AssignExternal(current.Player, new ExternalSeat((act, report) => RequestDecisionAsync(current, act, report)));
        _ = RunControlAsync(current, screen);
        return new ControlResult { Status = ControlStatus.Controlled, Session = current.Id };
    }

    private async Task RunControlAsync(Control current, AbstractGameScreenViewModel screen)
    {
        try
        {
            if (screen is BattleScreenViewModel battle)
            {
                await battle.ResumeAutomatedTurnAsync();
                await GameViewModel.WaitForBattleAsync(current.Model, current.Ended.Token);
            }
            else if (screen is LeaderUpgradeViewModel upgrade &&
                     game.RootScreen is WorldScreenViewModel upgradeWorld &&
                     ReferenceEquals(upgradeWorld.GameModel, current.Model))
            {
                await upgradeWorld.ResolveExternalLeaderUpgradeAsync(upgrade);
            }

            if (!current.Released && game.RootScreen is WorldScreenViewModel world &&
                ReferenceEquals(world.GameModel, current.Model))
            {
                await game.ExecuteAiTurnsAsync(world);
            }
        }
        catch (OperationCanceledException) when (current.Released)
        {
        }
        catch (Exception ex)
        {
            log.Error("Game control stopped.", ex);
        }
        finally
        {
            if (ReferenceEquals(control, current))
            {
                Release(current);
                control = null;
            }

            current.Ended.Dispose();
        }
    }

    private void OnGameChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GameViewModel.TopScreen))
        {
            PublishPromptChange();
        }
        if (e.PropertyName != nameof(GameViewModel.RootScreen))
        {
            return;
        }

        GameModel? model = (game.RootScreen as AbstractGameScreenViewModel)?.GameModel;
        if (!ReferenceEquals(connectionGame, model))
        {
            SetGame(model);
        }
    }

    private void SetGame(GameModel? model)
    {
        StopChanges();
        connectionGame = model;
        StartChanges();
        signingEpoch = RandomNumberGenerator.GetHexString(32, lowercase: true);
        connections.Clear();
        pairing = null;
        if (control is { } current)
        {
            Release(current);
        }

        foreach (SavedAgentKey saved in model?.AgentKeys ?? [])
        {
            if (saved.Id is null || !TryReadPublicKey(saved.Id, saved.PublicKey, out byte[] key))
            {
                continue;
            }

            AgentConnection agent = new(saved.Id, key);
            agent.Allowed.UnionWith((saved.Players ?? []).Select(id => new WorldPlayerId(id)));
            connections.TryAdd(agent.Id, agent);
        }
    }

    private async Task<int> RequestDecisionAsync(Control current, ExternalAct act, string? report)
    {
        if (current.Released || current.Model.Snapshot.ViewPlayerId != current.Player)
        {
            Release(current);
            return -1;
        }

        Decision decision = new(act, report);
        current.Pending = decision;
        PublishChanges([GameChangeSet.Command(ToolKind.Observe)]);
        try
        {
            return await decision.Reply.Task.WaitAsync(TimeSpan.FromMinutes(2));
        }
        catch (TimeoutException)
        {
            Release(current);
            return -1;
        }
        finally
        {
            current.Pending = null;
        }
    }

    private Control GetControl(ControlArguments args, AgentConnection agent, bool releasing = false)
    {
        if (args.HasSession && control is { Released: false } current && args.Session == current.Id &&
            ReferenceEquals(agent, current.Agent))
        {
            if (ReferenceEquals(connectionGame, current.Model) &&
                (releasing || current.Model.Snapshot.ViewPlayerId == current.Player))
            {
                return current;
            }

            Release(current);
        }

        throw new InvalidOperationException("The control session has ended or is invalid.");
    }

    private ControlResult Act(ControlArguments args, AgentConnection agent)
    {
        if (!args.HasCommand || args.Command > ushort.MaxValue) throw new InvalidOperationException("Missing or invalid command index.");
        int index = (int)args.Command;
        if (!args.HasSession)
        {
            if (agent.PlayerDecision is not { } offer || (!args.HasNonce || offer.Nonce != args.Nonce.ToString(CultureInfo.InvariantCulture)) || !offer.Matches(GetPlayableScreen(), GetContinuationScreen()))
            {
                throw new InvalidOperationException("The game changed. Observe again before choosing a command.");
            }

            ValidateCommand(offer.Payload, index);
            if (offer.Payload.Commands[index] is ExternalCommand.QuickSave or ExternalCommand.QuickLoad &&
                !ReferenceEquals(offer.QuickActionAgent, agent))
            {
                throw new InvalidOperationException("Quick actions must be requested by the agent submitting them.");
            }

            agent.PlayerDecision = null;
            _ = ExecutePlayerCommandAsync(offer, index);
            return Status(ControlStatus.Accepted);
        }

        Control current = GetControl(args, agent);
        if (current.Pending is not { } decision || (!args.HasDecision || decision.Id != args.Decision))
        {
            throw new InvalidOperationException("The decision is no longer pending.");
        }

        ValidateCommand(decision.Snapshot, index);
        if (!decision.Reply.TrySetResult(index))
        {
            throw new InvalidOperationException("The decision has already been answered.");
        }

        current.Pending = null;
        return Status(ControlStatus.Accepted);
    }

    private static void ValidateCommand(ExternalAct snapshot, int index)
    {
        if ((uint)index >= (uint)snapshot.Commands.Count)
        {
            throw new InvalidOperationException("Command index is outside the offered list.");
        }
    }

    private async Task ExecutePlayerCommandAsync(PlayerDecision offer, int index)
    {
        try
        {
            await offer.Execute(index);
        }
        catch (Exception ex)
        {
            log.Error("Could not execute a player command from game control.", ex);
        }
    }

    private static ControlResult Release(Control current)
    {
        if (!current.Released)
        {
            current.Released = true;
            current.Model.ReleaseExternal(current.Player);
            current.Pending?.Reply.TrySetResult(-1);
            current.Pending = null;
            current.Ended.Cancel();
        }

        return Status(ControlStatus.Released);
    }

    private static ControlResult Status(ControlStatus status) => new() { Status = status };

    private sealed class AgentConnection(string id, byte[] publicKey)
    {
        public string Id { get; } = id;
        public byte[] PublicKey { get; } = publicKey;
        public long Sequence { get; set; }
        public DateTimeOffset LastSeen { get; set; } = DateTimeOffset.UtcNow;
        public PlayerDecision? PlayerDecision { get; set; }
        public HashSet<WorldPlayerId> Allowed { get; } = [];
        public HashSet<WorldPlayerId> Denied { get; } = [];
    }

    private sealed record Pairing(AgentConnection Agent, WorldPlayerId Player, string Phrase,
        ConfirmPromptViewModel Prompt, DateTimeOffset ExpiresAt);

    private sealed class Control(GameModel model, WorldPlayerId player, AgentConnection agent)
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public GameModel Model { get; } = model;
        public WorldPlayerId Player { get; } = player;
        public AgentConnection Agent { get; } = agent;
        public CancellationTokenSource Ended { get; } = new();
        public bool Released { get; set; }
        public Decision? Pending { get; set; }
    }

    private sealed record PlayerDecision(
        AbstractGameScreenViewModel Screen, GameSnapshot Snapshot, ExternalAct Payload, Func<int, Task> Execute, AgentConnection? QuickActionAgent = null, AbstractScreenViewModel? ContinuationScreen = null, int DialogPage = 0)
    {
        public string Nonce { get; } = Interlocked.Increment(ref nextDecisionNonce).ToString(CultureInfo.InvariantCulture);

        public bool Matches(AbstractGameScreenViewModel? screen, AbstractScreenViewModel? continuation = null)
        {
            GameSnapshot current = Screen.GameModel.Snapshot;
            return ReferenceEquals(continuation, ContinuationScreen) && ReferenceEquals(screen, Screen) &&
                   current.WorldState == Snapshot.WorldState && current.BattleState == Snapshot.BattleState &&
                   current.ViewPlayerId == Snapshot.ViewPlayerId && current.ViewPlayerIsExternal == Snapshot.ViewPlayerIsExternal &&
                   DialogPage == ((Screen as ScenarioEventPopupViewModel)?.Messages.Count ?? 0);
        }
    }

    private sealed class Decision(ExternalAct snapshot, string? report)
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public ExternalAct Snapshot { get; } = snapshot;
        public string? Report { get; } = report;
        public TaskCompletionSource<int> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
