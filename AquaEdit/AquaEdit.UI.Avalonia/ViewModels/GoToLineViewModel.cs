using ReactiveUI;

namespace AquaEdit.UI.Avalonia.ViewModels;

public sealed class GoToLineViewModel(long currentLine, long lineCount) : ViewModelBase
{
    private decimal? _lineNumber = currentLine;

    public decimal Maximum => lineCount;
    public string PromptText => $"Line number (1 - {lineCount:N0}):";

    public decimal? LineNumber
    {
        get => _lineNumber;
        set
        {
            this.RaiseAndSetIfChanged(ref _lineNumber, value);
            this.RaisePropertyChanged(nameof(IsValid));
        }
    }

    public bool IsValid => LineNumber is { } line && line >= 1 && line <= lineCount;
}
