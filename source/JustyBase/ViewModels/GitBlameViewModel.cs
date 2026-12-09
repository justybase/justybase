using CommunityToolkit.Mvvm.ComponentModel;
using JustyBase.Common.Contracts;

namespace JustyBase.ViewModels;

/// <summary>Read-only blame presentation: pre-formatted per-line attribution rows.</summary>
public sealed partial class GitBlameViewModel : ObservableObject
{
    public GitBlameViewModel(string title, IReadOnlyList<GitBlameDisplayLine> lines)
    {
        Title = string.IsNullOrWhiteSpace(title) ? "Blame" : title;
        Lines = lines ?? [];
    }

    public string Title { get; }

    public IReadOnlyList<GitBlameDisplayLine> Lines { get; }
}
