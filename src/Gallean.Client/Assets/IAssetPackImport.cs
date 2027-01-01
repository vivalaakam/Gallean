namespace Gallean.Client;

internal sealed record AssetPackChoice(string SourcePath, string Name, long Bytes);

internal enum AssetPackImportStage
{
    Moving,
    Copying
}

internal readonly record struct AssetPackImportProgress(AssetPackImportStage Stage, long CopiedBytes, long TotalBytes);

internal enum AssetPackFileError
{
    NotAPack,
    Missing
}

internal sealed class AssetPackFileException(AssetPackFileError error) : Exception(error.ToString())
{
    public AssetPackFileError Error { get; } = error;
}

internal interface IAssetPackImport
{
    IReadOnlyList<AssetPackChoice> FindDownloaded();

    Task ImportAsync(AssetPackChoice choice, IProgress<AssetPackImportProgress> progress, CancellationToken cancellationToken);

    Task<bool> PickAndImportAsync(IProgress<AssetPackImportProgress> progress, CancellationToken cancellationToken);
}
