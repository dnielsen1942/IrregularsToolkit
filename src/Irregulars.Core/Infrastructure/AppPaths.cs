namespace Irregulars.Core.Infrastructure;

public sealed class AppPaths
{
    public AppPaths(string? root = null, string? bundledData = null)
    {
        Root = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IrregularsToolkit");
        BundledData = bundledData ?? Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Cache);
        Directory.CreateDirectory(DataOverrides);
        Directory.CreateDirectory(Logs);
    }

    /// <summary>%APPDATA%\IrregularsToolkit</summary>
    public string Root { get; }

    /// <summary>Data files shipped with the app (read-only defaults).</summary>
    public string BundledData { get; }

    /// <summary>User copies of data files; a file here wins over the bundled one.</summary>
    public string DataOverrides => Path.Combine(Root, "data");

    public string Cache => Path.Combine(Root, "cache");
    public string Logs => Path.Combine(Root, "logs");
    public string Database => Path.Combine(Root, "irregulars.db");
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string ContractsFile => Path.Combine(Root, "contracts.json");
}
