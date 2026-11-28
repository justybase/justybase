using System.Runtime.CompilerServices;

namespace JustyBase.HeadlessTests;

/// <summary>
/// Opt-in test switch: set JUSTYBASE_DATAGRID_NO_REFLECTION=1 to run the headless
/// suite the way a trimmed/Native AOT publish runs ProDataGrid (reflection off).
/// </summary>
internal static class ReflectionDisabledTestSwitch
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        if (Environment.GetEnvironmentVariable("JUSTYBASE_DATAGRID_NO_REFLECTION") == "1")
        {
            AppContext.SetSwitch("ProDataGrid.IsReflectionEnabledByDefault", false);
        }
    }
}
