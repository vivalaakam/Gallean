using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Views;
using AndroidX.Activity.Result;
using AndroidX.Activity.Result.Contract;
using Avalonia.Android;
using Gallean.Configuration;

namespace Gallean.Client.Android;

[Activity(
    Name = "org.gallean.client.MainActivity",
    Label = "Gallean",
    Theme = "@style/GalleanTheme",
    MainLauncher = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTask,
    ScreenOrientation = ScreenOrientation.SensorLandscape,
    HardwareAccelerated = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode
        | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation
        | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize)]
public class MainActivity : AvaloniaMainActivity
{
    private readonly AndroidAssetPackImport packImport = new();
    private bool storageSettingsOpened;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        MobileHost.Shutdown = FinishAndRemoveTask;
        AndroidGameData.Extract();
        base.OnCreate(savedInstanceState);
        ActivityResultLauncher packPicker = RegisterForActivityResult(
            new ActivityResultContracts.StartActivityForResult(),
            new AndroidAssetPackImport.PickCallback(packImport));
        packImport.Attach(this, packPicker);
        MobileHost.AssetPackImport = packImport;
        BackRequested += OnBackRequested;
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        EnterImmersive();
        EnsureStorage();
    }

    protected override void OnResume()
    {
        base.OnResume();
        EnterImmersive();
        EnsureStorage();
    }

    protected override void OnDestroy()
    {
        packImport.Detach(this);
        base.OnDestroy();
    }

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e is not null && AndroidGamepad.HandleKey(e))
        {
            return true;
        }

        return base.DispatchKeyEvent(e);
    }

    public override bool DispatchGenericMotionEvent(MotionEvent? e)
    {
        if (e is not null && AndroidGamepad.HandleMotion(e))
        {
            return true;
        }

        return base.DispatchGenericMotionEvent(e);
    }

    private void OnBackRequested(object? sender, AndroidBackRequestedEventArgs e)
    {
        e.Handled = true;

        if (!MobileHost.Ready.IsCompleted)
        {
            Finish();
            return;
        }

        MobileHost.PulseCancel();
    }

    private void EnterImmersive()
    {
        if (Window is not { } window)
        {
            return;
        }

        if (window.InsetsController is { } controller)
        {
            controller.Hide(WindowInsets.Type.SystemBars());
            controller.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
        }
    }

    private void EnsureStorage()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30) && !global::Android.OS.Environment.IsExternalStorageManager)
        {
            if (!storageSettingsOpened)
            {
                storageSettingsOpened = true;
                OpenAllFilesSettings();
            }

            return;
        }

        try
        {
            Directory.CreateDirectory(AppDirectories.Assets);
            Directory.CreateDirectory(AppDirectories.Saves);
            Directory.CreateDirectory(AppDirectories.Logs);
            Directory.CreateDirectory(AppDirectories.Leaders);
            Directory.CreateDirectory(AppDirectories.Scenarios);
            Directory.CreateDirectory(AppDirectories.Downloads);
            global::Android.Util.Log.Info("Gallean", "Storage ready at " + AppDirectories.Root);
            MobileHost.SignalReady();
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Error("Gallean", "Failed to create Gallean directories. " + ex);
        }
    }

    private void OpenAllFilesSettings()
    {
        try
        {
            Intent intent = new(Settings.ActionManageAppAllFilesAccessPermission);
            intent.SetData(global::Android.Net.Uri.Parse("package:" + PackageName));
            StartActivity(intent);
        }
        catch (ActivityNotFoundException)
        {
            StartActivity(new Intent(Settings.ActionManageAllFilesAccessPermission));
        }
    }
}
