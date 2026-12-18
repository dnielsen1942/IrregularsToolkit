using System.Text.RegularExpressions;

namespace Irregulars.Core.Telemetry;

public static class GameLogLocator
{
    public static readonly string[] Channels = { "LIVE", "PTU", "EPTU", "TECH-PREVIEW", "HOTFIX" };

    /// <summary>Find Game.log for the given channel, trying the RSI launcher's own log first, then common folders.</summary>
    public static string? Find(string channel = "LIVE")
    {
        foreach (var root in CandidateRoots())
        {
            var p = Path.Combine(root, channel, "Game.log");
            if (File.Exists(p)) return p;
        }
        // Fall back to "the folder exists" so we can wait for the game to create the log.
        foreach (var root in CandidateRoots())
        {
            var dir = Path.Combine(root, channel);
            if (Directory.Exists(dir)) return Path.Combine(dir, "Game.log");
        }
        return null;
    }

    public static IEnumerable<string> CandidateRoots()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in FromLauncherLog())
            if (seen.Add(r)) yield return r;

        string[] suffixes =
        {
            @"Program Files\Roberts Space Industries\StarCitizen",
            @"Roberts Space Industries\StarCitizen",
            @"Games\Roberts Space Industries\StarCitizen",
            @"StarCitizen",
            @"Games\StarCitizen"
        };
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        foreach (var s in suffixes)
        {
            var p = Path.Combine(drive.RootDirectory.FullName, s);
            if (seen.Add(p) && Directory.Exists(p)) yield return p;
        }
    }

    /// <summary>The RSI launcher logs its library folder; use it if present.</summary>
    private static IEnumerable<string> FromLauncherLog()
    {
        var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "rsilauncher", "logs", "log.log");
        if (!File.Exists(log)) yield break;

        string text;
        try
        {
            using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs);
            text = sr.ReadToEnd();
        }
        catch { yield break; }

        foreach (Match m in Regex.Matches(text, @"([A-Za-z]:\\\\?[^""\r\n]*?StarCitizen)\\\\?(?:LIVE|PTU|EPTU)"))
        {
            var p = m.Groups[1].Value.Replace(@"\\", @"\");
            if (Directory.Exists(p)) yield return p;
        }
    }
}
