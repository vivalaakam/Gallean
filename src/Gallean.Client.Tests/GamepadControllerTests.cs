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
using Gallean.Entities.GameData;
using Gallean.Tests.Common;
using NUnit.Framework;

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
        int stickX = 0, int stickY = 0) =>
        new(a, b, y, start, dpadUp, dpadDown, dpadLeft, dpadRight, stickX, stickY);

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
}
