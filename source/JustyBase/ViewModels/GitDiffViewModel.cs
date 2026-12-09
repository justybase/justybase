using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;

namespace JustyBase.ViewModels;

public partial class GitDiffViewModel : ObservableObject
{
    [ObservableProperty]
    public partial string Title { get; set; } = "Diff";

    [ObservableProperty]
    public partial string OldText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ObservableCollection<DiffLineViewModel> OldLines { get; set; } = [];

    [ObservableProperty]
    public partial ObservableCollection<DiffLineViewModel> NewLines { get; set; } = [];

    public Action? CloseAction { get; set; }

    public void SetContents(string title, string oldText, string newText)
    {
        Title = string.IsNullOrWhiteSpace(title) ? "Diff" : title;
        OldText = oldText ?? string.Empty;
        NewText = newText ?? string.Empty;
        BuildDiff();
    }

    private void BuildDiff()
    {
        (List<DiffLineViewModel> oldLines, List<DiffLineViewModel> newLines) =
            DiffLineBuilder.Build(OldText, NewText);

        OldLines.Clear();
        foreach (DiffLineViewModel line in oldLines)
        {
            OldLines.Add(line);
        }

        NewLines.Clear();
        foreach (DiffLineViewModel line in newLines)
        {
            NewLines.Add(line);
        }
    }

    [RelayCommand]
    private void Close() => CloseAction?.Invoke();
}
