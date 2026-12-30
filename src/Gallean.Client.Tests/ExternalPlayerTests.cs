using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Avalonia.Headless.NUnit;
using Grpc.Core;
using Google.Protobuf;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Gallean.Client.Protocol;
using Gallean.Common;
using Gallean.Configuration;
using Gallean.Engine;
using Gallean.Engine.Tests;
using Gallean.Tests.Common;

namespace Gallean.Client.Tests;

public sealed class ExternalPlayerTests
{
    [AvaloniaTest]
    public async Task GameControlSharesCommandsWithTheGameWindow()
    {
        using GameViewModel game = new TestGameViewModelBuilder().Build();
        TcpListener reservation = new(IPAddress.Loopback, 0);
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();

        string address = $"http://127.0.0.1:{port}/";
        using IDisposable server = GameControlServer.Start(game, NullLog.Instance, address);
        using GrpcChannel channel = GrpcChannel.ForAddress(address);
        GameControl.GameControlClient client = new(channel);
        TestAgentSigning signer = new();

        using JsonDocument observe = await ToolAsync("observe", new { }, signed: false);
        Assert.That(Result(observe).GetProperty("status").GetString(), Is.EqualTo("unavailable"));

        RpcException? rejection = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ChallengeAsync(new ChallengeRequest(),
                headers: new Metadata { { "origin", "http://example.com" } }))!;
        Assert.That(rejection!.StatusCode, Is.EqualTo(StatusCode.PermissionDenied));

        WorldMap map = TestHelpers.SimpleMap(2, 1);
        WorldPlayer first = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        WorldPlayer second = TestHelpers.SimplePlayer(new WorldPlayerId(2), WorldRace.Undead, map);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(first.LordId, first.Race, LordCategory.Warrior))
            .WithDefinition(TestHelpers.SimpleLord(second.LordId, second.Race, LordCategory.Warrior))
            .WithPlayer(first)
            .WithPlayer(second)
            .BuildSession();
        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        await model.World.DispatchCommandAsync(new WorldStartGameCommand());
        WorldScreenViewModel world = new(model, game, new RandomProvider(0));
        game.ShowScreen(world);
        world.CompleteGameStart();

        using JsonDocument unpaired = await ToolAsync("observe", new { }, signed: false);
        Assert.That(Result(unpaired).GetProperty("status").GetString(), Is.EqualTo("connection_required"));
        Assert.That(Result(unpaired).TryGetProperty("snapshot", out _), Is.False);

        await signer.ChallengeAsync(client);
        using JsonDocument firstConnection = await ToolAsync("connect", new { public_key = signer.PublicKey });
        await ApproveAsync(firstConnection);
        using JsonDocument badSignature = await ToolAsync("observe", new { }, tamper: true);
        Assert.That(Result(badSignature).GetProperty("status").GetString(), Is.EqualTo("connection_required"));
        using JsonDocument firstOffer = await ToolAsync("observe", new { });
        Assert.That(firstOffer.RootElement.GetProperty("result").GetProperty("status").GetString(), Is.EqualTo("ready"),
            $"Top screen: {game.TopScreen?.GetType().Name}, ended: {model.Snapshot.IsGameEnded}, busy: {!world.CanDispatchCommand()}");
        string[] regularCommands = CommandNames(firstOffer);
        Assert.That(regularCommands, Does.Not.Contain("quick_save").And.Not.Contain("quick_load"));
        using JsonDocument quickOffer = await ToolAsync("observe", new { quick_actions = true });
        Assert.That(CommandNames(quickOffer), Is.EqualTo(regularCommands.Concat(["quick_save", "quick_load"])));
        string? quickNonce = Result(quickOffer).GetProperty("nonce").GetString();
        using JsonDocument unchanged = await ToolAsync("observe", new { quick_actions = true, if_nonce = quickNonce });
        Assert.That(Result(unchanged).GetProperty("status").GetString(), Is.EqualTo("unchanged"));
        Assert.That(Result(unchanged).GetProperty("nonce").GetString(), Is.EqualTo(quickNonce));
        Assert.That(Result(unchanged).TryGetProperty("snapshot", out _), Is.False);

        using JsonDocument changed = await ToolAsync("observe", new { if_nonce = quickNonce });
        Assert.That(Result(changed).GetProperty("status").GetString(), Is.EqualTo("ready"));
        Assert.That(CommandNames(changed), Is.EqualTo(regularCommands));

        game.ShowDetails(new object());
        using JsonDocument detailsOffer = await ToolAsync("observe", new { });
        Assert.That(Result(detailsOffer).GetProperty("status").GetString(), Is.EqualTo("ready"));
        Assert.That(CommandNames(detailsOffer), Is.EqualTo(regularCommands));
        Assert.That(Result(detailsOffer).TryGetProperty("snapshot", out _), Is.True);
        game.HideDetails();

        AbstractScreenViewModel[] overlays =
        [
            new GameMenuViewModel(model, game),
            new SettingsScreenViewModel(game),
            new BattleLogPopupViewModel([]),
            new TextPromptViewModel(TextSpans.FromText("title"), "message", "", "", 20, _ => Task.CompletedTask),
        ];
        foreach (AbstractScreenViewModel overlay in overlays)
        {
            game.OpenScreen(overlay);
            game.ShowDetails(new object());
            using JsonDocument overlayOffer = await ToolAsync("observe", new { });
            Assert.That(Result(overlayOffer).GetProperty("status").GetString(), Is.EqualTo("ready"), overlay.GetType().Name);
            Assert.That(CommandNames(overlayOffer), Is.EqualTo(regularCommands), overlay.GetType().Name);
            game.CloseScreen(overlay);
        }

        AbstractScreenViewModel[] messages =
        [
            new ObjectiveChangeScreenViewModel("New objective", null),
            ThiefActionResultScreenViewModel.CreateMineSpyDiscovery("Spy", "Lord", "Humans", null),
        ];
        foreach (AbstractScreenViewModel message in messages)
        {
            game.OpenScreen(message);
            game.ShowDetails(new object());
            using JsonDocument messageOffer = await ToolAsync("observe", new { quick_actions = true });
            Assert.That(CommandNames(messageOffer), Is.EqualTo(new[] { "confirm" }));
            using JsonDocument autoplay = await ToolAsync("take_control", new { autoplay = true });
            Assert.That(Result(autoplay).GetProperty("status").GetString(), Is.EqualTo("unavailable"));
            Assert.That(Result(messageOffer).GetProperty("snapshot").GetProperty("dialog").GetProperty("text").GetString(), Is.Not.Empty);
            string? messageNonce = Result(messageOffer).GetProperty("nonce").GetString();
            using JsonDocument confirmed = await SendCommandAsync(messageNonce);
            Assert.That(Result(confirmed).GetProperty("status").GetString(), Is.EqualTo("accepted"));
            Assert.That(message.IsOpen, Is.False);
            using JsonDocument resumedWorld = await ToolAsync("observe", new { });
            Assert.That(CommandNames(resumedWorld), Is.EqualTo(regularCommands));
            using JsonDocument staleMessage = await SendCommandAsync(messageNonce);
            Assert.That(staleMessage.RootElement.GetProperty("error").GetProperty("message").GetString(), Does.Contain("changed"));
        }

        using JsonDocument replayed = await ToolAsync("observe", new { }, replay: true);
        Assert.That(Result(replayed).GetProperty("status").GetString(), Is.EqualTo("connection_required"));
        string? firstNonce = firstOffer.RootElement.GetProperty("result").GetProperty("nonce").GetString();
        Assert.That(world.EndTurnCommand.CanExecute(null), Is.True);
        Assert.That(model.Snapshot.ViewPlayerIsExternal, Is.False);

        await world.EndTurnCommand.ExecuteAsync(null);
        using JsonDocument stale = await SendCommandAsync(firstNonce);
        Assert.That(Result(stale).GetProperty("status").GetString(), Is.EqualTo("player_approval_required"));
        Assert.That(model.Snapshot.WorldState.TurnInfo.CurrentPlayerId, Is.EqualTo(second.Id));

        if (game.TopScreen is HotseatTurnScreenViewModel hotseat)
        {
            hotseat.Close();
        }

        using JsonDocument beforeSecondConsent = await ToolAsync("observe", new { });
        Assert.That(Result(beforeSecondConsent).GetProperty("status").GetString(), Is.EqualTo("player_approval_required"));
        Assert.That(Result(beforeSecondConsent).TryGetProperty("snapshot", out _), Is.False);

        TestAgentSigning otherAgent = new();
        await otherAgent.ChallengeAsync(client);
        using JsonDocument declinedConnection = await ToolAsync("connect", new { public_key = otherAgent.PublicKey }, agent: otherAgent);
        Assert.That(Result(declinedConnection).GetProperty("status").GetString(), Is.EqualTo("pending"));
        Assert.IsOfType<ConfirmPromptViewModel>(game.TopScreen).Close();
        using JsonDocument denied = await ToolAsync("connect", new { public_key = otherAgent.PublicKey }, agent: otherAgent);
        Assert.That(Result(denied).GetProperty("status").GetString(), Is.EqualTo("declined"));
        Assert.That(game.TopScreen, Is.SameAs(world));

        using JsonDocument secondConnection = await ToolAsync("connect", new { public_key = signer.PublicKey });
        await ApproveAsync(secondConnection);
        using JsonDocument outdated = await SendCommandAsync(firstNonce);
        Assert.That(outdated.RootElement.GetProperty("error").GetProperty("message").GetString(), Does.Contain("changed"));

        using JsonDocument secondOffer = await ToolAsync("observe", new { });
        string? secondNonce = secondOffer.RootElement.GetProperty("result").GetProperty("nonce").GetString();
        Assert.That(long.Parse(secondNonce!), Is.GreaterThan(long.Parse(firstNonce!)));
        using JsonDocument accepted = await SendCommandAsync(secondNonce);
        Assert.That(accepted.RootElement.GetProperty("result").GetProperty("status").GetString(), Is.EqualTo("accepted"));
        Assert.That(model.Snapshot.WorldState.TurnInfo.CurrentPlayerId, Is.EqualTo(first.Id));
        Assert.That(model.Snapshot.ViewPlayerIsExternal, Is.False);

        static string[] CommandNames(JsonDocument offer) =>
            Result(offer).GetProperty("snapshot").GetProperty("commands").EnumerateArray()
                .Select(command => command.GetProperty("name").GetString()!).ToArray();

        using JsonDocument approvalForFirstAgain = await ToolAsync("connect", new { public_key = signer.PublicKey });
        Assert.That(Result(approvalForFirstAgain).GetProperty("status").GetString(), Is.EqualTo("approved"));

        using Sandbox sandbox = Sandbox.Create();
        GameSaveStore store = new(sandbox.GetPath("saves"), 10);
        GameSaveMetadata metadata = new("Agent test", GameSaveType.Manual, model.ScenarioId, model.ScenarioName,
            model.Snapshot.WorldState.TurnInfo.TurnNumber, DateTimeOffset.UtcNow);
        GameSaveEntry save = await store.SaveAsync(null, metadata, model.Snapshot.WorldState, agentKeys: model.AgentKeys);
        model.AgentKeys = (await store.TryLoadAsync(save.Id))!.AgentKeys;
        SavedAgentKey saved = model.AgentKeys!.Single();
        Assert.That(saved.Players, Is.EquivalentTo(new[] { first.Id.Value, second.Id.Value }));

        server.Dispose();
        using IDisposable restarted = GameControlServer.Start(game, NullLog.Instance, address);
        using JsonDocument oldSignature = await ToolAsync("observe", new { });
        Assert.That(Result(oldSignature).GetProperty("status").GetString(), Is.EqualTo("connection_required"));
        Assert.That(saved.PublicKey, Is.EqualTo(signer.PublicKey));
        await signer.ChallengeAsync(client);
        using JsonDocument resumed = await ToolAsync("connect", new { public_key = signer.PublicKey });
        Assert.That(Result(resumed).GetProperty("status").GetString(), Is.EqualTo("approved"));
        Assert.That(game.TopScreen, Is.Not.TypeOf<ConfirmPromptViewModel>());

        async Task ApproveAsync(JsonDocument connection)
        {
            JsonElement result = Result(connection);
            Assert.That(result.GetProperty("status").GetString(), Is.EqualTo("pending"));
            string? phrase = result.GetProperty("phrase").GetString();
            ConfirmPromptViewModel prompt = Assert.IsOfType<ConfirmPromptViewModel>(game.TopScreen);
            Assert.That(prompt.Message.Text, Does.Contain(phrase));
            using JsonDocument beforeConsent = await ToolAsync("observe", new { });
            Assert.That(Result(beforeConsent).GetProperty("status").GetString(),
                Is.EqualTo("player_approval_required"));
            await prompt.ConfirmCommand.ExecuteAsync(null);
        }

        static JsonElement Result(JsonDocument response) => response.RootElement.GetProperty("result");

        Task<JsonDocument> SendCommandAsync(string? nonce) => ToolAsync("act", new { nonce, command = 0 });

        Task<JsonDocument> ToolAsync(string name, object arguments, bool signed = true, bool replay = false, bool tamper = false, TestAgentSigning? agent = null)
            => (agent ?? signer).ToolAsync(client, name, arguments, signed, replay, tamper);
    }

    [Test]
    public void ProtobufActPreservesSnapshotAndCommandZero()
    {
        ExternalAct act = new(
            Phase: "world",
            PlayerId: 1,
            Turn: 2,
            Gold: 3,
            DeathMana: 0,
            RuneMana: 0,
            LifeMana: 0,
            InfernalMana: 0,
            GroveMana: 0,
            BattleUnit: null,
            Stacks:
            [
                new ExternalStack(
                    "s",
                    Owner: 1,
                    X: 4,
                    Y: 5,
                    Movement: 6,
                    Own: true,
                    Units: [new ExternalUnit("u", "d", Hp: 7, MaxHp: 10, Level: 1)])
            ],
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
            BattleUnits: [],
            Commands: [new ExternalCommand.EndTurn()]);

        ActRequest request = ExternalActCodec.ToRequest(act);
        Assert.That(request.Snapshot.Phase, Is.EqualTo(Phase.World));
        Assert.That(request.Snapshot.Commands[0].Kind, Is.EqualTo(CommandKind.EndTurn));
        Assert.That(request.Snapshot.Turn, Is.EqualTo(act.Turn));
        Assert.That(ExternalActCodec.ReadDecision(ActResponse.Parser.ParseFrom(new byte[] { 8, 17, 16, 0 })), Is.Zero);
        Assert.Throws<ExternalPlayerException>(() => ExternalActCodec.ReadDecision(new ActResponse { Version = 17 }));
        Assert.That(ActRequest.Parser.ParseFrom(request.ToByteArray()), Is.EqualTo(request));
        Assert.That(request.Snapshot.Stacks[0].Units[0], Is.EqualTo(new UnitView
        {
            Id = "u", Definition = "d", Hp = 7, MaxHp = 10, Level = 1,
        }));
        Assert.That(request.Snapshot.HasBattleUnit, Is.False);
        Assert.That(request.Snapshot.HasReward, Is.False);
    }

    [Test]
    public async Task BattleSnapshotDescribesBothSides()
    {
        WorldMap map = TestHelpers.SimpleMap(3, 1);
        UnitDefinition humanDefinition = TestHelpers.SimpleUnitDefinition("human-unit", maxHitpoints: 60, initiative: 50, damage: 50) with
        {
            Category = UnitCategory.Leader,
            LeaderCategory = UnitLeaderCategory.Fighter,
            Leadership = 6,
            MovementPoints = 6,
            Attack = TestHelpers.SimpleAttack(
                new UnitAttackDefinitionId("human-unit"),
                initiative: 50,
                damage: 50,
                accuracy: 100,
                reach: UnitAttackReach.Adjacent with { NameTextId = new GlobalTextId("Adjacent units") })
        };
        UnitDefinition aiDefinition = TestHelpers.SimpleUnitDefinition("ai-unit", maxHitpoints: 30, initiative: 40, damage: 5) with
        {
            Category = UnitCategory.Leader,
            LeaderCategory = UnitLeaderCategory.Fighter,
            Leadership = 6,
            MovementPoints = 6,
            Attack = TestHelpers.SimpleAttack(
                new UnitAttackDefinitionId("ai-unit"),
                initiative: 40,
                damage: 5,
                accuracy: 100,
                reach: UnitAttackReach.All),
            SecondaryAttack = TestHelpers.SimpleAttack(
                new UnitAttackDefinitionId("poison"),
                initiative: 40,
                damage: 5,
                accuracy: 100,
                reach: UnitAttackReach.Any) with
            {
                Type = UnitAttackType.Poison
            }
        };
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        WorldPlayer ai = TestHelpers.SimplePlayer(new WorldPlayerId(2), WorldRace.Undead, map) with { IsAi = true };
        WorldStack humanStack = TestHelpers.SimpleStack(
            new WorldStackId("HumanStack"),
            human.Id,
            new WorldPosition(0, 0),
            new UnitGrid<WorldUnit>.Builder().Place(TestHelpers.SimpleUnit(new WorldUnitId("human"), humanDefinition), GridPosition.FrontBottom, false).Build(),
            movementPoints: 6);
        WorldStack aiStack = TestHelpers.SimpleStack(
            new WorldStackId("AiStack"),
            ai.Id,
            new WorldPosition(2, 0),
            new UnitGrid<WorldUnit>.Builder().Place(TestHelpers.SimpleUnit(new WorldUnitId("ai"), aiDefinition), GridPosition.FrontBottom, false).Build(),
            movementPoints: 6);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(humanDefinition)
            .WithDefinition(aiDefinition)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithDefinition(TestHelpers.SimpleLord(ai.LordId, ai.Race, LordCategory.Warrior))
            .WithPlayer(ai)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .WithStack(humanStack)
            .WithStack(aiStack)
            .BuildSession();
        BattleUnit ours = TestHelpers.SimpleBattleUnit(
            new BattleUnitId(1),
            new WorldUnitId("human"),
            humanDefinition.Id,
            BattleSide.Attacker,
            hitpoints: 40);
        BattleUnit enemy = TestHelpers.SimpleBattleUnit(
            new BattleUnitId(2),
            new WorldUnitId("ai"),
            aiDefinition.Id,
            BattleSide.Defender,
            hitpoints: 10);
        BattleState battle = new(
            AttackerGrid: new UnitGrid<BattleUnit>.Builder().Place(ours, GridPosition.FrontBottom, false).Build(),
            DefenderGrid: new UnitGrid<BattleUnit>.Builder().Place(enemy, GridPosition.FrontTop, false).Build(),
            CurrentUnitTurn: new BattleUnitTurn(ours.Id, BattleUnitTurnType.Normal),
            TurnQueue: [],
            WaitingQueue: [],
            Items: [],
            CurrentRound: BattleRound.Normal(1),
            Outcome: null,
            Modifiers: BattleModifiers.None,
            Info: TestHelpers.SimpleBattleInfo());

        PreparedAct<IBattleCommand<Empty>> prepared = ExternalObservation.PrepareBattle(
            session.World.State,
            battle,
            session.EngineContext,
            TestGameTextProvider.Instance,
            human.Id);
        Snapshot wireSnapshot = RoundTrip(prepared.Act);

        Assert.That(wireSnapshot.BattleUnits.Any(unit => unit.Id == 1 &&
            unit.Side == Side.Attacker &&
            unit.Own == true &&
            unit.Line == 0 &&
            unit.Flank == 0 &&
            unit.Hp == 40 &&
            unit.MaxHp == 60), Is.True);
        Assert.That(wireSnapshot.BattleUnits.Any(unit => unit.Attack.Contains("Damage: Adjacent units 1 (Melee)", StringComparison.Ordinal)), Is.True);
        Assert.That(wireSnapshot.BattleUnits.Any(unit => unit.Id == 2 &&
            unit.Side == Side.Defender &&
            unit.Own == false &&
            unit.Line == 0 &&
            unit.Flank == 2 &&
            unit.Hp == 10 &&
            unit.MaxHp == 30), Is.True);
        Assert.That(wireSnapshot.BattleUnits.Any(unit => unit.Attack.Contains("Damage: All units 6 (All)", StringComparison.Ordinal)), Is.True);
        Assert.That(wireSnapshot.BattleUnits.Any(unit => unit.Attack.Contains("Poison: Any cell 1 (Ranged)", StringComparison.Ordinal)), Is.True);
        Assert.That(!wireSnapshot.HasReward, Is.True);

        BattleState finished = battle with { Outcome = new BattleOutcome(BattleSide.Attacker) };
        PreparedAct<ExternalCommand> result = ExternalObservation.PrepareBattleResult(
            session.World.State,
            finished,
            session.EngineContext,
            TestGameTextProvider.Instance,
            human.Id);
        Snapshot resultSnapshot = RoundTrip(result.Act);
        string report = ExternalObservation.DescribeBattleResult(
            session.World.State,
            finished,
            session.EngineContext,
            TestGameTextProvider.Instance,
            human.Id,
            "Victory",
            "The fight is over.");

        Assert.That(result.Commands, Has.Count.EqualTo(1));
        Assert.That(result.Commands[0], Is.InstanceOf<ExternalCommand.Confirm>());
        Assert.That(resultSnapshot.Commands.Any(command => command.Kind == CommandKind.Confirm), Is.True);
        Assert.That(report, Does.Contain("Victory"));
        Assert.That(report, Does.Contain("The fight is over."));
        Assert.That(report, Does.Contain("you #1 attacker hp 40/60  Damage: Adjacent units 1 (Melee)"));
        Assert.That(report, Does.Contain("enemy #2 defender hp 10/30  Damage: All units 6 (All)"));
        Assert.That(report, Does.Contain("Poison: Any cell 1 (Ranged)"));

        PreparedAct<ExternalCommand> confirm = ExternalObservation.PrepareConfirm(
            session.World.State,
            human.Id);
        Snapshot confirmSnapshot = RoundTrip(confirm.Act);

        Assert.That(confirm.Commands, Has.Count.EqualTo(1));
        Assert.That(confirm.Commands[0], Is.InstanceOf<ExternalCommand.Confirm>());
        Assert.That(confirmSnapshot.Phase == Phase.World, Is.True);
        Assert.That(confirmSnapshot.Commands.Any(command => command.Kind == CommandKind.Confirm), Is.True);
        Assert.That(confirmSnapshot.Stacks.Count == 0, Is.True);
        Assert.That(!confirmSnapshot.HasReward, Is.True);
        Assert.That(confirmSnapshot.BattleUnits.Count == 0, Is.True);

        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        await model.World.DispatchCommandAsync(new WorldStartGameCommand());
        using GameViewModel game = new TestGameViewModelBuilder().Build();
        WorldScreenViewModel worldScreen = new(model, game, new RandomProvider(0));
        game.ShowScreen(worldScreen);
        worldScreen.CompleteGameStart();
        await model.RunAsync(() => session.StartBattle(new BattleSession(
            session.EngineContext, battle, NullBattleUnitUpgradeResolver.Instance, _ => { },
            isAttackerAi: false, isDefenderAi: true, canAutoResolve: true, new WorldPosition(0, 0))));
        using GameControlServer server = new(game, NullLog.Instance);
        Assert.That(server.GetPlayableScreen(), Is.Null, "A live battle must never fall back to the world screen.");
        BattleScreenViewModel battleScreen = new(model, model.ActiveBattle!, game,
            new TestMetadataProviderBuilder()
                .WithAnimation(new AssetAnimationKey.BattleUnit(humanDefinition.Id, AssetAnimationKey.BattleUnitPose.Idle, BattleSide.Attacker) { ModId = null }, new AssetAnimationMetadata(1, 80, 120, 0, 0, null, null))
                .WithAnimation(new AssetAnimationKey.BattleUnit(aiDefinition.Id, AssetAnimationKey.BattleUnitPose.Idle, BattleSide.Defender) { ModId = null }, new AssetAnimationMetadata(1, 80, 120, 0, 0, null, null))
                .Build(), NullAssetPreloader.Instance,
            MusicQueue.Create([new AssetSoundKey.BattleMusic(Variant: 0) { ModId = null }], isLooping: true), new RandomProvider(0));
        game.OpenScreen(battleScreen);
        await battleScreen.CompleteTransitionAsync();
        Assert.That(server.GetPlayableScreen(), Is.SameAs(battleScreen));
        game.OpenScreen(new BattleLogPopupViewModel([]));
        game.ShowDetails(new object());
        Assert.That(server.GetPlayableScreen(), Is.SameAs(battleScreen));
        Assert.That(model.PrepareExternalBattleTurn(model.Snapshot).Act.Phase, Is.EqualTo("battle"));
        game.CloseScreen(battleScreen);
    }

    [Test]
    public async Task WorldSnapshotOffersCityHealingAndBuilding()
    {
        WorldMap map = TestHelpers.SimpleMap(6, 6);
        UnitDefinition soldierDefinition = TestHelpers.SimpleUnitDefinition("soldier", maxHitpoints: 100, initiative: 40, damage: 10) with
        {
            HealCost = new WorldResourceSet(1, 0, 0, 0, 0, 0),
            ReviveCost = new WorldResourceSet(50, 0, 0, 0, 0, 0)
        };
        WorldPlayerBuildingDefinition temple = TestHelpers.SimpleBuildingDefinition(
            new WorldPlayerBuildingDefinitionId("temple"), WorldPlayerBuildingCategory.Heal) with
        {
            NameTextId = new GlobalTextId("Temple")
        };
        WorldPlayerBuildingDefinition barracks = TestHelpers.SimpleBuildingDefinition(
            new WorldPlayerBuildingDefinitionId("barracks"), WorldPlayerBuildingCategory.Unit) with
        {
            NameTextId = new GlobalTextId("Barracks"),
            Cost = new WorldResourceSet(100, 0, 0, 0, 0, 0)
        };
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map) with
        {
            Resources = new WorldResourceSet(500, 0, 0, 0, 0, 0),
            Buildings = new WorldPlayerBuildings([temple.Id, barracks.Id], [temple.Id])
        };
        UnitDefinition leaderDefinition = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 6, leadership: 3);
        WorldUnit wounded = TestHelpers.SimpleUnit(new WorldUnitId("wounded"), soldierDefinition) with { Hitpoints = 30 };
        WorldUnit dead = TestHelpers.SimpleUnit(new WorldUnitId("dead"), soldierDefinition) with { Hitpoints = 0 };
        WorldUnit leader = TestHelpers.SimpleUnit(new WorldUnitId("leader"), leaderDefinition);
        WorldUnit armyUnit = TestHelpers.SimpleUnit(new WorldUnitId("army-unit"), soldierDefinition) with { Hitpoints = 20 };
        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            human.Id,
            new WorldPosition(4, 4),
            new UnitGrid<WorldUnit>.Builder()
                .Place(wounded, GridPosition.FrontBottom, false)
                .Place(dead, GridPosition.BackBottom, false)
                .Build()) with
        {
            NameTextId = new ScenarioTextId("Capital")
        };
        WorldStack stack = TestHelpers.SimpleStack(
            new WorldStackId("army"),
            human.Id,
            new WorldPosition(4, 4),
            new UnitGrid<WorldUnit>.Builder()
                .Place(leader, GridPosition.BackBottom, false)
                .Place(armyUnit, GridPosition.FrontBottom, false)
                .Build(),
            movementPoints: 0);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(soldierDefinition)
            .WithDefinition(leaderDefinition)
            .WithDefinition(temple)
            .WithDefinition(barracks)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithCapital(capital)
            .WithStack(stack)
            .BuildSession();
        PreparedAct<IWorldCommand<Empty>> prepared = ExternalObservation.PrepareWorld(
            session.World.State,
            session.EngineContext,
            TestGameTextProvider.Instance,
            human.Id);
        Snapshot wireSnapshot = RoundTrip(prepared.Act);

        Assert.That(wireSnapshot.Cities.Any(city => city.Name == "Capital"), Is.True);
        Assert.That(wireSnapshot.Cities.Any(city => city.X == capital.Footprint.TopLeft.X && city.Y == capital.Footprint.TopLeft.Y &&
            city.EntranceX == capital.Entrance.X && city.EntranceY == capital.Entrance.Y), Is.True);
        Assert.That(wireSnapshot.Stacks.SelectMany(stack => stack.Units).Concat(wireSnapshot.Cities.SelectMany(city => city.Units)).Any(unit => unit.Id == "wounded" &&
            unit.Definition == "soldier" &&
            unit.Hp == 30 &&
            unit.MaxHp == 100 &&
            unit.Level == 1), Is.True);
        Assert.That(wireSnapshot.Stacks.SelectMany(stack => stack.Units).Concat(wireSnapshot.Cities.SelectMany(city => city.Units)).Any(unit => unit.Id == "dead" &&
            unit.Definition == "soldier" &&
            unit.Hp == 0 &&
            unit.MaxHp == 100 &&
            unit.Level == 1), Is.True);
        Assert.That(wireSnapshot.Buildings.Count == 2 &&
            wireSnapshot.Buildings[0].Id == "barracks" &&
            wireSnapshot.Buildings[0].Name == "Barracks" &&
            wireSnapshot.Buildings[0].Cost == "100 gold" &&
            wireSnapshot.Buildings[0].Acquired == false &&
            wireSnapshot.Buildings[1].Id == "temple" &&
            wireSnapshot.Buildings[1].Name == "Temple" &&
            wireSnapshot.Buildings[1].Cost == "0 gold" &&
            wireSnapshot.Buildings[1].Acquired == true, Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.HealUnit &&
            command.HealUnit.Unit == "wounded" &&
            command.HealUnit.Group.Kind == UnitGroupKind.City &&
            command.HealUnit.Group.Id == "cap"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.ResurrectUnit &&
            command.ResurrectUnit.Unit == "dead" &&
            command.ResurrectUnit.Group.Kind == UnitGroupKind.City &&
            command.ResurrectUnit.Group.Id == "cap"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.HealUnit &&
            command.HealUnit.Unit == "army-unit" &&
            command.HealUnit.Group.Kind == UnitGroupKind.Stack &&
            command.HealUnit.Group.Id == "army"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.Build &&
            command.Build.Building == "barracks" &&
            command.Build.Title == "Barracks" &&
            command.Build.Cost == "100 gold"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.HealUnit &&
            command.HealUnit.Unit == "dead"), Is.False);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.ResurrectUnit &&
            command.ResurrectUnit.Unit == "wounded"), Is.False);

        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        int buildIndex = IndexOf(prepared.Commands, command => command is WorldConstructBuildingCommand);
        int healCityIndex = IndexOf(prepared.Commands, command => command is WorldHealUnitCommand
        {
            Group: WorldUnitGroup.Fortification { FortificationId.Value: "cap" },
            UnitId.Value: "wounded"
        });
        int resurrectCityIndex = IndexOf(prepared.Commands, command => command is WorldResurrectUnitCommand
        {
            Group: WorldUnitGroup.Fortification { FortificationId.Value: "cap" },
            UnitId.Value: "dead"
        });
        int healStackIndex = IndexOf(prepared.Commands, command => command is WorldHealUnitCommand
        {
            Group: WorldUnitGroup.Stack { StackId.Value: "army" },
            UnitId.Value: "army-unit"
        });

        Assert.That(await model.World.DispatchCommandAsync(prepared.CommandAt(buildIndex)), Has.Property("Failed").False);
        Assert.That(await model.World.DispatchCommandAsync(prepared.CommandAt(healCityIndex)), Has.Property("Failed").False);
        Assert.That(await model.World.DispatchCommandAsync(prepared.CommandAt(resurrectCityIndex)), Has.Property("Failed").False);
        Assert.That(await model.World.DispatchCommandAsync(prepared.CommandAt(healStackIndex)), Has.Property("Failed").False);

        WorldPlayer updated = model.World.State.Players[human.Id];
        Assert.That(updated.Resources.Gold, Is.EqualTo(200));
        Assert.That(updated.Buildings.Acquired, Does.Contain(barracks.Id));
        Assert.That(updated.TurnActions.BuildingConstructed, Is.True);
        Assert.That(model.World.State.Fortifications[capital.Id].Garrison.GetUnits().Any(entry =>
            entry.Unit.Id == new WorldUnitId("wounded") && entry.Unit.Hitpoints == 100), Is.True);
        Assert.That(model.World.State.Fortifications[capital.Id].Garrison.GetUnits().Any(entry =>
            entry.Unit.Id == new WorldUnitId("dead") && entry.Unit.Hitpoints > 0), Is.True);
        Assert.That(model.World.State.Stacks[stack.Id].Units.GetUnits().Any(entry =>
            entry.Unit.Id == new WorldUnitId("army-unit") && entry.Unit.Hitpoints == 100), Is.True);

        static int IndexOf(IReadOnlyList<IWorldCommand<Empty>> commands, Func<IWorldCommand<Empty>, bool> match)
        {
            for (int index = 0; index < commands.Count; index++)
            {
                if (match(commands[index]))
                {
                    return index;
                }
            }

            return -1;
        }
    }

    [Test]
    public async Task WorldSnapshotIncludesMapObjectsAndSiteActions()
    {
        WorldMap map = TestHelpers.SimpleMap(8, 8);
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        UnitDefinition leaderDefinition = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 20, leadership: 3);
        IGameDefinitionProvider stackDefinitions = new TestGameDefinitionProviderBuilder()
            .AddUnit(leaderDefinition)
            .Build();
        WorldMerchantSite site = new(
            Id: new WorldSiteId("merchant"),
            Footprint: new WorldFootprint(new WorldPosition(2, 2), 3, 3),
            Variant: new WorldObjectVariant(0),
            TitleTextId: new ScenarioTextId("Merchant"),
            GreetingTextId: new ScenarioTextId("Greeting"),
            Items: [],
            VisitorIds: [],
            AiPriority: 3);
        WorldBag bag = new(
            Id: new WorldBagId("bag1"),
            Position: new WorldPosition(5, 5),
            Variant: new WorldObjectVariant(0),
            Inventory: WorldInventory.Empty,
            AiPriority: 0);
        WorldStack stack = TestHelpers.SimpleStack(
            new WorldStackId("stack"),
            human.Id,
            new WorldPosition(5, 6),
            TestHelpers.StackUnitGrid(stackDefinitions, [(TestHelpers.SimpleUnit(new WorldUnitId("leader"), leaderDefinition), GridPosition.FrontBottom)]),
            movementPoints: 20);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(leaderDefinition)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithSite(site)
            .WithBag(bag)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .WithStack(stack)
            .BuildSession();

        PreparedAct<IWorldCommand<Empty>> prepared = ExternalObservation.PrepareWorld(
            session.World.State,
            session.EngineContext,
            TestGameTextProvider.Instance,
            human.Id);
        Snapshot wireSnapshot = RoundTrip(prepared.Act);

        Assert.That(wireSnapshot.Map is not null &&
            wireSnapshot.Map.Width == 8 &&
            wireSnapshot.Map.Height == 8 &&
            wireSnapshot.Map.Rows.Count == 8 &&
            wireSnapshot.Map.Rows[0] == "1414141414141414" &&
            wireSnapshot.Map.Rows[2] == "1414525252141414" &&
            wireSnapshot.Map.Rows[5] == "14141414145D1414" &&
            wireSnapshot.Map.Rows[6] == "1414141414011414", Is.True);
        Assert.That(wireSnapshot.Objects.Any(item => item.Kind == "merchant" &&
            item.Name == "Merchant"), Is.True);
        Assert.That(wireSnapshot.Objects.Any(item => item.Kind == "bag"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.PickUpBag &&
            command.PickUpBag.Stack == "stack" &&
            command.PickUpBag.Bag == "bag1" &&
            command.PickUpBag.X == 5 &&
            command.PickUpBag.Y == 5), Is.True);
        var path = new WorldGetPathCommand(stack.Id, site.Entrance, AvoidBattles: false)
            .Execute(session.World.State, session.EngineContext);
        Assert.That(path.Failed, Is.False);
        Assert.That(path.Data?.Path.Cost, Is.Positive);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.VisitSite &&
            command.VisitSite.Stack == "stack" && command.VisitSite.Site == "merchant" &&
            command.VisitSite.Title == $"Merchant [{path.Data.Path.Cost} MP]"), Is.True);
        Assert.That(prepared.Commands.Any(command => command is WorldPickUpBagCommand), Is.True);
        Assert.That(prepared.Commands.Any(command => command is WorldMoveStackCommand), Is.True);
    }

    [Test]
    public async Task WorldSnapshotOffersSpellResearchAndCastTargets()
    {
        WorldMap map = TestHelpers.SimpleMap(3, 3);
        WorldSpellDefinitionId learnId = new("learn");
        WorldSpellDefinitionId priceyId = new("pricey");
        WorldSpellDefinitionId fogId = new("fog");
        WorldSpellDefinitionId mistId = new("mist");
        WorldSpellDefinitionId restoreId = new("restore");
        WorldSpellDefinitionId costlyId = new("costly");
        WorldPlayerBuildingDefinitionId guildId = new("MageGuild");
        WorldPlayerBuildingDefinition guild = new(
            Id: guildId,
            NameTextId: new GlobalTextId("Mage guild"),
            DescriptionTextId: new GlobalTextId("description"),
            RequiredId: null,
            Category: WorldPlayerBuildingCategory.Spell,
            UnitBranch: null,
            IsSideshow: false,
            Level: 1,
            Cost: WorldResourceSet.Empty,
            UnitIds: []);
        WorldSpellDefinition learn = TestHelpers.SimpleSpellDefinition(learnId, new WorldRestoreMovementSpellEffect(50)) with
        {
            NameTextId = new GlobalTextId("Restoration"),
            DescriptionTextId = new GlobalTextId("Restores movement")
        };
        WorldSpellDefinition pricey = TestHelpers.SimpleSpellDefinition(priceyId, new WorldRestoreMovementSpellEffect(50));
        WorldSpellDefinition fog = TestHelpers.SimpleSpellDefinition(fogId, new WorldFogSpellEffect()) with
        {
            NameTextId = new GlobalTextId("Veil"),
            DescriptionTextId = new GlobalTextId("Covers the land"),
            AreaRadius = 1
        };
        WorldSpellDefinition mist = TestHelpers.SimpleSpellDefinition(mistId, new WorldFogSpellEffect()) with
        {
            NameTextId = new GlobalTextId("Mist"),
            DescriptionTextId = new GlobalTextId("The whole land"),
            AreaRadius = null
        };
        WorldSpellDefinition restore = TestHelpers.SimpleSpellDefinition(restoreId, new WorldRestoreMovementSpellEffect(50)) with
        {
            NameTextId = new GlobalTextId("Restoration"),
            DescriptionTextId = new GlobalTextId("Restores movement"),
            AreaRadius = 0
        };
        WorldSpellDefinition costly = TestHelpers.SimpleSpellDefinition(costlyId, new WorldFogSpellEffect()) with
        {
            CastingCost = new WorldResourceSet(100000, 0, 0, 0, 0, 0)
        };
        UnitDefinition leaderDefinition = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 10, leadership: 3);
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map) with
        {
            Resources = new WorldResourceSet(500, 0, 0, 0, 0, 0),
            Buildings = new WorldPlayerBuildings([], [guildId]),
            Spellbook = new WorldPlayerSpellbook([learnId, priceyId], [fogId, mistId, restoreId, costlyId])
        };
        WorldPlayer enemy = TestHelpers.SimplePlayer(new WorldPlayerId(2), WorldRace.Undead, map) with { IsAi = true };
        WorldStack ours = TestHelpers.SimpleStack(
            new WorldStackId("ours"),
            human.Id,
            new WorldPosition(0, 0),
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("our-leader"), leaderDefinition), GridPosition.FrontBottom, false)
                .Build(),
            movementPoints: 0);
        WorldStack theirs = TestHelpers.SimpleStack(
            new WorldStackId("enemy"),
            enemy.Id,
            new WorldPosition(2, 2),
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("enemy-leader"), leaderDefinition), GridPosition.FrontBottom, false)
                .Build(),
            movementPoints: 0);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(leaderDefinition)
            .WithDefinition(guild)
            .WithDefinition(learn)
            .WithDefinition(pricey)
            .WithDefinition(fog)
            .WithDefinition(mist)
            .WithDefinition(restore)
            .WithDefinition(costly)
            .WithResearchableSpell(new WorldSpellResearchCost(human.LordId, learnId, new WorldResourceSet(200, 0, 0, 0, 0, 0)))
            .WithResearchableSpell(new WorldSpellResearchCost(human.LordId, priceyId, new WorldResourceSet(100000, 0, 0, 0, 0, 0)))
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithDefinition(TestHelpers.SimpleLord(enemy.LordId, enemy.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithPlayer(enemy)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .WithStack(ours)
            .WithStack(theirs)
            .BuildSession();

        PreparedAct<IWorldCommand<Empty>> prepared = ExternalObservation.PrepareWorld(
            session.World.State,
            session.EngineContext,
            TestGameTextProvider.Instance,
            human.Id);
        Snapshot wireSnapshot = RoundTrip(prepared.Act);

        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.ResearchSpell &&
            command.ResearchSpell.Spell == "learn" &&
            command.ResearchSpell.Title == "Restoration" &&
            command.ResearchSpell.Description == "Restores movement" &&
            command.ResearchSpell.Cost == "200 gold"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => (command.Kind == CommandKind.ResearchSpell && command.ResearchSpell.Spell == "pricey") ||
            (command.Kind == CommandKind.CastSpell && command.CastSpell.Spell == "pricey")), Is.False);
        Assert.That(wireSnapshot.Commands.Any(command => (command.Kind == CommandKind.ResearchSpell && command.ResearchSpell.Spell == "costly") ||
            (command.Kind == CommandKind.CastSpell && command.CastSpell.Spell == "costly")), Is.False);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.CastSpell &&
            command.CastSpell.Spell == "fog" &&
            command.CastSpell.Title == "Veil" &&
            command.CastSpell.Description == "Covers the land" &&
            command.CastSpell.Cost == "0 gold" &&
            command.CastSpell.HasX &&
            command.CastSpell.X == 0 &&
            command.CastSpell.HasY &&
            command.CastSpell.Y == 0 &&
            command.CastSpell.Affects == "own stack ours"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.CastSpell &&
            command.CastSpell.Spell == "fog" &&
            command.CastSpell.Title == "Veil" &&
            command.CastSpell.Description == "Covers the land" &&
            command.CastSpell.Cost == "0 gold" &&
            command.CastSpell.HasX &&
            command.CastSpell.X == 1 &&
            command.CastSpell.HasY &&
            command.CastSpell.Y == 1 &&
            command.CastSpell.Affects == "own stack ours, enemy stack enemy"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.CastSpell &&
            command.CastSpell.Spell == "fog" &&
            command.CastSpell.Title == "Veil" &&
            command.CastSpell.Description == "Covers the land" &&
            command.CastSpell.Cost == "0 gold" &&
            command.CastSpell.HasX &&
            command.CastSpell.X == 2 &&
            command.CastSpell.HasY &&
            command.CastSpell.Y == 2 &&
            command.CastSpell.Affects == "enemy stack enemy"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.CastSpell &&
            command.CastSpell.Spell == "mist" &&
            command.CastSpell.Title == "Mist" &&
            command.CastSpell.Description == "The whole land" &&
            command.CastSpell.Cost == "0 gold" &&
            !command.CastSpell.HasX &&
            !command.CastSpell.HasY &&
            command.CastSpell.Affects == ""), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.CastSpell &&
            command.CastSpell.Spell == "restore" &&
            command.CastSpell.Title == "Restoration" &&
            command.CastSpell.Description == "Restores movement" &&
            command.CastSpell.Cost == "0 gold" &&
            command.CastSpell.HasX &&
            command.CastSpell.X == 0 &&
            command.CastSpell.HasY &&
            command.CastSpell.Y == 0 &&
            command.CastSpell.Affects == "own stack ours"), Is.True);
        Assert.That(prepared.Commands.Count(command => command is WorldCastSpellCommand cast && cast.SpellId == fogId), Is.EqualTo(9));
        Assert.That(prepared.Commands.Count(command => command is WorldCastSpellCommand cast && cast.SpellId == restoreId), Is.EqualTo(1));
        Assert.That(prepared.Commands.Count(command => command is WorldCastSpellCommand cast && cast.SpellId == mistId && cast.Target is null), Is.EqualTo(1));

        int researchIndex = -1;
        int castIndex = -1;

        for (int index = 0; index < prepared.Commands.Count; index++)
        {
            if (prepared.Commands[index] is WorldResearchSpellCommand research && research.SpellId == learnId)
            {
                researchIndex = index;
            }

            if (prepared.Commands[index] is WorldCastSpellCommand cast &&
                cast.SpellId == fogId &&
                cast.Target?.Center == new WorldPosition(1, 1))
            {
                castIndex = index;
            }
        }

        Assert.That(researchIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(castIndex, Is.GreaterThan(researchIndex));

        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        Assert.That(await model.World.DispatchCommandAsync(prepared.CommandAt(researchIndex)), Has.Property("Failed").False);
        Assert.That(session.World.State.Players[human.Id].Spellbook.Acquired, Does.Contain(learnId));
        Assert.That(await model.World.DispatchCommandAsync(prepared.CommandAt(castIndex)), Has.Property("Failed").False);
    }

    [Test]
    public async Task WorldSnapshotOffersAttacksOnVisibleEnemies()
    {
        WorldMap map = TestHelpers.SimpleMap(4, 4);
        UnitDefinition soldierDefinition = TestHelpers.SimpleUnitDefinition("soldier", maxHitpoints: 100, initiative: 40, damage: 10);
        UnitDefinition leaderDefinition = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 6, leadership: 3);
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        WorldPlayer enemy = TestHelpers.SimplePlayer(new WorldPlayerId(2), WorldRace.Undead, map) with { IsAi = true };
        WorldStack ours = TestHelpers.SimpleStack(
            new WorldStackId("ours"),
            human.Id,
            new WorldPosition(0, 0),
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("our-leader"), leaderDefinition), GridPosition.BackBottom, false)
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("our-soldier"), soldierDefinition), GridPosition.FrontBottom, false)
                .Build(),
            movementPoints: 6);
        WorldStack theirs = TestHelpers.SimpleStack(
            new WorldStackId("enemy"),
            enemy.Id,
            new WorldPosition(1, 0),
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("enemy-leader"), leaderDefinition), GridPosition.BackBottom, false)
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("enemy-soldier"), soldierDefinition), GridPosition.FrontBottom, false)
                .Build(),
            movementPoints: 0);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(soldierDefinition)
            .WithDefinition(leaderDefinition)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithDefinition(TestHelpers.SimpleLord(enemy.LordId, enemy.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithPlayer(enemy)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .WithStack(ours)
            .WithStack(theirs)
            .BuildSession();
        PreparedAct<IWorldCommand<Empty>> prepared = ExternalObservation.PrepareWorld(
            session.World.State,
            session.EngineContext,
            TestGameTextProvider.Instance,
            human.Id);
        Snapshot wireSnapshot = RoundTrip(prepared.Act);

        Assert.That(wireSnapshot.Stacks.SelectMany(stack => stack.Units).Concat(wireSnapshot.Cities.SelectMany(city => city.Units)).Any(unit => unit.Id == "enemy-leader" &&
            unit.Definition == "leader" &&
            unit.Hp == 100 &&
            unit.MaxHp == 100 &&
            unit.Level == 1), Is.True);
        Assert.That(wireSnapshot.Stacks.SelectMany(stack => stack.Units).Concat(wireSnapshot.Cities.SelectMany(city => city.Units)).Any(unit => unit.Id == "enemy-soldier" &&
            unit.Definition == "soldier" &&
            unit.Hp == 100 &&
            unit.MaxHp == 100 &&
            unit.Level == 1), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.AttackStack &&
            command.AttackStack.Stack == "ours" &&
            command.AttackStack.Target == "enemy"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.MoveStack &&
            command.MoveStack.Stack == "ours" &&
            command.MoveStack.X == 1 &&
            command.MoveStack.Y == 0), Is.False);

        int attackIndex = IndexOf(prepared.Commands, command =>
            command is WorldMoveStackCommand move &&
            move.StackId == new WorldStackId("ours") &&
            move.TargetPosition == new WorldPosition(1, 0));
        Assert.That(attackIndex, Is.GreaterThanOrEqualTo(0));

        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        Assert.That(await model.World.DispatchCommandAsync(prepared.CommandAt(attackIndex)), Has.Property("Failed").False);

        static int IndexOf(IReadOnlyList<IWorldCommand<Empty>> commands, Func<IWorldCommand<Empty>, bool> match)
        {
            for (int index = 0; index < commands.Count; index++)
            {
                if (match(commands[index]))
                {
                    return index;
                }
            }

            return -1;
        }
    }

    [Test]
    public async Task WorldSnapshotOffersAttacksOnUnexploredRuins()
    {
        WorldMap map = TestHelpers.SimpleMap(6, 6);
        UnitDefinition soldierDefinition = TestHelpers.SimpleUnitDefinition("soldier", maxHitpoints: 100, initiative: 40, damage: 10);
        UnitDefinition leaderDefinition = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 10, leadership: 3);
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        WorldStack ours = TestHelpers.SimpleStack(
            new WorldStackId("ours"),
            human.Id,
            new WorldPosition(4, 4),
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("our-leader"), leaderDefinition), GridPosition.BackBottom, false)
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("our-soldier"), soldierDefinition), GridPosition.FrontBottom, false)
                .Build(),
            movementPoints: 10);
        WorldRuin ruin = new(
            Id: new WorldFortificationId("ruin1"),
            NameTextId: new ScenarioTextId("Ruins"),
            Footprint: FortificationCalculator.CreateFootprint(new WorldPosition(2, 2), FortificationCalculator.RuinFootprint),
            Variant: new WorldObjectVariant(0),
            Garrison: new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("ruin-guard"), soldierDefinition), GridPosition.FrontBottom, false)
                .Build(),
            Resources: new WorldResourceSet(200, 0, 0, 0, 0, 0),
            Item: null,
            LooterId: null,
            AiPriority: 3);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(soldierDefinition)
            .WithDefinition(leaderDefinition)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .WithStack(ours)
            .WithRuin(ruin)
            .BuildSession();
        PreparedAct<IWorldCommand<Empty>> prepared = ExternalObservation.PrepareWorld(
            session.World.State,
            session.EngineContext,
            TestGameTextProvider.Instance,
            human.Id);
        Snapshot wireSnapshot = RoundTrip(prepared.Act);

        Assert.That(wireSnapshot.Ruins.Count == 1 &&
            wireSnapshot.Ruins[0].Id == "ruin1" &&
            wireSnapshot.Ruins[0].Name == "Ruins" &&
            wireSnapshot.Ruins[0].X == 2 &&
            wireSnapshot.Ruins[0].Y == 2, Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.AttackRuin &&
            command.AttackRuin.Stack == "ours" &&
            command.AttackRuin.Target == "ruin1"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.MoveStack &&
            command.MoveStack.Stack == "ours" &&
            command.MoveStack.X == 2 &&
            command.MoveStack.Y == 2), Is.False);

        int attackIndex = IndexOf(prepared.Commands, command =>
            command is WorldMoveStackCommand move &&
            move.StackId == new WorldStackId("ours") &&
            move.TargetPosition == new WorldPosition(2, 2));
        Assert.That(attackIndex, Is.GreaterThanOrEqualTo(0));

        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        Assert.That(await model.World.DispatchCommandAsync(prepared.CommandAt(attackIndex)), Has.Property("Failed").False);

        static int IndexOf(IReadOnlyList<IWorldCommand<Empty>> commands, Func<IWorldCommand<Empty>, bool> match)
        {
            for (int index = 0; index < commands.Count; index++)
            {
                if (match(commands[index]))
                {
                    return index;
                }
            }

            return -1;
        }
    }

    [Test]
    public async Task LeaderUpgradeScreenOffersChoicesToTheAgent()
    {
        WorldMap map = TestHelpers.SimpleMap(3, 1);
        UnitDefinition leaderDefinition = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 6, leadership: 5);
        UnitModifierDefinition banner = TestHelpers.SimpleModifier("banner") with
        {
            Effects = TestHelpers.SimpleModifierEffects() with
            {
                LeaderAbilities = LeaderAbility.BannerUse,
                Leadership = new UnitStatModifier(1, 0, 0)
            }
        };
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Undead, map);
        WorldStack stack = TestHelpers.SimpleStack(
            new WorldStackId("army"),
            human.Id,
            new WorldPosition(0, 0),
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("leader"), leaderDefinition) with { Level = 2 },
                    GridPosition.FrontBottom, false)
                .Build(),
            movementPoints: 6) with
        {
            PendingLeaderUpgrades = 1
        };
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(leaderDefinition)
            .WithUnitDynamicUpgrade(new UnitDynamicUpgradeDefinition(
                leaderDefinition.Id,
                UpgradeChangeLevel: 3,
                UnitDynamicUpgrade.Empty,
                UnitDynamicUpgrade.Empty))
            .WithDefinition(banner)
            .WithLeaderUpgrade(new LeaderUpgradeDefinition(
                human.LordId,
                banner.Id,
                MinLevel: 2,
                LeaderCategory: null,
                Priority: 80,
                new GlobalTextId("Banner"),
                new GlobalTextId("Raises leadership")))
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithStack(stack)
            .BuildSession();
        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        await model.World.DispatchCommandAsync(new WorldStartGameCommand());
        using GameViewModel game = new TestGameViewModelBuilder().Build();
        WorldScreenViewModel world = new(model, game, new RandomProvider(0));
        game.ShowScreen(world);
        world.CompleteGameStart();
        LeaderUpgradeViewModel upgrade = new(model, game, stack.Id);
        game.OpenScreen(upgrade);
        GameControlServer server = new(game, NullLog.Instance);

        Assert.That(server.GetPlayableScreen(), Is.SameAs(upgrade));
        PreparedAct<IWorldCommand<Empty>> prepared = model.PrepareExternalLeaderUpgradeTurn(model.Snapshot, stack.Id);
        Snapshot wireSnapshot = RoundTrip(prepared.Act);
        Assert.That(wireSnapshot.LeaderUpgrade is not null &&
            wireSnapshot.LeaderUpgrade.Stack == "army", Is.True);
        Assert.That(wireSnapshot.LeaderUpgrade.Options.Any(option => option.Upgrade == "banner" &&
            option.Name == "Banner" &&
            option.Description == "Raises leadership" &&
            option.Recommended == true &&
            option.Available == true &&
            option.Error == ""), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.LearnLeaderUpgrade &&
            command.LearnLeaderUpgrade.Stack == "army" &&
            command.LearnLeaderUpgrade.Upgrade == "banner" &&
            command.LearnLeaderUpgrade.Title == "Banner"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.PostponeLeaderUpgrade &&
            command.PostponeLeaderUpgrade.Stack == "army"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.EndTurn), Is.False);

        int learnIndex = IndexOf(prepared.Commands, command => command is WorldSelectLeaderUpgradeCommand);
        Assert.That(learnIndex, Is.GreaterThanOrEqualTo(0));
        await upgrade.ExecuteExternalCommandAsync(prepared.CommandAt(learnIndex));

        Assert.That(model.World.State.Stacks[stack.Id].PendingLeaderUpgrades, Is.EqualTo(0));
        Assert.That(model.World.State.Stacks[stack.Id].Units.GetUnits().Single(entry =>
            entry.Unit.Id == new WorldUnitId("leader")).Unit.Modifiers, Does.Contain(
            UnitModifier.Permanent(banner.Id)));
        Assert.That(upgrade.IsOpen, Is.False);
        Assert.That(server.GetPlayableScreen(), Is.SameAs(world));

        static int IndexOf(IReadOnlyList<IWorldCommand<Empty>> commands, Func<IWorldCommand<Empty>, bool> match)
        {
            for (int index = 0; index < commands.Count; index++)
            {
                if (match(commands[index]))
                {
                    return index;
                }
            }

            return -1;
        }
    }

    [Test]
    public async Task HotseatTurnScreenAsksTheAgentToContinue()
    {
        WorldMap map = TestHelpers.SimpleMap(3, 1);
        UnitDefinition humanDefinition = TestHelpers.SimpleUnitDefinition("human-unit", maxHitpoints: 100, initiative: 50, damage: 50) with
        {
            Category = UnitCategory.Leader,
            LeaderCategory = UnitLeaderCategory.Fighter,
            Leadership = 6,
            MovementPoints = 6
        };
        WorldPlayer first = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        WorldPlayer second = TestHelpers.SimplePlayer(new WorldPlayerId(2), WorldRace.Undead, map);
        WorldStack firstStack = TestHelpers.SimpleStack(
            new WorldStackId("FirstStack"),
            first.Id,
            new WorldPosition(0, 0),
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("first"), humanDefinition),
                    GridPosition.FrontBottom, false)
                .Build(),
            movementPoints: 6);
        WorldStack secondStack = TestHelpers.SimpleStack(
            new WorldStackId("SecondStack"),
            second.Id,
            new WorldPosition(2, 0),
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("second"), humanDefinition),
                    GridPosition.FrontBottom, false)
                .Build(),
            movementPoints: 6);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(humanDefinition)
            .WithDefinition(TestHelpers.SimpleLord(first.LordId, first.Race, LordCategory.Warrior))
            .WithDefinition(TestHelpers.SimpleLord(second.LordId, second.Race, LordCategory.Warrior))
            .WithPlayer(first)
            .WithPlayer(second)
            .WithStack(firstStack)
            .WithStack(secondStack)
            .BuildSession();
        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        await model.World.DispatchCommandAsync(new WorldStartGameCommand());
        using GameViewModel game = new TestGameViewModelBuilder().Build();
        WorldScreenViewModel world = new(model, game, new RandomProvider(0));
        game.ShowScreen(world);
        world.CompleteGameStart();
        await world.EndTurnCommand.ExecuteAsync(null);

        HotseatTurnScreenViewModel hotseat = Assert.IsOfType<HotseatTurnScreenViewModel>(game.TopScreen);
        GameControlServer server = new(game, NullLog.Instance);

        Assert.That(server.GetPlayableScreen(), Is.SameAs(hotseat));
        PreparedAct<IWorldCommand<Empty>> prepared = model.PrepareExternalHotseatTurn(
            model.Snapshot, hotseat.PlayerId, hotseat.LordName, hotseat.RaceName);
        Snapshot wireSnapshot = RoundTrip(prepared.Act);
        Assert.That(wireSnapshot.HotseatTurn.PlayerId, Is.EqualTo(2));
        Assert.That(wireSnapshot.Commands.Count == 1 &&
            wireSnapshot.Commands[0].Index == 0 &&
            wireSnapshot.Commands[0].Kind == CommandKind.ContinueHotseatTurn, Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.EndTurn), Is.False);

        hotseat.Close();

        Assert.That(model.Snapshot.ViewPlayerId, Is.EqualTo(second.Id));
        Assert.That(hotseat.IsOpen, Is.False);
        Assert.That(server.GetPlayableScreen(), Is.Not.Null);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CityScreenKeepsWorldPlayableForTheAgent(bool showDetails)
    {
        WorldMap map = TestHelpers.SimpleMap(6, 6);
        UnitDefinition soldierDefinition = TestHelpers.SimpleUnitDefinition("soldier", maxHitpoints: 100, initiative: 40, damage: 10) with
        {
            HealCost = new WorldResourceSet(1, 0, 0, 0, 0, 0)
        };
        WorldPlayerBuildingDefinition temple = TestHelpers.SimpleBuildingDefinition(
            new WorldPlayerBuildingDefinitionId("temple"), WorldPlayerBuildingCategory.Heal);
        WorldPlayerBuildingDefinition barracks = TestHelpers.SimpleBuildingDefinition(
            new WorldPlayerBuildingDefinitionId("barracks"), WorldPlayerBuildingCategory.Unit) with
        {
            NameTextId = new GlobalTextId("Barracks"),
            Cost = new WorldResourceSet(100, 0, 0, 0, 0, 0)
        };
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map) with
        {
            Resources = new WorldResourceSet(500, 0, 0, 0, 0, 0),
            Buildings = new WorldPlayerBuildings([temple.Id, barracks.Id], [temple.Id])
        };
        WorldUnit wounded = TestHelpers.SimpleUnit(new WorldUnitId("wounded"), soldierDefinition) with { Hitpoints = 30 };
        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            human.Id,
            new WorldPosition(4, 4),
            new UnitGrid<WorldUnit>.Builder().Place(wounded, GridPosition.FrontBottom, false).Build());
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(soldierDefinition)
            .WithDefinition(temple)
            .WithDefinition(barracks)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithCapital(capital)
            .BuildSession();
        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        await model.World.DispatchCommandAsync(new WorldStartGameCommand());
        using GameViewModel game = new TestGameViewModelBuilder().Build();
        WorldScreenViewModel world = new(model, game, new RandomProvider(0));
        game.ShowScreen(world);
        world.CompleteGameStart();
        ManagementScreenViewModel management = ManagementScreenViewModel.CreateForFortification(model, game, capital.Id);
        game.OpenScreen(management);
        GameControlServer server = new(game, NullLog.Instance);

        if (showDetails)
        {
            game.ShowDetails(new object());
        }
        Assert.That(server.GetPlayableScreen(), Is.SameAs(world));
        game.HideDetails();

        Assert.That(game.TopScreen, Is.SameAs(management));
        Assert.That(server.GetPlayableScreen(), Is.SameAs(world));

        await world.ExecuteExternalCommandAsync(new WorldConstructBuildingCommand(human.Id, barracks.Id));

        Assert.That(model.World.State.Players[human.Id].Buildings.Acquired, Does.Contain(barracks.Id));
        Assert.That(game.TopScreen, Is.SameAs(management));
        Assert.That(server.GetPlayableScreen(), Is.SameAs(world));

        await world.ExecuteExternalCommandAsync(new WorldHealUnitCommand(
            new WorldUnitGroup.Fortification(capital.Id), new WorldUnitId("wounded")));

        Assert.That(model.World.State.Fortifications[capital.Id].Garrison.GetUnits().Any(entry =>
            entry.Unit.Id == new WorldUnitId("wounded") && entry.Unit.Hitpoints == 100), Is.True);
        Assert.That(server.GetPlayableScreen(), Is.SameAs(world));

        await world.ExecuteExternalCommandAsync(new WorldEndTurnCommand());

        Assert.That(game.TopScreen, Is.SameAs(world));
    }

    [Test]
    public async Task LootReportListsTheTreasure()
    {
        WorldMap map = TestHelpers.SimpleMap(2, 2);
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .BuildSession();
        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        using GameViewModel game = new TestGameViewModelBuilder().Build();
        LootScreenViewModel treasure = LootScreenViewModel.CreateForCapturedResources(
            model, game, new WorldResourceSet(40, 0, 0, 2, 0, 0));
        LootScreenViewModel empty = LootScreenViewModel.CreateForCapturedResources(
            model, game, WorldResourceSet.Empty);

        Assert.That(treasure.FormatAgentReport(), Is.EqualTo("Treasure\nYou have captured resources.\nGold 40\nLife mana 2"));
        Assert.That(empty.FormatAgentReport(), Is.EqualTo("Treasure\nYou have captured resources."));
    }

    [Test]
    public async Task DialogScreenOffersConfirmWithDialog()
    {
        WorldMap map = TestHelpers.SimpleMap(2, 2);
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .BuildSession();
        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        await model.World.DispatchCommandAsync(new WorldStartGameCommand());
        using GameViewModel game = new TestGameViewModelBuilder().Build();
        WorldScreenViewModel world = new(model, game, new RandomProvider(0));
        game.ShowScreen(world);
        world.CompleteGameStart();
        ScenarioEventPopupMessage first = new(
            [new ScenarioTextSpan("Greetings, milord.", ScenarioTextSpanType.Text)],
            Emote: null,
            "Squire",
            PortraitKey: null,
            IsPortraitLeft: true,
            new AssetSoundKey.ScenarioEventVoice(new ScenarioId("test-scenario"), new ScenarioTextId("First")) { ModId = null });
        ScenarioEventPopupMessage second = new(
            [new ScenarioTextSpan("The barrows stir.", ScenarioTextSpanType.Text)],
            Emote: null,
            "Wizard",
            PortraitKey: null,
            IsPortraitLeft: false,
            new AssetSoundKey.ScenarioEventVoice(new ScenarioId("test-scenario"), new ScenarioTextId("Second")) { ModId = null });
        ScenarioEventPopupViewModel dialog = new(model, game, [first, second], modId: null, voiceOver: true);
        game.OpenScreen(dialog);
        GameControlServer server = new(game, NullLog.Instance);

        Assert.That(server.GetPlayableScreen(), Is.SameAs(dialog));
        game.OpenScreen(new GameMenuViewModel(model, game));
        game.ShowDetails(new object());
        Assert.That(server.GetPlayableScreen(), Is.SameAs(dialog));
        game.CloseScreen(game.Screens[^2]);
        PreparedAct<ExternalCommand> prepared = model.PrepareExternalDialog(model.Snapshot, dialog.FormatAgentDialog());
        Snapshot wireSnapshot = RoundTrip(prepared.Act);
        Assert.That(wireSnapshot.Phase, Is.EqualTo(Phase.World));
        Assert.That(wireSnapshot.Dialog is not null &&
            wireSnapshot.Dialog.Speaker == "Squire" &&
            wireSnapshot.Dialog.Text == "Greetings, milord.", Is.True);
        Assert.That(wireSnapshot.Commands.Count == 1 &&
            wireSnapshot.Commands[0].Index == 0 &&
            wireSnapshot.Commands[0].Kind == CommandKind.Confirm, Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.EndTurn), Is.False);

        await dialog.ExecuteExternalCommandAsync(prepared.CommandAt(0));

        Assert.That(dialog.IsOpen, Is.True);
        Assert.That(dialog.FormatAgentDialog(), Is.EqualTo(new ExternalDialog("Wizard", "The barrows stir.")));

        PreparedAct<ExternalCommand> next = model.PrepareExternalDialog(model.Snapshot, dialog.FormatAgentDialog());
        await dialog.ExecuteExternalCommandAsync(next.CommandAt(0));

        Assert.That(dialog.IsOpen, Is.False);
        Assert.That(server.GetPlayableScreen(), Is.SameAs(world));
    }

    [Test]
    public async Task RewardScreenOffersConfirmWithReward()
    {
        WorldMap map = TestHelpers.SimpleMap(2, 2);
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .BuildSession();
        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        await model.World.DispatchCommandAsync(new WorldStartGameCommand());
        using GameViewModel game = new TestGameViewModelBuilder().Build();
        WorldScreenViewModel world = new(model, game, new RandomProvider(0));
        game.ShowScreen(world);
        world.CompleteGameStart();
        LootScreenViewModel loot = LootScreenViewModel.CreateForCapturedResources(
            model, game, new WorldResourceSet(40, 0, 0, 2, 0, 0));
        game.OpenScreen(loot);
        GameControlServer server = new(game, NullLog.Instance);

        Assert.That(server.GetPlayableScreen(), Is.SameAs(loot));
        game.OpenScreen(new GameMenuViewModel(model, game));
        game.ShowDetails(new object());
        Assert.That(server.GetPlayableScreen(), Is.SameAs(loot));
        game.CloseScreen(game.Screens[^2]);
        PreparedAct<ExternalCommand> prepared = model.PrepareExternalReward(model.Snapshot, loot.FormatAgentReport());
        Snapshot wireSnapshot = RoundTrip(prepared.Act);
        Assert.That(wireSnapshot.Phase, Is.EqualTo(Phase.World));
        Assert.That(wireSnapshot.Reward == "Treasure\nYou have captured resources.\nGold 40\nLife mana 2", Is.True);
        Assert.That(wireSnapshot.Commands.Count == 1 &&
            wireSnapshot.Commands[0].Index == 0 &&
            wireSnapshot.Commands[0].Kind == CommandKind.Confirm, Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.EndTurn), Is.False);

        await loot.ExecuteExternalCommandAsync(prepared.CommandAt(0));

        Assert.That(loot.IsOpen, Is.False);
        Assert.That(server.GetPlayableScreen(), Is.SameAs(world));
    }

    [Test]
    public async Task ExternalEndTurnHandsTheSeatToTheNextPlayer()
    {
        WorldMap map = TestHelpers.SimpleMap(3, 1);
        UnitDefinition humanDefinition = TestHelpers.SimpleUnitDefinition("human-unit", maxHitpoints: 100, initiative: 50, damage: 50) with
        {
            Category = UnitCategory.Leader,
            LeaderCategory = UnitLeaderCategory.Fighter,
            Leadership = 6,
            MovementPoints = 6
        };
        UnitDefinition aiDefinition = TestHelpers.SimpleUnitDefinition("ai-unit", maxHitpoints: 10, initiative: 40, damage: 5) with
        {
            Category = UnitCategory.Leader,
            LeaderCategory = UnitLeaderCategory.Fighter,
            Leadership = 6,
            MovementPoints = 6
        };
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        WorldPlayer ai = TestHelpers.SimplePlayer(new WorldPlayerId(2), WorldRace.Undead, map) with { IsAi = true };
        WorldStack humanStack = TestHelpers.SimpleStack(
            new WorldStackId("HumanStack"),
            human.Id,
            new WorldPosition(0, 0),
            new UnitGrid<WorldUnit>.Builder().Place(TestHelpers.SimpleUnit(new WorldUnitId("human"), humanDefinition), GridPosition.FrontBottom, false).Build(),
            movementPoints: 6);
        WorldStack aiStack = TestHelpers.SimpleStack(
            new WorldStackId("AiStack"),
            ai.Id,
            new WorldPosition(2, 0),
            new UnitGrid<WorldUnit>.Builder().Place(TestHelpers.SimpleUnit(new WorldUnitId("ai"), aiDefinition), GridPosition.FrontBottom, false).Build(),
            movementPoints: 6);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(humanDefinition)
            .WithDefinition(aiDefinition)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithDefinition(TestHelpers.SimpleLord(ai.LordId, ai.Race, LordCategory.Warrior))
            .WithPlayer(ai)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .WithStack(humanStack)
            .WithStack(aiStack)
            .BuildSession();

        using GameModel gameModel = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        TaskCompletionSource<int> pendingDecision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        gameModel.AssignExternal(human.Id, new ExternalSeat((_, _) => pendingDecision.Task));
        Task<bool> revokedAction = gameModel.ExecuteExternalWorldActionAsync();
        gameModel.ReleaseExternal(human.Id);
        pendingDecision.SetResult(0);
        Assert.That(await revokedAction, Is.False);
        Assert.That(gameModel.Snapshot.WorldState.TurnInfo.CurrentPlayerId, Is.EqualTo(human.Id));

        TestAgentService agent = new();
        await using WebApplication host = await StartAgentAsync(agent);
        gameModel.AssignExternal(human.Id, AgentAddress(host));

        Assert.That(gameModel.Snapshot.WorldState.TurnInfo.CurrentPlayerId, Is.EqualTo(human.Id));
        Assert.That(await gameModel.ExecuteExternalWorldActionAsync(), Is.True);

        ActRequest request = await agent.Decision.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var command = request.Snapshot.Commands[0];
        Assert.That(command.Index, Is.Zero);
        Assert.That(command.Kind, Is.EqualTo(CommandKind.EndTurn));
        Assert.That(gameModel.Snapshot.WorldState.TurnInfo.CurrentPlayerId, Is.EqualTo(ai.Id));
        Assert.That(gameModel.Snapshot.ViewPlayerIsExternal, Is.True);
    }

    [Test]
    public async Task EventsReachTheAgentWithoutHandingOverControl()
    {
        WorldMap map = TestHelpers.SimpleMap(3, 1);
        UnitDefinition humanDefinition = TestHelpers.SimpleUnitDefinition("human-unit", maxHitpoints: 100, initiative: 50, damage: 50) with
        {
            Category = UnitCategory.Leader,
            LeaderCategory = UnitLeaderCategory.Fighter,
            Leadership = 6,
            MovementPoints = 6
        };
        UnitDefinition aiDefinition = TestHelpers.SimpleUnitDefinition("ai-unit", maxHitpoints: 10, initiative: 40, damage: 5) with
        {
            Category = UnitCategory.Leader,
            LeaderCategory = UnitLeaderCategory.Fighter,
            Leadership = 6,
            MovementPoints = 6
        };
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        WorldPlayer ai = TestHelpers.SimplePlayer(new WorldPlayerId(2), WorldRace.Undead, map) with { IsAi = true };
        WorldStack humanStack = TestHelpers.SimpleStack(
            new WorldStackId("HumanStack"),
            human.Id,
            new WorldPosition(0, 0),
            new UnitGrid<WorldUnit>.Builder().Place(TestHelpers.SimpleUnit(new WorldUnitId("human"), humanDefinition), GridPosition.FrontBottom, false).Build(),
            movementPoints: 6);
        WorldStack aiStack = TestHelpers.SimpleStack(
            new WorldStackId("AiStack"),
            ai.Id,
            new WorldPosition(2, 0),
            new UnitGrid<WorldUnit>.Builder().Place(TestHelpers.SimpleUnit(new WorldUnitId("ai"), aiDefinition), GridPosition.FrontBottom, false).Build(),
            movementPoints: 6);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(humanDefinition)
            .WithDefinition(aiDefinition)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithDefinition(TestHelpers.SimpleLord(ai.LordId, ai.Race, LordCategory.Warrior))
            .WithPlayer(ai)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .WithStack(humanStack)
            .WithStack(aiStack)
            .BuildSession();

        using GameModel gameModel = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        TestAgentService agent = new();
        await using WebApplication host = await StartAgentAsync(agent);
        gameModel.SetMessageEndpoint(AgentAddress(host));

        await gameModel.World.DispatchCommandAsync(new WorldEndTurnCommand());

        string message = await agent.TurnEnded.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(message, Does.Contain("WorldTurnEndedEvent"));
        Assert.That(gameModel.IsExternal(human.Id), Is.False);
        Assert.That(gameModel.Snapshot.WorldState.TurnInfo.CurrentPlayerId, Is.EqualTo(ai.Id));
    }

    [Test]
    public void WorldSnapshotOffersLeaderHireAndVisibleJournal()
    {
        WorldMap map = TestHelpers.SimpleMap(20, 20);
        ImmutableBitmap.Builder fog = ImmutableBitmap.Create(map.Width, map.Height).ToBuilder();
        fog.Set(6, 6);
        fog.Set(10, 10);
        WorldPlayerId humanId = new(1);
        WorldPlayerId enemyId = new(2);
        WorldPlayer human = TestHelpers.SimplePlayer(humanId, WorldRace.Human, map) with
        {
            Resources = new WorldResourceSet(100, 0, 0, 0, 0, 0),
            FogOfWar = fog.ToImmutable()
        };
        WorldPlayer enemy = TestHelpers.SimplePlayer(enemyId, WorldRace.Undead, map) with { IsAi = true };
        UnitDefinition leaderDefinition = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 20, leadership: 3);
        UnitDefinition priceyDefinition = leaderDefinition with
        {
            Id = new UnitDefinitionId("pricey"),
            PurchaseCost = new WorldResourceSet(100000, 0, 0, 0, 0, 0)
        };
        WorldRaceDefinition race = TestHelpers.SimpleRace(WorldRace.Human, new GlobalTextId("Human"), WorldMapTerrain.Human) with
        {
            Leaders = [leaderDefinition.Id, priceyDefinition.Id]
        };
        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            humanId,
            new WorldPosition(6, 6),
            UnitGrid<WorldUnit>.Empty);
        WorldCityDefinition townDefinition = TestHelpers.SimpleCityDefinition(new WorldCityDefinitionId(WorldRace.Human, 1), WorldResourceSet.Empty);
        WorldCity town = TestHelpers.SimpleCity(
            new WorldFortificationId("town"),
            townDefinition,
            humanId,
            new WorldPosition(15, 3),
            UnitGrid<WorldUnit>.Empty);
        WorldStack guard = TestHelpers.SimpleStack(
            new WorldStackId("guard"),
            humanId,
            town.Entrance,
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("guard-leader"), leaderDefinition), GridPosition.FrontBottom, false)
                .Build(),
            movementPoints: 0);
        WorldStack shade = TestHelpers.SimpleStack(
            new WorldStackId("shade"),
            enemyId,
            new WorldPosition(16, 16),
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("shade-leader"), leaderDefinition), GridPosition.FrontBottom, false)
                .Build(),
            movementPoints: 0);
        ScenarioLocationDefinition near = new(new ScenarioLocationId("near"), new ScenarioTextId("Near"), new WorldPosition(6, 7), 0);
        ScenarioLocationDefinition far = new(new ScenarioLocationId("far"), new ScenarioTextId("Far"), new WorldPosition(18, 18), 0);
        ScenarioEventDefinition victory = new(
            new ScenarioEventId("win"),
            [WorldRace.Human],
            [WorldRace.Human],
            [
                new ScenarioEventEnteringCityCondition(capital.Id),
                new ScenarioEventEnteringZoneCondition(near.Id),
                new ScenarioEventEnteringZoneCondition(far.Id),
                new ScenarioEventDestroyingStackCondition(new ScenarioStackReference.Stack(shade.Id))
            ],
            [new ScenarioEventWinEffect(humanId)],
            Enabled: true,
            OccurOnce: true,
            Chance: 100,
            Order: 0);
        WorldScenarioState scenarioState = WorldScenarioState.Empty with
        {
            ObjectiveTextId = new ScenarioTextId("Hold the pass."),
            Messages =
            [
                new WorldScenarioMessage(
                    3,
                    new ScenarioEventId("journal"),
                    new ScenarioTextId("Squire \n\"The road is clear.\""),
                    PortraitId: null,
                    PortraitName: null,
                    IsPortraitLeft: true,
                    humanId,
                    [humanId]),
                new WorldScenarioMessage(
                    4,
                    new ScenarioEventId("secret"),
                    new ScenarioTextId("Spy \n\"Secret orders.\""),
                    PortraitId: null,
                    PortraitName: null,
                    IsPortraitLeft: true,
                    enemyId,
                    [enemyId])
            ]
        };
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(leaderDefinition)
            .WithDefinition(priceyDefinition)
            .WithDefinition(townDefinition)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithDefinition(TestHelpers.SimpleLord(enemy.LordId, enemy.Race, LordCategory.Warrior))
            .WithRace(race)
            .WithPlayer(human)
            .WithPlayer(enemy)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .WithCapital(capital)
            .WithCity(town)
            .WithStack(guard)
            .WithStack(shade)
            .WithScenarioLocation(near)
            .WithScenarioLocation(far)
            .WithScenarioEvent(victory)
            .WithScenarioState(scenarioState)
            .BuildSession();

        PreparedAct<IWorldCommand<Empty>> prepared = ExternalObservation.PrepareWorld(
            session.World.State,
            session.EngineContext,
            TestGameTextProvider.Instance,
            humanId);
        Snapshot wireSnapshot = RoundTrip(prepared.Act);

        Assert.That(wireSnapshot.Objective == "Hold the pass.", Is.True);
        Assert.That(wireSnapshot.Journal.Title == "test-scenario:NAME:0", Is.True);
        Assert.That(wireSnapshot.Journal.Briefing == "test-scenario:BRIEFLONG:0", Is.True);
        Assert.That(wireSnapshot.Journal.Entries.Any(entry => entry.Turn == 3 &&
            entry.Speaker == "Squire" &&
            entry.Emote == "" &&
            entry.Text == "The road is clear."), Is.True);
        Assert.That(wireSnapshot.ToString(), Does.Not.Contain("Secret orders."));
        Assert.That(wireSnapshot.Goals.Any(goal => goal.Kind == "capital" &&
            goal.Id == "cap" &&
            goal.Name == "Name" &&
            goal.X == 2 &&
            goal.Y == 2 &&
            goal.Width == 5 &&
            goal.Height == 5), Is.True);
        Assert.That(wireSnapshot.Goals.Any(goal => goal.Kind == "zone" &&
            goal.Id == "" &&
            goal.Name == "" &&
            goal.X == 6 &&
            goal.Y == 7 &&
            goal.Width == 1 &&
            goal.Height == 1), Is.True);
        Assert.That(wireSnapshot.Goals.Any(goal => goal.Kind == "zone" &&
            goal.Id == "" &&
            goal.Name == "" &&
            goal.X == 16 &&
            goal.Y == 16 &&
            goal.Width == 1 &&
            goal.Height == 1), Is.True);
        Assert.That(wireSnapshot.Goals.Any(goal => goal.X == 18), Is.False);
        Assert.That(wireSnapshot.ToString(), Does.Not.Contain("shade"));
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.HireLeader &&
            command.HireLeader.City == "cap" &&
            command.HireLeader.Leader == "leader" &&
            command.HireLeader.Title == "name" &&
            command.HireLeader.Description == "description" &&
            command.HireLeader.Cost == "50 gold"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => (command.Kind == CommandKind.HireLeader && command.HireLeader.Leader == "pricey")), Is.False);
        Assert.That(wireSnapshot.Commands.Any(command => (command.Kind == CommandKind.HireLeader && command.HireLeader.City == "town") ||
            (command.Kind == CommandKind.UpgradeCity && command.UpgradeCity.City == "town") ||
            (command.Kind == CommandKind.HireUnit && command.HireUnit.City == "town")), Is.False);

        int hireIndex = -1;

        for (int index = 0; index < prepared.Commands.Count; index++)
        {
            if (prepared.Commands[index] is WorldPurchaseLeaderCommand hire && hire.LeaderId == leaderDefinition.Id)
            {
                hireIndex = index;
            }
        }

        Assert.That(hireIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(session.World.DispatchCommand(prepared.CommandAt(hireIndex)).Failed, Is.False);

        WorldStack hired = session.World.State.Stacks.Values.Single(stack => stack.Position == capital.Entrance);
        (WorldUnit hiredUnit, GridPosition hiredPosition) = hired.Units.GetUnits().Single();
        Assert.That(hiredPosition, Is.EqualTo(GridPosition.FrontCenter));
        Assert.That(hiredUnit.DefinitionId, Is.EqualTo(leaderDefinition.Id));
        Assert.That(session.World.State.Players[humanId].Resources.Gold, Is.EqualTo(50));
    }

    [Test]
    public void WorldSnapshotOffersCityUpgradeAndRodActions()
    {
        WorldMap map = TestHelpers.SimpleMap(16, 16);
        WorldPlayerId humanId = new(1);
        WorldPlayerId enemyId = new(2);
        WorldPlayer human = TestHelpers.SimplePlayer(humanId, WorldRace.Human, map) with
        {
            Resources = new WorldResourceSet(500, 0, 0, 0, 0, 0)
        };
        WorldPlayer enemy = TestHelpers.SimplePlayer(enemyId, WorldRace.Undead, map) with { IsAi = true };
        UnitDefinition rodLeader = TestHelpers.SimpleUnitDefinition("rod-leader", maxHitpoints: 100, initiative: 50, damage: 10) with
        {
            Category = UnitCategory.Leader,
            LeaderCategory = UnitLeaderCategory.Rod,
            LeaderAbilities = LeaderAbility.Rod,
            Leadership = 1,
            MovementPoints = 20
        };
        UnitDefinition fighter = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("fighter", maxHitpoints: 80, initiative: 40, damage: 8),
            movementPoints: 20,
            leadership: 1);
        WorldCityDefinition level1 = TestHelpers.SimpleCityDefinition(
            new WorldCityDefinitionId(WorldRace.Human, 1),
            new WorldResourceSet(150, 0, 0, 0, 0, 0));
        WorldCityDefinition level2 = TestHelpers.SimpleCityDefinition(
            new WorldCityDefinitionId(WorldRace.Human, 2),
            new WorldResourceSet(150, 0, 0, 0, 0, 0));
        WorldCityDefinition level5 = TestHelpers.SimpleCityDefinition(
            new WorldCityDefinitionId(WorldRace.Human, 5),
            new WorldResourceSet(150, 0, 0, 0, 0, 0));
        WorldCityDefinition foeLevel1 = TestHelpers.SimpleCityDefinition(
            new WorldCityDefinitionId(WorldRace.Undead, 1),
            new WorldResourceSet(150, 0, 0, 0, 0, 0));
        WorldCityDefinition foeLevel2 = TestHelpers.SimpleCityDefinition(
            new WorldCityDefinitionId(WorldRace.Undead, 2),
            new WorldResourceSet(150, 0, 0, 0, 0, 0));
        WorldCity town = TestHelpers.SimpleCity(
            new WorldFortificationId("town"),
            level1,
            humanId,
            new WorldPosition(3, 3),
            UnitGrid<WorldUnit>.Empty);
        WorldCity maxed = TestHelpers.SimpleCity(
            new WorldFortificationId("maxed"),
            level5,
            humanId,
            new WorldPosition(3, 15),
            UnitGrid<WorldUnit>.Empty);
        WorldCity foe = TestHelpers.SimpleCity(
            new WorldFortificationId("foe"),
            foeLevel1,
            enemyId,
            new WorldPosition(15, 15),
            UnitGrid<WorldUnit>.Empty);
        WorldStack planter = Stack("planter", humanId, new WorldPosition(8, 8), rodLeader, movementPoints: 1);
        WorldStack remover = Stack("remover", humanId, new WorldPosition(14, 8), rodLeader, movementPoints: 1);
        WorldStack indoors = Stack("indoors", humanId, town.Entrance, rodLeader, movementPoints: 1);
        WorldStack plain = Stack("plain", humanId, new WorldPosition(8, 12), fighter, movementPoints: 1);
        WorldStack foeStack = Stack("foe-stack", enemyId, new WorldPosition(6, 2), rodLeader, movementPoints: 1);
        WorldRod besideCity = new(new WorldRodId("Rod0001"), enemyId, new WorldPosition(4, 3));
        WorldRod enemyRod = new(new WorldRodId("Rod0002"), enemyId, new WorldPosition(7, 2));
        WorldRod removable = new(new WorldRodId("Rod0003"), enemyId, new WorldPosition(15, 8));
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(rodLeader)
            .WithDefinition(fighter)
            .WithDefinition(level1)
            .WithDefinition(level2)
            .WithDefinition(level5)
            .WithDefinition(foeLevel1)
            .WithDefinition(foeLevel2)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithDefinition(TestHelpers.SimpleLord(enemy.LordId, enemy.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithPlayer(enemy)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .WithCity(town)
            .WithCity(maxed)
            .WithCity(foe)
            .WithStack(planter)
            .WithStack(remover)
            .WithStack(indoors)
            .WithStack(plain)
            .WithStack(foeStack)
            .WithRod(besideCity)
            .WithRod(enemyRod)
            .WithRod(removable)
            .BuildSession();

        PreparedAct<IWorldCommand<Empty>> prepared = ExternalObservation.PrepareWorld(
            session.World.State,
            session.EngineContext,
            TestGameTextProvider.Instance,
            humanId);
        Snapshot wireSnapshot = RoundTrip(prepared.Act);

        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.UpgradeCity &&
            command.UpgradeCity.City == "town" &&
            command.UpgradeCity.Title == "Name" &&
            command.UpgradeCity.Level == 2 &&
            command.UpgradeCity.Cost == "150 gold"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.PlantRod &&
            command.PlantRod.Stack == "planter" &&
            command.PlantRod.X == 9 &&
            command.PlantRod.Y == 8 &&
            command.PlantRod.Cost == "150 gold"), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => command.Kind == CommandKind.RemoveRod &&
            command.RemoveRod.Stack == "remover" &&
            command.RemoveRod.X == 15 &&
            command.RemoveRod.Y == 8), Is.True);
        Assert.That(wireSnapshot.Commands.Any(command => (command.Kind == CommandKind.HireLeader && command.HireLeader.City == "maxed") ||
            (command.Kind == CommandKind.UpgradeCity && command.UpgradeCity.City == "maxed") ||
            (command.Kind == CommandKind.HireUnit && command.HireUnit.City == "maxed")), Is.False);
        Assert.That(wireSnapshot.Commands.Any(command => (command.Kind == CommandKind.HireLeader && command.HireLeader.City == "foe") ||
            (command.Kind == CommandKind.UpgradeCity && command.UpgradeCity.City == "foe") ||
            (command.Kind == CommandKind.HireUnit && command.HireUnit.City == "foe")), Is.False);
        Assert.That(prepared.Commands.OfType<WorldCreateRodCommand>().Any(command => command.StackId != planter.Id), Is.False);
        Assert.That(prepared.Commands.OfType<WorldRemoveRodCommand>().Any(command => command.StackId != remover.Id), Is.False);
        WorldGetRodInfoCommand.Result rodInfo =
            new WorldGetRodInfoCommand(planter.Id).Execute(session.World.State, session.EngineContext).Data
            ?? throw new InvalidOperationException("Rod info failed.");
        Assert.That(
            prepared.Commands.OfType<WorldCreateRodCommand>().Select(command => command.TargetPosition),
            Is.EquivalentTo(rodInfo.PlantPositions));

        int upgradeIndex = IndexOf(prepared, command => command is WorldUpgradeCityCommand upgrade && upgrade.CityId == town.Id);
        int plantIndex = IndexOf(prepared, command => command is WorldCreateRodCommand plant && plant.StackId == planter.Id && plant.TargetPosition == new WorldPosition(9, 8));
        int removeIndex = IndexOf(prepared, command => command is WorldRemoveRodCommand remove && remove.StackId == remover.Id && remove.TargetPosition == removable.Position);

        Assert.That(session.World.DispatchCommand(prepared.CommandAt(upgradeIndex)).Failed, Is.False);
        Assert.That(((WorldCity)session.World.State.Fortifications[town.Id]).DefinitionId, Is.EqualTo(level2.Id));
        Assert.That(session.World.DispatchCommand(prepared.CommandAt(plantIndex)).Failed, Is.False);
        Assert.That(session.World.State.Rods.Values.Any(rod => rod.Position == new WorldPosition(9, 8) && rod.OwnerId == humanId), Is.True);
        Assert.That(session.World.State.Stacks[planter.Id].MovementPoints, Is.EqualTo(0));
        Assert.That(session.World.DispatchCommand(prepared.CommandAt(removeIndex)).Failed, Is.False);
        Assert.That(session.World.State.Rods.ContainsKey(removable.Id), Is.False);
        Assert.That(session.World.State.Rods.ContainsKey(besideCity.Id), Is.True);
        Assert.That(session.World.State.Rods.ContainsKey(enemyRod.Id), Is.True);
        Assert.That(session.World.State.Players[humanId].Resources.Gold, Is.EqualTo(200));
    }

    private static WorldStack Stack(string id, WorldPlayerId owner, WorldPosition position, UnitDefinition leader, int movementPoints)
    {
        return TestHelpers.SimpleStack(
            new WorldStackId(id),
            owner,
            position,
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId(id + "-leader"), leader), GridPosition.FrontCenter, false)
                .Build(),
            movementPoints);
    }

    private static int IndexOf(PreparedAct<IWorldCommand<Empty>> prepared, Func<IWorldCommand<Empty>, bool> match)
    {
        for (int index = 0; index < prepared.Commands.Count; index++)
        {
            if (match(prepared.Commands[index]))
            {
                return index;
            }
        }

        Assert.Fail("The offered commands do not include the expected action.");
        return -1;
    }

    [AvaloniaTest]
    public async Task InspectReturnsVisibleUnitAndItemCardsOnly()
    {
        WorldMap map = TestHelpers.SimpleMap(12, 12);
        ImmutableBitmap.Builder fog = ImmutableBitmap.Create(map.Width, map.Height).ToBuilder();
        fog.Set(1, 1);
        WorldPlayerId humanId = new(1);
        WorldPlayerId enemyId = new(2);
        WorldPlayer human = TestHelpers.SimplePlayer(humanId, WorldRace.Human, map) with { FogOfWar = fog.ToImmutable() };
        WorldPlayer enemy = TestHelpers.SimplePlayer(enemyId, WorldRace.Undead, map) with { IsAi = true };
        UnitDefinition leader = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 80, initiative: 50, damage: 10),
            movementPoints: 20,
            leadership: 2);
        ItemDefinition potion = TestHelpers.SimpleItemDefinition(new ItemDefinitionId("potion-def"), ItemCategory.PotionHeal);
        WorldItem ownItem = new(new WorldItemId("potion"), potion.Id, null);
        WorldItem secretItem = new(new WorldItemId("secret"), potion.Id, null);
        WorldItem chestItem = new(new WorldItemId("chest"), potion.Id, null);
        WorldStack own = TestHelpers.SimpleStack(
            new WorldStackId("own"),
            humanId,
            new WorldPosition(1, 1),
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("hero"), leader), GridPosition.FrontCenter, false)
                .Build(),
            movementPoints: 20) with
        {
            Inventory = new WorldInventory([ownItem])
        };
        WorldStack hidden = TestHelpers.SimpleStack(
            new WorldStackId("hidden"),
            enemyId,
            new WorldPosition(8, 8),
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("shade"), leader), GridPosition.FrontCenter, false)
                .Build(),
            movementPoints: 20) with
        {
            Inventory = new WorldInventory([secretItem])
        };
        WorldBag bag = new(
            new WorldBagId("bag"),
            new WorldPosition(1, 1),
            new WorldObjectVariant(0),
            new WorldInventory([chestItem]),
            AiPriority: 0);

        Guid playId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithPlayId(playId)
            .WithDefinition(leader)
            .WithDefinition(potion)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithDefinition(TestHelpers.SimpleLord(enemy.LordId, enemy.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithPlayer(enemy)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .WithStack(own)
            .WithStack(hidden)
            .WithBag(bag)
            .BuildSession();

        using GameViewModel game = new TestGameViewModelBuilder().Build();
        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        await model.World.DispatchCommandAsync(new WorldStartGameCommand());
        WorldScreenViewModel world = new(model, game, new RandomProvider(0));
        game.ShowScreen(world);
        world.CompleteGameStart();

        TcpListener reservation = new(IPAddress.Loopback, 0);
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        string address = $"http://127.0.0.1:{port}/";
        using IDisposable server = GameControlServer.Start(game, NullLog.Instance, address);
        using GrpcChannel channel = GrpcChannel.ForAddress(address);
        GameControl.GameControlClient client = new(channel);
        TestAgentSigning signer = new();

        Task<JsonDocument> ToolAsync(string name, object arguments) => signer.ToolAsync(client, name, arguments);

        await signer.ChallengeAsync(client);
        using JsonDocument connection = await ToolAsync("connect", new { public_key = signer.PublicKey });
        Assert.That(connection.RootElement.GetProperty("result").GetProperty("status").GetString(), Is.EqualTo("pending"));
        await Assert.IsOfType<ConfirmPromptViewModel>(game.TopScreen).ConfirmCommand.ExecuteAsync(null);

        using JsonDocument observed = await ToolAsync("observe", new { quick_actions = true });
        Assert.That(observed.RootElement.GetProperty("result").GetProperty("play_id").GetString(), Is.EqualTo(playId.ToString("D")));

        using JsonDocument all = await ToolAsync("inspect", new { });
        JsonElement cards = all.RootElement.GetProperty("result");
        Assert.That(cards.GetProperty("status").GetString(), Is.EqualTo("ready"));
        string listed = cards.GetRawText();
        Assert.That(cards.GetProperty("units").EnumerateArray().Select(unit => unit.GetProperty("id").GetString()),
            Is.EqualTo(new[] { "hero" }));
        Assert.That(cards.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()),
            Is.EqualTo(new[] { "potion" }));
        Assert.That(listed, Does.Not.Contain("shade"));
        Assert.That(listed, Does.Not.Contain("secret"));
        Assert.That(listed, Does.Not.Contain("chest"));

        using JsonDocument unit = await ToolAsync("inspect", new { unit = "hero" });
        string unitText = unit.RootElement.GetProperty("result").GetProperty("units")[0].GetProperty("text").GetString()!;
        Assert.That(unitText, Does.Contain("description"));
        Assert.That(unitText, Does.Contain("Armor"));
        Assert.That(unitText, Does.Contain("Initiative"));
        Assert.That(unitText, Does.Contain("hp 80/80"));

        using JsonDocument item = await ToolAsync("inspect", new { item = "potion" });
        string itemText = item.RootElement.GetProperty("result").GetProperty("items")[0].GetProperty("text").GetString()!;
        Assert.That(itemText, Does.Contain("description"));
        Assert.That(itemText, Does.Contain("place inventory"));

        using JsonDocument hiddenCard = await ToolAsync("inspect", new { unit = "shade" });
        Assert.That(hiddenCard.RootElement.GetProperty("result").GetProperty("status").GetString(), Is.EqualTo("hidden"));
    }

    [AvaloniaTest]
    public async Task InspectCityAndStackCardsAndOfferInventoryTransfers()
    {
        WorldMap map = TestHelpers.SimpleMap(8, 8);
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        UnitDefinition leader = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 80, initiative: 50, damage: 10),
            movementPoints: 20,
            leadership: 2);
        UnitDefinition guard = TestHelpers.SimpleUnitDefinition("guard", maxHitpoints: 35, initiative: 50, damage: 10);
        ItemDefinition potion = TestHelpers.SimpleItemDefinition(new ItemDefinitionId("potion-def"), ItemCategory.PotionHeal);
        WorldItem cityItem = new(new WorldItemId("city-potion"), potion.Id, null);
        WorldItem stackItem = new(new WorldItemId("stack-potion"), potion.Id, null);
        WorldCity city = new(
            Id: new WorldFortificationId("city"),
            NameTextId: new ScenarioTextId("Hemwyk Court"),
            DefinitionId: new WorldCityDefinitionId(WorldRace.Human, 2),
            OwnerId: human.Id,
            SubraceId: TestHelpers.NeutralSubrace.Id,
            Footprint: new WorldFootprint(new WorldPosition(0, 0), 4, 4),
            Garrison: new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("guard"), guard), GridPosition.BackCenter, false)
                .Build(),
            Inventory: new WorldInventory([cityItem]),
            AiPriority: 1,
            RiotTurns: 0,
            GrowthTurn: 0);
        WorldStack stack = TestHelpers.SimpleStack(
            new WorldStackId("army"),
            human.Id,
            new WorldPosition(3, 3),
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("hero"), leader), GridPosition.FrontCenter, false)
                .Build(),
            movementPoints: 20) with
        {
            Inventory = new WorldInventory([stackItem])
        };
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(leader)
            .WithDefinition(guard)
            .WithDefinition(potion)
            .WithDefinition(TestHelpers.SimpleCityDefinition(new WorldCityDefinitionId(WorldRace.Human, 2), WorldResourceSet.Empty))
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .WithCity(city)
            .WithStack(stack)
            .BuildSession();

        PreparedAct<IWorldCommand<Empty>> prepared = ExternalObservation.PrepareWorld(
            session.World.State,
            session.EngineContext,
            TestGameTextProvider.Instance,
            human.Id);

        Assert.That(prepared.Commands.Any(command => command is WorldTransferInventoryItemCommand), Is.True);
        Assert.That(prepared.Commands.Any(command => command is WorldTransferInventoryCommand), Is.True);
        Assert.That(prepared.Act.Commands.Any(command => command is ExternalCommand.TransferItem transfer &&
            transfer.Item == "city-potion" && transfer.Source == "city" && transfer.SourceId == "city" &&
            transfer.Target == "stack" && transfer.TargetId == "army"), Is.True);
        Assert.That(prepared.Act.Commands.Any(command => command is ExternalCommand.TransferItem transfer &&
            transfer.Item == "stack-potion" && transfer.Source == "stack" && transfer.SourceId == "army" &&
            transfer.Target == "city" && transfer.TargetId == "city"), Is.True);
        Assert.That(prepared.Act.Commands.Any(command => command is ExternalCommand.TransferInventory transfer &&
            transfer.Source == "city" && transfer.Target == "stack"), Is.True);

        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        await model.World.DispatchCommandAsync(new WorldStartGameCommand());

        ControlResult stackResult = ExternalDetails.Inspect(model, null, null, stackId: "army");
        Assert.That(stackResult.Status, Is.EqualTo(ControlStatus.Ready));
        Assert.That(stackResult.Stacks, Has.Count.EqualTo(1));
        string stackText = stackResult.Stacks[0].Text;
        Assert.That(stackText, Does.Contain("stack army"));
        Assert.That(stackText, Does.Contain("hit points"));
        Assert.That(stackText, Does.Contain("movement"));
        Assert.That(stackText, Does.Contain("leader details"));
        Assert.That(stackText, Does.Contain("hero"));
        Assert.That(stackText, Does.Contain("stack-potion"));
        Assert.That(stackText, Does.Not.Contain("city-potion"));

        ControlResult cityResult = ExternalDetails.Inspect(model, null, null, cityId: "city");
        Assert.That(cityResult.Status, Is.EqualTo(ControlStatus.Ready));
        Assert.That(cityResult.Cities, Has.Count.EqualTo(1));
        string cityText = cityResult.Cities[0].Text;
        Assert.That(cityText, Does.Contain("Hemwyk Court"));
        Assert.That(cityText, Does.Contain("city level 2"));
        Assert.That(cityText, Does.Contain("guard"));
        Assert.That(cityText, Does.Contain("visiting stack"));
        Assert.That(cityText, Does.Contain("stack army"));
        Assert.That(cityText, Does.Contain("city inventory"));
        Assert.That(cityText, Does.Contain("city-potion"));
        Assert.That(cityText, Does.Contain("stack-potion"));

        using GameViewModel game = new TestGameViewModelBuilder().Build();
        WorldScreenViewModel world = new(model, game, new RandomProvider(0));
        game.ShowScreen(world);
        world.CompleteGameStart();
        TcpListener reservation = new(IPAddress.Loopback, 0);
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        string address = $"http://127.0.0.1:{port}/";
        using IDisposable server = GameControlServer.Start(game, NullLog.Instance, address);
        using GrpcChannel channel = GrpcChannel.ForAddress(address);
        GameControl.GameControlClient client = new(channel);
        TestAgentSigning signer = new();
        await signer.ChallengeAsync(client);
        using (var unauthorized = signer.Watch(client))
        {
            var error = await Assert.ThrowsAsync<RpcException>(async () => await unauthorized.ResponseStream.MoveNext(CancellationToken.None));
            Assert.That(error!.StatusCode, Is.EqualTo(StatusCode.Unauthenticated));
        }
        using JsonDocument pairing = await signer.ToolAsync(client, "connect", new { public_key = signer.PublicKey });
        using (var unapproved = signer.Watch(client))
        {
            var error = await Assert.ThrowsAsync<RpcException>(async () => await unapproved.ResponseStream.MoveNext(CancellationToken.None));
            Assert.That(error!.StatusCode, Is.EqualTo(StatusCode.PermissionDenied));
        }
        await ((ConfirmPromptViewModel)game.TopScreen!).ConfirmCommand.ExecuteAsync(null);
        using var first = signer.Watch(client);
        Assert.That(await first.ResponseStream.MoveNext(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        ulong revision = first.ResponseStream.Current.Revision;
        Assert.That(first.ResponseStream.Current.Commands.Select(command => command.Tool),
            Is.EquivalentTo(new[] { ToolKind.Observe, ToolKind.Logs }), "Initial watch event asks for snapshot and logs.");
        using var second = signer.Watch(client);
        Assert.That(await second.ResponseStream.MoveNext(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        TestAgentSigning other = new();
        await other.ChallengeAsync(client);
        using JsonDocument otherPairing = await other.ToolAsync(client, "connect", new { public_key = other.PublicKey });
        await ((ConfirmPromptViewModel)game.TopScreen!).ConfirmCommand.ExecuteAsync(null);
        using JsonDocument ownOffer = await signer.ToolAsync(client, "observe", new { quick_actions = true });
        string nonce = ownOffer.RootElement.GetProperty("result").GetProperty("nonce").GetString()!;
        using JsonDocument otherOffer = await other.ToolAsync(client, "observe", new { quick_actions = true });
        using JsonDocument stillCurrent = await signer.ToolAsync(client, "observe", new { quick_actions = true, if_nonce = nonce });
        Assert.That(stillCurrent.RootElement.GetProperty("result").GetProperty("status").GetString(), Is.EqualTo("unchanged"));
        Task<bool> firstChange = first.ResponseStream.MoveNext(CancellationToken.None);
        Task<bool> secondChange = second.ResponseStream.MoveNext(CancellationToken.None);
        game.ShowDetails(new object());
        game.HideDetails();
        await model.RunAsync(() => { });
        await Task.Delay(100);
        Assert.That(firstChange.IsCompleted, Is.False, "Details and busy flags must not produce game changes.");
        Assert.That(secondChange.IsCompleted, Is.False);
        using JsonDocument afterNoOp = await signer.ToolAsync(client, "observe", new { quick_actions = true, if_nonce = nonce });
        Assert.That(afterNoOp.RootElement.GetProperty("result").GetProperty("status").GetString(), Is.EqualTo("unchanged"));
        var transfer = prepared.Commands.OfType<WorldTransferInventoryItemCommand>().First();
        await model.World.DispatchCommandAsync(transfer);
        Assert.That(await firstChange.WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        Assert.That(await secondChange.WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        Assert.That(first.ResponseStream.Current.Revision, Is.GreaterThan(revision));
        Assert.That(second.ResponseStream.Current.Revision, Is.EqualTo(first.ResponseStream.Current.Revision));
        Assert.That(first.ResponseStream.Current.Commands.Any(command =>
            command.Tool == ToolKind.Observe), Is.True);
        Assert.That(first.ResponseStream.Current.Commands.Any(command =>
            command.Tool == ToolKind.Inspect && command.Arguments.Stack == "army"), Is.True);
        Assert.That(first.ResponseStream.Current.Commands.Any(command =>
            command.Tool == ToolKind.Inspect && command.Arguments.City == "city"), Is.True);
        Assert.That(first.ResponseStream.Current.Commands.Any(command =>
            command.Tool == ToolKind.Inspect && command.Arguments.Item == "city-potion"), Is.True);
        Assert.That(first.ResponseStream.Current.Commands.Any(command =>
            command.Tool == ToolKind.Logs), Is.True);
        using JsonDocument logs = await signer.ToolAsync(client, "logs", new { log_after = 0UL });
        JsonElement logResult = logs.RootElement.GetProperty("result");
        Assert.That(logResult.GetProperty("status").GetString(), Is.EqualTo("ready"));
        string[] logTexts = logResult.GetProperty("logs").EnumerateArray()
            .Select(entry => entry.GetProperty("text").GetString()!).ToArray();
        Assert.That(logTexts, Has.Some.Contains("WorldInventoryItemTransferredEvent"));
        (List<LogLine> worldLines, _) = model.EventLog.Since(0);
        Assert.That(worldLines.Any(line => line.Source == LogSource.World &&
            line.Text.Contains("WorldInventoryItemTransferredEvent")), Is.True,
            "World events must be logged with the world source.");
        ulong logSequence = ulong.Parse(logResult.GetProperty("log_sequence").GetString()!,
            CultureInfo.InvariantCulture);
        using JsonDocument newer = await signer.ToolAsync(client, "logs", new { log_after = logSequence });
        Assert.That(newer.RootElement.GetProperty("result").GetProperty("logs").GetArrayLength(), Is.Zero);
        ScenarioEventPopupMessage message = new(
            [new ScenarioTextSpan("Continue the story.", ScenarioTextSpanType.Text)], null, "Squire", null, true,
            new AssetSoundKey.ScenarioEventVoice(new ScenarioId("test"), new ScenarioTextId("line")) { ModId = null });
        ScenarioEventPopupViewModel dialog = new(model, game, [message, message], null, voiceOver: true);
        game.OpenScreen(dialog);
        Assert.That(await first.ResponseStream.MoveNext(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        Assert.That(await second.ResponseStream.MoveNext(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        using JsonDocument firstPage = await signer.ToolAsync(client, "observe", new { });
        using JsonDocument otherFirstPage = await other.ToolAsync(client, "observe", new { });
        string firstPageNonce = firstPage.RootElement.GetProperty("result").GetProperty("nonce").GetString()!;
        string oldPageNonce = otherFirstPage.RootElement.GetProperty("result").GetProperty("nonce").GetString()!;
        using JsonDocument confirm = await signer.ToolAsync(client, "act", new { nonce = firstPageNonce, command = 0 });
        Assert.That(await first.ResponseStream.MoveNext(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        Assert.That(await second.ResponseStream.MoveNext(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        using JsonDocument staleConfirm = await other.ToolAsync(client, "act", new { nonce = oldPageNonce, command = 0 });
        Assert.That(staleConfirm.RootElement.GetProperty("error").GetProperty("message").GetString(), Does.Contain("changed"));
        Assert.That(dialog.IsOpen, Is.True);
        dialog.Close();
        Assert.That(await first.ResponseStream.MoveNext(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        Assert.That(await second.ResponseStream.MoveNext(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        BattleState battleState = new BattleStateBuilder(session.EngineContext.Definitions)
            .Add(TestHelpers.SimpleBattleUnit(new BattleUnitId(1), new WorldUnitId("hero"), leader.Id, BattleSide.Attacker, hitpoints: 80))
            .Add(TestHelpers.SimpleBattleUnit(new BattleUnitId(2), new WorldUnitId("guard"), guard.Id, BattleSide.Defender, hitpoints: 35))
            .Build(BattleModifiers.None, TestHelpers.SimpleBattleInfo());
        await model.RunAsync(() => session.StartBattle(new BattleSession(session.EngineContext, battleState,
            NullBattleUnitUpgradeResolver.Instance, _ => { }, isAttackerAi: false, isDefenderAi: false,
            canAutoResolve: true, new WorldPosition(3, 3))));
        Assert.That(await first.ResponseStream.MoveNext(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        Assert.That(await second.ResponseStream.MoveNext(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        foreach (int move in Enumerable.Range(0, 2))
        {
            Task<bool> changed = first.ResponseStream.MoveNext(CancellationToken.None);
            var current = model.ActiveBattle!.State.CurrentUnitId;
            var result = await model.ActiveBattle.DispatchCommandAsync(new BattleDefendCommand(current));
            Assert.That(result.Failed, Is.False);
            Assert.That(await changed.WaitAsync(TimeSpan.FromSeconds(3)), Is.True, $"Battle action {move} must notify clients.");
            Assert.That(await second.ResponseStream.MoveNext(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)), Is.True);
        }
        (List<LogLine> battleLines, _) = model.EventLog.Since(logSequence);
        Assert.That(battleLines.Any(line => line.Source == LogSource.Battle), Is.True,
            "Battle events must be logged with the battle source.");
        using CancellationTokenSource cancellation = new();
        Task<bool> stoppedStream = first.ResponseStream.MoveNext(cancellation.Token);
        cancellation.Cancel();
        var cancelled = await Assert.ThrowsAsync<RpcException>(async () => await stoppedStream);
        Assert.That(cancelled!.StatusCode, Is.EqualTo(StatusCode.Cancelled));
        server.Dispose();

    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task GameEventLogReportsBattleLootAtWorldLevel(bool withLoot)
    {
        WorldMap map = TestHelpers.SimpleMap(6, 6);
        UnitDefinition leaderDefinition = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 10, leadership: 3);
        ItemDefinition potion = TestHelpers.SimpleItemDefinition(new ItemDefinitionId("potion"), ItemCategory.PotionHeal);
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        WorldStack ours = TestHelpers.SimpleStack(
            new WorldStackId("ours"),
            human.Id,
            new WorldPosition(5, 5),
            new UnitGrid<WorldUnit>.Builder()
                .Place(TestHelpers.SimpleUnit(new WorldUnitId("our-leader"), leaderDefinition), GridPosition.BackBottom, false)
                .Build(),
            movementPoints: 10);
        WorldRuin ruin = new(
            Id: new WorldFortificationId("ruin1"),
            NameTextId: new ScenarioTextId("Ruins"),
            Footprint: FortificationCalculator.CreateFootprint(new WorldPosition(2, 2), FortificationCalculator.RuinFootprint),
            Variant: new WorldObjectVariant(0),
            Garrison: UnitGrid<WorldUnit>.Empty,
            Resources: withLoot ? new WorldResourceSet(200, 0, 0, 0, 0, 0) : WorldResourceSet.Empty,
            Item: withLoot ? potion.Id : null,
            LooterId: null,
            AiPriority: 3);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(leaderDefinition)
            .WithDefinition(potion)
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .WithStack(ours)
            .WithRuin(ruin)
            .BuildSession();
        using GameModel model = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        await model.World.DispatchCommandAsync(new WorldStartGameCommand());
        BattleState battleState = new BattleStateBuilder(session.EngineContext.Definitions)
            .Add(TestHelpers.SimpleBattleUnit(new BattleUnitId(1), new WorldUnitId("our-leader"), leaderDefinition.Id, BattleSide.Attacker, hitpoints: 80))
            .Build(BattleModifiers.None, TestHelpers.SimpleBattleInfo()) with
        {
            Outcome = new BattleOutcome(BattleSide.Attacker)
        };

        var result = await model.World.DispatchCommandAsync(new WorldResolveFortificationBattleCommand(
            new WorldStackId("ours"), new WorldFortificationId("ruin1"), battleState));

        Assert.That(result.Failed, Is.False);
        (List<LogLine> lines, _) = model.EventLog.Since(0);
        Assert.That(lines.Any(line => line.Source == LogSource.World && line.Text ==
            (withLoot ? "Battle loot: found Gold 200, name" : "Battle loot: nothing found")), Is.True,
            string.Join(" | ", lines.Select(line => $"{line.Source}: {line.Text}")));
    }

    [Test]
    public void MapRowsFollowTheByteEncoding()
    {
        WorldMap map = TestHelpers.BuildMap([
            "H+^=R~E.",
            "D.^H+=^U",
            "........"
        ]);
        UnitDefinition leaderDefinition = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 0, leadership: 1);
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map) with
        {
            FogOfWar = TestHelpers.BuildFogOfWar([
                ".......?",
                "?.......",
                "........"
            ])
        };
        WorldPlayer cityOwner = TestHelpers.SimplePlayer(new WorldPlayerId(2), WorldRace.Human, map);
        WorldPlayer undead = TestHelpers.SimplePlayer(new WorldPlayerId(3), WorldRace.Undead, map);
        WorldStack ownInFog = Stack("own-fog", human.Id, new WorldPosition(7, 0), leaderDefinition);
        WorldStack ownOnCity = Stack("own-city", human.Id, new WorldPosition(3, 1), leaderDefinition);
        WorldStack visibleEnemy = Stack("visible-enemy", undead.Id, new WorldPosition(1, 0), leaderDefinition);
        WorldStack hiddenEnemy = Stack("hidden-enemy", undead.Id, new WorldPosition(2, 0), leaderDefinition) with
        {
            Concealed = true
        };
        WorldStack foggedEnemy = Stack("fogged-enemy", undead.Id, new WorldPosition(0, 1), leaderDefinition) with
        {
            Concealed = true
        };
        WorldCityDefinitionId cityDefinitionId = new(WorldRace.Human, 1);
        WorldCity city = new(
            Id: new WorldFortificationId("town"),
            NameTextId: new ScenarioTextId("Town"),
            DefinitionId: cityDefinitionId,
            OwnerId: cityOwner.Id,
            SubraceId: TestHelpers.NeutralSubrace.Id,
            Footprint: new WorldFootprint(new WorldPosition(3, 1), 2, 1),
            Garrison: UnitGrid<WorldUnit>.Empty,
            Inventory: WorldInventory.Empty,
            AiPriority: 0,
            RiotTurns: 0,
            GrowthTurn: 0);
        WorldCapital capital = new(
            Id: new WorldFortificationId("cap"),
            NameTextId: new ScenarioTextId("Cap"),
            OwnerId: undead.Id,
            Footprint: new WorldFootprint(new WorldPosition(2, 2), 1, 1),
            Garrison: UnitGrid<WorldUnit>.Empty,
            Inventory: WorldInventory.Empty,
            AiPriority: 0,
            CapturedById: human.Id);
        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(leaderDefinition)
            .WithDefinition(TestHelpers.SimpleCityDefinition(cityDefinitionId, WorldResourceSet.Empty))
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithDefinition(TestHelpers.SimpleLord(cityOwner.LordId, cityOwner.Race, LordCategory.Warrior))
            .WithDefinition(TestHelpers.SimpleLord(undead.LordId, undead.Race, LordCategory.Warrior))
            .WithDefinition(new WorldLandmarkDefinition(
                new WorldLandmarkDefinitionId("g000mg0001"),
                new GlobalTextId("Stone"),
                new GlobalTextId("desc"),
                WorldLandmarkType.Structure,
                false,
                1,
                1))
            .WithPlayer(human)
            .WithPlayer(cityOwner)
            .WithPlayer(undead)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .WithStack(ownInFog)
            .WithStack(ownOnCity)
            .WithStack(visibleEnemy)
            .WithStack(hiddenEnemy)
            .WithStack(foggedEnemy)
            .WithCity(city)
            .WithCapital(capital)
            .WithRuin(Ruin("intact", new WorldPosition(5, 1), looter: null))
            .WithRuin(Ruin("looted", new WorldPosition(1, 2), human.Id))
            .WithRod(new WorldRod(new WorldRodId("rod"), human.Id, new WorldPosition(6, 1)))
            .WithResourceNode(new WorldResourceNode(
                new WorldResourceNodeId("gold"),
                new WorldPosition(2, 1),
                WorldResourceType.Gold,
                AiPriority: 0))
            .WithBag(new WorldBag(
                new WorldBagId("bag"),
                new WorldPosition(3, 2),
                new WorldObjectVariant(0),
                WorldInventory.Empty,
                AiPriority: 0))
            .WithTomb(new WorldTomb(
                new WorldTombId("tomb"),
                new WorldPosition(7, 1),
                human.Id,
                leaderDefinition.Id,
                LeaderName: null,
                DestroyerPlayerId: null,
                DestroyerLeaderDefinitionId: null,
                DestroyerLeaderName: null,
                Turn: 1))
            .WithLandmark(new WorldLandmark(
                new WorldLandmarkId("stone"),
                new WorldLandmarkDefinitionId("g000mg0001"),
                new WorldFootprint(new WorldPosition(0, 2), 1, 1)))
            .WithSite(new WorldMageSite(
                new WorldSiteId("mage"),
                new WorldFootprint(new WorldPosition(4, 2), 1, 1),
                new WorldObjectVariant(0),
                new ScenarioTextId("Mage"),
                new ScenarioTextId("Greeting"),
                [],
                [],
                AiPriority: 0))
            .BuildSession();

        PreparedAct<IWorldCommand<Empty>> prepared = ExternalObservation.PrepareWorld(
            session.World.State,
            session.EngineContext,
            TestGameTextProvider.Instance,
            human.Id);
        Snapshot wireSnapshot = RoundTrip(prepared.Act);

        Assert.That(wireSnapshot.Map.Rows, Is.EqualTo(new[]
        {
            "040216170C1C1801",
            "001457012050275E",
            "5F512E5D53141414"
        }));

        static WorldStack Stack(string id, WorldPlayerId owner, WorldPosition position, UnitDefinition leader)
        {
            return TestHelpers.SimpleStack(
                new WorldStackId(id),
                owner,
                position,
                TestHelpers.SingleUnitGrid(new WorldUnitId(id), leader),
                movementPoints: 0);
        }

        static WorldRuin Ruin(string id, WorldPosition position, WorldPlayerId? looter)
        {
            return new WorldRuin(
                new WorldFortificationId(id),
                new ScenarioTextId(id),
                new WorldFootprint(position, 1, 1),
                new WorldObjectVariant(0),
                UnitGrid<WorldUnit>.Empty,
                WorldResourceSet.Empty,
                Item: null,
                looter,
                AiPriority: 0);
        }
    }

    private static Snapshot RoundTrip(ExternalAct act) =>
        ActRequest.Parser.ParseFrom(ExternalActCodec.ToRequest(act).ToByteArray()).Snapshot;

    private static async Task<WebApplication> StartAgentAsync(TestAgentService agent)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0,
            listener => listener.Protocols = HttpProtocols.Http2));
        builder.Services.AddGrpc();
        builder.Services.AddSingleton(agent);
        WebApplication host = builder.Build();
        host.MapGrpcService<TestAgentService>();
        await host.StartAsync();
        return host;
    }

    private static Uri AgentAddress(WebApplication host) =>
        new(host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());

    public sealed class TestAgentService : Agent.AgentBase
    {
        public TaskCompletionSource<ActRequest> Decision { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> TurnEnded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task<ActResponse> Decide(ActRequest request, ServerCallContext context)
        {
            Decision.TrySetResult(request);
            return Task.FromResult(new ActResponse { Version = 17, Command = 0 });
        }

        public override Task<Google.Protobuf.WellKnownTypes.Empty> Notify(AgentMessage request, ServerCallContext context)
        {
            if (request.Text.Contains("WorldTurnEndedEvent", StringComparison.Ordinal))
            {
                TurnEnded.TrySetResult(request.Text);
            }

            return Task.FromResult(new Google.Protobuf.WellKnownTypes.Empty());
        }
    }
}
