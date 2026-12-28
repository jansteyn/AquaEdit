using AquaEdit.UI.Avalonia.Controls;
using AquaEdit.UI.Avalonia.ViewModels;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace AquaEdit.UI.Avalonia.Views;

/// <summary>The text view with its scroll bars.</summary>
public partial class EditorView : UserControl
{
    private bool _isUpdating;

    public EditorView()
    {
        InitializeComponent();
        TextView.ScrollChanged += (_, _) => UpdateScrollBars();
        VerticalBar.ValueChanged += OnBarMoved;
        HorizontalBar.ValueChanged += OnBarMoved;
        TextView.ClipboardRequested += OnClipboardRequested;
    }

    public void FocusText() => TextView.Focus();

    private void OnBarMoved(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_isUpdating)
            TextView.ScrollTo((long)Math.Round(VerticalBar.Value), HorizontalBar.Value);
    }

    private void UpdateScrollBars()
    {
        _isUpdating = true;
        try
        {
            VerticalBar.Maximum = TextView.MaxTopLine;
            VerticalBar.ViewportSize = TextView.VisibleLineCount;
            VerticalBar.LargeChange = Math.Max(1, TextView.VisibleLineCount - 1);
            VerticalBar.SmallChange = 1;
            VerticalBar.Value = TextView.Editor?.TopLine ?? 0;

            HorizontalBar.Maximum = TextView.MaxHorizontalOffset;
            HorizontalBar.ViewportSize = TextView.TextAreaWidth;
            HorizontalBar.LargeChange = Math.Max(1, TextView.TextAreaWidth * 0.8);
            HorizontalBar.SmallChange = 20;
            HorizontalBar.Value = TextView.Editor?.HorizontalOffset ?? 0;
        }
        finally
        {
            _isUpdating = false;
        }
    }

    private void OnClipboardRequested(object? sender, TextView.ClipboardAction action)
    {
        if (DataContext is not MainViewModel main)
            return;
        System.Windows.Input.ICommand command = action switch
        {
            TextView.ClipboardAction.Cut => main.CutCommand,
            TextView.ClipboardAction.Copy => main.CopyCommand,
            _ => main.PasteCommand,
        };
        if (command.CanExecute(null))
            command.Execute(null);
    }
}
