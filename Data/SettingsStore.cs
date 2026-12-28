using System.Text.Json;

namespace ProbeCast.Data;

internal sealed record AppSettings(string? DatabasePath = null, bool WifiEnabled = false, int WifiPort = 8787,
    TargetSettings? Targets = null, CookStopwatch? Stopwatch = null);

internal static class SettingsStore
{
    private static readonly string PathName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProbeCast", "settings.json");

    public static AppSettings Load() => File.Exists(PathName)
        ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(PathName)) ?? new()
        : new();

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
        string temporaryPath = PathName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporaryPath, PathName, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}
