using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Gallean.Common;
using Gallean.Configuration;
using Gallean.Engine;
using Gallean.Engine.Contracts;
using Gallean.Engine.Tests;
using Gallean.Entities.GameData;
using Gallean.Tests.Common;
using NUnit.Framework;
using SkiaSharp;

namespace Gallean.Client.Tests;

[NonParallelizable]
public sealed class GamepadControllerTests
{
    private IReadOnlyList<GameCampaign> campaigns = null!;
    private IGameTextProvider texts = null!;
    private IGameDefinitionProvider definitions = null!;
    private IUnitStatsProvider stats = null!;
    private CleanupList cleanupList = null!;

    private sealed class FakeGamepadStateReader : IGamepadStateReader
    {
        public GamepadSnapshot? Snapshot { get; set; }

        public int ReadCount { get; private set; }

        public GamepadSnapshot? ReadSnapshot()
        {
            ReadCount++;
            return Snapshot;
        }
    }

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        (campaigns, texts, definitions, stats) =
            new GameLoader(new RandomProvider(0), GameDataCommon.Path, mod: null).LoadCampaigns(Language.English);
    }

    [SetUp]
    public void SetUp()
    {
        cleanupList = new CleanupList();
    }

    [TearDown]
    public void TearDown()
    {
        cleanupList.Dispose();
    }

    private static GamepadSnapshot Snapshot(
        bool a = false, bool b = false, bool y = false, bool start = false,
        bool dpadUp = false, bool dpadDown = false, bool dpadLeft = false, bool dpadRight = false,
        int stickX = 0, int stickY = 0,
        bool rightShoulder = false, int rightStickX = 0, int rightStickY = 0,
        bool select = false) =>
        new(a, b, y, start, dpadUp, dpadDown, dpadLeft, dpadRight, stickX, stickY, rightShoulder, rightStickX, rightStickY, select);

    private (GameView Window, GameViewModel Game, FakeGamepadStateReader Reader) CreateHarness(Sandbox sb)
    {
        GameViewModel gameViewModel = new TestGameViewModelBuilder()
            .WithSaveStore(new GameSaveStore(sb.GetPath("saves"), 10))
            .WithLeaderStore(new LeaderStore(sb.GetPath("leaders")))
            .WithSettingsStore(new GameSettingsStore(sb.GetPath("config")))
            .Build();

        GameView window = new() { DataContext = gameViewModel };
        FakeGamepadStateReader reader = new();
        GamepadController controller = new(
            window,
            reader,
            timeProvider: new TestTimeProvider(DateTimeOffset.UtcNow, TimeZoneInfo.Utc));

        cleanupList.Add(controller);
        cleanupList.Add(new ActionDisposable(() =>
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }));
        cleanupList.Add(gameViewModel);

        window.Show();

        return (window, gameViewModel, reader);
    }

    private static async Task SkipFramesAsync(int count)
    {
        Dispatcher.UIThread.RunJobs();

        for (int frame = 0; frame < count; frame++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(TimeSpan.FromMilliseconds(5));
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static async Task WaitForPollAsync(FakeGamepadStateReader reader)
    {
        int before = reader.ReadCount;
        await WaitUntilAsync(() => reader.ReadCount > before, "GamepadController did not poll the reader.");
    }

    private static async Task TapAsync(FakeGamepadStateReader reader, GamepadSnapshot pressed)
    {
        reader.Snapshot = pressed;
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string? failureMessage = null)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();

        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(10))
        {
            await SkipFramesAsync(2);
        }

        if (failureMessage is not null)
        {
            Assert.That(condition(), Is.True, failureMessage);
        }
    }

    private ScenarioSelectScreenViewModel ShowScenarioSelect(GameViewModel gameViewModel)
    {
        ScenarioSelectScreenViewModel screen = new(
            gameViewModel,
            NullAssetPreloader.Instance,
            texts,
            definitions,
            stats,
            campaigns,
            customScenarios: []);
        gameViewModel.ShowScreen(screen);

        return screen;
    }

    private RaceSelectScreenViewModel ShowRaceSelect(GameViewModel gameViewModel)
    {
        GameScenario scenario = new(
            ModId: null,
            CustomScenarioId: null,
            "S217SC0000",
            "Fardale's Web",
            null,
            "Destroy the web",
            1,
            48,
            4,
            "Strategy First",
            IsSkirmish: true,
            CanImportLeader: true,
            [
                new ScenarioRace(WorldRace.Elf, new GlobalTextId("X000TG0013")),
                new ScenarioRace(WorldRace.Human, new GlobalTextId("X000TG0000"))
            ],
            []);

        RaceSelectScreenViewModel screen = new(gameViewModel, NullAssetPreloader.Instance, texts, definitions, stats, scenario);
        gameViewModel.ShowScreen(screen);

        return screen;
    }

    private ScenarioConfigurationScreenViewModel ShowScenarioConfiguration(
        GameViewModel gameViewModel,
        bool singleHumanRace = false,
        string scenarioId = "S217SC0000")
    {
        ScenarioRace[] playableRaces = singleHumanRace
            ? [new ScenarioRace(WorldRace.Elf, new GlobalTextId("X000TG0013"))]
            : [
                new ScenarioRace(WorldRace.Elf, new GlobalTextId("X000TG0013")),
                new ScenarioRace(WorldRace.Human, new GlobalTextId("X000TG0000"))
            ];

        GameScenario scenario = new(
            ModId: null,
            CustomScenarioId: null,
            scenarioId,
            "Fardale's Web",
            null,
            "Destroy the web",
            1,
            48,
            4,
            "Strategy First",
            IsSkirmish: true,
            CanImportLeader: true,
            playableRaces,
            []);

        ScenarioConfigurationScreenViewModel screen = new(gameViewModel, texts, definitions, stats, scenario, [.. playableRaces]);
        gameViewModel.ShowScreen(screen);

        return screen;
    }

    private static ComboBox FindComboBox(GameView window, object itemsSource) =>
        window.GetVisualDescendants()
            .OfType<ComboBox>()
            .First(combo => ReferenceEquals(combo.ItemsSource, itemsSource));

    [AvaloniaTest]
    public async Task MainMenu_InitialFocus_IsFirstVisibleButton()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, _) = CreateHarness(sb);

        gameViewModel.ShowScreen(new MainMenuScreenViewModel(gameViewModel, saves: []));

        await WaitUntilAsync(() =>
        {
            MainMenuScreenView? view = window.GetVisualDescendants().OfType<MainMenuScreenView>().FirstOrDefault();
            return view is not null && window.FocusManager?.GetFocusedElement() == view.NewCampaign;
        });

        MainMenuScreenView mainMenu = window.GetVisualDescendants().OfType<MainMenuScreenView>().First();
        Assert.That(window.FocusManager?.GetFocusedElement(), Is.EqualTo(mainMenu.NewCampaign));
    }

    [AvaloniaTest]
    public async Task MainMenu_DPadDown_MovesFocusToNextButton()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        gameViewModel.ShowScreen(new MainMenuScreenViewModel(gameViewModel, saves: []));

        MainMenuScreenView mainMenu = window.GetVisualDescendants().OfType<MainMenuScreenView>().First();
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() == mainMenu.NewCampaign);
        Assert.That(window.FocusManager?.GetFocusedElement(), Is.EqualTo(mainMenu.NewCampaign));

        await TapAsync(reader, Snapshot(dpadDown: true));

        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() == mainMenu.NewScenario);
        Assert.That(window.FocusManager?.GetFocusedElement(), Is.EqualTo(mainMenu.NewScenario));
    }

    [AvaloniaTest]
    public async Task MainMenu_DPadUp_MovesFocusToPreviousButton()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        gameViewModel.ShowScreen(new MainMenuScreenViewModel(gameViewModel, saves: []));

        MainMenuScreenView mainMenu = window.GetVisualDescendants().OfType<MainMenuScreenView>().First();
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() == mainMenu.NewCampaign);

        await TapAsync(reader, Snapshot(dpadDown: true));
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() == mainMenu.NewScenario);

        await TapAsync(reader, Snapshot(dpadUp: true));
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() == mainMenu.NewCampaign);

        Assert.That(window.FocusManager?.GetFocusedElement(), Is.EqualTo(mainMenu.NewCampaign));
    }

    [AvaloniaTest]
    public async Task MainMenu_AButton_ActivatesFocusedButton()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        gameViewModel.ShowScreen(new MainMenuScreenViewModel(gameViewModel, saves: []));

        MainMenuScreenView mainMenu = window.GetVisualDescendants().OfType<MainMenuScreenView>().First();
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() == mainMenu.NewCampaign);

        int clickCount = 0;
        mainMenu.NewCampaign.Click += (_, _) => clickCount++;

        reader.Snapshot = Snapshot(a: true);

        await WaitUntilAsync(() => clickCount > 0);
        Assert.That(clickCount, Is.GreaterThan(0));
    }

    [AvaloniaTest]
    public async Task MainMenu_WhenWindowMinimized_IgnoresGamepadInput()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        gameViewModel.ShowScreen(new MainMenuScreenViewModel(gameViewModel, saves: []));

        MainMenuScreenView mainMenu = window.GetVisualDescendants().OfType<MainMenuScreenView>().First();
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() == mainMenu.NewCampaign);

        window.WindowState = WindowState.Minimized;
        reader.Snapshot = Snapshot(dpadDown: true);
        await SkipFramesAsync(5);
        reader.Snapshot = Snapshot();
        await SkipFramesAsync(5);

        Assert.That(window.FocusManager?.GetFocusedElement(), Is.EqualTo(mainMenu.NewCampaign));
    }

    [AvaloniaTest]
    public async Task ScenarioSelect_InitialFocus_IsScenarioList()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, _) = CreateHarness(sb);

        ShowScenarioSelect(gameViewModel);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ListBox>().Any());
        ListBox list = window.GetVisualDescendants().OfType<ListBox>().First();

        await WaitUntilAsync(() =>
            window.FocusManager?.GetFocusedElement() is Visual focused &&
            (ReferenceEquals(focused, list) || list.IsVisualAncestorOf(focused)));

        Visual? focusedElement = window.FocusManager?.GetFocusedElement() as Visual;
        Assert.That(focusedElement, Is.Not.Null);
        Assert.That(ReferenceEquals(focusedElement, list) || list.IsVisualAncestorOf(focusedElement!), Is.True);
    }

    [AvaloniaTest]
    public async Task ScenarioSelect_AButton_StartsSelectedScenario()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        ShowScenarioSelect(gameViewModel);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ScenarioSelectScreenView>().Any());
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() is not null);

        string focusedBefore = window.FocusManager?.GetFocusedElement()?.GetType().Name ?? "null";

        reader.Snapshot = Snapshot(a: true);

        await WaitUntilAsync(() => gameViewModel.TopScreen is RaceSelectScreenViewModel);

        Assert.That(
            gameViewModel.TopScreen,
            Is.InstanceOf<RaceSelectScreenViewModel>(),
            $"A button did not start the scenario; focused element was {focusedBefore}");
    }

    [AvaloniaTest]
    public async Task ScenarioSelect_BButton_ReturnsToMainMenu()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        ShowScenarioSelect(gameViewModel);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ScenarioSelectScreenView>().Any());
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() is not null);

        reader.Snapshot = Snapshot(b: true);

        await WaitUntilAsync(() => gameViewModel.TopScreen is MainMenuScreenViewModel);
        Assert.That(gameViewModel.TopScreen, Is.InstanceOf<MainMenuScreenViewModel>());
    }

    [AvaloniaTest]
    public async Task RaceSelect_DPadRight_CyclesPlayerTypeWithWraparound()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        RaceSelectScreenViewModel raceSelect = ShowRaceSelect(gameViewModel);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<RaceSelectScreenView>().Any());
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() is not null);

        RaceSelectItemViewModel elf = raceSelect.Races[0];
        Assert.That(elf.PlayerType, Is.EqualTo(PlayerType.Human));

        await TapAsync(reader, Snapshot(dpadRight: true));
        await WaitUntilAsync(() => elf.PlayerType == PlayerType.Computer, "First DPadRight did not cycle Human -> Computer.");

        await TapAsync(reader, Snapshot(dpadRight: true));
        await WaitUntilAsync(() => elf.PlayerType == PlayerType.Human, "Second DPadRight did not wrap Computer -> Human.");

        Assert.That(elf.PlayerType, Is.EqualTo(PlayerType.Human));
    }

    [AvaloniaTest]
    public async Task RaceSelect_DPadLeft_CyclesPlayerTypeBackward()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        RaceSelectScreenViewModel raceSelect = ShowRaceSelect(gameViewModel);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<RaceSelectScreenView>().Any());
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() is not null);

        RaceSelectItemViewModel elf = raceSelect.Races[0];
        Assert.That(elf.PlayerType, Is.EqualTo(PlayerType.Human));

        await TapAsync(reader, Snapshot(dpadLeft: true));
        await WaitUntilAsync(() => elf.PlayerType == PlayerType.Computer, "First DPadLeft did not wrap Human -> Computer.");

        await TapAsync(reader, Snapshot(dpadLeft: true));
        await WaitUntilAsync(() => elf.PlayerType == PlayerType.Human, "Second DPadLeft did not cycle Computer -> Human.");

        Assert.That(elf.PlayerType, Is.EqualTo(PlayerType.Human));
    }

    [AvaloniaTest]
    public async Task RaceSelect_DPadRight_WhenFocusLagsSelection_ChangesSelectedRace()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        RaceSelectScreenViewModel raceSelect = ShowRaceSelect(gameViewModel);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ListBox>().Any());
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() is not null);

        ListBox list = window.GetVisualDescendants().OfType<ListBox>().First();
        list.SelectedIndex = 1;
        await SkipFramesAsync(2);

        RaceSelectItemViewModel elf = raceSelect.Races[0];
        RaceSelectItemViewModel human = raceSelect.Races[1];
        Assert.That(elf.PlayerType, Is.EqualTo(PlayerType.Human));
        Assert.That(human.PlayerType, Is.EqualTo(PlayerType.Computer));

        await TapAsync(reader, Snapshot(dpadRight: true));
        await WaitUntilAsync(() => human.PlayerType == PlayerType.Human, "DPadRight did not cycle selected race.");

        Assert.That(human.PlayerType, Is.EqualTo(PlayerType.Human));
        Assert.That(elf.PlayerType, Is.EqualTo(PlayerType.Human));
    }

    [AvaloniaTest]
    public async Task RaceSelect_ComboBoxDropdown_RemainsOpenWithGamepadControllerRunning()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        ShowRaceSelect(gameViewModel);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ComboBox>().Any());
        ComboBox combo = window.GetVisualDescendants().OfType<ComboBox>().First();
        combo.Focus();
        combo.IsDropDownOpen = true;

        // Connected idle gamepad must not steal focus out of the open ComboBox popup.
        reader.Snapshot = Snapshot();
        await SkipFramesAsync(10);

        Assert.That(combo.IsDropDownOpen, Is.True);
    }

    [AvaloniaTest]
    public async Task RaceSelect_AButton_OpensScenarioConfiguration()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        ShowRaceSelect(gameViewModel);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<RaceSelectScreenView>().Any());
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() is not null);

        reader.Snapshot = Snapshot(a: true);

        await WaitUntilAsync(() => gameViewModel.TopScreen is ScenarioConfigurationScreenViewModel);
        Assert.That(gameViewModel.TopScreen, Is.InstanceOf<ScenarioConfigurationScreenViewModel>());
    }

    [AvaloniaTest]
    public async Task RaceSelect_BButton_ReturnsToScenarioSelect()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        ShowScenarioSelect(gameViewModel);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ScenarioSelectScreenView>().Any());

        ScenarioSelectScreenViewModel scenarioSelect = (ScenarioSelectScreenViewModel)gameViewModel.TopScreen!;
        scenarioSelect.StartCommand.Execute(null);

        await WaitUntilAsync(() => gameViewModel.TopScreen is RaceSelectScreenViewModel);
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<RaceSelectScreenView>().Any());
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() is not null);

        reader.Snapshot = Snapshot(b: true);

        await WaitUntilAsync(() => gameViewModel.TopScreen is ScenarioSelectScreenViewModel);
        Assert.That(gameViewModel.TopScreen, Is.InstanceOf<ScenarioSelectScreenViewModel>());
    }

    [AvaloniaTest]
    public async Task ScenarioConfiguration_DPadRight_CyclesPortraitWithWraparound()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        ScenarioConfigurationScreenViewModel configuration = ShowScenarioConfiguration(gameViewModel);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<Button>().Any(b => b.Classes.Contains("portrait")));
        Button portrait = window.GetVisualDescendants()
            .OfType<Button>()
            .First(b => b.Classes.Contains("portrait"));
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() == portrait);
        Assert.That(window.FocusManager?.GetFocusedElement(), Is.EqualTo(portrait));

        Assert.That(configuration.LordFaceVariant, Is.EqualTo(0));

        await TapAsync(reader, Snapshot(dpadRight: true));
        await WaitUntilAsync(() => configuration.LordFaceVariant == 1, "DPadRight did not advance portrait.");

        await TapAsync(reader, Snapshot(dpadLeft: true));
        await WaitUntilAsync(() => configuration.LordFaceVariant == 0, "DPadLeft did not step back portrait.");

        // Turning backward from the first variant wraps around to the last one.
        await TapAsync(reader, Snapshot(dpadLeft: true));
        await WaitUntilAsync(() => configuration.LordFaceVariant == 3, "DPadLeft did not wrap portrait to last variant.");

        Assert.That(configuration.LordFaceVariant, Is.EqualTo(3));
    }

    [AvaloniaTest]
    public async Task ScenarioConfiguration_DPadRight_CyclesLordCategory()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        ScenarioConfigurationScreenViewModel configuration = ShowScenarioConfiguration(gameViewModel);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ComboBox>().Any(c => ReferenceEquals(c.ItemsSource, configuration.LordCategories)));

        ComboBox lordCombo = FindComboBox(window, configuration.LordCategories);
        lordCombo.Focus();
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() == lordCombo);

        Assert.That(configuration.SelectedLordCategory, Is.EqualTo(LordCategory.Warrior));

        await TapAsync(reader, Snapshot(dpadRight: true));
        await WaitUntilAsync(() => configuration.SelectedLordCategory == LordCategory.Mage, "DPadRight did not advance lord category.");

        await TapAsync(reader, Snapshot(dpadLeft: true));
        await WaitUntilAsync(() => configuration.SelectedLordCategory == LordCategory.Warrior, "DPadLeft did not restore lord category.");

        Assert.That(configuration.SelectedLordCategory, Is.EqualTo(LordCategory.Warrior));
    }

    [AvaloniaTest]
    public async Task ScenarioConfiguration_DPadRight_CyclesDifficultyWithWraparound()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        ScenarioConfigurationScreenViewModel configuration = ShowScenarioConfiguration(gameViewModel);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ComboBox>().Any(c => ReferenceEquals(c.ItemsSource, configuration.Difficulties)));

        ComboBox difficultyCombo = FindComboBox(window, configuration.Difficulties);
        difficultyCombo.Focus();
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() == difficultyCombo);

        Assert.That(configuration.SelectedDifficulty, Is.EqualTo(WorldDifficulty.Average));

        // Average -> Hard -> VeryHard -> Easy (wraps around at the end).
        for (int press = 0; press < 3; press++)
        {
            await TapAsync(reader, Snapshot(dpadRight: true));
        }

        await WaitUntilAsync(() => configuration.SelectedDifficulty == WorldDifficulty.Easy);
        Assert.That(configuration.SelectedDifficulty, Is.EqualTo(WorldDifficulty.Easy));
    }

    [AvaloniaTest]
    public async Task ScenarioConfiguration_YButton_OpensLeaderImport()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        // A single human race enables leader importing.
        ShowScenarioConfiguration(gameViewModel, singleHumanRace: true);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ScenarioConfigurationScreenView>().Any());
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() is not null);

        await TapAsync(reader, Snapshot(y: true));
        await WaitUntilAsync(() => gameViewModel.TopScreen is LeaderImportScreenViewModel);
        Assert.That(gameViewModel.TopScreen, Is.InstanceOf<LeaderImportScreenViewModel>());

        // The circle button cancels the import window and returns to the lord screen.
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() is not null);

        await TapAsync(reader, Snapshot(b: true));
        await WaitUntilAsync(() => gameViewModel.TopScreen is ScenarioConfigurationScreenViewModel);
        Assert.That(gameViewModel.TopScreen, Is.InstanceOf<ScenarioConfigurationScreenViewModel>());
    }

    [AvaloniaTest]
    public async Task ScenarioConfiguration_AButton_AdvancesToNextPlayer()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        ScenarioConfigurationScreenViewModel configuration = ShowScenarioConfiguration(gameViewModel);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ComboBox>().Any(c => ReferenceEquals(c.ItemsSource, configuration.Difficulties)));
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() is not null);

        Assert.That(configuration.IsLastPlayer, Is.False);

        // Focus a non-button control so A confirms the screen instead of activating a button.
        ComboBox difficultyCombo = FindComboBox(window, configuration.Difficulties);
        difficultyCombo.Focus();
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() == difficultyCombo);

        await TapAsync(reader, Snapshot(a: true));

        await WaitUntilAsync(() => gameViewModel.TopScreen is ScenarioConfigurationScreenViewModel { IsLastPlayer: true });
        Assert.That(gameViewModel.TopScreen, Is.InstanceOf<ScenarioConfigurationScreenViewModel>());
    }

    [AvaloniaTest]
    public async Task ScenarioConfiguration_AButton_StartsGameForLastPlayer()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        // An unknown scenario id makes the game start fail fast; the error screen proves that
        // the A button reached StartGameCommand.
        ScenarioConfigurationScreenViewModel configuration = ShowScenarioConfiguration(
            gameViewModel, singleHumanRace: true, scenarioId: "S000SC0000");

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ComboBox>().Any(c => ReferenceEquals(c.ItemsSource, configuration.Difficulties)));

        ComboBox difficultyCombo = FindComboBox(window, configuration.Difficulties);
        difficultyCombo.Focus();
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() == difficultyCombo);

        reader.Snapshot = Snapshot(a: true);
        await SkipFramesAsync(2);

        await WaitUntilAsync(() => gameViewModel.TopScreen is ErrorScreenViewModel);
        Assert.That(gameViewModel.TopScreen, Is.InstanceOf<ErrorScreenViewModel>());
    }

    [AvaloniaTest]
    public async Task RaceSelect_DPadUp_DoesNotFocusScenarioListBehind()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        ShowScenarioSelect(gameViewModel);

        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() is ListBoxItem);
        await SkipFramesAsync(10);

        ScenarioSelectScreenViewModel scenarioSelect = (ScenarioSelectScreenViewModel)gameViewModel.TopScreen!;
        scenarioSelect.StartCommand.Execute(null);

        await WaitUntilAsync(() => gameViewModel.TopScreen is RaceSelectScreenViewModel);
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<RaceSelectScreenView>().Any());
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() is ListBoxItem);
        await SkipFramesAsync(10);

        // Focus the top row's player type selector and push up: there is nothing above it on
        // the race screen, so focus must stay put instead of jumping to the scenario list that
        // is still stacked underneath (whose focus adorner would show through as a ghost row).
        RaceSelectScreenView raceView = window.GetVisualDescendants().OfType<RaceSelectScreenView>().First();
        ComboBox playerType = raceView.GetVisualDescendants().OfType<ComboBox>().First();
        playerType.Focus();
        await WaitUntilAsync(() => window.FocusManager?.GetFocusedElement() == playerType);

        await TapAsync(reader, Snapshot(dpadUp: true));
        await SkipFramesAsync(5);

        Assert.That(window.FocusManager?.GetFocusedElement(), Is.EqualTo(playerType));
    }

    private async Task<(GameView Window, GameViewModel Game, WorldScreenViewModel World, WorldScreenView View, FakeGamepadStateReader Reader)> CreateWorldHarnessAsync(
        Sandbox sb,
        bool includeCapital = false)
    {
        TestAssetProviderBuilder assetBuilder = new();
        Sprite ground = assetBuilder.CreateSprite(SKColors.Gray, 64, 32);
        Sprite feature = assetBuilder.CreateSprite(SKColors.Red, 8, 8);
        Animation animation = assetBuilder.CreateAnimation(
            new AssetAnimationMetadata(FrameCount: 1, Width: 8, Height: 8, OffsetX: 0, OffsetY: 0, TriggerFrame: null, SecondTriggerFrame: null),
            [feature]);
        TestAssetProvider testAssets = cleanupList.Add(assetBuilder
            .ResolveSprite(key => key is AssetSpriteKey.Ground ? ground : feature, long.MaxValue)
            .ResolveAnimation(_ => animation, long.MaxValue)
            .ResolveSound(_ => null, long.MaxValue)
            .Build());

        NullAudioPlayer audioPlayer = new();
        GameViewModel gameViewModel = new TestGameViewModelBuilder()
            .WithAssets(testAssets)
            .WithAudioPlayer(audioPlayer)
            .WithSaveStore(new GameSaveStore(sb.GetPath("saves"), 10))
            .WithLeaderStore(new LeaderStore(sb.GetPath("leaders")))
            .WithSettingsStore(new GameSettingsStore(sb.GetPath("config")))
            .Build();

        GameView window = new()
        {
            DataContext = gameViewModel,
            WindowState = WindowState.Normal,
            SizeToContent = SizeToContent.Manual,
            Width = 1366,
            Height = 768
        };
        AssetScope.SetAssets(window, testAssets);
        AudioScope.SetAudio(window, audioPlayer);

        FakeGamepadStateReader reader = new();
        GamepadController controller = new(
            window,
            reader,
            timeProvider: new TestTimeProvider(DateTimeOffset.UtcNow, TimeZoneInfo.Utc));

        cleanupList.Add(controller);
        cleanupList.Add(new ActionDisposable(() =>
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }));
        cleanupList.Add(gameViewModel);

        string[] mapRows = Enumerable.Repeat(new string('.', 24), 24).ToArray();
        WorldMap map = TestHelpers.BuildMap(mapRows);
        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        UnitDefinition leader = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("Leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 10,
            leadership: 6);
        WorldStack alpha = TestHelpers.SimpleStack(
            new WorldStackId("Alpha"),
            player.Id,
            new WorldPosition(12, 12),
            TestHelpers.SingleUnitGrid(new WorldUnitId("leader1"), leader),
            movementPoints: 10);
        WorldStack exhausted = TestHelpers.SimpleStack(
            new WorldStackId("Exhausted"),
            player.Id,
            new WorldPosition(14, 12),
            TestHelpers.SingleUnitGrid(new WorldUnitId("leader2"), leader),
            movementPoints: 0);
        WorldStack bravo = TestHelpers.SimpleStack(
            new WorldStackId("Bravo"),
            player.Id,
            new WorldPosition(16, 12),
            TestHelpers.SingleUnitGrid(new WorldUnitId("leader3"), leader),
            movementPoints: 10);

        TestWorldEngineBuilder worldBuilder = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(leader)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithPlayer(player)
            .WithStack(alpha)
            .WithStack(exhausted)
            .WithStack(bravo)
            .WithSubrace(TestHelpers.NeutralSubrace);

        if (includeCapital)
        {
            WorldCapital capital = TestHelpers.SimpleCapital(
                new WorldFortificationId("Capital"),
                player.Id,
                new WorldPosition(4, 4),
                UnitGrid<WorldUnit>.Empty);
            worldBuilder.WithCapital(capital);
        }

        (GameSession session, _) = worldBuilder.BuildSession();
        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        window.Show();

        WorldScreenViewModel world = new(gameModel, gameViewModel, new RandomProvider(0));
        gameViewModel.ShowScreen(world);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<WorldScreenView>().Any(), "WorldScreenView did not attach.");
        WorldScreenView worldView = window.GetVisualDescendants().OfType<WorldScreenView>().First();

        await WaitUntilAsync(() => worldView.SnapshotWorker?.Current is not null, "WorldScreenSnapshotWorker did not produce an initial snapshot.");
        world.CompleteGameStart();
        await SkipFramesAsync(4);

        return (window, gameViewModel, world, worldView, reader);
    }

    [AvaloniaTest]
    public async Task World_RightStick_PansMapCamera()
    {
        using Sandbox sb = Sandbox.Create();
        (_, _, _, WorldScreenView worldView, FakeGamepadStateReader reader) = await CreateWorldHarnessAsync(sb);

        Point initialCenter = worldView.Camera.Center;

        reader.Snapshot = Snapshot(rightStickX: 30000, rightStickY: 20000);
        await WaitUntilAsync(
            () => worldView.Camera.Center.X > initialCenter.X + 20 && worldView.Camera.Center.Y > initialCenter.Y + 20,
            "Right stick did not pan the world camera.");

        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);
        Point stoppedTarget = worldView.Camera.Target;
        await SkipFramesAsync(5);

        Assert.That(worldView.Camera.Target.X, Is.EqualTo(stoppedTarget.X).Within(0.01));
        Assert.That(worldView.Camera.Target.Y, Is.EqualTo(stoppedTarget.Y).Within(0.01));
    }

    [AvaloniaTest]
    public async Task World_LeftStick_MovesVirtualCursorAndUpdatesMapHover()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, _, WorldScreenViewModel world, _, FakeGamepadStateReader reader) = await CreateWorldHarnessAsync(sb);

        Assert.That(CursorScope.GetVirtualPosition(window), Is.Null);

        Point center = new(window.ClientSize.Width / 2.0, window.ClientSize.Height / 2.0);
        reader.Snapshot = Snapshot(stickX: 32767, stickY: 16000);

        await WaitUntilAsync(() =>
        {
            Point? pos = CursorScope.GetVirtualPosition(window);
            return pos is not null && pos.Value.X > center.X + 20 && pos.Value.Y > center.Y + 5;
        }, "Left stick did not move the virtual cursor.");

        await WaitUntilAsync(() => world.RenderRequest.Cursor.HoverTile is not null, "Moving the virtual cursor did not update world hover tile.");

        Point? finalPosition = CursorScope.GetVirtualPosition(window);
        Assert.That(finalPosition, Is.Not.Null);
        Assert.That(finalPosition!.Value.X, Is.GreaterThan(center.X));
        Assert.That(finalPosition.Value.Y, Is.GreaterThan(center.Y));
    }

    [AvaloniaTest]
    public async Task World_RightShoulder_SelectsFirstAvailableAndCyclesActiveHeroes()
    {
        using Sandbox sb = Sandbox.Create();
        (_, _, WorldScreenViewModel world, _, FakeGamepadStateReader reader) = await CreateWorldHarnessAsync(sb);

        Assert.That(world.StackItems.All(item => !item.IsSelected), Is.True);

        // First R1 press selects the first available hero (Alpha).
        await TapAsync(reader, Snapshot(rightShoulder: true));
        await WaitUntilAsync(() => world.StackItems.First(i => i.StackId == new WorldStackId("Alpha")).IsSelected, "R1 did not select the first available hero.");

        // Second R1 press skips the exhausted hero and selects Bravo.
        await TapAsync(reader, Snapshot(rightShoulder: true));
        await WaitUntilAsync(() => world.StackItems.First(i => i.StackId == new WorldStackId("Bravo")).IsSelected, "R1 did not switch to the next active hero.");

        // Third R1 press wraps back to Alpha.
        await TapAsync(reader, Snapshot(rightShoulder: true));
        await WaitUntilAsync(() => world.StackItems.First(i => i.StackId == new WorldStackId("Alpha")).IsSelected, "R1 did not wrap back to the first active hero.");
    }

    [AvaloniaTest]
    public async Task World_AButton_ClicksMapToSelectHeroAndBuildMovePath()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, _, WorldScreenViewModel world, WorldScreenView worldView, FakeGamepadStateReader reader) = await CreateWorldHarnessAsync(sb);

        // Center the camera on Alpha (12, 12) so the default virtual cursor at screen center lands directly on Alpha.
        WorldPosition alphaTile = new(12, 12);
        worldView.Camera.LookAt(WorldTransform.ToWorldPoint(alphaTile));
        await SkipFramesAsync(2);

        Assert.That(world.StackItems.All(item => !item.IsSelected), Is.True);

        // Pressing A clicks the tile under the cursor, selecting Alpha.
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(() => world.StackItems.First(i => i.StackId == new WorldStackId("Alpha")).IsSelected, "A button did not select the hero under the cursor.");

        // Move the virtual cursor away from Alpha with the left stick onto a neighboring tile.
        reader.Snapshot = Snapshot(stickX: 32767);
        await WaitUntilAsync(() => world.RenderRequest.Cursor.HoverTile is { } hovered && hovered != alphaTile, "Left stick did not move cursor to a neighboring tile.");
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        // Pressing A again clicks that tile and builds a move path (without finishing the stack as Enter would).
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(() => world.RenderRequest.Cursor.Path is not null, "A button did not set a move path on the clicked tile.");
        Assert.That(world.StackItems.First(i => i.StackId == new WorldStackId("Alpha")).IsFinished, Is.False);
    }

    [AvaloniaTest]
    public async Task World_AButton_ClicksHudButtonAndDeactivatesVirtualCursor()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, _, WorldScreenView worldView, FakeGamepadStateReader reader) = await CreateWorldHarnessAsync(sb, includeCapital: true);

        Button capitalButton = worldView.GetVisualDescendants()
            .OfType<Button>()
            .First(button => button.Classes.Contains("primary"));
        Point? buttonCenter = capitalButton.TranslatePoint(new Point(capitalButton.Bounds.Width / 2.0, capitalButton.Bounds.Height / 2.0), window);
        Assert.That(buttonCenter, Is.Not.Null);

        // Start from a known mouse location near the Capital button, then nudge with the right stick and click with A.
        window.MouseMove(buttonCenter!.Value);
        await SkipFramesAsync(2);

        await TapAsync(reader, Snapshot(a: true));

        await WaitUntilAsync(() => gameViewModel.TopScreen is ManagementScreenViewModel, "A button did not click the Capital HUD button.");
        await WaitUntilAsync(() => CursorScope.GetVirtualPosition(window) is null, "Virtual cursor did not hide after leaving the world screen.");
    }

    [AvaloniaTest]
    public async Task World_RealMouseMove_HidesVirtualCursor()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, _, _, _, FakeGamepadStateReader reader) = await CreateWorldHarnessAsync(sb);

        reader.Snapshot = Snapshot(stickX: 25000);
        await WaitUntilAsync(() => CursorScope.GetVirtualPosition(window) is not null, "Left stick did not activate the virtual cursor.");
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        window.MouseMove(new Point(200, 200));
        await SkipFramesAsync(2);

        Assert.That(CursorScope.GetVirtualPosition(window), Is.Null);
    }

    [AvaloniaTest]
    public async Task World_HoldingAAcrossTransition_DoesNotTriggerPhantomClick()
    {
        using Sandbox sb = Sandbox.Create();
        (_, GameViewModel gameViewModel, WorldScreenViewModel world, WorldScreenView worldView, FakeGamepadStateReader reader) = await CreateWorldHarnessAsync(sb);

        WorldPosition alphaTile = new(12, 12);
        worldView.Camera.LookAt(WorldTransform.ToWorldPoint(alphaTile));
        await SkipFramesAsync(2);

        // Open a modal screen on top of World and hold A there.
        ExitPromptViewModel prompt = new(gameViewModel);
        gameViewModel.OpenScreen(prompt);
        await SkipFramesAsync(2);

        reader.Snapshot = Snapshot(a: true);
        await WaitForPollAsync(reader);

        // Close the modal while A is still held — returning to World must not click the map.
        gameViewModel.CloseScreen(prompt);
        await WaitUntilAsync(() => ReferenceEquals(gameViewModel.TopScreen, world));
        await WaitForPollAsync(reader);
        await SkipFramesAsync(4);

        Assert.That(world.StackItems.All(item => !item.IsSelected), Is.True, "Holding A across a screen transition should not click the map.");

        // Releasing and pressing A fresh clicks normally.
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);
        await TapAsync(reader, Snapshot(a: true));

        await WaitUntilAsync(() => world.StackItems.First(i => i.StackId == new WorldStackId("Alpha")).IsSelected, "Fresh A press after release did not click the map.");
    }

    [AvaloniaTest]
    public async Task World_Select_WithConfirmEnabled_OpensPromptAndConfirmEndsTurn()
    {
        using Sandbox sb = Sandbox.Create();
        (_, GameViewModel gameViewModel, WorldScreenViewModel world, _, FakeGamepadStateReader reader) = await CreateWorldHarnessAsync(sb);

        Assert.That(gameViewModel.Settings.ConfirmEndTurn, Is.True);
        int initialTurn = world.RenderRequest.State.TurnInfo.TurnNumber;

        await TapAsync(reader, Snapshot(select: true));
        await WaitUntilAsync(() => gameViewModel.TopScreen is ConfirmPromptViewModel, "Select did not open the end turn confirmation prompt.");
        Assert.That(world.RenderRequest.State.TurnInfo.TurnNumber, Is.EqualTo(initialTurn));

        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));

        await WaitUntilAsync(() => ReferenceEquals(gameViewModel.TopScreen, world), "Confirming the prompt did not return to the world screen.");
        await WaitUntilAsync(() => world.RenderRequest.State.TurnInfo.TurnNumber == initialTurn + 1, "Confirming the prompt did not end the turn.");
    }

    [AvaloniaTest]
    public async Task World_Select_WithConfirmEnabled_CancelKeepsCurrentTurn()
    {
        using Sandbox sb = Sandbox.Create();
        (_, GameViewModel gameViewModel, WorldScreenViewModel world, _, FakeGamepadStateReader reader) = await CreateWorldHarnessAsync(sb);

        int initialTurn = world.RenderRequest.State.TurnInfo.TurnNumber;

        await TapAsync(reader, Snapshot(select: true));
        await WaitUntilAsync(() => gameViewModel.TopScreen is ConfirmPromptViewModel, "Select did not open the end turn confirmation prompt.");

        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(b: true));

        await WaitUntilAsync(() => ReferenceEquals(gameViewModel.TopScreen, world), "Canceling the prompt did not return to the world screen.");
        await SkipFramesAsync(4);
        Assert.That(world.RenderRequest.State.TurnInfo.TurnNumber, Is.EqualTo(initialTurn));
    }

    [AvaloniaTest]
    public async Task World_Select_WithConfirmDisabled_EndsTurnImmediately()
    {
        using Sandbox sb = Sandbox.Create();
        (_, GameViewModel gameViewModel, WorldScreenViewModel world, _, FakeGamepadStateReader reader) = await CreateWorldHarnessAsync(sb);

        gameViewModel.UpdateSettings(gameViewModel.Settings with { ConfirmEndTurn = false });
        int initialTurn = world.RenderRequest.State.TurnInfo.TurnNumber;

        await TapAsync(reader, Snapshot(select: true));

        await WaitUntilAsync(() => world.RenderRequest.State.TurnInfo.TurnNumber == initialTurn + 1, "Select did not end the turn immediately when confirmation is disabled.");
        Assert.That(gameViewModel.TopScreen, Is.SameAs(world));
    }
}
