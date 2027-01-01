using Android.App;
using Android.Content;
using Android.Database;
using Android.Provider;
using AndroidX.Activity.Result;
using AndroidX.Activity.Result.Contract;
using Gallean.Configuration;

namespace Gallean.Client.Android;

internal sealed class AndroidAssetPackImport : IAssetPackImport
{
    private MainActivity? activity;
    private ActivityResultLauncher? launcher;
    private TaskCompletionSource<global::Android.Net.Uri?>? pending;

    public void Attach(MainActivity owner, ActivityResultLauncher picker)
    {
        activity = owner;
        launcher = picker;
    }

    public void Detach(MainActivity owner)
    {
        if (ReferenceEquals(activity, owner))
        {
            activity = null;
        }
    }

    public void CompletePick(global::Android.Net.Uri? uri)
    {
        pending?.TrySetResult(uri);
    }

    public IReadOnlyList<AssetPackChoice> FindDownloaded()
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<AssetPackChoice> choices = [];

        foreach (string? directory in DownloadDirectories())
        {
            Collect(directory, depth: 0, seen, choices);
        }

        choices.Sort(static (left, right) => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));
        return choices;
    }

    public Task ImportAsync(
        AssetPackChoice choice,
        IProgress<AssetPackImportProgress> progress,
        CancellationToken cancellationToken)
    {
        global::Android.Util.Log.Info("Gallean", "Moving asset pack " + choice.SourcePath);
        return AssetPackFiles.ImportPathAsync(choice.SourcePath, progress, cancellationToken);
    }

    public async Task<bool> PickAndImportAsync(
        IProgress<AssetPackImportProgress> progress,
        CancellationToken cancellationToken)
    {
        MainActivity? owner = activity;
        ActivityResultLauncher? picker = launcher;

        if (owner is null || picker is null)
        {
            throw new InvalidOperationException("The game is not in the foreground.");
        }

        TaskCompletionSource<global::Android.Net.Uri?> pick = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<global::Android.Net.Uri?>? previous = Interlocked.Exchange(ref pending, pick);
        previous?.TrySetResult(null);

        Intent intent = new(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType("*/*");
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
        picker.Launch(intent);

        global::Android.Net.Uri? uri = await pick.Task.WaitAsync(cancellationToken);

        if (uri is null)
        {
            return false;
        }

        string? path = TryResolvePath(uri);

        if (path is not null && File.Exists(path))
        {
            global::Android.Util.Log.Info("Gallean", "Moving picked asset pack " + path);
            await AssetPackFiles.ImportPathAsync(path, progress, cancellationToken);
            return true;
        }

        string name = QueryDisplayName(owner, uri);

        if (!name.EndsWith(".galleanpack", StringComparison.OrdinalIgnoreCase) &&
            path is not null &&
            Path.GetFileName(path).EndsWith(".galleanpack", StringComparison.OrdinalIgnoreCase))
        {
            name = Path.GetFileName(path);
        }

        await using Stream? stream = owner.ContentResolver?.OpenInputStream(uri);

        if (stream is null)
        {
            throw new IOException("Could not open the selected file.");
        }

        global::Android.Util.Log.Info("Gallean", "Copying picked asset pack " + name);
        await AssetPackFiles.ImportStreamAsync(stream, name, QuerySize(owner, uri), progress, cancellationToken);
        TryDeleteDocument(owner, uri);
        return true;
    }

    private static IEnumerable<string?> DownloadDirectories()
    {
        yield return global::Android.OS.Environment.GetExternalStoragePublicDirectory(
            global::Android.OS.Environment.DirectoryDownloads)?.AbsolutePath;

        string? root = global::Android.OS.Environment.ExternalStorageDirectory?.AbsolutePath;

        if (!string.IsNullOrWhiteSpace(root))
        {
            yield return Path.Combine(root, "Download");
            yield return Path.Combine(root, "Downloads");
        }

        yield return "/storage/emulated/0/Download";
        yield return "/storage/emulated/0/Downloads";
        yield return AppDirectories.Downloads;
    }

    private static void Collect(string? directory, int depth, HashSet<string> seen, List<AssetPackChoice> choices)
    {
        if (depth > 1 || string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        string fullDirectory;

        try
        {
            fullDirectory = Path.GetFullPath(directory);
        }
        catch (Exception)
        {
            return;
        }

        if (!seen.Add(fullDirectory) || IsAssetsDirectory(fullDirectory))
        {
            return;
        }

        IEnumerable<string> files;

        try
        {
            files = Directory.EnumerateFiles(fullDirectory);
        }
        catch (Exception)
        {
            return;
        }

        foreach (string file in files)
        {
            if (!file.EndsWith(".galleanpack", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            long bytes = 0;

            try
            {
                bytes = new FileInfo(file).Length;
            }
            catch (Exception)
            {
                // The name is still enough to choose the file.
            }

            choices.Add(new AssetPackChoice(file, Path.GetFileName(file), bytes));
        }

        if (depth == 1)
        {
            return;
        }

        IEnumerable<string> children;

        try
        {
            children = Directory.EnumerateDirectories(fullDirectory);
        }
        catch (Exception)
        {
            return;
        }

        foreach (string child in children)
        {
            Collect(child, depth + 1, seen, choices);
        }
    }

    private static bool IsAssetsDirectory(string directory)
    {
        try
        {
            return string.Equals(directory, Path.GetFullPath(AppDirectories.Assets), StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string? TryResolvePath(global::Android.Net.Uri uri)
    {
        if (string.Equals(uri.Scheme, "file", StringComparison.OrdinalIgnoreCase))
        {
            return uri.Path;
        }

        try
        {
            if (!string.Equals(uri.Authority, "com.android.externalstorage.documents", StringComparison.Ordinal))
            {
                if (string.Equals(uri.Authority, "com.android.providers.downloads.documents", StringComparison.Ordinal))
                {
                    string? downloadId = DocumentsContract.GetDocumentId(uri);

                    if (downloadId?.StartsWith("raw:", StringComparison.Ordinal) == true)
                    {
                        return downloadId["raw:".Length..];
                    }
                }

                return null;
            }

            string? documentId = DocumentsContract.GetDocumentId(uri);
            int colon = documentId?.IndexOf(':') ?? -1;

            if (documentId is null || colon <= 0 || colon == documentId.Length - 1)
            {
                return null;
            }

            string volume = documentId[..colon];
            string relative = documentId[(colon + 1)..];
            string root = volume == "primary" ? "/storage/emulated/0" : "/storage/" + volume;
            return Path.Combine(root, relative);
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Gallean", "Could not resolve the picked pack path. " + ex.Message);
            return null;
        }
    }

    private static string QueryDisplayName(Activity owner, global::Android.Net.Uri uri)
    {
        try
        {
            using ICursor? cursor = owner.ContentResolver?.Query(uri, [IOpenableColumns.DisplayName], null, null, null);

            if (cursor is not null && cursor.MoveToFirst())
            {
                int index = cursor.GetColumnIndex(IOpenableColumns.DisplayName);

                if (index >= 0)
                {
                    return cursor.GetString(index) ?? "assets.galleanpack";
                }
            }
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Gallean", "Could not read the picked pack name. " + ex.Message);
        }

        return "assets.galleanpack";
    }

    private static long QuerySize(Activity owner, global::Android.Net.Uri uri)
    {
        try
        {
            using ICursor? cursor = owner.ContentResolver?.Query(uri, [IOpenableColumns.Size], null, null, null);

            if (cursor is not null && cursor.MoveToFirst())
            {
                int index = cursor.GetColumnIndex(IOpenableColumns.Size);

                if (index >= 0 && !cursor.IsNull(index))
                {
                    return cursor.GetLong(index);
                }
            }
        }
        catch (Exception)
        {
            // Progress then shows only how much has been copied.
        }

        return -1;
    }

    private static void TryDeleteDocument(Activity owner, global::Android.Net.Uri uri)
    {
        try
        {
            if (owner.ContentResolver is { } resolver)
            {
                DocumentsContract.DeleteDocument(resolver, uri);
            }
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Info("Gallean", "The original pack was left in place. " + ex.Message);
        }
    }

    internal sealed class PickCallback(AndroidAssetPackImport import) : Java.Lang.Object, IActivityResultCallback
    {
        public void OnActivityResult(Java.Lang.Object? result)
        {
            global::Android.Net.Uri? uri = null;

            if (result is ActivityResult activityResult && activityResult.ResultCode == (int)Result.Ok)
            {
                uri = activityResult.Data?.Data;
            }

            import.CompletePick(uri);
        }
    }
}
