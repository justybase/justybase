namespace JustyBase.Views.Tools;

/// <summary>
/// Message bubble that exposes the role as a style class so its palette can
/// come from the active light/dark resource dictionary.
/// </summary>
public sealed partial class AiChatMessageBubble : Border
{
    [GeneratedStyledProperty]
    public partial string? Role { get; set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == RoleProperty)
        {
            var isUser = string.Equals(change.GetNewValue<string?>(), "user", StringComparison.OrdinalIgnoreCase);
            Classes.Set("ai-user", isUser);
            Classes.Set("ai-assistant", !isUser);
        }
    }
}
