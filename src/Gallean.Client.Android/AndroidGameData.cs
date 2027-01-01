using System.Reflection;

namespace Gallean.Client.Android;

internal static class AndroidGameData
{
    private static readonly string[] Names =
    [
        "Common.galleandata",
        "DziejeNevendaar.galleandata",
        "Mns.galleandata",
    ];

    public static void Extract()
    {
        try
        {
            string directory = AppContext.BaseDirectory;
            Directory.CreateDirectory(directory);
            Assembly assembly = typeof(AndroidGameData).Assembly;

            foreach (string name in Names)
            {
                ExtractOne(assembly, directory, name);
            }
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Error("Gallean", "Failed to extract game data. " + ex);
        }
    }

    private static void ExtractOne(Assembly assembly, string directory, string name)
    {
        string resourceName = "GameData." + name;
        using Stream? source = assembly.GetManifestResourceStream(resourceName);

        if (source is null)
        {
            string found = string.Join(
                ", ",
                assembly.GetManifestResourceNames().Where(resource => resource.Contains("galleandata", StringComparison.OrdinalIgnoreCase)));
            global::Android.Util.Log.Error("Gallean", "Missing embedded game data " + resourceName + ". Found: " + found);
            return;
        }

        string destination = Path.Combine(directory, name);
        string partial = destination + ".partial";

        try
        {
            if (source.CanSeek && File.Exists(destination) && new FileInfo(destination).Length == source.Length)
            {
                return;
            }

            using (FileStream output = File.Create(partial))
            {
                source.CopyTo(output);
            }

            File.Move(partial, destination, overwrite: true);
            global::Android.Util.Log.Info("Gallean", "Extracted game data " + destination);
        }
        finally
        {
            if (File.Exists(partial))
            {
                File.Delete(partial);
            }
        }
    }
}
