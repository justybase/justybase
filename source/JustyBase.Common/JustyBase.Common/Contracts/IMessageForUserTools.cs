namespace JustyBase.Common.Contracts;

public interface IMessageForUserTools
{
    void ShowSimpleMessageBoxInstance(Exception ex);
    void ShowSimpleMessageBoxInstance(string messageForUser, string title = "Information");
    void FlashWindowExIfNeeded();
    void DispatcherActionInstance(Action actionToDispatch);
    void DispatcherActionInstance(Action actionToDispatch, object dispatcherPriority);
    void ScreenShot();
    void ShowOrShowInExplorerHelper(string path, string? argOverRide = null);
    void OpenInExplorerHelper(string path);
    Task<bool> ShowConfirmationDialogAsync(string message, string title = "Confirmation");
    Task<string?> ShowAskForFileNameDialogAsync(bool gotoLine = false, bool showInTaskbar = true, bool isRename = false);
    Task ShowAboutDialogAsync();
    Task ShowFileDiffDialogAsync(string filePath, string currentText, string newText, Action reloadAction, Action keepCurrentAction);
    Task ShowGitDiffDialogAsync(string title, string oldText, string newText);
    Task ShowGitBlameDialogAsync(string title, IReadOnlyList<GitBlameDisplayLine> lines);
}

/// <summary>One pre-formatted blame row for display (keeps Common free of Core.Git types).</summary>
public sealed record GitBlameDisplayLine(
    int LineNumber,
    string ShortHash,
    string Author,
    string RelativeDate,
    string Summary,
    string Text,
    bool IsFirstInGroup,
    bool IsUncommitted);
