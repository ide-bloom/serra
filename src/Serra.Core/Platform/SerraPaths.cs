namespace Serra.Core.Platform;

/// <summary>
/// Machine-wide Serra state: the crash-safe journal and policy backups. Defaults to
/// <c>%ProgramData%\Serra</c>; <c>SERRA_DATA_DIR</c> overrides it (the tests use this).
/// </summary>
public static class SerraPaths
{
    public static string DataRoot =>
        Environment.GetEnvironmentVariable("SERRA_DATA_DIR") is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Serra");

    public static string JournalDirectory => Path.Combine(DataRoot, "journal");

    public static string BackupsDirectory => Path.Combine(DataRoot, "backups");
}
