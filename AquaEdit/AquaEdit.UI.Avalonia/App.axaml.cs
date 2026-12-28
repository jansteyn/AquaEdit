using AquaEdit.UI.Avalonia.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace AquaEdit.UI.Avalonia;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;

            // A file that is locked or gone must not end the app and lose work in other tabs.
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                if (e.Exception is not (IOException or UnauthorizedAccessException))
                    return;
                e.Handled = true;
                window.Main.Message = e.Exception.Message;
            };

            window.Opened += async (_, _) =>
            {
                foreach (var path in desktop.Args ?? [])
                    await window.Main.OpenFileAsync(path);
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
