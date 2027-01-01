using System.Collections.Immutable;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Gallean.Common;
using Gallean.Configuration;
using Gallean.Engine;

namespace Gallean.Client;

internal sealed class App(ILog log, GCMemoryInfo memoryInfo) : Application
{
    private CleanupList cleanupList = new();
    private readonly Panel mobileRoot = new()
    {
        Background = Brushes.Black
    };
    private readonly CallbackLifetime mobileLifetime = new(() => MobileHost.Shutdown?.Invoke());
    private GameViewModel? currentGame;
    private Exception? currentGameException;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ThemeAccentResources.Register(Resources, Theme.Accent.Default);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Dispatcher.UIThread.UnhandledException += (_, ev) => OnUnhandledException(desktop, ev);
            desktop.Exit += (_, _) => cleanupList.Dispose();
            _ = TryStartGameAsync(desktop);
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
        {
            Dispatcher.UIThread.UnhandledException += (_, ev) => OnMobileUnhandledException(ev);
            single.MainView = mobileRoot;
            _ = TryStartMobileAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task TryStartMobileAsync()
    {
        try
        {
            ShowMobileMessage("Gallean", "Waiting for storage access.\nAllow all files for Gallean, then return to the game.");
            await MobileHost.Ready;

            if (!Dispatcher.UIThread.CheckAccess())
            {
                await Dispatcher.UIThread.InvokeAsync(static () => { });
            }

            GameSettingsStore gameSettingsStore = new(AppDirectories.Root);
            GameSettings gameSettings = await LoadSettingsAsync(gameSettingsStore);
            TextCatalogLoader.Load(gameSettings.EffectiveInterfaceLanguage).MakeCurrent();

            while (true)
            {
                if (!AssetPackFiles.AnyInstalled())
                {
                    if (!await AssetPackImportScreen.ShowAsync(mobileRoot, log, gameSettings.NintendoGamepadLayout, problem: null))
                    {
                        mobileLifetime.Shutdown();
                        return;
                    }
                }

                try
                {
                    await StartGameAsync(mobileLifetime, mobile: true);
                    return;
                }
                catch (InstalledAssetPackException ex)
                {
                    log.Error("The asset pack cannot be used.", ex);
                    ResetMobileCleanup();
                    string problem = ex switch
                    {
                        InstalledAssetPackIncompatibleException =>
                            Tr("The installed asset pack was made for a different version of Gallean. Replace it with a pack made for this version."),
                        InstalledAssetPackNotEnhancedException =>
                            Tr("The installed asset pack does not include the enhanced assets. Replace it with an appropriate pack."),
                        _ =>
                            Tr("Gallean is an open-source implementation of Disciples II game mechanics. To play, you need an asset pack.")
                    };

                    if (!await AssetPackImportScreen.ShowAsync(mobileRoot, log, gameSettings.NintendoGamepadLayout, problem))
                    {
                        mobileLifetime.Shutdown();
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log.Error("Failed to start the game.", ex);
            cleanupList.Dispose();
            ShowMobileMessage("Failed to start the game", ex.Message);
        }
    }

    private void ResetMobileCleanup()
    {
        CleanupList previous = cleanupList;
        cleanupList = new CleanupList();
        currentGame = null;

        try
        {
            previous.Dispose();
        }
        catch (Exception ex)
        {
            log.Error("Failed to release the previous startup.", ex);
        }
    }

    private async Task TryStartGameAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            await StartGameAsync(desktop, mobile: false);
        }
        catch (Exception ex)
        {
            log.Error("Failed to start the game.", ex);
            cleanupList.Dispose();
            HandleStartupException(desktop, ex);
        }
    }

    private async Task StartGameAsync(IControlledApplicationLifetime lifetime, bool mobile)
    {
        GameSettingsStore gameSettingsStore = new(AppDirectories.Root);
        GameSettings gameSettings = await LoadSettingsAsync(gameSettingsStore);
        TextCatalog textCatalog = TextCatalogLoader.Load(gameSettings.EffectiveInterfaceLanguage);
        textCatalog.MakeCurrent();

        string? processPath = Environment.ProcessPath;
        ClientVersion clientVersion = ClientVersion.Get();
        UpdateClient updateClient = cleanupList.Add(new UpdateClient(clientVersion, AppDirectories.Downloads, log));
        Task<UpdateInfo?> updateGetLatestTask = Task.Run(updateClient.TryGetLatestAsync);
        UpdateInstaller updateInstaller = new(AppContext.BaseDirectory);
        Task updateCleanupTask = Task.Run(updateInstaller.Cleanup);

        Task<AudioOutput> audioOutputTask = Task.Run(() => AudioOutput.CreateAsync(log));
        GameSettingsSource gameSettingsSource = new(gameSettings);
        Task<AssetProvider> assetProviderTask = Task.Run(() => AssetProvider.LoadDefault(gameSettingsSource, memoryInfo));
        AudioOutput audioOutput = cleanupList.Add(await audioOutputTask);
        AssetProvider assetProvider = cleanupList.Add(await assetProviderTask);

        CheckAssetPack(assetProvider);

        try
        {
            await updateCleanupTask;
        }
        catch (Exception ex)
        {
            log.Error("Failed to clean up updates.", ex);
        }

        FreeThreadedRandomProvider random = new();
        IReadOnlyList<GameLoader> gameLoaders = GameLoader.LoadDefault(random, log);

        GameSaveStore gameSaveStore = new(AppDirectories.Saves, gameSettings.AutoSaveLimit);
        LeaderStore leaderStore = new(AppDirectories.Leaders);
        CustomScenarioStore customScenarioStore = new(AppDirectories.Scenarios);
        AssetPreloader assetPreloader = new(assetProvider);
        AudioPlayer audioPlayer = new(assetProvider, audioOutput, log, gameSettings.SoundVolumeRatio, gameSettings.MusicVolumeRatio);
        GameViewModel gameViewModel = cleanupList.Add(new GameViewModel(
            lifetime,
            assetProvider,
            assetPreloader,
            audioPlayer,
            gameLoaders,
            gameSaveStore,
            leaderStore,
            customScenarioStore,
            gameSettingsStore,
            gameSettingsSource,
            clientVersion,
            log,
            random,
            TaskScheduler.Default));

        IGamepadStateReader? gamepadReader = OpenGamepad(log);

        if (mobile)
        {
            GameScreen screen = new()
            {
                DataContext = gameViewModel
            };
            AssetScope.SetAssets(screen, assetProvider);
            AudioScope.SetAudio(screen, audioPlayer);
            PresentMobile(screen, gamepadReader);
        }
        else if (lifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            GameView window = new()
            {
                DataContext = gameViewModel,
                WindowState = gameSettings.Windowed ? WindowState.Normal : WindowState.FullScreen
            };
            AssetScope.SetAssets(window, assetProvider);
            AudioScope.SetAudio(window, audioPlayer);
            desktop.MainWindow = window;
            window.Show();

            if (gamepadReader is not null)
            {
                cleanupList.Add(new GamepadController(window, gamepadReader, log));
            }
        }

        currentGame = gameViewModel;
        await gameViewModel.ShowMainMenuCommand.ExecuteAsync(null);

        UpdateInfo? latestUpdate = await updateGetLatestTask;
        ImmutableArray<AssetPackFeatureType> missingAssetPackFeatures = AssetPackFeatures.GetMissing(assetProvider, gameSettingsSource.Current.EffectiveAudioLanguage);

        if (gameViewModel.TopScreen is MainMenuScreenViewModel)
        {
            if (!mobile && lifetime is IClassicDesktopStyleApplicationLifetime desktopLifetime && latestUpdate is not null && latestUpdate.Version > clientVersion)
            {
                gameViewModel.OpenScreen(new UpdatePromptViewModel(
                    latestUpdate,
                    clientVersion,
                    updateClient,
                    updateInstaller,
                    () => Restart(desktopLifetime, processPath),
                    log));
            }
            else if (!missingAssetPackFeatures.IsEmpty)
            {
                gameViewModel.OpenScreen(new AssetPackFeaturesPromptViewModel(missingAssetPackFeatures));
            }
        }
    }

    private IGamepadStateReader? OpenGamepad(ILog log)
    {
        if (MobileHost.CreateGamepad is { } createGamepad)
        {
            return createGamepad(log);
        }

        SdlGamepadStateReader reader = new(log);

        if (reader.InitializationError is not null)
        {
            log.Error("Gamepad disabled.", reader.InitializationError);
            reader.Dispose();

            return null;
        }

        return reader;
    }

    private void PresentMobile(GameScreen screen, IGamepadStateReader? gamepadReader)
    {
        mobileRoot.Children.Clear();
        mobileRoot.Children.Add(screen);

        if (gamepadReader is null)
        {
            return;
        }

        void Attach(object? sender, VisualTreeAttachmentEventArgs e)
        {
            screen.AttachedToVisualTree -= Attach;

            if (TopLevel.GetTopLevel(screen) is { } top)
            {
                cleanupList.Add(new GamepadController(top, gamepadReader, log));
            }
        }

        if (TopLevel.GetTopLevel(screen) is { } existing)
        {
            cleanupList.Add(new GamepadController(existing, gamepadReader, log));
        }
        else
        {
            screen.AttachedToVisualTree += Attach;
        }
    }

    private void ShowMobileMessage(string title, string message)
    {
        mobileRoot.Children.Clear();
        mobileRoot.Children.Add(new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = title,
                    FontSize = 28,
                    Foreground = Brushes.White,
                    TextWrapping = TextWrapping.Wrap
                },
                new TextBlock
                {
                    Text = message,
                    FontSize = 18,
                    Foreground = Brushes.White,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        });
    }

    private void OnMobileUnhandledException(DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        log.Error("Unhandled exception.", e.Exception);

        if (currentGameException is not null)
        {
            return;
        }

        currentGameException = e.Exception;

        try
        {
            if (currentGame is not null)
            {
                currentGame.OpenScreen(new ErrorScreenViewModel(
                    Tr("An unexpected error occurred.\n{0}", e.Exception.Message),
                    Tr("Exit"),
                    () => mobileLifetime.Shutdown(),
                    log.Location));
            }
            else
            {
                ShowMobileMessage(Tr("An unexpected error occurred"), e.Exception.Message);
            }
        }
        catch (Exception ex)
        {
            log.Error("Failed to show error details.", ex);
            mobileLifetime.Shutdown();
        }
    }

    private static void Restart(IClassicDesktopStyleApplicationLifetime desktop, string? processPath)
    {
        if (processPath is not null)
        {
            using Process process = Process.Start(processPath, desktop.Args ?? []);
        }

        desktop.Shutdown();
    }

    private static void CheckAssetPack(IAssetMetadataProvider assets)
    {
        AssetSpriteMetadata metadata = assets.GetRequiredSpriteMetadata(new AssetSpriteKey.MainMenuBackground { ModId = null });

        if (metadata.PixelScale == 1)
        {
            throw new InstalledAssetPackNotEnhancedException();
        }
    }

    private async Task<GameSettings> LoadSettingsAsync(GameSettingsStore gameSettingsStore)
    {
        try
        {
            return await gameSettingsStore.TryLoadAsync() ?? GameSettings.Default;
        }
        catch (Exception ex) when (ex is GameSettingsInvalidException or GameSettingsUnsupportedFormatException)
        {
            log.Error("Failed to load the settings.", ex);

            return GameSettings.Default;
        }
    }

    private void OnUnhandledException(IClassicDesktopStyleApplicationLifetime desktop, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;

        log.Error("Unhandled exception.", e.Exception);

        if (currentGameException is null)
        {
            currentGameException = e.Exception;

            try
            {
                if (currentGame is not null)
                {
                    ErrorScreenViewModel errorScreen = new(
                        Tr("An unexpected error occurred.\n{0}", e.Exception.Message),
                        Tr("Exit"),
                        () => desktop.Shutdown(),
                        log.Location);

                    currentGame.OpenScreen(errorScreen);
                }
                else
                {
                    FatalErrorWindow errorWindow = new(Tr("An unexpected error occurred"), e.Exception.Message, log.Location);

                    SetMainWindow(desktop, errorWindow);
                }
            }
            catch (Exception ex)
            {
                log.Error("Failed to show error details.", ex);

                desktop.Shutdown();
            }
        }
    }

    private void HandleStartupException(IClassicDesktopStyleApplicationLifetime desktop, Exception ex)
    {
        Window errorWindow;

        if (ex is InstalledAssetPackException assetPackException)
        {
            AssetPackErrorWindow window = new();
            string gameDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            AssetPackErrorViewModel errorViewModel = new(assetPackException, gameDirectory, desktop);
            window.DataContext = errorViewModel;

            errorWindow = window;
        }
        else
        {
            errorWindow = new FatalErrorWindow(Tr("Failed to start the game"), ex.Message, log.Location);
        }

        SetMainWindow(desktop, errorWindow);
    }

    private static void SetMainWindow(IClassicDesktopStyleApplicationLifetime desktop, Window window)
    {
        Window? previousWindow = desktop.MainWindow;
        desktop.MainWindow = window;
        window.Show();
        previousWindow?.Close();
    }
}
