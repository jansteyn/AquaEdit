using System.Reflection;

namespace AquaEdit.UI.Avalonia.ViewModels;

public sealed class AboutViewModel : ViewModelBase
{
    public string Version { get; } = $"Version {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}";
    public string Copyright { get; } = $"© {DateTime.Now.Year} AquaEdit Contributors";
    public Uri GitHubUrl { get; } = new("https://github.com/jansteyn/AquaEdit");
    public Uri LicenseUrl { get; } = new("https://github.com/jansteyn/AquaEdit/blob/main/LICENSE");
}
