using AquaEdit.Core;
using AquaEdit.UI.Avalonia.Services;
using ReactiveUI;

namespace AquaEdit.UI.Avalonia.ViewModels;

/// <summary>An editable copy of the settings, applied only on OK or Apply.</summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly Action<AppSettings> _apply;
    private AppSettings _edited;

    public SettingsViewModel(AppSettings settings, Action<AppSettings> apply)
    {
        _edited = settings;
        _apply = apply;
        AvailableFonts = [.. new[] { "Consolas", "Cascadia Mono", "Courier New", "DejaVu Sans Mono", "Fira Code", "JetBrains Mono", "Menlo", "Monaco", "Source Code Pro" }
            .Append(settings.FontFamily).Distinct()];
    }

    public IReadOnlyList<string> AvailableFonts { get; }
    public IReadOnlyList<string> AvailableThemes { get; } = ["System", "Light", "Dark"];
    public IReadOnlyList<string> AvailableEncodings { get; } = [.. DocumentEncoding.All.Select(e => e.Name)];

    public string FontFamily { get => _edited.FontFamily; set => Set(_edited with { FontFamily = value ?? _edited.FontFamily }); }
    public decimal? FontSize { get => _edited.FontSize; set => Set(_edited with { FontSize = (int)(value ?? _edited.FontSize) }); }
    public decimal? TabSize { get => _edited.TabSize; set => Set(_edited with { TabSize = (int)(value ?? _edited.TabSize) }); }
    public bool InsertSpaces { get => _edited.InsertSpaces; set => Set(_edited with { InsertSpaces = value }); }
    public bool ShowLineNumbers { get => _edited.ShowLineNumbers; set => Set(_edited with { ShowLineNumbers = value }); }
    public bool ShowWhitespace { get => _edited.ShowWhitespace; set => Set(_edited with { ShowWhitespace = value }); }
    public string Theme { get => _edited.Theme; set => Set(_edited with { Theme = value ?? _edited.Theme }); }
    public string DefaultEncoding { get => _edited.DefaultEncoding; set => Set(_edited with { DefaultEncoding = value ?? _edited.DefaultEncoding }); }
    public bool AutoSave { get => _edited.AutoSave; set => Set(_edited with { AutoSave = value }); }
    public decimal? AutoSaveMinutes { get => _edited.AutoSaveMinutes; set => Set(_edited with { AutoSaveMinutes = (int)(value ?? _edited.AutoSaveMinutes) }); }
    public decimal? WindowCacheSize { get => _edited.WindowCacheSize; set => Set(_edited with { WindowCacheSize = (int)(value ?? _edited.WindowCacheSize) }); }
    public decimal? WindowSizeMegabytes { get => _edited.WindowSizeMegabytes; set => Set(_edited with { WindowSizeMegabytes = (int)(value ?? _edited.WindowSizeMegabytes) }); }

    public void Apply() => _apply(_edited);
    public void Reset() => Set(new AppSettings());

    private void Set(AppSettings edited)
    {
        if (_edited == edited)
            return;
        _edited = edited;
        this.RaisePropertyChanged(string.Empty); // every property reads from the record
    }
}
