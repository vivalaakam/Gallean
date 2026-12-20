using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Transport;
using Avalonia.Threading;

namespace Gallean.Client;

internal abstract class AbstractAnimatedVisual : Control
{
    private readonly Stopwatch clock = new();
    private bool frameRequested;
    private bool running;
    private DispatcherTimer? timer;

    protected virtual TimeSpan RenderInterval => TimeSpan.Zero;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        running = true;

        if (RenderInterval > TimeSpan.Zero)
        {
            StartTimer();
        }
        else
        {
            StartFramesAsync().FileAndForget();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        running = false;
        StopTimer();
    }

    protected abstract void OnFrame(TimeSpan frameTime);

    protected void StartFrames()
    {
        if (running)
        {
            return;
        }

        running = true;

        if (RenderInterval > TimeSpan.Zero)
        {
            if (TopLevel.GetTopLevel(this) is not null)
            {
                StartTimer();
            }
        }
        else
        {
            RequestFrame();
        }
    }

    protected void StopFrames()
    {
        running = false;
        StopTimer();
    }

    private async Task StartFramesAsync()
    {
        CompositionVisual? visual = ElementComposition.GetElementVisual(this);

        if (visual is not null)
        {
            CompositionBatch batch = visual.Compositor.RequestCompositionBatchCommitAsync();

            await batch.Rendered;
        }

        if (running)
        {
            RequestFrame();
        }
    }

    private void StartTimer()
    {
        if (timer is not null)
        {
            return;
        }

        if (!clock.IsRunning)
        {
            clock.Restart();
        }

        timer = new DispatcherTimer(RenderInterval, DispatcherPriority.Background, OnTimerTick);
    }

    private void StopTimer()
    {
        if (timer is null)
        {
            return;
        }

        timer.Stop();
        timer.Tick -= OnTimerTick;
        timer = null;
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (!running)
        {
            StopTimer();
            return;
        }

        OnFrame(clock.Elapsed);
    }

    private void RequestFrame()
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);

        if (!frameRequested && topLevel is not null)
        {
            frameRequested = true;
            topLevel.RequestAnimationFrame(OnAnimationFrame);
        }
    }

    private void OnAnimationFrame(TimeSpan frameTime)
    {
        frameRequested = false;

        if (running)
        {
            try
            {
                OnFrame(frameTime);
            }
            finally
            {
                if (running)
                {
                    RequestFrame();
                }
            }
        }
    }
}
