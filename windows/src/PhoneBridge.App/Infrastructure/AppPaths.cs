namespace PhoneBridge.App.Infrastructure;

/// <summary>
/// Where the app keeps its data. When installed as an MSIX package this is the package's own
/// LocalState folder (not virtualized, so Explorer and the app agree on the path); when run
/// unpackaged during development it is %LOCALAPPDATA%\PhoneBridge.
/// </summary>
public static class AppPaths
{
    private static readonly Lazy<string> DataRoot = new(() =>
    {
        string root;
        if (PackageInfo.HasIdentity)
        {
            root = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
        }
        else
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhoneBridge");
        }
        Directory.CreateDirectory(root);
        return root;
    });

    public static string Data => DataRoot.Value;
    public static string Logs => Ensure(Path.Combine(Data, "logs"));
    public static string Cache => Ensure(Path.Combine(Data, "cache"));
    public static string IconCache => Ensure(Path.Combine(Cache, "icons"));
    public static string Settings => Path.Combine(Data, "settings.json");
    public static string PairedPhones => Path.Combine(Data, "paired-phones.json");
    public static string Identity => Path.Combine(Data, "identity.bin");

    public static string AppDirectory => AppContext.BaseDirectory;

    private static string Ensure(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}
