using Gallean.Configuration;

namespace Gallean.Client;

internal static class AssetPackFiles
{
    public static bool AnyInstalled()
    {
        try
        {
            if (!Directory.Exists(AppDirectories.Assets))
            {
                return false;
            }

            foreach (string path in Directory.EnumerateFiles(AppDirectories.Assets))
            {
                if (IsPackName(Path.GetFileName(path)))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static Task ImportPathAsync(
        string sourcePath,
        IProgress<AssetPackImportProgress> progress,
        CancellationToken cancellationToken)
    {
        return Task.Run(() => ImportPath(sourcePath, progress, cancellationToken), cancellationToken);
    }

    public static Task ImportStreamAsync(
        Stream source,
        string fileName,
        long totalBytes,
        IProgress<AssetPackImportProgress> progress,
        CancellationToken cancellationToken)
    {
        string safeName = RequirePackName(fileName);

        return Task.Run(async () =>
        {
            string destination = Destination(safeName);
            string staged = destination + ".partial";
            Directory.CreateDirectory(AppDirectories.Assets);
            DeleteQuiet(staged);
            await CopyToAsync(source, staged, totalBytes, progress, cancellationToken).ConfigureAwait(false);
            Commit(staged, destination);
        }, cancellationToken);
    }

    private static async Task ImportPath(
        string sourcePath,
        IProgress<AssetPackImportProgress> progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string fileName = RequirePackName(Path.GetFileName(sourcePath));

        if (!File.Exists(sourcePath))
        {
            throw new AssetPackFileException(AssetPackFileError.Missing);
        }

        string destination = Destination(fileName);

        if (SameFile(sourcePath, destination))
        {
            KeepOnly(destination);
            return;
        }

        long length = new FileInfo(sourcePath).Length;
        progress.Report(new AssetPackImportProgress(AssetPackImportStage.Moving, 0, length));
        Directory.CreateDirectory(AppDirectories.Assets);
        string staged = destination + ".partial";
        DeleteQuiet(staged);

        try
        {
            // Download and the Gallean folder are usually the same volume, so this is a rename.
            File.Move(sourcePath, staged);
        }
        catch (IOException) when (File.Exists(sourcePath))
        {
            await using FileStream input = File.OpenRead(sourcePath);
            await CopyToAsync(input, staged, length, progress, cancellationToken).ConfigureAwait(false);
            DeleteQuiet(sourcePath);
        }

        Commit(staged, destination);
    }

    private static async Task CopyToAsync(
        Stream source,
        string staged,
        long totalBytes,
        IProgress<AssetPackImportProgress> progress,
        CancellationToken cancellationToken)
    {
        bool finished = false;

        try
        {
            await using FileStream output = new(
                staged,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                256 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            byte[] buffer = new byte[256 * 1024];
            long copied = 0;
            long lastReport = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);

                if (read == 0)
                {
                    break;
                }

                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                copied += read;

                if (copied - lastReport >= 32L * 1024 * 1024)
                {
                    lastReport = copied;
                    progress.Report(new AssetPackImportProgress(AssetPackImportStage.Copying, copied, totalBytes));
                }
            }

            progress.Report(new AssetPackImportProgress(AssetPackImportStage.Copying, copied, totalBytes));
            finished = true;
        }
        finally
        {
            if (!finished)
            {
                DeleteQuiet(staged);
            }
        }
    }

    private static void Commit(string staged, string destination)
    {
        DeleteQuiet(destination);
        File.Move(staged, destination);
        KeepOnly(destination);
    }

    private static void KeepOnly(string kept)
    {
        foreach (string path in Directory.EnumerateFiles(AppDirectories.Assets))
        {
            if (IsPackName(Path.GetFileName(path)) && !SameFile(path, kept))
            {
                DeleteQuiet(path);
            }
        }
    }

    private static string Destination(string fileName)
    {
        return Path.Combine(AppDirectories.Assets, fileName);
    }

    private static string RequirePackName(string? fileName)
    {
        if (!IsPackName(fileName))
        {
            throw new AssetPackFileException(AssetPackFileError.NotAPack);
        }

        return fileName!;
    }

    private static bool IsPackName(string? fileName)
    {
        return !string.IsNullOrWhiteSpace(fileName)
            && fileName is not ("." or "..")
            && fileName.EndsWith(".galleanpack", StringComparison.OrdinalIgnoreCase)
            && fileName.IndexOfAny(['/', '\\']) < 0;
    }

    private static bool SameFile(string left, string right)
    {
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.Ordinal);
    }

    private static void DeleteQuiet(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
            // The next import replaces this path.
        }
    }
}
