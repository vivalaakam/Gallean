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
        bool select = false, bool leftShoulder = false,
        bool x = false, bool leftTrigger = false,
        GamepadGlyphStyle glyphStyle = GamepadGlyphStyle.Xbox,
        bool rightTrigger = false) =>
        new(a, b, y, start, dpadUp, dpadDown, dpadLeft, dpadRight, stickX, stickY, rightShoulder, rightStickX, rightStickY, select, leftShoulder, x, leftTrigger, glyphStyle, rightTrigger);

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
        bool includeCapital = false,
        bool adjacentStacks = false)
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
            adjacentStacks ? new WorldPosition(13, 12) : new WorldPosition(14, 12),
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

        // L1 cycles backwards from Alpha to Bravo.
        await TapAsync(reader, Snapshot(leftShoulder: true));
        await WaitUntilAsync(() => world.StackItems.First(i => i.StackId == new WorldStackId("Bravo")).IsSelected, "L1 did not select the previous active hero.");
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

    [AvaloniaTest]
    public async Task City_Shoulders_SwitchTabsForwardAndBackwardWithWraparound()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, WorldScreenViewModel world, _, FakeGamepadStateReader reader) = await CreateWorldHarnessAsync(sb, includeCapital: true);

        world.OpenCapitalCommand.Execute(null);
        await WaitUntilAsync(() => gameViewModel.TopScreen is ManagementScreenViewModel, "Capital screen did not open.");
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ManagementScreenView>().Any(), "ManagementScreenView did not attach.");
        await SkipFramesAsync(2);

        ManagementScreenViewModel management = (ManagementScreenViewModel)gameViewModel.TopScreen!;
        Assert.That(management.Tabs.Count, Is.GreaterThanOrEqualTo(3));
        Assert.That(management.SelectedTab, Is.SameAs(management.Tabs[0]));

        // R1 advances to the next tab.
        await TapAsync(reader, Snapshot(rightShoulder: true));
        await WaitUntilAsync(() => ReferenceEquals(management.SelectedTab, management.Tabs[1]), "R1 did not switch to the next tab.");

        // L1 steps back to the previous tab.
        await TapAsync(reader, Snapshot(leftShoulder: true));
        await WaitUntilAsync(() => ReferenceEquals(management.SelectedTab, management.Tabs[0]), "L1 did not switch to the previous tab.");

        // L1 from the first tab wraps around to the last tab.
        await TapAsync(reader, Snapshot(leftShoulder: true));
        await WaitUntilAsync(() => ReferenceEquals(management.SelectedTab, management.Tabs[^1]), "L1 did not wrap around to the last tab.");
    }

    [AvaloniaTest]
    public async Task CityTab_L2FaceButtonChords_UpdateDisabledStatesAndExecuteUnitActions()
    {
        using Sandbox sb = Sandbox.Create();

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

        WorldMap map = TestHelpers.SimpleMap(12, 12);
        WorldPlayerBuildingDefinition temple = new(
            Id: new WorldPlayerBuildingDefinitionId("temple"),
            NameTextId: new GlobalTextId("Temple"),
            DescriptionTextId: new GlobalTextId("Temple description"),
            RequiredId: null,
            Category: WorldPlayerBuildingCategory.Heal,
            UnitBranch: null,
            IsSideshow: false,
            Level: 1,
            Cost: WorldResourceSet.Empty,
            UnitIds: []);

        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map) with
        {
            Resources = new WorldResourceSet(500, 0, 0, 0, 0, 0),
            Buildings = new WorldPlayerBuildings([temple.Id], [temple.Id]),
            Spellbook = new WorldPlayerSpellbook([], [])
        };

        UnitDefinition leaderDef = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 20, leadership: 5);
        UnitDefinition soldierDef = TestHelpers.SimpleUnitDefinition("soldier", maxHitpoints: 100, initiative: 40, damage: 10) with
        {
            HealCost = new WorldResourceSet(1, 0, 0, 0, 0, 0),
            ReviveCost = new WorldResourceSet(50, 0, 0, 0, 0, 0)
        };
        UnitDefinition knightDef = TestHelpers.SimpleUnitDefinition("knight", maxHitpoints: 200, initiative: 50, damage: 20);

        WorldUnit leader = new(new WorldUnitId("leader"), leaderDef.Id, 100, 0, leaderDef.Level, [], null, false);
        WorldUnit woundedSoldier = new(new WorldUnitId("wounded"), soldierDef.Id, 30, 0, soldierDef.Level, [], null, false);
        WorldUnit deadSoldier = new(new WorldUnitId("dead"), soldierDef.Id, 0, 0, soldierDef.Level, [], null, false);

        IGameDefinitionProvider stackDefs = new TestGameDefinitionProviderBuilder()
            .AddUnit(leaderDef)
            .AddUnit(soldierDef)
            .AddUnit(knightDef)
            .Build();

        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            player.Id,
            new WorldPosition(4, 4),
            new UnitGrid<WorldUnit>.Builder()
                .Place(deadSoldier, GridPosition.FrontCenter, false)
                .Build());

        WorldStack stack = TestHelpers.SimpleStack(
            new WorldStackId("stack"),
            player.Id,
            capital.Entrance,
            TestHelpers.StackUnitGrid(
                stackDefs,
                [
                    (leader, GridPosition.FrontBottom),
                    (woundedSoldier, GridPosition.FrontCenter)
                ]),
            movementPoints: 20);

        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithPlayer(player)
            .WithDefinition(temple)
            .WithDefinition(leaderDef)
            .WithDefinition(soldierDef)
            .WithDefinition(knightDef)
            .WithUnitUpgrade(new UnitUpgradeDefinition(soldierDef.Id, knightDef.Id, RequiredBuildingId: null))
            .WithCapital(capital)
            .WithStack(stack)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .BuildSession();

        session.World.DispatchCommand(new WorldStartGameCommand());
        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        window.Show();

        ManagementScreenViewModel management = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        gameViewModel.ShowScreen(management);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<CityTabView>().Any(), "CityTabView did not attach.");
        CityTabView cityView = window.GetVisualDescendants().OfType<CityTabView>().First();

        // Connect a PlayStation controller so gamepad icon hints become visible.
        reader.Snapshot = Snapshot(glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);

        Assert.That(GamepadScope.GetIsConnected(window), Is.True);
        Assert.That(GamepadScope.GetGlyphStyle(window), Is.EqualTo(GamepadGlyphStyle.PlayStation));

        Button woundedSlotButton = cityView.GetVisualDescendants()
            .OfType<Button>()
            .First(button => button.DataContext is UnitGridSlotViewModel slot && slot.UnitId == woundedSoldier.Id);
        Button deadSlotButton = cityView.GetVisualDescendants()
            .OfType<Button>()
            .First(button => button.DataContext is UnitGridSlotViewModel slot && slot.UnitId == deadSoldier.Id);

        // Focus the wounded upgradable soldier and hold L2: Heal, Dismiss, Lock are enabled; Resurrect is disabled.
        woundedSlotButton.Focus();
        await SkipFramesAsync(2);

        reader.Snapshot = Snapshot(leftTrigger: true, glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);
        Assert.That(cityView.ActionButtonsPanel.Classes.Contains("gamepad-chord-ready"), Is.True);
        Assert.That(cityView.HealButton.IsEnabled, Is.True);
        Assert.That(cityView.ResurrectButton.IsEnabled, Is.False);
        Assert.That(cityView.DismissButton.IsEnabled, Is.True);
        Assert.That(cityView.LockTypeButton.IsEnabled, Is.True);

        // Pressing L2 + B (Resurrect, disabled) does nothing and does NOT close the city screen.
        reader.Snapshot = Snapshot(b: true, leftTrigger: true, glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(leftTrigger: true, glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);
        Assert.That(gameViewModel.TopScreen, Is.SameAs(management));

        // Pressing L2 + A heals the wounded soldier and disables Heal afterward.
        reader.Snapshot = Snapshot(a: true, leftTrigger: true, glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(leftTrigger: true, glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await WaitUntilAsync(() => !cityView.HealButton.IsEnabled, "L2 + A did not heal the wounded unit.");
        Assert.That(session.World.State.Stacks[stack.Id].Units.GetUnits().First(u => u.Unit.Id == woundedSoldier.Id).Unit.Hitpoints, Is.EqualTo(100));

        // Pressing L2 + Y opens the Lock unit type confirmation; confirming locks the unit type.
        reader.Snapshot = Snapshot(y: true, leftTrigger: true, glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await WaitUntilAsync(() => gameViewModel.TopScreen is ConfirmPromptViewModel, "L2 + Y did not open Lock unit type prompt.");

        reader.Snapshot = Snapshot(glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await TapAsync(reader, Snapshot(a: true, glyphStyle: GamepadGlyphStyle.PlayStation));
        await WaitUntilAsync(() => ReferenceEquals(gameViewModel.TopScreen, management), "Confirming Lock prompt did not return to city.");
        await WaitUntilAsync(() => session.World.State.Stacks[stack.Id].Units.GetUnits().First(u => u.Unit.Id == woundedSoldier.Id).Unit.IsTypeLocked, "Unit type was not locked.");

        // After locking the soldier's type and holding L2, LockTypeButton disables for this unit.
        woundedSlotButton.Focus();
        reader.Snapshot = Snapshot(leftTrigger: true, glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);
        Assert.That(cityView.LockTypeButton.IsEnabled, Is.False);

        // Focus the dead soldier in garrison with L2 held: Resurrect and Dismiss are enabled; Heal is disabled.
        deadSlotButton.Focus();
        await SkipFramesAsync(2);

        Assert.That(cityView.HealButton.IsEnabled, Is.False);
        Assert.That(cityView.ResurrectButton.IsEnabled, Is.True);
        Assert.That(cityView.DismissButton.IsEnabled, Is.True);

        // Pressing L2 + B resurrects the dead soldier.
        reader.Snapshot = Snapshot(leftTrigger: true, glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(b: true, leftTrigger: true, glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(leftTrigger: true, glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await WaitUntilAsync(() => session.World.State.Fortifications[capital.Id].Garrison.GetUnits().First(u => u.Unit.Id == deadSoldier.Id).Unit.Hitpoints > 0, "L2 + B did not resurrect the dead unit.");

        // Pressing L2 + X opens the Dismiss confirmation; confirming dismisses the soldier.
        reader.Snapshot = Snapshot(x: true, leftTrigger: true, glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await WaitUntilAsync(() => gameViewModel.TopScreen is ConfirmPromptViewModel, "L2 + X did not open Dismiss prompt.");

        reader.Snapshot = Snapshot(glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await TapAsync(reader, Snapshot(a: true, glyphStyle: GamepadGlyphStyle.PlayStation));
        await WaitUntilAsync(() => ReferenceEquals(gameViewModel.TopScreen, management), "Confirming Dismiss prompt did not return to city.");
        await WaitUntilAsync(() => !session.World.State.Fortifications[capital.Id].Garrison.GetUnits().Any(u => u.Unit.Id == deadSoldier.Id), "L2 + X did not dismiss the unit.");
    }

    [AvaloniaTest]
    public void GamepadIconPack_AllButtonsResolveForXboxAndPlayStation()
    {
        GamepadButton[] buttons =
        [
            GamepadButton.A,
            GamepadButton.B,
            GamepadButton.X,
            GamepadButton.Y,
            GamepadButton.LeftShoulder,
            GamepadButton.RightShoulder,
            GamepadButton.LeftTrigger,
            GamepadButton.RightTrigger,
            GamepadButton.Select,
            GamepadButton.Start,
            GamepadButton.DpadLeft,
            GamepadButton.DpadRight
        ];

        foreach (GamepadGlyphStyle style in Enum.GetValues<GamepadGlyphStyle>())
        {
            foreach (GamepadButton button in buttons)
            {
                IconMoniker moniker = GamepadHint.ResolveMoniker(button, style);
                Assert.That(moniker, Is.Not.EqualTo(IconMoniker.Unknown));

                IconGeometry geometry = Icons.Get(moniker);
                Assert.That(geometry.Layers, Is.Not.Empty);
                Assert.That(geometry.ViewBox, Is.GreaterThan(0));
            }
        }

        Assert.That(GamepadHint.ResolveMoniker(GamepadButton.A, GamepadGlyphStyle.PlayStation), Is.EqualTo(IconMoniker.GamepadCross));
        Assert.That(GamepadHint.ResolveMoniker(GamepadButton.A, GamepadGlyphStyle.Xbox), Is.EqualTo(IconMoniker.GamepadA));
        Assert.That(GamepadHint.ResolveMoniker(GamepadButton.LeftTrigger, GamepadGlyphStyle.PlayStation), Is.EqualTo(IconMoniker.GamepadL2));
        Assert.That(GamepadHint.ResolveMoniker(GamepadButton.LeftTrigger, GamepadGlyphStyle.Xbox), Is.EqualTo(IconMoniker.GamepadLT));
    }

    [AvaloniaTest]
    public async Task CityTab_SelectMoveSwapUnits_EnforcesLeaderAndGuardianBoundaries()
    {
        using Sandbox sb = Sandbox.Create();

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

        WorldMap map = TestHelpers.SimpleMap(12, 12);
        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);

        UnitDefinition leaderDef = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 20, leadership: 5);
        UnitDefinition soldierDef = TestHelpers.SimpleUnitDefinition("soldier", maxHitpoints: 100, initiative: 40, damage: 10);
        UnitDefinition guardianDef = TestHelpers.SimpleUnitDefinition("guardian", maxHitpoints: 900, initiative: 90, damage: 250) with
        {
            Category = UnitCategory.Guardian
        };

        WorldUnit leader = new(new WorldUnitId("leader"), leaderDef.Id, 100, 0, 1, [], null, false);
        WorldUnit soldierA = new(new WorldUnitId("soldierA"), soldierDef.Id, 100, 0, 1, [], null, false);
        WorldUnit soldierB = new(new WorldUnitId("soldierB"), soldierDef.Id, 100, 0, 1, [], null, false);
        WorldUnit guardian = new(new WorldUnitId("guardian"), guardianDef.Id, 900, 0, 1, [], null, false);

        IGameDefinitionProvider defs = new TestGameDefinitionProviderBuilder()
            .AddUnit(leaderDef)
            .AddUnit(soldierDef)
            .AddUnit(guardianDef)
            .Build();

        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            player.Id,
            new WorldPosition(4, 4),
            new UnitGrid<WorldUnit>.Builder()
                .Place(guardian, GridPosition.FrontCenter, false)
                .Place(soldierB, GridPosition.BackCenter, false)
                .Build());

        WorldStack stack = TestHelpers.SimpleStack(
            new WorldStackId("stack"),
            player.Id,
            capital.Entrance,
            TestHelpers.StackUnitGrid(
                defs,
                [
                    (leader, GridPosition.FrontBottom),
                    (soldierA, GridPosition.FrontCenter)
                ]),
            movementPoints: 20);

        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithPlayer(player)
            .WithDefinition(leaderDef)
            .WithDefinition(soldierDef)
            .WithDefinition(guardianDef)
            .WithCapital(capital)
            .WithStack(stack)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .BuildSession();

        session.World.DispatchCommand(new WorldStartGameCommand());
        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        window.Show();

        ManagementScreenViewModel management = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        gameViewModel.ShowScreen(management);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<CityTabView>().Any(), "CityTabView did not attach.");
        CityTabView cityView = window.GetVisualDescendants().OfType<CityTabView>().First();
        CityTabViewModel cityTab = (CityTabViewModel)management.Tabs[0];

        Button FindSlotButton(UnitGridViewModel grid, GridPosition position) =>
            cityView.GetVisualDescendants()
                .OfType<Button>()
                .First(button => button.DataContext is UnitGridSlotViewModel slot &&
                                 ReferenceEquals(slot.Grid, grid) &&
                                 slot.Position == position);

        // 1. Press A on soldierA to select it; press B to deselect without closing the city screen.
        FindSlotButton(cityTab.StackGrid, GridPosition.FrontCenter).Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(() => cityTab.StackGrid.Slots.First(s => s.Position == GridPosition.FrontCenter).IsSelected, "A did not select soldierA.");

        await TapAsync(reader, Snapshot(b: true));
        await WaitUntilAsync(() => cityTab.StackGrid.Slots.All(s => !s.IsSelected), "B did not clear unit selection.");
        Assert.That(gameViewModel.TopScreen, Is.SameAs(management), "B should clear selection before closing the city screen.");
        Assert.That(
            (window.FocusManager?.GetFocusedElement() as Button)?.DataContext,
            Is.InstanceOf<UnitGridSlotViewModel>().With.Property(nameof(UnitGridSlotViewModel.UnitId)).EqualTo(soldierA.Id),
            "Focus should stay on soldierA after clearing selection.");

        // 2. Select soldierA with A, then press A on an empty party slot to move it there; focus must stay on soldierA.
        FindSlotButton(cityTab.StackGrid, GridPosition.FrontCenter).Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(() => cityTab.StackGrid.Slots.First(s => s.Position == GridPosition.FrontCenter).IsSelected);

        FindSlotButton(cityTab.StackGrid, GridPosition.BackTop).Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(() => session.World.State.Stacks[stack.Id].Units[GridPosition.BackTop]?.Id == soldierA.Id, "Selected unit did not move to empty party slot.");
        Assert.That(session.World.State.Stacks[stack.Id].Units[GridPosition.FrontCenter], Is.Null);
        await WaitUntilAsync(
            () => (window.FocusManager?.GetFocusedElement() as Button)?.DataContext is UnitGridSlotViewModel focusedSlot &&
                  ReferenceEquals(focusedSlot.Grid, cityTab.StackGrid) &&
                  focusedSlot.Position == GridPosition.BackTop &&
                  focusedSlot.UnitId == soldierA.Id,
            "Focus did not remain on the moved unit after moving and clearing selection.");

        // 3. Select soldierA, then press A on occupied garrison slot (soldierB) to swap them.
        FindSlotButton(cityTab.StackGrid, GridPosition.BackTop).Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(() => cityTab.StackGrid.Slots.First(s => s.Position == GridPosition.BackTop).IsSelected);

        FindSlotButton(cityTab.GarrisonGrid, GridPosition.BackCenter).Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(
            () => session.World.State.Fortifications[capital.Id].Garrison[GridPosition.BackCenter]?.Id == soldierA.Id &&
                  session.World.State.Stacks[stack.Id].Units[GridPosition.BackTop]?.Id == soldierB.Id,
            "Selecting occupied target slot did not swap units across party and garrison.");

        // 4. Select soldierB in party, then press A on an empty garrison slot to transfer it (must not open unit purchase).
        FindSlotButton(cityTab.StackGrid, GridPosition.BackTop).Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(() => cityTab.StackGrid.Slots.First(s => s.Position == GridPosition.BackTop).IsSelected);

        FindSlotButton(cityTab.GarrisonGrid, GridPosition.FrontTop).Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(() => session.World.State.Fortifications[capital.Id].Garrison[GridPosition.FrontTop]?.Id == soldierB.Id, "Selected unit did not transfer to empty garrison slot.");
        Assert.That(gameViewModel.TopScreen, Is.SameAs(management));

        // 5. Leader can reposition within party, but CANNOT move to garrison (and garrison slots are not highlighted).
        FindSlotButton(cityTab.StackGrid, GridPosition.FrontBottom).Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(() => cityTab.StackGrid.Slots.First(s => s.Position == GridPosition.FrontBottom).IsSelected);
        Assert.That(cityTab.GarrisonGrid.Slots.All(s => !s.IsHighlighted), Is.True, "Garrison slots must not be highlighted for a party leader.");

        FindSlotButton(cityTab.GarrisonGrid, GridPosition.BackTop).Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await SkipFramesAsync(3);
        Assert.That(session.World.State.Stacks[stack.Id].Units[GridPosition.FrontBottom]?.Id, Is.EqualTo(leader.Id), "Leader must not move to garrison.");

        FindSlotButton(cityTab.StackGrid, GridPosition.FrontTop).Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(() => session.World.State.Stacks[stack.Id].Units[GridPosition.FrontTop]?.Id == leader.Id, "Leader did not reposition within party.");

        // 6. Capital guardian can reposition within garrison, but CANNOT move to party (and party slots are not highlighted).
        FindSlotButton(cityTab.GarrisonGrid, GridPosition.FrontCenter).Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(() => cityTab.GarrisonGrid.Slots.First(s => s.Position == GridPosition.FrontCenter).IsSelected);
        Assert.That(cityTab.StackGrid.Slots.All(s => !s.IsHighlighted), Is.True, "Party slots must not be highlighted for a city guardian.");

        FindSlotButton(cityTab.StackGrid, GridPosition.BackBottom).Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await SkipFramesAsync(3);
        Assert.That(session.World.State.Fortifications[capital.Id].Garrison[GridPosition.FrontCenter]?.Id, Is.EqualTo(guardian.Id), "Guardian must not move to party.");

        FindSlotButton(cityTab.GarrisonGrid, GridPosition.BackBottom).Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(() => session.World.State.Fortifications[capital.Id].Garrison[GridPosition.BackBottom]?.Id == guardian.Id, "Guardian did not reposition within garrison.");
        await WaitUntilAsync(
            () => (window.FocusManager?.GetFocusedElement() as Button)?.DataContext is UnitGridSlotViewModel focusedSlot &&
                  ReferenceEquals(focusedSlot.Grid, cityTab.GarrisonGrid) &&
                  focusedSlot.Position == GridPosition.BackBottom &&
                  focusedSlot.UnitId == guardian.Id,
            "Focus did not stay on guardian after repositioning.");

        // 7. When no units in any squad can be healed or resurrected (and focus is not on a unit), those buttons stay disabled.
        cityView.DismissButton.Focus();
        await SkipFramesAsync(2);
        Assert.That(cityView.HealButton.IsEnabled, Is.False);
        Assert.That(cityView.ResurrectButton.IsEnabled, Is.False);
        Assert.That(cityView.DismissButton.IsEnabled, Is.True);
        Assert.That(cityView.LockTypeButton.IsEnabled, Is.False);
    }

    [AvaloniaTest]
    public async Task CityTab_ActionButton_FocusesFirstValidTargetUnit()
    {
        using Sandbox sb = Sandbox.Create();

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

        WorldMap map = TestHelpers.SimpleMap(12, 12);
        WorldPlayerBuildingDefinition temple = new(
            Id: new WorldPlayerBuildingDefinitionId("temple"),
            NameTextId: new GlobalTextId("Temple"),
            DescriptionTextId: new GlobalTextId("Temple description"),
            RequiredId: null,
            Category: WorldPlayerBuildingCategory.Heal,
            UnitBranch: null,
            IsSideshow: false,
            Level: 1,
            Cost: WorldResourceSet.Empty,
            UnitIds: []);

        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map) with
        {
            Resources = new WorldResourceSet(500, 0, 0, 0, 0, 0),
            Buildings = new WorldPlayerBuildings([temple.Id], [temple.Id]),
            Spellbook = new WorldPlayerSpellbook([], [])
        };

        UnitDefinition leaderDef = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 20, leadership: 5);
        UnitDefinition soldierDef = TestHelpers.SimpleUnitDefinition("soldier", maxHitpoints: 100, initiative: 40, damage: 10) with
        {
            HealCost = new WorldResourceSet(1, 0, 0, 0, 0, 0),
            ReviveCost = new WorldResourceSet(50, 0, 0, 0, 0, 0)
        };

        WorldUnit leader = new(new WorldUnitId("leader"), leaderDef.Id, 100, 0, 1, [], null, false);
        WorldUnit woundedSoldier = new(new WorldUnitId("wounded"), soldierDef.Id, 30, 0, 1, [], null, false);
        WorldUnit deadSoldier = new(new WorldUnitId("dead"), soldierDef.Id, 0, 0, 1, [], null, false);

        IGameDefinitionProvider defs = new TestGameDefinitionProviderBuilder()
            .AddUnit(leaderDef)
            .AddUnit(soldierDef)
            .Build();

        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            player.Id,
            new WorldPosition(4, 4),
            new UnitGrid<WorldUnit>.Builder()
                .Place(deadSoldier, GridPosition.FrontCenter, false)
                .Build());

        WorldStack stack = TestHelpers.SimpleStack(
            new WorldStackId("stack"),
            player.Id,
            capital.Entrance,
            TestHelpers.StackUnitGrid(
                defs,
                [
                    (leader, GridPosition.FrontBottom),
                    (woundedSoldier, GridPosition.FrontCenter)
                ]),
            movementPoints: 20);

        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithPlayer(player)
            .WithDefinition(temple)
            .WithDefinition(leaderDef)
            .WithDefinition(soldierDef)
            .WithCapital(capital)
            .WithStack(stack)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .BuildSession();

        session.World.DispatchCommand(new WorldStartGameCommand());
        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        window.Show();

        ManagementScreenViewModel management = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        gameViewModel.ShowScreen(management);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<CityTabView>().Any(), "CityTabView did not attach.");
        CityTabView cityView = window.GetVisualDescendants().OfType<CityTabView>().First();

        // Focusing HealButton: Heal and Resurrect are enabled (valid targets exist), Lock is disabled (no upgradable unit).
        cityView.HealButton.Focus();
        await SkipFramesAsync(2);
        Assert.That(cityView.HealButton.IsEnabled, Is.True);
        Assert.That(cityView.ResurrectButton.IsEnabled, Is.True);
        Assert.That(cityView.LockTypeButton.IsEnabled, Is.False);

        // Pressing A on HealButton immediately focuses the first healable unit (woundedSoldier).
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(
            () => (window.FocusManager?.GetFocusedElement() as Button)?.DataContext is UnitGridSlotViewModel focused &&
                  focused.UnitId == woundedSoldier.Id,
            "Clicking Heal button did not focus the first healable unit.");

        // Pressing B cancels targeting; focusing ResurrectButton and pressing A focuses the dead unit.
        await TapAsync(reader, Snapshot(b: true));
        await SkipFramesAsync(2);

        cityView.ResurrectButton.Focus();
        await SkipFramesAsync(2);
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(
            () => (window.FocusManager?.GetFocusedElement() as Button)?.DataContext is UnitGridSlotViewModel focused &&
                  focused.UnitId == deadSoldier.Id,
            "Clicking Resurrect button did not focus the first dead unit.");
    }

    [AvaloniaTest]
    public async Task CityTab_InventoryTransferAndR2Chords_WorkEndToEnd()
    {
        using Sandbox sb = Sandbox.Create();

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

        WorldMap map = TestHelpers.SimpleMap(12, 12);
        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map) with
        {
            Resources = new WorldResourceSet(500, 0, 0, 0, 0, 0)
        };

        UnitDefinition leaderDef = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 20, leadership: 3);
        UnitDefinition soldierDef = TestHelpers.SimpleUnitDefinition("soldier", maxHitpoints: 100, initiative: 40, damage: 10);
        ItemDefinition potionDef = new(
            new ItemDefinitionId("potion"),
            new GlobalTextId("Potion"),
            new GlobalTextId("Potion desc"),
            ItemCategory.PotionHeal,
            new WorldResourceSet(10, 0, 0, 0, 0, 0),
            EquipmentModifierId: null,
            EquipmentAttackId: null,
            Effect: new HealItemEffect(25),
            AnimationUnitId: null);

        WorldItem stackItem = new(new WorldItemId("stackPotion"), potionDef.Id, Charges: null);
        WorldItem cityItem = new(new WorldItemId("cityPotion"), potionDef.Id, Charges: null);

        WorldUnit leader = new(new WorldUnitId("leader"), leaderDef.Id, 100, 0, 1, [], null, false);
        WorldUnit garrisonSoldier = new(new WorldUnitId("garrisonSoldier"), soldierDef.Id, 100, 0, 1, [], null, false);

        IGameDefinitionProvider defs = new TestGameDefinitionProviderBuilder()
            .AddUnit(leaderDef)
            .AddUnit(soldierDef)
            .Build();

        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            player.Id,
            new WorldPosition(4, 4),
            new UnitGrid<WorldUnit>.Builder()
                .Place(garrisonSoldier, GridPosition.FrontCenter, false)
                .Build()) with
        {
            Inventory = new WorldInventory([cityItem])
        };

        WorldStack stack = TestHelpers.SimpleStack(
            new WorldStackId("stack"),
            player.Id,
            capital.Entrance,
            TestHelpers.StackUnitGrid(defs, [(leader, GridPosition.FrontBottom)]),
            movementPoints: 20) with
        {
            Inventory = new WorldInventory([stackItem])
        };

        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithPlayer(player)
            .WithDefinition(leaderDef)
            .WithDefinition(soldierDef)
            .WithDefinition(potionDef)
            .WithCapital(capital)
            .WithStack(stack)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .BuildSession();

        session.World.DispatchCommand(new WorldStartGameCommand());
        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        window.Show();

        ManagementScreenViewModel management = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        gameViewModel.ShowScreen(management);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<CityTabView>().Any(), "CityTabView did not attach.");
        CityTabView cityView = window.GetVisualDescendants().OfType<CityTabView>().First();

        // 1. L2 + Left transfers all inventory items from City -> Party.
        reader.Snapshot = Snapshot(leftTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(dpadLeft: true, leftTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(leftTrigger: true);
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => session.World.State.Fortifications[capital.Id].Inventory.Items.IsEmpty &&
                  session.World.State.Stacks[stack.Id].Inventory.Items.Length == 2,
            "L2 + Left did not transfer all inventory from city to party.");

        // 2. L2 + Right transfers all inventory items from Party -> City.
        reader.Snapshot = Snapshot(dpadRight: true, leftTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => session.World.State.Stacks[stack.Id].Inventory.Items.IsEmpty &&
                  session.World.State.Fortifications[capital.Id].Inventory.Items.Length == 2,
            "L2 + Right did not transfer all inventory from party to city.");

        // 3. R2 + Triangle (Y) auto-fits the party (pulls garrisonSoldier into stack).
        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);
        Assert.That(cityView.ActionButtonsPanel.Classes.Contains("gamepad-r2-ready"), Is.True);

        reader.Snapshot = Snapshot(y: true, rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => session.World.State.Stacks[stack.Id].Units.GetUnits().Any(u => u.Unit.Id == garrisonSoldier.Id),
            "R2 + Triangle did not auto-fit the party.");

        // 4. R2 + Cross (A) does NOTHING while a leader is already in the city.
        reader.Snapshot = Snapshot(a: true, rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);
        Assert.That(gameViewModel.TopScreen, Is.SameAs(management), "R2 + Cross should not open leader hire while a leader is already in the city.");

        // 5. R2 + Circle (B) exits the party from the city and closes the management screen.
        reader.Snapshot = Snapshot(b: true, rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => session.World.State.Stacks[stack.Id].Position != capital.Entrance,
            "R2 + Circle did not exit the party from the city.");

        // 6. Reopen the city (now without a leader) and press R2 + Cross (A) to open Hire Leader.
        ManagementScreenViewModel managementWithoutLeader = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        gameViewModel.ShowScreen(managementWithoutLeader);
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<CityTabView>().Any(), "CityTabView did not reattach.");

        reader.Snapshot = Snapshot(a: true, rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => gameViewModel.TopScreen is LeaderPurchaseViewModel,
            "R2 + Cross did not open leader hire when no leader is in the city.");
    }

    [AvaloniaTest]
    public async Task ManagementScreen_ReplacesQAndEWithL1AndR1WhenGamepadConnected()
    {
        using Sandbox sb = Sandbox.Create();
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

        WorldMap map = TestHelpers.SimpleMap(12, 12);
        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        UnitDefinition guardianDef = TestHelpers.SimpleUnitDefinition("guardian", maxHitpoints: 200, initiative: 40, damage: 10);
        WorldUnit guardian = new(new WorldUnitId("g1"), guardianDef.Id, 200, 0, 1, [], null, false);
        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            player.Id,
            new WorldPosition(4, 4),
            new UnitGrid<WorldUnit>.Builder()
                .Place(guardian, GridPosition.FrontCenter, false)
                .Build());

        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithPlayer(player)
            .WithDefinition(guardianDef)
            .WithCapital(capital)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .BuildSession();

        session.World.DispatchCommand(new WorldStartGameCommand());
        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        // Start disconnected (keyboard/mouse mode).
        reader.Snapshot = null;
        window.Show();

        ManagementScreenViewModel management = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        gameViewModel.ShowScreen(management);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ManagementScreenView>().Any(), "ManagementScreenView did not attach.");
        ManagementScreenView managementView = window.GetVisualDescendants().OfType<ManagementScreenView>().First();

        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);

        // Keyboard/mouse mode: Q/E keycaps visible, L1/R1 hints collapsed.
        Assert.That(managementView.PreviousTabKeyLabel.IsVisible, Is.True);
        Assert.That(managementView.NextTabKeyLabel.IsVisible, Is.True);
        Assert.That(managementView.PreviousTabButton.Classes.Contains("gamepad"), Is.False);
        Assert.That(managementView.NextTabButton.Classes.Contains("gamepad"), Is.False);
        Assert.That(managementView.PreviousTabGamepadHint.DesiredSize, Is.EqualTo(default(Size)));
        Assert.That(managementView.NextTabGamepadHint.DesiredSize, Is.EqualTo(default(Size)));

        // Connect PlayStation gamepad: Q/E hidden, L1/R1 shoulder icons shown.
        reader.Snapshot = Snapshot(glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);

        Assert.That(managementView.PreviousTabKeyLabel.IsVisible, Is.False);
        Assert.That(managementView.NextTabKeyLabel.IsVisible, Is.False);
        Assert.That(managementView.PreviousTabButton.Classes.Contains("gamepad"), Is.True);
        Assert.That(managementView.NextTabButton.Classes.Contains("gamepad"), Is.True);
        Assert.That(managementView.PreviousTabGamepadHint.DesiredSize, Is.EqualTo(new Size(28, 28)));
        Assert.That(managementView.NextTabGamepadHint.DesiredSize, Is.EqualTo(new Size(28, 28)));
        Assert.That(GamepadScope.GetGlyphStyle(managementView.PreviousTabGamepadHint), Is.EqualTo(GamepadGlyphStyle.PlayStation));
        Assert.That(
            GamepadHint.ResolveMoniker(managementView.PreviousTabGamepadHint.Button, GamepadScope.GetGlyphStyle(managementView.PreviousTabGamepadHint)),
            Is.EqualTo(IconMoniker.GamepadL1));
        Assert.That(
            GamepadHint.ResolveMoniker(managementView.NextTabGamepadHint.Button, GamepadScope.GetGlyphStyle(managementView.NextTabGamepadHint)),
            Is.EqualTo(IconMoniker.GamepadR1));

        // Switch to Xbox gamepad: LB/RB icons resolved.
        reader.Snapshot = Snapshot(glyphStyle: GamepadGlyphStyle.Xbox);
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);

        Assert.That(
            GamepadHint.ResolveMoniker(managementView.PreviousTabGamepadHint.Button, GamepadScope.GetGlyphStyle(managementView.PreviousTabGamepadHint)),
            Is.EqualTo(IconMoniker.GamepadLB));
        Assert.That(
            GamepadHint.ResolveMoniker(managementView.NextTabGamepadHint.Button, GamepadScope.GetGlyphStyle(managementView.NextTabGamepadHint)),
            Is.EqualTo(IconMoniker.GamepadRB));

        // Disconnect gamepad: Q/E keycaps restored.
        reader.Snapshot = null;
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);

        Assert.That(managementView.PreviousTabKeyLabel.IsVisible, Is.True);
        Assert.That(managementView.NextTabKeyLabel.IsVisible, Is.True);
        Assert.That(managementView.PreviousTabButton.Classes.Contains("gamepad"), Is.False);
        Assert.That(managementView.NextTabButton.Classes.Contains("gamepad"), Is.False);
        Assert.That(managementView.PreviousTabGamepadHint.DesiredSize, Is.EqualTo(default(Size)));
        Assert.That(managementView.NextTabGamepadHint.DesiredSize, Is.EqualTo(default(Size)));
    }

    [AvaloniaTest]
    public async Task ManagementScreen_TopBarCannotReceiveFocus()
    {
        using Sandbox sb = Sandbox.Create();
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

        WorldMap map = TestHelpers.SimpleMap(12, 12);
        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);
        UnitDefinition guardianDef = TestHelpers.SimpleUnitDefinition("guardian", maxHitpoints: 200, initiative: 40, damage: 10);
        WorldUnit guardian = new(new WorldUnitId("g1"), guardianDef.Id, 200, 0, 1, [], null, false);
        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            player.Id,
            new WorldPosition(4, 4),
            new UnitGrid<WorldUnit>.Builder()
                .Place(guardian, GridPosition.FrontCenter, false)
                .Build());

        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithPlayer(player)
            .WithDefinition(guardianDef)
            .WithCapital(capital)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .BuildSession();

        session.World.DispatchCommand(new WorldStartGameCommand());
        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        window.Show();
        ManagementScreenViewModel management = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        gameViewModel.ShowScreen(management);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<CityTabView>().Any(), "CityTabView did not attach.");
        ManagementScreenView managementView = window.GetVisualDescendants().OfType<ManagementScreenView>().First();
        CityTabView cityView = window.GetVisualDescendants().OfType<CityTabView>().First();

        // Top bar buttons must never be focusable.
        Assert.That(managementView.PreviousTabButton.Focusable, Is.False);
        Assert.That(managementView.NextTabButton.Focusable, Is.False);
        foreach (Button tabButton in managementView.TabStrip.GetVisualDescendants().OfType<Button>())
        {
            Assert.That(tabButton.Focusable, Is.False);
        }

        // Focus a top-row slot in CityTabView and press D-pad Up repeatedly: focus must stay inside CityTabView.
        Button topSlot = cityView.GetVisualDescendants()
            .OfType<Button>()
            .First(b => b.DataContext is UnitGridSlotViewModel slot && slot.Position == GridPosition.FrontTop && b.IsEffectivelyVisible);
        topSlot.Focus();
        await SkipFramesAsync(2);

        for (int i = 0; i < 4; i++)
        {
            await TapAsync(reader, Snapshot(dpadUp: true));
            await SkipFramesAsync(2);
            Visual? focused = window.FocusManager?.GetFocusedElement() as Visual;
            Assert.That(focused is not null && cityView.IsVisualAncestorOf(focused), Is.True, "Focus escaped CityTabView into the top tab bar.");
        }
    }

    [AvaloniaTest]
    public async Task CityTab_PurchaseUnit_FocusesPurchasedUnit()
    {
        using Sandbox sb = Sandbox.Create();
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

        WorldMap map = TestHelpers.SimpleMap(12, 12);
        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map) with
        {
            Resources = new WorldResourceSet(500, 0, 0, 0, 0, 0)
        };
        UnitDefinition soldierDef = TestHelpers.SimpleUnitDefinition("soldier", maxHitpoints: 100, initiative: 40, damage: 10) with
        {
            PurchaseCost = new WorldResourceSet(50, 0, 0, 0, 0, 0)
        };
        WorldRaceDefinition raceDef = new(
            Race: WorldRace.Human,
            NameTextId: new GlobalTextId("Human"),
            Income: WorldResourceSet.Empty,
            NativeTerrain: WorldMapTerrain.Human,
            IsPlayable: true,
            CapitalRegeneration: 35,
            CapitalProtectionModifierId: null,
            Cities: [],
            Leaders: [],
            Units: [soldierDef.Id],
            MaleLeaderNameCount: 1,
            FemaleLeaderNameCount: 1);
        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            player.Id,
            new WorldPosition(4, 4),
            UnitGrid<WorldUnit>.Empty);

        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithPlayer(player)
            .WithDefinition(soldierDef)
            .WithRace(raceDef)
            .WithCapital(capital)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .BuildSession();

        session.World.DispatchCommand(new WorldStartGameCommand());
        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        window.Show();
        ManagementScreenViewModel management = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        gameViewModel.ShowScreen(management);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<CityTabView>().Any(), "CityTabView did not attach.");
        CityTabView cityView = window.GetVisualDescendants().OfType<CityTabView>().First();
        CityTabViewModel cityTab = (CityTabViewModel)cityView.DataContext!;

        // Open purchase dialog for BackBottom garrison slot.
        UnitGridSlotViewModel emptySlot = cityTab.GarrisonGrid.Slots.First(s => s.Position == GridPosition.BackBottom);
        await ((IUnitGridSelectionProvider)cityTab).InvokeEmptySlotAsync(emptySlot.Reference);

        await WaitUntilAsync(() => gameViewModel.TopScreen is UnitPurchaseViewModel, "UnitPurchaseViewModel did not open.");
        UnitPurchaseViewModel purchaseVm = (UnitPurchaseViewModel)gameViewModel.TopScreen!;
        await purchaseVm.PurchaseAsync(purchaseVm.Options[0]);

        // After purchasing, UnitPurchaseViewModel closes and focus lands on the newly purchased unit at BackBottom.
        await WaitUntilAsync(
            () => gameViewModel.TopScreen == management &&
                  window.FocusManager?.GetFocusedElement() is Button { DataContext: UnitGridSlotViewModel focused } &&
                  focused.Grid == cityTab.GarrisonGrid &&
                  focused.Position == GridPosition.BackBottom &&
                  focused.UnitId is not null,
            "Focus did not land on the purchased unit slot.");
    }

    [AvaloniaTest]
    public async Task WorldScreen_L2AndR2Chords_WorkEndToEnd()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, WorldScreenViewModel world, WorldScreenView worldView, FakeGamepadStateReader reader) =
            await CreateWorldHarnessAsync(sb, includeCapital: true, adjacentStacks: true);

        // 1. L2 + Square (X) opens Capital.
        reader.Snapshot = Snapshot(leftTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(leftTrigger: true, x: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => gameViewModel.TopScreen is ManagementScreenViewModel { SelectedTab: CityTabViewModel },
            "L2 + Square did not open Capital.");
        gameViewModel.TopScreen!.CloseCommand.Execute(null);
        await WaitUntilAsync(() => gameViewModel.TopScreen == world, "Did not return to world screen after closing Capital.");

        // 2. L2 + Triangle (Y) opens Spellbook.
        reader.Snapshot = Snapshot(leftTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(leftTrigger: true, y: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => gameViewModel.TopScreen is ManagementScreenViewModel { SelectedTab: SpellbookTabViewModel },
            "L2 + Triangle did not open Spellbook.");
        gameViewModel.TopScreen!.CloseCommand.Execute(null);
        await WaitUntilAsync(() => gameViewModel.TopScreen == world, "Did not return to world screen after closing Spellbook.");

        // 3. L2 + Circle (B) opens Quest (Journal) without triggering Escape.
        reader.Snapshot = Snapshot(leftTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(leftTrigger: true, b: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => gameViewModel.TopScreen is ManagementScreenViewModel { SelectedTab: QuestTabViewModel },
            "L2 + Circle did not open Quest journal.");
        gameViewModel.TopScreen!.CloseCommand.Execute(null);
        await WaitUntilAsync(() => gameViewModel.TopScreen == world, "Did not return to world screen after closing Quest.");

        // 4. Select Alpha (which is adjacent to Exhausted at (13, 12) and has movement points).
        WorldStackId alphaId = new("Alpha");
        world.SelectStackItemCommand.Execute(alphaId);
        await WaitUntilAsync(() => world.StackItems.First(i => i.StackId == alphaId).IsSelected, "Alpha was not selected.");

        // 5. R2 + Triangle (Y) inspects the selected hero.
        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(rightTrigger: true, y: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => gameViewModel.TopScreen is ManagementScreenViewModel { SelectedTab: MapStackTabViewModel },
            "R2 + Triangle did not open hero inspection.");
        gameViewModel.TopScreen!.CloseCommand.Execute(null);
        await WaitUntilAsync(() => gameViewModel.TopScreen == world, "Did not return to world screen after closing Inspect.");

        // 6. R2 + Square (X) opens Exchange with the adjacent friendly hero.
        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(rightTrigger: true, x: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => gameViewModel.TopScreen is ManagementScreenViewModel { SelectedTab: ExchangeTabViewModel },
            "R2 + Square did not open Exchange.");
        gameViewModel.TopScreen!.CloseCommand.Execute(null);
        await WaitUntilAsync(() => gameViewModel.TopScreen == world, "Did not return to world screen after closing Exchange.");

        // 7. R2 + Cross (A) continues plotted path without firing a synthetic pointer click.
        WorldPosition initialPos = world.GameModel.Snapshot.WorldState.Stacks[alphaId].Position;
        WorldPosition targetPos = new(initialPos.X - 1, initialPos.Y);
        await world.HandleMapClickAsync(targetPos, null, 1);
        await WaitUntilAsync(() => world.ContinuePathCommand.CanExecute(null), "ContinuePathCommand did not become executable after plotting path.");

        int worldPointerClicks = 0;
        worldView.World.PointerPressed += (_, _) => worldPointerClicks++;

        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(rightTrigger: true, a: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () =>
            {
                world.CompleteAnimation();
                return world.GameModel.Snapshot.WorldState.Stacks[alphaId].Position == targetPos;
            },
            "R2 + Cross did not continue hero movement along plotted path.");
        Assert.That(worldPointerClicks, Is.EqualTo(0), "R2 + Cross should not fire a synthetic left mouse click.");

        // 8. R2 + Circle (B) marks the hero Done and advances to Bravo (without opening GameMenu).
        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(rightTrigger: true, b: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => world.StackItems.First(i => i.StackId == new WorldStackId("Bravo")).IsSelected && gameViewModel.TopScreen == world,
            "R2 + Circle did not finish Alpha and advance to Bravo.");
    }

    [AvaloniaTest]
    public async Task CityTab_RightTriggerSquare_UpgradesCityNotCapital()
    {
        using Sandbox sb = Sandbox.Create();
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

        WorldMap map = TestHelpers.SimpleMap(16, 16);
        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map) with
        {
            Resources = new WorldResourceSet(500, 0, 0, 0, 0, 0)
        };
        WorldCityDefinition cityLevel1 = TestHelpers.SimpleCityDefinition(
            new WorldCityDefinitionId(WorldRace.Human, 1),
            new WorldResourceSet(100, 0, 0, 0, 0, 0));
        WorldCityDefinition cityLevel2 = TestHelpers.SimpleCityDefinition(
            new WorldCityDefinitionId(WorldRace.Human, 2),
            new WorldResourceSet(200, 0, 0, 0, 0, 0));
        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            player.Id,
            new WorldPosition(4, 4),
            UnitGrid<WorldUnit>.Empty);
        WorldCity city = TestHelpers.SimpleCity(
            new WorldFortificationId("city"),
            cityLevel1,
            player.Id,
            new WorldPosition(10, 10),
            UnitGrid<WorldUnit>.Empty);

        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithDefinition(cityLevel1)
            .WithDefinition(cityLevel2)
            .WithPlayer(player)
            .WithCapital(capital)
            .WithCity(city)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .BuildSession();

        session.World.DispatchCommand(new WorldStartGameCommand());
        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        window.Show();

        // 1. In Capital: R2 + Square does NOT open upgrade prompt.
        ManagementScreenViewModel capitalScreen = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        gameViewModel.ShowScreen(capitalScreen);
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<CityTabView>().Any(), "Capital CityTabView did not attach.");

        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(rightTrigger: true, x: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);

        Assert.That(gameViewModel.TopScreen, Is.SameAs(capitalScreen), "R2 + Square should not trigger upgrade in Capital.");

        // 2. In regular City: R2 + Square opens upgrade ConfirmPromptViewModel.
        ManagementScreenViewModel cityScreen = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, city.Id);
        gameViewModel.ShowScreen(cityScreen);
        await WaitUntilAsync(
            () => window.GetVisualDescendants().OfType<CityTabView>().Any(v => v.DataContext is CityTabViewModel vm && vm.UpgradeCommand.CanExecute(null)),
            "CityTabView for upgradable city did not attach.");

        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(rightTrigger: true, x: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => gameViewModel.TopScreen is ConfirmPromptViewModel,
            "R2 + Square did not open city upgrade confirmation.");
    }

    [AvaloniaTest]
    public async Task CityTab_InitialFocus_PrefersHeroThenGuardianThenDefender()
    {
        using Sandbox sb = Sandbox.Create();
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

        WorldMap map = TestHelpers.SimpleMap(16, 16);
        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);

        UnitDefinition leaderDef = TestHelpers.SimpleLeaderDefinition(
            TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 50, damage: 10),
            movementPoints: 20, leadership: 3);
        UnitDefinition soldierDef = TestHelpers.SimpleUnitDefinition("soldier", maxHitpoints: 100, initiative: 40, damage: 10);
        UnitDefinition guardianDef = TestHelpers.SimpleUnitDefinition("guardian", maxHitpoints: 300, initiative: 60, damage: 50) with
        {
            Category = UnitCategory.Guardian
        };

        WorldUnit leader = new(new WorldUnitId("leader"), leaderDef.Id, 100, 0, 1, [], null, false);
        WorldUnit partySoldier = new(new WorldUnitId("partySoldier"), soldierDef.Id, 100, 0, 1, [], null, false);
        WorldUnit capitalSoldier = new(new WorldUnitId("capitalSoldier"), soldierDef.Id, 100, 0, 1, [], null, false);
        WorldUnit guardian = new(new WorldUnitId("guardian"), guardianDef.Id, 300, 0, 1, [], null, false);
        WorldUnit cityDefender = new(new WorldUnitId("cityDefender"), soldierDef.Id, 100, 0, 1, [], null, false);

        IGameDefinitionProvider defs = new TestGameDefinitionProviderBuilder()
            .AddUnit(leaderDef)
            .AddUnit(soldierDef)
            .AddUnit(guardianDef)
            .Build();

        // Capital has both a regular soldier (at FrontTop) and the Capital Guardian (at BackBottom).
        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            player.Id,
            new WorldPosition(4, 4),
            new UnitGrid<WorldUnit>.Builder()
                .Place(capitalSoldier, GridPosition.FrontTop, false)
                .Place(guardian, GridPosition.BackBottom, false)
                .Build());

        // Visiting stack has a regular soldier at FrontTop and the hero (leader) at BackBottom.
        WorldStack stack = TestHelpers.SimpleStack(
            new WorldStackId("stack"),
            player.Id,
            capital.Entrance,
            TestHelpers.StackUnitGrid(defs, [(partySoldier, GridPosition.FrontTop), (leader, GridPosition.BackBottom)]),
            movementPoints: 20);

        // Regular city has no visiting hero and no guardian, only a defender at BackCenter.
        WorldCityDefinition cityDef = TestHelpers.SimpleCityDefinition(
            new WorldCityDefinitionId(WorldRace.Human, 2),
            WorldResourceSet.Empty);
        WorldCity city = TestHelpers.SimpleCity(
            new WorldFortificationId("city"),
            cityDef,
            player.Id,
            new WorldPosition(11, 11),
            new UnitGrid<WorldUnit>.Builder()
                .Place(cityDefender, GridPosition.BackCenter, false)
                .Build());

        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithDefinition(leaderDef)
            .WithDefinition(soldierDef)
            .WithDefinition(guardianDef)
            .WithDefinition(cityDef)
            .WithPlayer(player)
            .WithCapital(capital)
            .WithCity(city)
            .WithStack(stack)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .BuildSession();

        session.World.DispatchCommand(new WorldStartGameCommand());
        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        window.Show();

        // 1. Capital WITH visiting hero -> focus lands on the hero (leader at BackBottom), not partySoldier at FrontTop.
        ManagementScreenViewModel capitalWithHero = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        gameViewModel.ShowScreen(capitalWithHero);

        await WaitUntilAsync(
            () => window.FocusManager?.GetFocusedElement() is Button { DataContext: UnitGridSlotViewModel focused } &&
                  focused.UnitId == leader.Id,
            "Initial city focus did not land on the visiting hero.");

        // 2. Exit the hero from the capital, then reopen Capital -> focus lands on the Capital Guardian (not capitalSoldier).
        ((CityTabViewModel)capitalWithHero.SelectedTab!).ExitStackCommand.Execute(null);
        await WaitUntilAsync(
            () => gameModel.Snapshot.WorldState.Stacks[stack.Id].Position != capital.Entrance,
            "Stack did not exit capital.");
        ManagementScreenViewModel capitalNoHero = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        gameViewModel.ShowScreen(capitalNoHero);

        await WaitUntilAsync(
            () => window.FocusManager?.GetFocusedElement() is Button { DataContext: UnitGridSlotViewModel focused } &&
                  focused.UnitId == guardian.Id,
            "Initial capital focus without hero did not land on the capital guardian.");

        // 3. Regular city without hero or guardian -> focus lands on the garrison defender.
        ManagementScreenViewModel regularCity = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, city.Id);
        gameViewModel.ShowScreen(regularCity);

        await WaitUntilAsync(
            () => window.FocusManager?.GetFocusedElement() is Button { DataContext: UnitGridSlotViewModel focused } &&
                  focused.UnitId == cityDefender.Id,
            "Initial city focus without hero did not land on the garrison defender.");
    }

    [AvaloniaTest]
    public async Task World_TriangleButton_ShowsAndHidesObjectInfoLikeRightClick()
    {
        using Sandbox sb = Sandbox.Create();
        (_, GameViewModel gameViewModel, WorldScreenViewModel world, WorldScreenView worldView, FakeGamepadStateReader reader) =
            await CreateWorldHarnessAsync(sb, includeCapital: true);

        // Center camera on Alpha (12, 12) so the virtual cursor at screen center rests on Alpha.
        WorldPosition alphaTile = new(12, 12);
        worldView.Camera.LookAt(WorldTransform.ToWorldPoint(alphaTile));
        await SkipFramesAsync(2);

        Assert.That(world.PositionInfo, Is.Null);
        Assert.That(worldView.PositionInfoPopup.IsOpen, Is.False);

        // Holding Triangle (Y) behaves like right mouse button down: shows object info popup.
        reader.Snapshot = Snapshot(y: true);
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => world.PositionInfo is WorldStackInfoViewModel && worldView.PositionInfoPopup.IsOpen,
            "Holding Triangle did not show object info popup on the world map.");

        // Releasing Triangle behaves like right mouse button up: hides object info popup.
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => world.PositionInfo is null && !worldView.PositionInfoPopup.IsOpen,
            "Releasing Triangle did not hide object info popup on the world map.");

        // Holding L2 + Triangle opens Spellbook and does NOT trigger right-click object info.
        reader.Snapshot = Snapshot(leftTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(leftTrigger: true, y: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => gameViewModel.TopScreen is ManagementScreenViewModel { SelectedTab: SpellbookTabViewModel },
            "L2 + Triangle did not open Spellbook.");
        Assert.That(world.PositionInfo, Is.Null);
    }

    [AvaloniaTest]
    public async Task BattleScreen_L2AndR2Chords_WorkEndToEnd()
    {
        using Sandbox sb = Sandbox.Create();

        UnitDefinition leaderDef = TestHelpers.SimpleUnitDefinition("leader", maxHitpoints: 100, initiative: 60, damage: 10) with
        {
            Category = UnitCategory.Leader,
            LeaderCategory = UnitLeaderCategory.Fighter,
            Leadership = 2
        };
        UnitDefinition allyDef = TestHelpers.SimpleUnitDefinition("ally", maxHitpoints: 50, initiative: 50, damage: 5);
        UnitDefinition ally2Def = TestHelpers.SimpleUnitDefinition("ally2", maxHitpoints: 50, initiative: 45, damage: 5);
        UnitDefinition enemyDef = TestHelpers.SimpleUnitDefinition("enemy", maxHitpoints: 30, initiative: 30, damage: 5);

        GlobalVariables globals = new() { BattleInitiativeVariance = 0, BattleDamageVariance = 0 };
        WorldMap map = TestHelpers.SimpleMap(1, 1);
        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);

        (GameSession session, IEngineContext engine) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithGlobals(globals)
            .WithDefinition(leaderDef)
            .WithDefinition(allyDef)
            .WithDefinition(ally2Def)
            .WithDefinition(enemyDef)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithPlayer(player)
            .BuildSession();

        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        BattleUnitId leaderId = new(1);
        BattleUnitId allyId = new(2);
        BattleUnitId ally2Id = new(3);
        BattleUnitId enemyId = new(4);

        BattleUnit leader = TestHelpers.SimpleBattleUnit(leaderId, null, leaderDef.Id, BattleSide.Attacker, hitpoints: 100);
        BattleUnit ally = TestHelpers.SimpleBattleUnit(allyId, null, allyDef.Id, BattleSide.Attacker, hitpoints: 50);
        BattleUnit ally2 = TestHelpers.SimpleBattleUnit(ally2Id, null, ally2Def.Id, BattleSide.Attacker, hitpoints: 50);
        BattleUnit enemy = TestHelpers.SimpleBattleUnit(enemyId, null, enemyDef.Id, BattleSide.Defender, hitpoints: 30);

        BattleState battleState = new BattleStateBuilder(engine.Definitions)
            .Add(leader)
            .Add(ally)
            .Add(ally2)
            .Add(enemy)
            .Build(
                new BattleModifiers(
                    new BattleSideModifiers(ExperiencePercent: 0, AccuracyBonus: 0, RandomDamageBonus: 0, CanRetreat: true),
                    BattleSideModifiers.None),
                TestHelpers.SimpleBattleInfo());

        EngineContext battleEngine = new(new RandomProvider(0), engine.Definitions, engine.UnitStats, GameScenarioProvider.Empty, globals);
        await gameModel.RunAsync(() =>
        {
            gameModel.Session.StartBattle(new BattleSession(
                battleEngine,
                battleState,
                NullBattleUnitUpgradeResolver.Instance,
                _ => { },
                isAttackerAi: false,
                isDefenderAi: true,
                canAutoResolve: true,
                new WorldPosition(0, 0)));
        });
        BattleModel battle = Assert.NotNull(gameModel.ActiveBattle);

        TestAssetProviderBuilder assetBuilder = new();
        Sprite sprite = assetBuilder.CreateSprite(SKColors.Gray, 80, 120);
        Sprite depthSprite = assetBuilder.CreateSprite(SKColors.Gray, 80, 120);
        Sprite background = sprite with { Depth = depthSprite.Image, Normal = depthSprite.Image, Albedo = depthSprite.Image };
        Animation animation = assetBuilder.CreateAnimation(
            new AssetAnimationMetadata(FrameCount: 1, Width: 80, Height: 120, OffsetX: 0, OffsetY: 0, TriggerFrame: null, SecondTriggerFrame: null),
            [sprite]);
        Animation attackAnimation = assetBuilder.CreateAnimation(
            new AssetAnimationMetadata(FrameCount: 1, Width: 80, Height: 120, OffsetX: 0, OffsetY: 0, TriggerFrame: 1, SecondTriggerFrame: 0),
            [sprite]);
        TestAssetProvider testAssets = cleanupList.Add(assetBuilder
            .ResolveSprite(key => key is AssetSpriteKey.BattleBackground ? background : sprite, long.MaxValue)
            .ResolveAnimation(key => key switch
            {
                AssetAnimationKey.BattleUnit { Pose: AssetAnimationKey.BattleUnitPose.Attack } => attackAnimation,
                AssetAnimationKey.BattleEffect => null,
                _ => animation
            }, long.MaxValue)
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

        BattleScreenViewModel battleVm = new(
            gameModel,
            battle,
            gameViewModel,
            testAssets,
            NullAssetPreloader.Instance,
            MusicQueue.Create([new AssetSoundKey.BattleMusic(Variant: 0) { ModId = null }], isLooping: true),
            new RandomProvider(0));

        window.Show();
        gameViewModel.ShowScreen(battleVm);
        await battleVm.CompleteTransitionAsync();
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<BattleScreenView>().Any(), "BattleScreenView did not attach.");
        BattleScreenView battleView = window.GetVisualDescendants().OfType<BattleScreenView>().First();
        battleView.Battlefield.IsVisible = false;
        await SkipFramesAsync(2);
        Assert.That(gameViewModel.TopScreen, Is.SameAs(battleVm), (gameViewModel.TopScreen as ErrorScreenViewModel)?.Message ?? gameViewModel.TopScreen?.GetType().Name);

        // Complete side-switch animation after UpdateSidesAsync finishes setting Positions.
        bool sideSwitchTriggered = false;
        battleVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BattleScreenViewModel.SideSwitchState) && battleVm.SideSwitchState is not null)
            {
                sideSwitchTriggered = true;
                Dispatcher.UIThread.Post(() =>
                {
                    if (battleVm.SideSwitchState is not null)
                    {
                        battleVm.CompleteSideSwitchAsync().FileAndForget();
                    }
                }, DispatcherPriority.Send);
            }
        };

        // 1. L2 + Circle (B) opens battle log.
        reader.Snapshot = Snapshot(leftTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(leftTrigger: true, b: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(() => gameViewModel.TopScreen is BattleLogPopupViewModel, "L2 + Circle did not open battle log.");
        gameViewModel.TopScreen!.CloseCommand.Execute(null);
        await WaitUntilAsync(() => gameViewModel.TopScreen == battleVm, "Did not return to battle after closing log.");

        // 2. L2 + Cross (A) switches sides.
        BattlePosition initialBattlePosition = gameViewModel.Settings.BattlePosition;
        reader.Snapshot = Snapshot(leftTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(leftTrigger: true, a: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () => sideSwitchTriggered && gameViewModel.Settings.BattlePosition != initialBattlePosition && battleVm.SideSwitchState is null,
            "L2 + Cross did not switch battle sides.");

        // 3. L2 + Triangle (Y) opens instant resolve confirmation.
        reader.Snapshot = Snapshot(leftTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(leftTrigger: true, y: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(() => gameViewModel.TopScreen is ConfirmPromptViewModel, "L2 + Triangle did not open instant resolve prompt.");
        gameViewModel.TopScreen!.CloseCommand.Execute(null);
        await WaitUntilAsync(() => gameViewModel.TopScreen == battleVm, "Did not return to battle after canceling instant resolve.");

        // 4. R2 + Triangle (Y) makes leader Wait -> turn passes to ally.
        Assert.That(gameModel.Snapshot.BattleState!.CurrentUnitId, Is.EqualTo(leaderId));
        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(rightTrigger: true, y: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () =>
            {
                battleVm.CompleteAnimation(TimeSpan.Zero);
                return gameModel.Snapshot.BattleState!.CurrentUnitId == allyId;
            },
            "R2 + Triangle did not execute Wait.");

        // 5. R2 + Square (X) makes ally Defend -> turn passes to ally2.
        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(rightTrigger: true, x: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () =>
            {
                battleVm.CompleteAnimation(TimeSpan.Zero);
                return gameModel.Snapshot.BattleState!.CurrentUnitId == ally2Id;
            },
            "R2 + Square did not execute Defend.");

        // 6. R2 + Circle (B) makes ally2 Skip -> AI enemy acts, then turn returns to waiting leader.
        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(rightTrigger: true, b: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () =>
            {
                battleVm.CompleteAnimation(TimeSpan.Zero);
                if (gameViewModel.TopScreen is ErrorScreenViewModel err)
                {
                    Assert.Fail(err.Message);
                }
                return gameModel.Snapshot.BattleState is { } s && s.CurrentUnitId == leaderId;
            },
            "R2 + Circle did not execute Skip.");

        // 7. R2 + Cross (A) makes leader Retreat.
        reader.Snapshot = Snapshot(rightTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(rightTrigger: true, a: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(
            () =>
            {
                battleVm.CompleteAnimation(TimeSpan.Zero);
                return gameModel.Snapshot.BattleState!.GetUnit(leaderId).IsRetreating();
            },
            "R2 + Cross did not execute Retreat.");

        // 8. L2 + Square (X) toggles auto-battle on and off.
        Assert.That(battleVm.IsAutoBattle, Is.False);
        reader.Snapshot = Snapshot(leftTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(leftTrigger: true, x: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(() => battleVm.IsAutoBattle, "L2 + Square did not enable auto-battle.");

        reader.Snapshot = Snapshot(leftTrigger: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot(leftTrigger: true, x: true);
        await WaitForPollAsync(reader);
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);

        await WaitUntilAsync(() => !battleVm.IsAutoBattle, "L2 + Square did not disable auto-battle.");
    }

    [AvaloniaTest]
    public async Task BattleScreen_GamepadCursor_OnlyTargetsValidUnitsAndExecutesOnCross()
    {
        using Sandbox sb = Sandbox.Create();

        UnitDefinition archerDef = TestHelpers.SimpleUnitDefinition("archer", maxHitpoints: 100, initiative: 60, damage: 15) with
        {
            Attack = TestHelpers.SimpleAttack(new UnitAttackDefinitionId("archer"), initiative: 60, damage: 15, accuracy: 100, reach: UnitAttackReach.Any)
        };
        UnitDefinition clericDef = TestHelpers.SimpleUnitDefinition("cleric", maxHitpoints: 100, initiative: 50, damage: 0) with
        {
            Attack = TestHelpers.SimpleAttack(new UnitAttackDefinitionId("cleric"), initiative: 50, damage: 0, accuracy: 100, reach: UnitAttackReach.Any) with
            {
                Type = UnitAttackType.Heal,
                Heal = 30
            }
        };
        UnitDefinition allyDef = TestHelpers.SimpleUnitDefinition("ally", maxHitpoints: 100, initiative: 20, damage: 5);
        UnitDefinition enemyDef = TestHelpers.SimpleUnitDefinition("enemy", maxHitpoints: 100, initiative: 30, damage: 5);

        GlobalVariables globals = new() { BattleInitiativeVariance = 0, BattleDamageVariance = 0 };
        WorldMap map = TestHelpers.SimpleMap(1, 1);
        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map);

        (GameSession session, IEngineContext engine) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithGlobals(globals)
            .WithDefinition(archerDef)
            .WithDefinition(clericDef)
            .WithDefinition(allyDef)
            .WithDefinition(enemyDef)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithPlayer(player)
            .BuildSession();

        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        BattleUnitId archerId = new(1);
        BattleUnitId clericId = new(2);
        BattleUnitId allyId = new(3);
        BattleUnitId enemy1Id = new(4);
        BattleUnitId enemy2Id = new(5);

        BattleUnit archer = TestHelpers.SimpleBattleUnit(archerId, null, archerDef.Id, BattleSide.Attacker, hitpoints: 70);
        BattleUnit cleric = TestHelpers.SimpleBattleUnit(clericId, null, clericDef.Id, BattleSide.Attacker, hitpoints: 100);
        BattleUnit ally = TestHelpers.SimpleBattleUnit(allyId, null, allyDef.Id, BattleSide.Attacker, hitpoints: 40);
        BattleUnit enemy1 = TestHelpers.SimpleBattleUnit(enemy1Id, null, enemyDef.Id, BattleSide.Defender, hitpoints: 100);
        BattleUnit enemy2 = TestHelpers.SimpleBattleUnit(enemy2Id, null, enemyDef.Id, BattleSide.Defender, hitpoints: 100);

        BattleState battleState = new BattleStateBuilder(engine.Definitions)
            .Add(archer, GridPosition.FrontTop)
            .Add(ally, GridPosition.FrontBottom)
            .Add(cleric, GridPosition.BackCenter)
            .Add(enemy1, GridPosition.FrontTop)
            .Add(enemy2, GridPosition.FrontBottom)
            .Build(BattleModifiers.None, TestHelpers.SimpleBattleInfo());

        EngineContext battleEngine = new(new RandomProvider(0), engine.Definitions, engine.UnitStats, GameScenarioProvider.Empty, globals);
        await gameModel.RunAsync(() =>
        {
            gameModel.Session.StartBattle(new BattleSession(
                battleEngine,
                battleState,
                NullBattleUnitUpgradeResolver.Instance,
                _ => { },
                isAttackerAi: false,
                isDefenderAi: true,
                canAutoResolve: true,
                new WorldPosition(0, 0)));
        });
        BattleModel battle = Assert.NotNull(gameModel.ActiveBattle);

        TestAssetProviderBuilder assetBuilder = new();
        Sprite sprite = assetBuilder.CreateSprite(SKColors.Gray, 80, 120);
        Sprite depthSprite = assetBuilder.CreateSprite(SKColors.Gray, 80, 120);
        Sprite background = sprite with { Depth = depthSprite.Image, Normal = depthSprite.Image, Albedo = depthSprite.Image };
        Animation animation = assetBuilder.CreateAnimation(
            new AssetAnimationMetadata(FrameCount: 1, Width: 80, Height: 120, OffsetX: 0, OffsetY: 0, TriggerFrame: null, SecondTriggerFrame: null),
            [sprite]);
        Animation attackAnimation = assetBuilder.CreateAnimation(
            new AssetAnimationMetadata(FrameCount: 1, Width: 80, Height: 120, OffsetX: 0, OffsetY: 0, TriggerFrame: 1, SecondTriggerFrame: 0),
            [sprite]);
        TestAssetProvider testAssets = cleanupList.Add(assetBuilder
            .ResolveSprite(key => key is AssetSpriteKey.BattleBackground ? background : sprite, long.MaxValue)
            .ResolveAnimation(key => key switch
            {
                AssetAnimationKey.BattleUnit { Pose: AssetAnimationKey.BattleUnitPose.Attack } => attackAnimation,
                AssetAnimationKey.BattleEffect => null,
                _ => animation
            }, long.MaxValue)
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

        FakeGamepadStateReader reader = new() { Snapshot = Snapshot() };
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

        BattleScreenViewModel battleVm = new(
            gameModel,
            battle,
            gameViewModel,
            testAssets,
            NullAssetPreloader.Instance,
            MusicQueue.Create([new AssetSoundKey.BattleMusic(Variant: 0) { ModId = null }], isLooping: true),
            new RandomProvider(0));

        window.Show();
        gameViewModel.ShowScreen(battleVm);
        await battleVm.CompleteTransitionAsync();
        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<BattleScreenView>().Any(), "BattleScreenView did not attach.");
        BattleScreenView battleView = window.GetVisualDescendants().OfType<BattleScreenView>().First();
        battleView.Battlefield.IsVisible = false;
        await WaitForPollAsync(reader);

        // 1. Archer's turn: cursor automatically targets enemy1 (Defender FrontTop), never an ally.
        await WaitUntilAsync(
            () => battleVm.SelectedTargetTile == new BattleGridTile(BattleSide.Defender, GridPosition.FrontTop),
            "Archer's initial gamepad target should be enemy1 (Defender FrontTop).");
        Assert.That(battleVm.TargetUnit?.UnitId, Is.EqualTo(enemy1Id));

        // Pressing Left (toward allies) must NOT move selection onto an ally.
        await TapAsync(reader, Snapshot(dpadLeft: true));
        await SkipFramesAsync(2);
        Assert.That(battleVm.SelectedTargetTile, Is.EqualTo(new BattleGridTile(BattleSide.Defender, GridPosition.FrontTop)));

        // Pressing Down moves selection to enemy2 (Defender FrontBottom).
        await TapAsync(reader, Snapshot(dpadDown: true));
        await WaitUntilAsync(
            () => battleVm.SelectedTargetTile == new BattleGridTile(BattleSide.Defender, GridPosition.FrontBottom),
            "D-pad Down did not move selection to enemy2.");
        Assert.That(battleVm.TargetUnit?.UnitId, Is.EqualTo(enemy2Id));

        // Pressing Cross (A) attacks enemy2 and passes turn to cleric.
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(
            () =>
            {
                battleVm.CompleteAnimation(TimeSpan.Zero);
                return gameModel.Snapshot.BattleState!.CurrentUnitId == clericId;
            },
            "Cross (A) did not execute archer's attack on enemy2.");
        Assert.That(gameModel.Snapshot.BattleState!.GetUnit(enemy2Id).Hitpoints, Is.EqualTo(85));
        Assert.That(gameModel.Snapshot.BattleState!.GetUnit(enemy1Id).Hitpoints, Is.EqualTo(100));

        // 2. Cleric's turn (healer): cursor automatically targets wounded ally (archer at Attacker FrontTop), never enemies.
        await WaitUntilAsync(
            () => battleVm.SelectedTargetTile == new BattleGridTile(BattleSide.Attacker, GridPosition.FrontTop),
            "Cleric's initial gamepad target should be wounded archer (Attacker FrontTop).");
        Assert.That(battleVm.TargetUnit?.UnitId, Is.EqualTo(archerId));

        // Pressing Right (toward enemies) must NOT move selection onto an enemy.
        await TapAsync(reader, Snapshot(dpadRight: true));
        await SkipFramesAsync(2);
        Assert.That(battleVm.SelectedTargetTile, Is.EqualTo(new BattleGridTile(BattleSide.Attacker, GridPosition.FrontTop)));

        // Pressing Down moves selection to wounded ally (Attacker FrontBottom), skipping full-HP cleric.
        await TapAsync(reader, Snapshot(dpadDown: true));
        await WaitUntilAsync(
            () => battleVm.SelectedTargetTile == new BattleGridTile(BattleSide.Attacker, GridPosition.FrontBottom),
            "D-pad Down did not move healer selection to wounded ally.");
        Assert.That(battleVm.TargetUnit?.UnitId, Is.EqualTo(allyId));

        // Pressing Cross (A) heals ally (40 -> 70 HP).
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(
            () =>
            {
                battleVm.CompleteAnimation(TimeSpan.Zero);
                return gameModel.Snapshot.BattleState!.GetUnit(allyId).Hitpoints == 70;
            },
            "Cross (A) did not execute cleric's heal on wounded ally.");
    }

    [AvaloniaTest]
    public async Task BuildingTab_GamepadCursor_OnlyNavigatesBuildingsConstructsOnCrossAndTogglesDetailsOnTriangle()
    {
        using CleanupList cleanupList = new();

        GameViewModel gameViewModel = new TestGameViewModelBuilder().Build();
        GameView window = new()
        {
            DataContext = gameViewModel,
            Width = 1366,
            Height = 768
        };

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

        WorldMap map = TestHelpers.SimpleMap(12, 12);

        UnitDefinition squireDef = TestHelpers.SimpleUnitDefinition("squire", maxHitpoints: 100, initiative: 40, damage: 20) with { Level = 1 };
        UnitDefinition knightDef = TestHelpers.SimpleUnitDefinition("knight", maxHitpoints: 150, initiative: 45, damage: 30) with { Level = 2 };

        WorldPlayerBuildingDefinitionId guildId = new("guild");
        WorldPlayerBuildingDefinitionId mageTowerId = new("mage_tower");
        WorldPlayerBuildingDefinitionId templeId = new("temple");
        WorldPlayerBuildingDefinitionId stablesId = new("stables");

        WorldPlayerBuildingDefinition guild = new(
            Id: guildId,
            NameTextId: new GlobalTextId("Guild"),
            DescriptionTextId: new GlobalTextId("Guild description"),
            RequiredId: null,
            Category: WorldPlayerBuildingCategory.Guild,
            UnitBranch: null,
            IsSideshow: false,
            Level: 1,
            Cost: new WorldResourceSet(100, 0, 0, 0, 0, 0),
            UnitIds: []);
        WorldPlayerBuildingDefinition mageTower = new(
            Id: mageTowerId,
            NameTextId: new GlobalTextId("Mage Tower"),
            DescriptionTextId: new GlobalTextId("Mage Tower description"),
            RequiredId: null,
            Category: WorldPlayerBuildingCategory.Spell,
            UnitBranch: null,
            IsSideshow: false,
            Level: 1,
            Cost: new WorldResourceSet(150, 0, 0, 0, 0, 0),
            UnitIds: []);
        WorldPlayerBuildingDefinition temple = new(
            Id: templeId,
            NameTextId: new GlobalTextId("Temple"),
            DescriptionTextId: new GlobalTextId("Temple description"),
            RequiredId: null,
            Category: WorldPlayerBuildingCategory.Heal,
            UnitBranch: null,
            IsSideshow: false,
            Level: 1,
            Cost: new WorldResourceSet(200, 0, 0, 0, 0, 0),
            UnitIds: []);
        WorldPlayerBuildingDefinition stables = new(
            Id: stablesId,
            NameTextId: new GlobalTextId("Stables"),
            DescriptionTextId: new GlobalTextId("Stables description"),
            RequiredId: null,
            Category: WorldPlayerBuildingCategory.Unit,
            UnitBranch: UnitBranch.Fighter,
            IsSideshow: false,
            Level: 2,
            Cost: new WorldResourceSet(120, 0, 0, 0, 0, 0),
            UnitIds: [knightDef.Id]);

        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map) with
        {
            Resources = new WorldResourceSet(500, 0, 0, 0, 0, 0),
            Buildings = new WorldPlayerBuildings([guildId, mageTowerId, templeId, stablesId], []),
            Spellbook = new WorldPlayerSpellbook([], [])
        };

        LordDefinition lord = TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior) with
        {
            BuildingIds = [guildId, mageTowerId, templeId, stablesId]
        };

        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            player.Id,
            new WorldPosition(4, 4),
            UnitGrid<WorldUnit>.Empty);

        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(lord)
            .WithPlayer(player)
            .WithDefinition(squireDef)
            .WithDefinition(knightDef)
            .WithUnitUpgrade(new UnitUpgradeDefinition(squireDef.Id, knightDef.Id, RequiredBuildingId: stablesId))
            .WithDefinition(guild)
            .WithDefinition(mageTower)
            .WithDefinition(temple)
            .WithDefinition(stables)
            .WithCapital(capital)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .BuildSession();

        session.World.DispatchCommand(new WorldStartGameCommand());
        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        window.Show();

        ManagementScreenViewModel management = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        BuildingTabViewModel buildingTab = management.Tabs.OfType<BuildingTabViewModel>().First();
        management.SelectTabCommand.Execute(buildingTab);
        gameViewModel.ShowScreen(management);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<BuildingTabView>().Any(), "BuildingTabView did not attach.");
        BuildingTabView buildingView = window.GetVisualDescendants().OfType<BuildingTabView>().First();

        // Connect gamepad -> first building node (non-root) is selected and details popup is enabled by default.
        reader.Snapshot = Snapshot(glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);

        await WaitUntilAsync(() => buildingTab.SelectedBuilding is not null, "BuildingTab did not auto-select initial building for gamepad.");
        Assert.That(buildingTab.SelectedBuilding!.BuildingId, Is.Not.Null);
        Assert.That(buildingTab.SelectedBuilding.IsBranchRoot, Is.False);
        Assert.That(buildingTab.IsDetailsVisible, Is.True);

        Avalonia.Controls.Primitives.Popup? FindSelectedPopup() => buildingView.GetVisualDescendants()
            .OfType<Avalonia.Controls.Primitives.Popup>()
            .FirstOrDefault(p => ReferenceEquals(p.DataContext, buildingTab.SelectedBuilding));

        await WaitUntilAsync(() => FindSelectedPopup()?.IsOpen == true, "Building details popup should be open by default.");
        Assert.That(window.FocusManager?.GetFocusedElement(), Is.InstanceOf<Button>());
        Assert.That(((Button)window.FocusManager!.GetFocusedElement()!).DataContext, Is.SameAs(buildingTab.SelectedBuilding));

        // Navigate across buildings with D-pad -> always stays on building cells (never branch root or non-building buttons).
        WorldPlayerBuildingDefinitionId firstId = buildingTab.SelectedBuilding.BuildingId!.Value;
        await TapAsync(reader, Snapshot(dpadDown: true));
        await WaitUntilAsync(
            () => buildingTab.SelectedBuilding is { BuildingId: { } id } && id != firstId,
            "D-pad Down did not move selection to another building.");
        Assert.That(buildingTab.SelectedBuilding!.IsBranchRoot, Is.False);
        Assert.That(((Button)window.FocusManager!.GetFocusedElement()!).DataContext, Is.SameAs(buildingTab.SelectedBuilding));

        WorldPlayerBuildingDefinitionId secondId = buildingTab.SelectedBuilding.BuildingId!.Value;
        await TapAsync(reader, Snapshot(dpadRight: true));
        await WaitUntilAsync(
            () => buildingTab.SelectedBuilding is { BuildingId: { } id } && id != secondId,
            "D-pad Right did not move selection to another building.");
        Assert.That(buildingTab.SelectedBuilding!.IsBranchRoot, Is.False);

        // Press Triangle (Y) -> disables info popup while keeping building cursor active and navigable.
        await TapAsync(reader, Snapshot(y: true));
        await WaitUntilAsync(() => !buildingTab.IsDetailsVisible, "Triangle (Y) did not hide building details popup.");
        await WaitUntilAsync(() => FindSelectedPopup()?.IsOpen == false, "Building details popup stayed open after Triangle toggle.");
        Assert.That(buildingTab.SelectedBuilding, Is.Not.Null);

        WorldPlayerBuildingDefinitionId beforeMoveId = buildingTab.SelectedBuilding!.BuildingId!.Value;
        await TapAsync(reader, Snapshot(dpadLeft: true));
        await WaitUntilAsync(
            () => buildingTab.SelectedBuilding is { BuildingId: { } id } && id != beforeMoveId,
            "D-pad Left did not move building selection while details popup was hidden.");
        Assert.That(buildingTab.IsDetailsVisible, Is.False);
        Assert.That(FindSelectedPopup()?.IsOpen, Is.False);

        // Press Triangle (Y) again -> re-enables info popup for current building.
        await TapAsync(reader, Snapshot(y: true));
        await WaitUntilAsync(() => buildingTab.IsDetailsVisible, "Second Triangle (Y) press did not re-enable building details popup.");
        await WaitUntilAsync(() => FindSelectedPopup()?.IsOpen == true, "Building details popup did not reopen after second Triangle press.");

        // Press Cross (A) -> constructs currently selected building.
        WorldPlayerBuildingDefinitionId targetBuildId = buildingTab.SelectedBuilding!.BuildingId!.Value;
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(
            () => gameModel.Snapshot.WorldState.Players[player.Id].Buildings.Acquired.Contains(targetBuildId),
            "Cross (A) did not construct the selected building.");
    }

    [AvaloniaTest]
    public async Task SpellbookTab_GamepadCursor_OnlyNavigatesSpellsActivatesOnCrossAndTogglesDetailsOnTriangle()
    {
        using CleanupList cleanupList = new();

        GameViewModel gameViewModel = new TestGameViewModelBuilder().Build();
        GameView window = new()
        {
            DataContext = gameViewModel,
            Width = 1366,
            Height = 768
        };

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

        WorldMap map = TestHelpers.SimpleMap(12, 12);

        WorldPlayerBuildingDefinitionId mageTowerId = new("mage_tower");
        WorldPlayerBuildingDefinition mageTower = new(
            Id: mageTowerId,
            NameTextId: new GlobalTextId("Mage Tower"),
            DescriptionTextId: new GlobalTextId("Mage Tower description"),
            RequiredId: null,
            Category: WorldPlayerBuildingCategory.Spell,
            UnitBranch: null,
            IsSideshow: false,
            Level: 1,
            Cost: WorldResourceSet.Empty,
            UnitIds: []);

        WorldSpellDefinitionId healId = new("spell_a_heal");
        WorldSpellDefinitionId blessId = new("spell_b_bless");
        WorldSpellDefinitionId hasteId = new("spell_c_haste");

        WorldSpellDefinition healSpell = new(
            healId,
            new GlobalTextId("Heal"),
            new GlobalTextId("Heals stack"),
            new GlobalTextId("+20 HP"),
            WorldRace.Human,
            Level: 1,
            WorldResourceSet.Empty,
            PurchaseCost: WorldResourceSet.Empty,
            AreaRadius: 0,
            new WorldRestoreMovementSpellEffect(50),
            AiType: WorldAiSpellType.All);
        WorldSpellDefinition blessSpell = new(
            blessId,
            new GlobalTextId("Bless"),
            new GlobalTextId("Blesses stack"),
            new GlobalTextId("+10% damage"),
            WorldRace.Human,
            Level: 1,
            WorldResourceSet.Empty,
            PurchaseCost: WorldResourceSet.Empty,
            AreaRadius: 0,
            new WorldRestoreMovementSpellEffect(50),
            AiType: WorldAiSpellType.All);
        WorldSpellDefinition hasteSpell = new(
            hasteId,
            new GlobalTextId("Haste"),
            new GlobalTextId("Hastens stack"),
            new GlobalTextId("+50% move"),
            WorldRace.Human,
            Level: 2,
            WorldResourceSet.Empty,
            PurchaseCost: WorldResourceSet.Empty,
            AreaRadius: 0,
            new WorldRestoreMovementSpellEffect(50),
            AiType: WorldAiSpellType.All);

        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map) with
        {
            Resources = new WorldResourceSet(500, 100, 0, 0, 0, 0),
            Buildings = new WorldPlayerBuildings([mageTowerId], [mageTowerId]),
            Spellbook = new WorldPlayerSpellbook([healId, blessId, hasteId], [])
        };

        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            player.Id,
            new WorldPosition(4, 4),
            UnitGrid<WorldUnit>.Empty);

        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithPlayer(player)
            .WithDefinition(mageTower)
            .WithDefinition(healSpell)
            .WithDefinition(blessSpell)
            .WithDefinition(hasteSpell)
            .WithResearchableSpell(new WorldSpellResearchCost(WorldRace.Human, healId, new WorldResourceSet(100, 0, 0, 0, 0, 0)))
            .WithResearchableSpell(new WorldSpellResearchCost(WorldRace.Human, blessId, new WorldResourceSet(100, 0, 0, 0, 0, 0)))
            .WithResearchableSpell(new WorldSpellResearchCost(WorldRace.Human, hasteId, new WorldResourceSet(100, 0, 0, 0, 0, 0)))
            .WithCapital(capital)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .BuildSession();

        session.World.DispatchCommand(new WorldStartGameCommand());
        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        window.Show();

        ManagementScreenViewModel management = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        SpellbookTabViewModel spellbookTab = management.Tabs.OfType<SpellbookTabViewModel>().First();
        management.SelectTabCommand.Execute(spellbookTab);
        gameViewModel.ShowScreen(management);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<SpellbookTabView>().Any(), "SpellbookTabView did not attach.");
        SpellbookTabView spellbookView = window.GetVisualDescendants().OfType<SpellbookTabView>().First();

        // Connect gamepad -> first spell tile is selected and details popup is open by default.
        reader.Snapshot = Snapshot(glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);

        await WaitUntilAsync(() => spellbookTab.SelectedSpell?.SpellId == healId, "SpellbookTab did not auto-select first spell for gamepad.");
        Assert.That(spellbookTab.IsDetailsVisible, Is.True);

        Avalonia.Controls.Primitives.Popup? FindSelectedPopup() => spellbookView.GetVisualDescendants()
            .OfType<Avalonia.Controls.Primitives.Popup>()
            .FirstOrDefault(p => ReferenceEquals(p.DataContext, spellbookTab.SelectedSpell));

        await WaitUntilAsync(() => FindSelectedPopup()?.IsOpen == true, "Spell details popup should be open by default.");
        Assert.That(window.FocusManager?.GetFocusedElement(), Is.InstanceOf<Button>());
        Assert.That(((Button)window.FocusManager!.GetFocusedElement()!).DataContext, Is.SameAs(spellbookTab.SelectedSpell));

        // D-pad Right moves to second spell in Level 1; Up cannot escape to top tab bar.
        await TapAsync(reader, Snapshot(dpadRight: true));
        await WaitUntilAsync(() => spellbookTab.SelectedSpell?.SpellId == blessId, "D-pad Right did not move to second Level 1 spell.");

        await TapAsync(reader, Snapshot(dpadUp: true));
        await SkipFramesAsync(2);
        Assert.That(spellbookTab.SelectedSpell?.SpellId, Is.EqualTo(blessId));
        Assert.That(((Button)window.FocusManager!.GetFocusedElement()!).DataContext, Is.SameAs(spellbookTab.SelectedSpell));

        // D-pad Down moves to Level 2 spell.
        await TapAsync(reader, Snapshot(dpadDown: true));
        await WaitUntilAsync(() => spellbookTab.SelectedSpell?.SpellId == hasteId, "D-pad Down did not move to Level 2 spell.");

        // Press Triangle (Y) -> hides details popup while keeping spell selection active and navigable.
        await TapAsync(reader, Snapshot(y: true));
        await WaitUntilAsync(() => !spellbookTab.IsDetailsVisible, "Triangle (Y) did not hide spell details popup.");
        await WaitUntilAsync(() => FindSelectedPopup()?.IsOpen == false, "Spell details popup stayed open after Triangle toggle.");

        await TapAsync(reader, Snapshot(dpadUp: true));
        await WaitUntilAsync(() => spellbookTab.SelectedSpell?.SpellId == healId, "D-pad Up did not navigate back to Level 1 while popup was hidden.");
        Assert.That(spellbookTab.IsDetailsVisible, Is.False);
        Assert.That(FindSelectedPopup()?.IsOpen, Is.False);

        // Press Triangle (Y) again -> re-enables spell details popup.
        await TapAsync(reader, Snapshot(y: true));
        await WaitUntilAsync(() => spellbookTab.IsDetailsVisible, "Second Triangle (Y) press did not re-enable spell details popup.");
        await WaitUntilAsync(() => FindSelectedPopup()?.IsOpen == true, "Spell details popup did not reopen after second Triangle press.");

        // Press Cross (A) -> researches selected spell and keeps cursor on it (now Known).
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(
            () => gameModel.Snapshot.WorldState.Players[player.Id].Spellbook.Acquired.Contains(healId),
            "Cross (A) did not research the selected spell.");
        Assert.That(spellbookTab.SelectedSpell?.SpellId, Is.EqualTo(healId));
        Assert.That(spellbookTab.SelectedSpell?.Type, Is.EqualTo(SpellbookItemType.Known));
    }

    [AvaloniaTest]
    public async Task ManagementScreen_R1AndL1_SwitchTabsEvenWhenTabHasNoFocusableControls()
    {
        using CleanupList cleanupList = new();

        GameViewModel gameViewModel = new TestGameViewModelBuilder().Build();
        GameView window = new()
        {
            DataContext = gameViewModel,
            Width = 1366,
            Height = 768
        };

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

        WorldMap map = TestHelpers.SimpleMap(12, 12);
        WorldPlayer player = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Human, map) with
        {
            Resources = new WorldResourceSet(500, 0, 0, 0, 0, 0),
            Buildings = new WorldPlayerBuildings([], []),
            Spellbook = new WorldPlayerSpellbook([], [])
        };

        WorldCapital capital = TestHelpers.SimpleCapital(
            new WorldFortificationId("cap"),
            player.Id,
            new WorldPosition(4, 4),
            UnitGrid<WorldUnit>.Empty);

        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithDefinition(TestHelpers.SimpleLord(player.LordId, player.Race, LordCategory.Warrior))
            .WithPlayer(player)
            .WithCapital(capital)
            .WithSubrace(TestHelpers.NeutralSubrace)
            .BuildSession();

        session.World.DispatchCommand(new WorldStartGameCommand());
        GameModel gameModel = cleanupList.Add(new GameModel(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance));

        window.Show();

        ManagementScreenViewModel management = ManagementScreenViewModel.CreateForFortification(gameModel, gameViewModel, capital.Id);
        gameViewModel.ShowScreen(management);

        await WaitUntilAsync(() => window.GetVisualDescendants().OfType<ManagementScreenView>().Any(), "ManagementScreenView did not attach.");

        reader.Snapshot = Snapshot(glyphStyle: GamepadGlyphStyle.PlayStation);
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);

        // Clear focus explicitly so events dispatch directly to window (e.g., empty VisitingStack / empty City).
        window.FocusManager?.Focus(null);
        Assert.That(management.SelectedTab, Is.InstanceOf<CityTabViewModel>());

        // R1 -> VisitingStackTab (empty: no hero, no focusable controls)
        await TapAsync(reader, Snapshot(rightShoulder: true));
        await WaitUntilAsync(() => management.SelectedTab is VisitingStackTabViewModel, "R1 did not switch from City to VisitingStack.");

        // R1 again from empty VisitingStackTab -> BuildingTab (previously broken when ManagementScreenView did not listen on TopLevel)
        await TapAsync(reader, Snapshot(rightShoulder: true));
        await WaitUntilAsync(() => management.SelectedTab is BuildingTabViewModel, "R1 did not switch from empty VisitingStack to BuildingTab.");

        // R1 -> SpellbookTab
        await TapAsync(reader, Snapshot(rightShoulder: true));
        await WaitUntilAsync(() => management.SelectedTab is SpellbookTabViewModel, "R1 did not switch from BuildingTab to SpellbookTab.");

        // L1 -> back to BuildingTab
        await TapAsync(reader, Snapshot(leftShoulder: true));
        await WaitUntilAsync(() => management.SelectedTab is BuildingTabViewModel, "L1 did not switch back to BuildingTab.");
    }

    [AvaloniaTest]
    public async Task NintendoGamepadLayout_SwapsABAndXYButtons()
    {
        using Sandbox sb = Sandbox.Create();
        (GameView window, GameViewModel gameViewModel, FakeGamepadStateReader reader) = CreateHarness(sb);

        gameViewModel.UpdateSettings(gameViewModel.Settings with { NintendoGamepadLayout = true });
        await gameViewModel.ShowMainMenuCommand.ExecuteAsync(null);
        gameViewModel.OpenSettingsCommand.Execute(null);
        await WaitUntilAsync(() => gameViewModel.TopScreen is SettingsScreenViewModel, "Settings screen did not open.");

        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);

        List<Key> observedKeys = [];
        window.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.KeyDeviceType == KeyDeviceType.Gamepad)
            {
                observedKeys.Add(args.Key);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);

        // With NintendoGamepadLayout=true, X emits Triangle (Y) and Y emits Square (X).
        await TapAsync(reader, Snapshot(x: true));
        await TapAsync(reader, Snapshot(y: true));
        Assert.That(observedKeys, Is.EqualTo(new[] { GamepadVirtualKeys.Triangle, GamepadVirtualKeys.Square }));

        // Pressing A acts as Cancel (Escape) and closes the Settings screen.
        await TapAsync(reader, Snapshot(a: true));
        await WaitUntilAsync(() => gameViewModel.TopScreen is MainMenuScreenViewModel, "Swapped A button did not cancel/close Settings screen.");

        // Pressing B acts as Confirm (Enter) and activates the focused Main Menu button.
        Button settingsButton = window.GetVisualDescendants()
            .OfType<Button>()
            .First(b => b.Command == gameViewModel.OpenSettingsCommand);
        settingsButton.Focus();

        await TapAsync(reader, Snapshot(b: true));
        await WaitUntilAsync(() => gameViewModel.TopScreen is SettingsScreenViewModel, "Swapped B button did not confirm/open Settings screen.");
    }

    [AvaloniaTest]
    public async Task StartButton_OpensAndClosesPauseMenuFromWorldAndCity()
    {
        using Sandbox sb = Sandbox.Create();
        (_, GameViewModel gameViewModel, WorldScreenViewModel world, _, FakeGamepadStateReader reader) = await CreateWorldHarnessAsync(sb, includeCapital: true);

        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);

        // From World Map: Start opens GameMenuViewModel (pause + settings).
        await TapAsync(reader, Snapshot(start: true));
        await WaitUntilAsync(() => gameViewModel.TopScreen is GameMenuViewModel, "Start did not open GameMenu from World Map.");

        // Pressing Start again closes GameMenuViewModel back to World Map.
        await TapAsync(reader, Snapshot(start: true));
        await WaitUntilAsync(() => ReferenceEquals(gameViewModel.TopScreen, world), "Second Start did not close GameMenu back to World Map.");

        // From City (ManagementScreenViewModel): Start opens GameMenuViewModel without closing the city underneath.
        world.OpenCapitalCommand.Execute(null);
        await WaitUntilAsync(() => gameViewModel.TopScreen is ManagementScreenViewModel, "Capital did not open.");

        await TapAsync(reader, Snapshot(start: true));
        await WaitUntilAsync(() => gameViewModel.TopScreen is GameMenuViewModel, "Start did not open GameMenu from City screen.");

        await TapAsync(reader, Snapshot(start: true));
        await WaitUntilAsync(() => gameViewModel.TopScreen is ManagementScreenViewModel, "Second Start did not close GameMenu back to City screen.");
    }

    [AvaloniaTest]
    public async Task World_LeftTriggerDpadUpDown_ZoomsCameraWithoutPanning()
    {
        using Sandbox sb = Sandbox.Create();
        (_, _, _, WorldScreenView worldView, FakeGamepadStateReader reader) = await CreateWorldHarnessAsync(sb);

        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);

        double initialZoom = worldView.Camera.TargetZoom;
        Point initialTarget = worldView.Camera.Target;

        // L2 + D-pad Up zooms in without panning upward.
        reader.Snapshot = Snapshot(leftTrigger: true, dpadUp: true);
        await WaitUntilAsync(
            () => worldView.Camera.TargetZoom > initialZoom * 1.1,
            "L2 + D-pad Up did not zoom the world camera in.");

        double zoomedIn = worldView.Camera.TargetZoom;
        Assert.That(worldView.Camera.Target.Y, Is.EqualTo(initialTarget.Y).Within(2.0));

        // L2 + D-pad Down zooms back out without panning downward.
        reader.Snapshot = Snapshot(leftTrigger: true, dpadDown: true);
        await WaitUntilAsync(
            () => worldView.Camera.TargetZoom < zoomedIn * 0.9,
            "L2 + D-pad Down did not zoom the world camera out.");

        // Releasing stops zooming.
        reader.Snapshot = Snapshot();
        await WaitForPollAsync(reader);
        await SkipFramesAsync(2);
        double stoppedZoom = worldView.Camera.TargetZoom;
        await SkipFramesAsync(4);

        Assert.That(worldView.Camera.TargetZoom, Is.EqualTo(stoppedZoom).Within(0.001));
    }
}
