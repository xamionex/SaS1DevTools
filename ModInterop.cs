using System;
using System.Reflection;

namespace SaS1DevTools;

/// <summary>
///     Optional checks against other mods that are not compile-time dependencies.
///     All lookups are by name and fail closed to the vanilla behavior.
/// </summary>
internal static class ModInterop
{
    private static PropertyInfo _explorerActive;
    private static bool _resolved;

    /// <summary>
    ///     True while SaS1Explorer is open. Dev Tools reads its own hotkeys directly,
    ///     so it has to stop when the explorer owns input.
    /// </summary>
    internal static bool IsExplorerActive()
    {
        if (!_resolved)
        {
            _resolved = true;
            var type = Type.GetType("SaS1Explorer.UI.UIManager, amione.SaS1Explorer");
            _explorerActive = type?.GetProperty("ExplorerActive", BindingFlags.Public | BindingFlags.Static);
        }

        return _explorerActive != null && _explorerActive.GetValue(null) is true;
    }
}
