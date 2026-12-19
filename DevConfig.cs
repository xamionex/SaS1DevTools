using System;
using BepInEx.Configuration;

namespace SaS1DevTools;

/// <summary>
///     One row in the Dev Tools menu. A row is either a config entry or an action that runs when accepted.
///     Actions are used for reset buttons.
/// </summary>
internal sealed class DevConfig(
    ConfigEntryBase entry,
    string modName,
    string category,
    string displayName,
    int order,
    string[] acceptableValues = null,
    Keybind keybind = null,
    bool showAsPercent = false,
    Action action = null,
    double step = 0.0,
    Func<int?> liveGet = null,
    Action<int> liveSet = null)
{
    public ConfigEntryBase GlobalEntry { get; } = entry;
    public string ModName { get; private set; } = modName;
    public string Category { get; private set; } = string.IsNullOrEmpty(category) ? modName : category;
    public string DisplayName { get; private set; } = displayName;
    public int Order { get; private set; } = order;
    public bool IsPercent { get; private set; } = showAsPercent;
    public double Step { get; private set; } = step;
    public string[] AcceptableValues { get; private set; } = acceptableValues;
    public Keybind Keybind { get; } = keybind;
    public Action Action { get; } = action;

    public bool IsKeybind => Keybind != null;
    public bool IsAction => Action != null;

    /// <summary>A number read from and written to the running game instead of the config.</summary>
    public bool IsLive => LiveGet != null;

    public Func<int?> LiveGet { get; } = liveGet;
    public Action<int> LiveSet { get; } = liveSet;

    /// <summary>
    ///     Dev Tools creates a separate config entry per player, so a row always maps to one entry.
    ///     The method exists so the menu code can share its value handling with Mod Options.
    /// </summary>
    public ConfigEntryBase GetEntryForPlayer(int playerId)
    {
        return GlobalEntry;
    }
}