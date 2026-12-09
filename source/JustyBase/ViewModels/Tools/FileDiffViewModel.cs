using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiffPlex;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;
using System.Collections.ObjectModel;

namespace JustyBase.ViewModels;

/// <summary>One word-level piece of a diff line (DiffPlex sub-piece).</summary>
public sealed record DiffSegment(string Text, string Type);

/// <summary>Changed word range within one diff line; offsets are character offsets in the line.</summary>
public sealed record DiffWordRange(int Offset, int Length, bool IsInserted);

public partial class DiffLineViewModel : ObservableObject
{
    public string Text { get; set; } = string.Empty;
    public string Type { get; set; } = "Unchanged";

    /// <summary>Word-level pieces for modified lines; a single unchanged segment otherwise.</summary>
    public IReadOnlyList<DiffSegment> Segments { get; set; } = [];

    public IBrush Background => Type switch
    {
        "Deleted" => new SolidColorBrush(Color.Parse("#40FF0000")),
        "Inserted" => new SolidColorBrush(Color.Parse("#4000FF00")),
        "Modified" => new SolidColorBrush(Color.Parse("#40FFFF00")),
        "Imaginary" => new SolidColorBrush(Color.Parse("#20000000")),
        _ => Brushes.Transparent
    };
}

public partial class FileDiffViewModel : ObservableObject
{
    [ObservableProperty]
    public partial string OldText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FilePath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ObservableCollection<DiffLineViewModel> OldLines { get; set; } = [];

    [ObservableProperty]
    public partial ObservableCollection<DiffLineViewModel> NewLines { get; set; } = [];

    public Action? ReloadAction { get; set; }
    public Action? KeepCurrentAction { get; set; }
    public Action? CloseAction { get; set; }

    public FileDiffViewModel()
    {
        BuildDiff();
    }

    public void SetTexts(string oldText, string newText)
    {
        OldText = oldText;
        NewText = newText;
    }

    partial void OnOldTextChanged(string value)
    {
        BuildDiff();
    }

    partial void OnNewTextChanged(string value)
    {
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
    private void Reload()
    {
        ReloadAction?.Invoke();
        CloseAction?.Invoke();
    }

    [RelayCommand]
    private void KeepCurrent()
    {
        KeepCurrentAction?.Invoke();
        CloseAction?.Invoke();
    }

    [RelayCommand]
    private void Dismiss()
    {
        CloseAction?.Invoke();
    }
}

/// <summary>
/// Builds aligned side-by-side diff lines with word-level segments for modified
/// lines (DiffPlex sub-pieces), shared by the diff window and document diffs.
/// </summary>
public static class DiffLineBuilder
{
    public static (List<DiffLineViewModel> OldLines, List<DiffLineViewModel> NewLines) Build(
        string oldText, string newText)
    {
        (List<DiffLineViewModel> oldLines, List<DiffLineViewModel> newLines, _, _) = BuildAll(oldText, newText);
        return (oldLines, newLines);
    }

    /// <summary>Changed word ranges per line (aligned with the side-by-side model), for editor rendering.</summary>
    public static (List<IReadOnlyList<DiffWordRange>> OldRanges, List<IReadOnlyList<DiffWordRange>> NewRanges) BuildWordRanges(
        string oldText, string newText)
    {
        (_, _, List<IReadOnlyList<DiffWordRange>> oldRanges, List<IReadOnlyList<DiffWordRange>> newRanges) =
            BuildAll(oldText, newText);
        return (oldRanges, newRanges);
    }

    /// <summary>Single-pass diff producing aligned lines and per-line changed word ranges.</summary>
    public static (List<DiffLineViewModel> OldLines, List<DiffLineViewModel> NewLines,
        List<IReadOnlyList<DiffWordRange>> OldRanges, List<IReadOnlyList<DiffWordRange>> NewRanges) BuildAll(
        string oldText, string newText)
    {
        var diffBuilder = new SideBySideDiffBuilder(new Differ());
        var diff = diffBuilder.BuildDiffModel(oldText ?? string.Empty, newText ?? string.Empty);

        var oldLines = new List<DiffLineViewModel>(diff.OldText.Lines.Count);
        foreach (var line in diff.OldText.Lines)
        {
            oldLines.Add(ToLine(line));
        }

        var newLines = new List<DiffLineViewModel>(diff.NewText.Lines.Count);
        foreach (var line in diff.NewText.Lines)
        {
            newLines.Add(ToLine(line));
        }

        return (oldLines, newLines, CollectRanges(diff.OldText.Lines), CollectRanges(diff.NewText.Lines));
    }

    private static List<IReadOnlyList<DiffWordRange>> CollectRanges(IReadOnlyList<DiffPiece> lines)
    {
        var result = new List<IReadOnlyList<DiffWordRange>>(lines.Count);
        foreach (var line in lines)
        {
            var ranges = new List<DiffWordRange>();
            if (line.Type == DiffPlex.DiffBuilder.Model.ChangeType.Modified && line.SubPieces is { Count: > 0 })
            {
                int offset = 0;
                foreach (var piece in line.SubPieces)
                {
                    string text = piece.Text ?? string.Empty;
                    if (piece.Type == DiffPlex.DiffBuilder.Model.ChangeType.Deleted)
                    {
                        ranges.Add(new DiffWordRange(offset, text.Length, IsInserted: false));
                    }
                    else if (piece.Type == DiffPlex.DiffBuilder.Model.ChangeType.Inserted)
                    {
                        ranges.Add(new DiffWordRange(offset, text.Length, IsInserted: true));
                    }

                    offset += text.Length;
                }
            }

            result.Add(ranges);
        }

        return result;
    }

    private static DiffLineViewModel ToLine(DiffPiece line)
    {
        string type = line.Type.ToString();
        IReadOnlyList<DiffSegment> segments;
        if (line.SubPieces is { Count: > 0 })
        {
            segments = line.SubPieces
                .Select(static piece => new DiffSegment(piece.Text ?? string.Empty, piece.Type.ToString()))
                .ToList();
        }
        else
        {
            segments = [new DiffSegment(line.Text ?? string.Empty, type)];
        }

        return new DiffLineViewModel
        {
            Text = line.Text ?? string.Empty,
            Type = type,
            Segments = segments,
        };
    }
}
