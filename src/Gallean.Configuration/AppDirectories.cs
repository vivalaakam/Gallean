namespace Gallean.Configuration;

public static class AppDirectories
{
    public const string AndroidRoot = "/storage/emulated/0/Gallean";

    private static string LocalApplicationData { get; } =
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);

    public static string Root { get; } = ResolveRoot();
    public static string Assets { get; } = Path.Combine(Root, "Assets");
    public static string Downloads { get; } = Path.Combine(Root, "Downloads");
    public static string EnhanceCache { get; } = Path.Combine(Root, "Enhance", "Cache");
    public static string EnhanceModels { get; } = Path.Combine(Root, "Enhance", "Models");
    public static string Leaders { get; } = Path.Combine(Root, "Leaders");
    public static string Libraries { get; } = Path.Combine(Root, "Libraries");
    public static string Logs { get; } = Path.Combine(Root, "Logs");
    public static string Mods { get; } = Path.Combine(Root, "Mods");
    public static string OriginalAssets { get; } = Path.Combine(Root, "OriginalAssets");
    public static string Saves { get; } = Path.Combine(Root, "Saves");
    public static string Scenarios { get; } = Path.Combine(Root, "Scenarios");

    private static string ResolveRoot()
    {
        string? home = Environment.GetEnvironmentVariable("GALLEAN_HOME");

        if (!string.IsNullOrWhiteSpace(home))
        {
            return home;
        }

        if (OperatingSystem.IsAndroid())
        {
            return AndroidRoot;
        }

        return Path.Combine(LocalApplicationData, "Gallean");
    }
}
