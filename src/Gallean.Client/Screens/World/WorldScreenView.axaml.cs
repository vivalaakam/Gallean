using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Gallean.Client.Texts;
using Gallean.Common;
using Gallean.Engine;
using AvaloniaAnimation = Avalonia.Animation.Animation;

namespace Gallean.Client;

internal sealed partial class WorldScreenView : UserControl
{
    private readonly IGameDefinitionProvider definitions;
    private readonly IGameScenarioProvider scenario;
    private readonly DiagnosticsRecorder diagnostics;
    private CleanupList? cleanupList;
    private WorldStackItemViewModel? radialHero;

    public WorldScreenView(IGameDefinitionProvider definitions, IGameScenarioProvider scenario, DiagnosticsRecorder diagnostics)
    {
        this.definitions = definitions;
        this.scenario = scenario;
        this.diagnostics = diagnostics;

        InitializeComponent();

        World.AddHandler(PointerPressedEvent, OnWorldPointerPressed, RoutingStrategies.Tunnel);
    }

    internal WorldScreenSnapshotWorker? SnapshotWorker { get; private set; }
    internal WorldCamera Camera { get; } = new();

    private WorldScreenViewModel ViewModel => (WorldScreenViewModel)DataContext!;
    private IAssetProvider Assets => AssetScope.GetRequiredAssets(this);

    internal bool IsRadialMenuOpen => RadialMenu.IsVisible;

    internal void OpenRadialMenu(bool forHero, GameViewModel game)
    {
        if (forHero)
        {
            WorldStackItemViewModel? hero = ViewModel.StackItems.FirstOrDefault(item => item.IsSelected);
            if (hero is null)
            {
                return;
            }

            radialHero = hero;
            List<WorldRadialOption> options =
            [
                new(IconMoniker.Stack, TextKey.For("Inspect").Translation, ViewModel.InspectStackCommand),
                new(IconMoniker.ChevronsRight, TextKey.For("Continue").Translation, ViewModel.ContinuePathCommand),
                new(IconMoniker.Check, TextKey.For("Done").Translation, ViewModel.FinishStackCommand)
            ];
            if (ViewModel.StackActions is { } actions)
            {
                foreach (WorldStackActionItemViewModel item in actions.Items)
                {
                    options.Add(new WorldRadialOption(item.Icon, item.Label, ViewModel.ActivateStackActionCommand, item.Action));
                }
            }

            RadialMenu.Open(options, hero);
            return;
        }

        radialHero = null;
        RadialMenu.Open(
        [
            new(IconMoniker.Capital, TextKey.For("Capital").Translation, ViewModel.OpenCapitalCommand),
            new(IconMoniker.Spellbook, TextKey.For("Spellbook").Translation, ViewModel.OpenSpellbookCommand),
            new(IconMoniker.Quest, TextKey.For("Quest").Translation, ViewModel.OpenQuestCommand),
            new(IconMoniker.SaveGame, TextKey.For("Quick save").Translation, game.QuickSaveCommand),
            new(IconMoniker.LoadGame, TextKey.For("Quick load").Translation, game.QuickLoadCommand)
        ]);
    }

    internal void UpdateRadialMenu(GamepadSnapshot snapshot)
    {
        if (radialHero is { } hero && (!hero.IsSelected || !ViewModel.StackItems.Contains(hero)))
        {
            CancelRadialMenu();
            return;
        }

        RadialMenu.UpdateSelection(snapshot);
    }

    internal void CancelRadialMenu()
    {
        RadialMenu.IsVisible = false;
        radialHero = null;
    }

    internal void ExecuteRadialAction()
    {
        if (RadialMenu.IsVisible && RadialMenu.SelectedOption is { } option && option.Command.CanExecute(option.Parameter))
        {
            CancelRadialMenu();
            option.Command.Execute(option.Parameter);
        }
    }

    private void OnWorldPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(World);

        if (point.Properties.IsRightButtonPressed)
        {
            Rect cursor = new(point.Position, new Size(1, 1));
            PositionInfoPopup.PlacementRect = cursor.Inflate(new Thickness(24, 0));
        }
    }

    private void OnStackCardPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Button { DataContext: WorldStackItemViewModel item })
        {
            ViewModel.UpdateStackItemHover(item.StackId);
        }
    }

    private void OnStackCardPointerExited(object? sender, PointerEventArgs e)
    {
        ViewModel.ClearStackItemHover();
    }

    private void OnStackCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!ViewModel.IsActive)
        {
            return;
        }

        if (sender is Button { DataContext: WorldStackItemViewModel item } card)
        {
            PointerPoint point = e.GetCurrentPoint(card);

            if (point.Properties.IsRightButtonPressed)
            {
                Matrix? transform = card.TransformToVisual(World);

                if (transform is not null)
                {
                    Rect bounds = new(card.Bounds.Size);
                    PositionInfoPopup.PlacementRect = bounds.TransformToAABB(transform.Value);
                }

                ViewModel.ShowStackInfo(item.StackId);
                e.Handled = true;
            }
        }
    }

    private void OnStackCardPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Right)
        {
            ViewModel.HidePositionInfo();
            e.Handled = true;
        }
    }

    private void OnStackCardDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Button { DataContext: WorldStackItemViewModel { IsSelected: true } })
        {
            if (ViewModel.InspectStackCommand.CanExecute(null))
            {
                ViewModel.InspectStackCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    private void OnStackCardPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        ViewModel.HidePositionInfo();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        SnapshotWorker = new WorldScreenSnapshotWorker(Assets, definitions, scenario, diagnostics);

        World.Attach(Camera, SnapshotWorker);
        Minimap.Attach(Camera, SnapshotWorker);

        CleanupList cleanup = new();
        cleanupList = cleanup;

        WorldScreenViewModel viewModel = ViewModel;
        viewModel.ObjectiveChanged += OnObjectiveChanged;
        cleanup.Add(new ActionDisposable(() => viewModel.ObjectiveChanged -= OnObjectiveChanged));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        CancelRadialMenu();
        SnapshotWorker?.Dispose();
        SnapshotWorker = null;

        cleanupList?.Dispose();
        cleanupList = null;
    }

    private void OnObjectiveChanged()
    {
        AvaloniaAnimation animation = new()
        {
            Duration = TimeSpan.FromSeconds(0.7),
            IterationCount = new IterationCount(3),
            Easing = new SineEaseInOut(),
            Children =
            {
                MakeKeyFrame(0.0, 0.0),
                MakeKeyFrame(0.5, 1.0),
                MakeKeyFrame(1.0, 0.0)
            }
        };

        animation.RunAsync(ObjectiveHighlight).FileAndForget();

        static KeyFrame MakeKeyFrame(double cue, double opacity)
        {
            return new KeyFrame
            {
                Cue = new Cue(cue),
                Setters = { new Setter(OpacityProperty, opacity) }
            };
        }
    }
}
