using System.Text.Json;
using AquaEdit.Core;

namespace AquaEdit.UI.Avalonia.Services;

/// <summary>User settings. Replaced as a whole when changed.</summary>
public sealed record AppSettings
{
    public string FontFamily { get; init; } = "Consolas";
    public int FontSize { get; init; } = 14;
    public int TabSize { get; init; } = 4;
    public bool InsertSpaces { get; init; } = true;
    public bool ShowLineNumbers { get; init; } = true;
    public bool ShowWhitespace { get; init; }
    public string Theme { get; init; } = "System";
    public string DefaultEncoding { get; init; } = DocumentEncoding.Utf8.Name;
    public bool AutoSave { get; init; }
    public int AutoSaveMinutes { get; init; } = 5;
    public int WindowCacheSize { get; init; } = 10;
    public int WindowSizeMegabytes { get; init; } = 16;
    public IReadOnlyList<string> RecentFiles { get; init; } = [];

    public BufferOptions BufferOptions => new(WindowCacheSize, WindowSizeMegabytes);

    /// <summary>Limits values that may come from a hand-edited file.</summary>
    public AppSettings Normalized() => this with
    {
        FontFamily = string.IsNullOrWhiteSpace(FontFamily) ? "Consolas" : FontFamily,
        FontSize = Math.Clamp(FontSize, 6, 72),
        TabSize = Math.Clamp(TabSize, 1, 16),
        AutoSaveMinutes = Math.Clamp(AutoSaveMinutes, 1, 60),
        WindowCacheSize = Math.Clamp(WindowCacheSize, 1, 50),
        WindowSizeMegabytes = Math.Clamp(WindowSizeMegabytes, 4, 64),
        RecentFiles = RecentFiles ?? [],
    };
}

/// <summary>Loads and saves settings as JSON.</summary>
public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, IgnoreReadOnlyProperties = true };

    public static SettingsStore Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AquaEdit", "settings.json"));

    public AppSettings Load()
    {
        try
        {
            return (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new AppSettings()).Normalized();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings(); // first run, or an unreadable file
        }
    }

    /// <summary>Saves the settings and returns an error message if that failed.</summary>
    public string? Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(settings, Options));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Settings could not be saved: {ex.Message}";
        }
    }
}
