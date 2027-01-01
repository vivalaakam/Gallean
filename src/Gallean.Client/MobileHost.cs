using Avalonia.Controls.ApplicationLifetimes;
using NAudio.Wave;

namespace Gallean.Client;

internal static class MobileHost
{
    private static readonly TaskCompletionSource ReadySource = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static Task Ready => ReadySource.Task;

    public static Func<ILog, IGamepadStateReader>? CreateGamepad { get; set; }

    public static Func<Task<IWavePlayer>>? CreateAudioDevice { get; set; }

    public static IAssetPackImport? AssetPackImport { get; set; }

    public static Action? Shutdown { get; set; }

    private static int cancelFrames;

    public static void SignalReady()
    {
        ReadySource.TrySetResult();
    }

    public static void PulseCancel()
    {
        Interlocked.Exchange(ref cancelFrames, 2);
    }

    public static bool ConsumeCancel()
    {
        if (Volatile.Read(ref cancelFrames) <= 0)
        {
            return false;
        }

        Interlocked.Decrement(ref cancelFrames);

        return true;
    }
}

internal sealed class CallbackLifetime(Action shutdown) : IControlledApplicationLifetime
{
    public int ExitCode { get; private set; }

#pragma warning disable CS0067
    public event EventHandler<ControlledApplicationLifetimeStartupEventArgs>? Startup;
#pragma warning restore CS0067

    public event EventHandler<ControlledApplicationLifetimeExitEventArgs>? Exit;

    public void Shutdown(int exitCode = 0)
    {
        ExitCode = exitCode;
        Exit?.Invoke(this, new ControlledApplicationLifetimeExitEventArgs(exitCode));
        shutdown();
    }
}
