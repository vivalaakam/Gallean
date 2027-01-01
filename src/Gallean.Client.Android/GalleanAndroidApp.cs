using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using NAudio.Wave;

namespace Gallean.Client.Android;

public sealed class AndroidMarkerApp : Avalonia.Application;

[Application(
    Name = "org.gallean.client.GalleanAndroidApp",
    Label = "Gallean",
    Theme = "@style/GalleanTheme",
    HardwareAccelerated = true,
    LargeHeap = true)]
public class GalleanAndroidApp : AvaloniaAndroidApplication<AndroidMarkerApp>
{
    protected GalleanAndroidApp(nint javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CreateAppBuilder()
    {
        MobileHost.CreateGamepad = static log => new AndroidGamepadReader(log);
        MobileHost.CreateAudioDevice = static () => Task.FromResult<IWavePlayer>(new AndroidAudioTrackPlayer());

        return ClientApp.Configure(useDirectRendering: false).UseAndroid();
    }
}
