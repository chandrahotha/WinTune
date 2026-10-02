namespace WinTune.Infrastructure;

public sealed record AppDataPaths(
    string Root,
    string LogsDirectory,
    string ReportsDirectory,
    string BackupsDirectory,
    string LogFile)
{
    /// <summary>Resolves the WinTune data paths without creating any directories.</summary>
    public static AppDataPaths Resolve(string? rootOverride = null) => Build(rootOverride);

    public static AppDataPaths Create(string? rootOverride = null)
    {
        var paths = Build(rootOverride);
        Directory.CreateDirectory(paths.Root);
        Directory.CreateDirectory(paths.LogsDirectory);
        Directory.CreateDirectory(paths.ReportsDirectory);
        Directory.CreateDirectory(paths.BackupsDirectory);
        return paths;
    }

    private static AppDataPaths Build(string? rootOverride = null)
    {
        var root = rootOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinTune");
        return new AppDataPaths(
            root,
            Path.Combine(root, "logs"),
            Path.Combine(root, "reports"),
            Path.Combine(root, "backups"),
            Path.Combine(root, "logs", "wintune.jsonl"));
    }
}
