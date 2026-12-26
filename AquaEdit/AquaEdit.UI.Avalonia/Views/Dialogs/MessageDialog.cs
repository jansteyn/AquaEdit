using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AquaEdit.UI.Avalonia.Views.Dialogs;

/// <summary>A message with buttons. Returns the index of the button, or null if the window was closed.</summary>
public sealed class MessageDialog : Window
{
    public MessageDialog(string title, string message, params string[] buttons)
    {
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (var i = 0; i < buttons.Length; i++)
        {
            var index = i;
            var button = new Button { Content = buttons[i], MinWidth = 80, IsDefault = i == 0, IsCancel = i == buttons.Length - 1 };
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            if (i == 0)
                button.Classes.Add("accent");
            button.Click += (_, _) => Close((int?)index);
            row.Children.Add(button);
        }

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 20,
            Children = { new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, row },
        };
    }
}
