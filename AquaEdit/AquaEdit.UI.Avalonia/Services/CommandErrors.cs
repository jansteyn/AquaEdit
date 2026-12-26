using AquaEdit.UI.Avalonia.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace AquaEdit.UI.Avalonia.Services;

/// <summary>
/// Shows errors that a command did not handle, such as a clipboard held by another program.
/// ReactiveUI would otherwise end the app and lose unsaved work.
/// </summary>
public sealed class CommandErrors : IObserver<Exception>
{
    public void OnNext(Exception value) => Dispatcher.UIThread.Post(async () =>
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow window })
            await window.Main.ShowErrorAsync("Something went wrong", value.Message);
    });

    public void OnCompleted()
    {
    }

    public void OnError(Exception error) => OnNext(error);
}
