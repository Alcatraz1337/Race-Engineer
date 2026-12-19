namespace RaceEngineer.Core;

public static class AppPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RaceEngineer");

    public static string Recordings => Ensure(Path.Combine(Root, "recordings"));
    public static string Logs => Ensure(Path.Combine(Root, "logs"));
    public static string Models => Ensure(Path.Combine(Root, "models"));
    public static string Debriefs => Ensure(Path.Combine(Root, "debriefs"));
    public static string Database => Path.Combine(Ensure(Root), "race-engineer.db");
    public static string Config => Path.Combine(Ensure(Root), "config.json");

    public static string NewRecordingPath(string gameId) =>
        Path.Combine(Recordings, $"{gameId}-{DateTime.Now:yyyyMMdd-HHmmss}.rerc");

    public static string NewDebriefPath(ComboKey combo) => Path.Combine(Debriefs, DebriefFileName(combo, DateTime.Now));

    public static string DebriefFileName(ComboKey combo, DateTime at)
    {
        var name = string.Concat(combo.ToString().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        return $"{at:yyyyMMdd-HHmmss}-{name}.txt";
    }

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
