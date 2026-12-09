using JustyBase.Services.Actions;

namespace JustyBase.Tests;

/// <summary>
/// The shell handles a few gestures before any registered key binding runs (window tunnel
/// handlers and the side-panel toggle), so an action that defaults to one of them would be
/// silently unreachable. This guards the action catalog against that regression.
/// </summary>
public sealed class ActionGestureTests
{
    [Fact]
    public void Actions_do_not_bind_gestures_owned_by_the_shell()
    {
        var registry = new ActionRegistry();
        SqlDocumentActions.Register(registry);
        WorkspaceActions.Register(registry);

        foreach (IdeAction action in registry.All)
        {
            Assert.False(
                KeymapService.IsReservedGesture(action.Shortcut),
                $"Action '{action.Id}' binds {action.Shortcut}, which the shell consumes before key bindings run.");
        }
    }
}
