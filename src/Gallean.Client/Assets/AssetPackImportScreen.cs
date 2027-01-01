using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Gallean.Client;

internal static class AssetPackImportScreen
{
    private const int StickThreshold = GamepadSnapshot.DefaultDeadZone;

    public static async Task<bool> ShowAsync(Panel root, ILog log, bool nintendoLayout, string? problem)
    {
        if (MobileHost.AssetPackImport is not { } import)
        {
            return false;
        }

        TaskCompletionSource<bool> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IGamepadStateReader? reader = MobileHost.CreateGamepad?.Invoke(log);
        CancellationTokenSource copy = new();
        bool finished = false;
        bool busy = false;
        bool wasUp = false;
        bool wasDown = false;
        bool wasConfirm = false;
        bool wasBack = false;
        int selected = 0;
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };

        IReadOnlyList<AssetPackChoice> files;

        try
        {
            files = import.FindDownloaded();
        }
        catch (Exception ex)
        {
            log.Error("Failed to list downloaded asset packs.", ex);
            files = [];
        }

        SolidColorBrush normalBrush = new(Color.FromRgb(0x22, 0x22, 0x22));
        SolidColorBrush selectedBrush = new(Color.FromRgb(0x34, 0x50, 0x70));
        List<Button> buttons = [];
        StackPanel list = new() { Spacing = 4 };

        TextBlock status = new()
        {
            Foreground = Brushes.White,
            FontSize = 16,
            TextWrapping = TextWrapping.Wrap,
            Text = Tr("A confirms. B closes.")
        };

        Progress<AssetPackImportProgress> progress = new(value =>
        {
            if (!finished)
            {
                status.Text = FormatProgress(value);
            }
        });

        for (int i = 0; i < files.Count; i++)
        {
            int index = i;
            Button button = CreateButton(files[i].Name, FormatBytes(files[i].Bytes), normalBrush);
            button.Click += (_, _) => Choose(index);
            list.Children.Add(button);
            buttons.Add(button);
        }

        Button browse = CreateButton(Tr("Choose a file"), null, normalBrush);
        browse.Click += (_, _) => Choose(files.Count);
        buttons.Add(browse);

        TextBlock empty = new()
        {
            Foreground = Brushes.White,
            FontSize = 18,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = files.Count == 0,
            Text = Tr("No .galleanpack file in Downloads. Choose the file you downloaded.")
        };

        Grid view = new()
        {
            Margin = new Thickness(16),
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto)
            },
            Children =
            {
                Text(Tr("Asset pack"), 28),
                Text(Tr("Choose the downloaded pack. Gallean moves it next to your saves and loads it from there."), 18),
                Text(problem, 18),
                empty,
                new ScrollViewer
                {
                    Content = list,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                },
                status,
                browse
            }
        };

        for (int i = 0; i < view.Children.Count; i++)
        {
            Grid.SetRow((Control)view.Children[i], i);
        }

        if (problem is null)
        {
            view.Children[2].IsVisible = false;
        }

        root.Children.Clear();
        root.Children.Add(view);
        Highlight();

        timer.Tick += (_, _) => Poll();
        timer.Start();

        try
        {
            return await done.Task;
        }
        finally
        {
            finished = true;
            timer.Stop();
            copy.Cancel();
            copy.Dispose();

            if (reader is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        void Choose(int index)
        {
            if (busy || finished)
            {
                return;
            }

            selected = index;
            Highlight();
            busy = true;
            _ = ActivateAsync();
        }

        async Task ActivateAsync()
        {
            try
            {
                int index = selected;
                bool imported = index < files.Count
                    ? await ImportChoice(files[index])
                    : await import.PickAndImportAsync(progress, copy.Token);

                if (imported && !finished)
                {
                    status.Text = Tr("Opening the pack.");
                    Finish(true);
                }
            }
            catch (OperationCanceledException)
            {
                if (!finished)
                {
                    status.Text = Tr("The move was cancelled.");
                }
            }
            catch (Exception ex)
            {
                log.Error("Failed to import the asset pack.", ex);

                if (!finished)
                {
                    status.Text = ex is AssetPackFileException fileError
                        ? fileError.Error switch
                        {
                            AssetPackFileError.NotAPack => Tr("Choose a .galleanpack file."),
                            _ => Tr("The selected pack is no longer there.")
                        }
                        : ex.Message;
                }
            }
            finally
            {
                if (!finished && copy.IsCancellationRequested)
                {
                    copy.Dispose();
                    copy = new CancellationTokenSource();
                }

                busy = false;
            }
        }

        async Task<bool> ImportChoice(AssetPackChoice choice)
        {
            await import.ImportAsync(choice, progress, copy.Token);
            return true;
        }

        void Poll()
        {
            if (finished)
            {
                return;
            }

            GamepadSnapshot? snapshot = reader?.ReadSnapshot();
            bool cancelPulse = false;

            while (MobileHost.ConsumeCancel())
            {
                cancelPulse = true;
            }
            bool up = false;
            bool down = false;
            bool confirm = false;
            bool back = false;

            if (snapshot is { } pad)
            {
                up = pad.DpadUp || pad.LeftStickY < -StickThreshold;
                down = pad.DpadDown || pad.LeftStickY > StickThreshold;
                confirm = nintendoLayout ? pad.B : pad.A;
                back = nintendoLayout ? pad.A : pad.B;
            }

            bool upEdge = up && !wasUp;
            bool downEdge = down && !wasDown;
            bool confirmEdge = confirm && !wasConfirm;
            bool backEdge = (back && !wasBack) || cancelPulse;
            wasUp = up;
            wasDown = down;
            wasConfirm = confirm;
            wasBack = back;

            if (backEdge)
            {
                if (busy)
                {
                    copy.Cancel();
                }
                else
                {
                    Finish(false);
                }

                return;
            }

            if (busy)
            {
                return;
            }

            if (upEdge)
            {
                selected = Math.Max(0, selected - 1);
                Highlight();
            }
            else if (downEdge)
            {
                selected = Math.Min(buttons.Count - 1, selected + 1);
                Highlight();
            }
            else if (confirmEdge)
            {
                Choose(selected);
            }
        }

        void Highlight()
        {
            for (int i = 0; i < buttons.Count; i++)
            {
                buttons[i].Background = i == selected ? selectedBrush : normalBrush;
            }

            buttons[selected].BringIntoView();
        }

        void Finish(bool imported)
        {
            if (finished)
            {
                return;
            }

            finished = true;
            timer.Stop();
            done.TrySetResult(imported);
        }

        static Button CreateButton(string title, string? detail, IBrush background)
        {
            StackPanel content = new()
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = title,
                        Foreground = Brushes.White,
                        FontSize = 18,
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            };

            if (detail is not null)
            {
                content.Children.Add(new TextBlock
                {
                    Text = detail,
                    Foreground = Brushes.LightGray,
                    FontSize = 14
                });
            }

            return new Button
            {
                Content = content,
                Background = background,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 10),
                Margin = new Thickness(0, 4)
            };
        }

        static TextBlock Text(string? value, double size)
        {
            return new TextBlock
            {
                Text = value,
                Foreground = Brushes.White,
                FontSize = size,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
        }

        static string FormatProgress(AssetPackImportProgress value)
        {
            if (value.Stage == AssetPackImportStage.Moving)
            {
                return Tr("Moving the pack next to your saves.");
            }

            if (value.TotalBytes > 0)
            {
                return Tr("Copying {0}", $"{FormatBytes(value.CopiedBytes)} / {FormatBytes(value.TotalBytes)}");
            }

            return Tr("Copying {0}", FormatBytes(value.CopiedBytes));
        }

        static string FormatBytes(long bytes)
        {
            const double gigabyte = 1024d * 1024d * 1024d;
            const double megabyte = 1024d * 1024d;

            if (bytes >= gigabyte)
            {
                return $"{bytes / gigabyte:0.0} GB";
            }

            if (bytes >= megabyte)
            {
                return $"{bytes / megabyte:0} MB";
            }

            return $"{Math.Max(0, bytes / 1024)} KB";
        }
    }
}
