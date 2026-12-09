using Avalonia.Controls;
using System.Windows.Input;

namespace JustyBase.Services.Schema;

/// <summary>Builds context-menu items outside ViewModels (keeps VM sources UI-type free).</summary>
public static class SchemaMenuItemFactory
{
    public static MenuItem Create(string header, ICommand? command, object? parameter = null) =>
        new() { Header = header, Command = command, CommandParameter = parameter };
}
