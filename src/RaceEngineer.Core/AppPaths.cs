namespace RaceEngineer.Core;

public static class AppPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RaceEngineer");

    public static string Recordings => Ensure(Path.Combine(Root, "recordings"));
    public static string Logs => Ensure(Path.Combine(Root, "logs"));
    public static string Models => Ensure(Path.Combine(Root, "models"));
    public static string Database => Path.Combine(Ensure(Root), "race-engineer.db");
    public static string Config => Path.Combine(Ensure(Root), "config.json");

    public static string NewRecordingPath(string gameId) =>
        Path.Combine(Recordings, $"{gameId}-{DateTime.Now:yyyyMMdd-HHmmss}.rerc");

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
