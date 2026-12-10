using JustyBase.PluginCommon.Enums;
using System.Collections.ObjectModel;

namespace JustyBase.Common.Models;

public sealed class ConnectionItem(string name, DatabaseTypeEnum dbType)
{
    public string Name { get; set; } = name;
    public DatabaseTypeEnum DatabaseType { get; set; } = dbType;
    public required ObservableCollection<string> DatabaseList { get; set; }
    public required string DefaultDatabase { get; set; }

    /// <summary>Safety guard mode of the saved connection (drives the editor badge and title prefix).</summary>
    public ConnectionSafetyMode SafetyMode { get; set; } = ConnectionSafetyMode.Normal;

    /// <summary>Environment display tag of the saved connection.</summary>
    public ConnectionEnvironmentTag EnvironmentTag { get; set; } = ConnectionEnvironmentTag.Unspecified;
}
