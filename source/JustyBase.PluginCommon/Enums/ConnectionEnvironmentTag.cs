namespace JustyBase.PluginCommon.Enums;

/// <summary>
/// Optional display tag describing which environment a saved connection points
/// at. Purely informational (status chip and document tab title); the actual
/// guard behavior comes from <see cref="ConnectionSafetyMode"/>.
/// </summary>
public enum ConnectionEnvironmentTag
{
    Unspecified,
    Dev,
    Test,
    Prod
}
