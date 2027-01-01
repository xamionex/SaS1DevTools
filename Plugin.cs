using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Timers;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.NET.Common;
using ProjectTower.gamestate;

namespace SaS1DevTools;

[BepInPlugin(PluginInfo.PluginGuid, PluginInfo.PluginName, PluginInfo.PluginVersion)]
[BepInDependency("LeonUzumakiX.SaSTogether", BepInDependency.DependencyFlags.SoftDependency)]
public class SaS1DevTools : BasePlugin
{
    internal static SaS1DevTools Instance;

    internal static readonly List<DevConfig> RegisteredConfigs = [];

    internal static ConfigEntry<bool> WrapDown;
    internal static ConfigEntry<bool> WrapUp;
    internal static ConfigEntry<bool> RememberLastPosition;
    internal static ConfigEntry<float> MenuWidth;
    internal static ConfigEntry<float> MenuHeight;
    internal static ConfigEntry<string> SwitchModKey;
    internal static Keybind SwitchModKeyBind;

    private FileSystemWatcher _configWatcher;
    private Timer _debounceTimer;

    internal PlayerCheats Player1 { get; private set; }
    internal PlayerCheats Player2 { get; private set; }
    internal GlobalSettings Global { get; private set; }

    internal PlayerCheats GetCheats(int playerId)
    {
        return PlayerSlot(playerId) == 1 ? Player1 : Player2;
    }

    /// <summary>
    ///     Maps a raw Player.ID to the Player 1 or Player 2 tab. Player 1 is the main player and
    ///     Player 2 is the co-op player, regardless of which object index the game assigned.
    /// </summary>
    internal static int PlayerSlot(int playerId)
    {
        if (playerId == GameStateManager.mainPlayerIdx)
            return 1;
        if (playerId == GameStateManager.coopPlayerIdx)
            return 2;
        return playerId == 1 ? 2 : 1;
    }

    public override void Load()
    {
        Instance = this;
        RegisteredConfigs.Clear();

        // Continuous camera input writes the speed and zoom entries every frame. BepInEx
        // saves on every config set by default, which would rewrite the file and trigger the
        // watcher continuously. The menu saves explicitly after each edit, keybinds save
        // themselves, and the camera uses its own Save Camera Defaults action.
        Config.SaveOnConfigSet = false;

        WrapDown = Config.Bind("Navigation", "WrapDown", true,
            "When on, pressing down on the last option wraps around to the top of the menu.");
        WrapUp = Config.Bind("Navigation", "WrapUp", true,
            "When on, pressing up on the first option wraps around to the bottom of the menu.");
        RememberLastPosition = Config.Bind("Navigation", "RememberLastPosition", true,
            "When on, reopening the menu restores the last tab and row.");
        SwitchModKey = Config.Bind("Navigation", "SwitchModKey", "None|None|0|0|1",
            "Optional key or button combo that switches to the next tab while the menu is open.");
        MenuWidth = Config.Bind("Appearance", "MenuWidth", 1.0f,
            new ConfigDescription("Width of the full screen Dev Tools menu. The in game menu uses the pause panel size.",
                new AcceptableValueRange<float>(0.5f, 2f)));
        MenuHeight = Config.Bind("Appearance", "MenuHeight", 1.0f,
            new ConfigDescription("Height of the full screen Dev Tools menu. The in game menu uses the pause panel size.",
                new AcceptableValueRange<float>(0.5f, 1.6f)));

        Player1 = new PlayerCheats(Config, "Player 1", 1);
        Player2 = new PlayerCheats(Config, "Player 2", 1);
        Global = new GlobalSettings(Config);
        RemoveOldKeybinds();

        try
        {
            Config.Save();
        }
        catch (Exception ex)
        {
            Log.LogWarning("Initial configuration save failed: " + ex.Message);
        }

        RegisterConfig(WrapDown, "Dev Tools", "Navigation", "Wrap Around When Going Down", 1);
        RegisterConfig(WrapUp, "Dev Tools", "Navigation", "Wrap Around When Going Up", 2);
        RegisterConfig(RememberLastPosition, "Dev Tools", "Navigation", "Remember Last Position", 3);
        RegisterKeybind(SwitchModKey, "Dev Tools", "Navigation", "Switch Tab", 4);
        SwitchModKeyBind = RegisteredConfigs[RegisteredConfigs.Count - 1].Keybind;
        RegisterConfig(MenuWidth, "Dev Tools", "Appearance", "Menu Width", 1);
        RegisterConfig(MenuHeight, "Dev Tools", "Appearance", "Menu Height", 2);

        RegisterPlayerEntries("Player 1", Player1, 1);
        RegisterPlayerEntries("Player 2", Player2, 2);
        HookMatchmakingGuard(Config);

        RegisterConfig(Global.ShowHud, "Global", "Visibility", "Show HUD", 1);
        RegisterConfig(Global.ShowFps, "Global", "Visibility", "Show FPS", 2);
        RegisterConfig(Global.MonsterInfo, "Global", "Visibility", "Monster Info", 3);
        RegisterConfig(Global.ShowPlayers, "Global", "Visibility", "Show Players", 4);
        RegisterConfig(Global.ShowNpcs, "Global", "Visibility", "Show NPCs", 5);
        RegisterConfig(Global.ShowMonsters, "Global", "Visibility", "Show Monsters", 6);
        RegisterConfig(Global.ShowBosses, "Global", "Visibility", "Show Bosses", 7);
        RegisterConfig(Global.ShowPickups, "Global", "Visibility", "Show Pickups", 8);
        RegisterConfig(Global.ShowSmashables, "Global", "Visibility", "Show Smashables", 9);
        RegisterConfig(Global.ShowMapEntities, "Global", "Visibility", "Show Map Entities", 10);
        RegisterConfig(Global.ShowDebugHud, "Global", "Visibility", "Show Debug HUD", 11);

        RegisterConfig(Global.BlockInputInFreecam, "Global", "Camera", "Block Input In Freecam", 21);
        RegisterConfig(Global.CamSpeed, "Global", "Camera", "Camera Speed", 22, null, false, 1.0);
        RegisterConfig(Global.CamZoom, "Global", "Camera", "Freecam Zoom", 23, null, false, 0.5);
        RegisterConfig(Global.CamZoomNonFreecam, "Global", "Camera", "Camera Zoom (Non-Freecam)", 24,
            null, true, 0.05);

        RegisterKeybind(Global.ToggleDevMenu.Config, "Global", "Keybinds", "Toggle Dev Menu", 41);
        RegisterKeybind(Global.FreecamBind.Config, "Global", "Keybinds", "Toggle Freecam", 42);
        RegisterKeybind(Global.ToggleHudBind.Config, "Global", "Keybinds", "Toggle HUD", 43);
        RegisterKeybind(Global.ZoomOutBind.Config, "Global", "Keybinds", "Zoom Out (Non-Freecam)", 44);
        RegisterKeybind(Global.ZoomInBind.Config, "Global", "Keybinds", "Zoom In (Non-Freecam)", 45);

        RegisterAction("Global", "Camera", "Toggle Freecam", 25,
            delegate { Global.ToggleFreeCam(); });
        RegisterAction("Global", "Camera", "Reset Camera To Player", 26,
            delegate { Global.ResetCamToPlayer(); });
        RegisterAction("Global", "Camera", "Save Camera Defaults", 27,
            delegate { Global.SaveDefaults(); });

        RegisterAction("Player 1", "Actions", "Reset All Player 1", 1, delegate { ResetAll("Player 1"); });
        RegisterAction("Player 2", "Actions", "Reset All Player 2", 1, delegate { ResetAll("Player 2"); });
        RegisterAction("Global", "Actions", "Reset All Global", 61, delegate { ResetAll("Global"); });

        StartConfigWatcher();

        HarmonyInstance.PatchAll();
        Log.LogInfo(PluginInfo.PluginName + " v" + PluginInfo.PluginVersion + " loaded.");
    }

    public override bool Unload()
    {
        if (_configWatcher != null)
        {
            _configWatcher.Dispose();
            _configWatcher = null;
        }

        if (_debounceTimer != null)
        {
            _debounceTimer.Dispose();
            _debounceTimer = null;
        }

        try
        {
            Config.Save();
        }
        catch (Exception ex)
        {
            Log.LogWarning("Configuration save on unload failed: " + ex.Message);
        }

        HarmonyInstance.UnpatchSelf();
        return true;
    }

    private static void RegisterPlayerEntries(string modName, PlayerCheats cheats, int slot)
    {
        RegisterConfig(cheats.Godmode, modName, "Cheats", "Godmode", 1);
        RegisterConfig(cheats.Invulnerable, modName, "Cheats", "Invulnerable", 2);
        RegisterConfig(cheats.InfiniteStamina, modName, "Cheats", "Infinite Stamina", 3);
        RegisterConfig(cheats.InfinitePoise, modName, "Cheats", "Infinite Poise", 4);
        RegisterConfig(cheats.Unstaggerable, modName, "Cheats", "Unstaggerable", 5);
        RegisterConfig(cheats.OneHitKill, modName, "Cheats", "One Hit Kill", 6);

        RegisterConfig(cheats.PlayJumpSound, modName, "Movement", "Play Jump Sound", 1);
        RegisterConfig(cheats.InfiniteJumps, modName, "Movement", "Infinite Jumps", 2);
        RegisterConfig(cheats.IncreaseJumps, modName, "Movement", "Increase Jumps", 3);
        RegisterConfig(cheats.ExtraJumps, modName, "Movement", "Extra Jumps", 4);
        RegisterConfig(cheats.NoFallDamage, modName, "Movement", "No Fall Damage", 5);
        RegisterConfig(cheats.NoClip, modName, "Movement", "NoClip", 6);
        RegisterConfig(cheats.NoClipSpeed, modName, "Movement", "NoClip Speed", 7);
        RegisterConfig(cheats.MovementSpeedMult, modName, "Movement", "Movement Speed", 8, null, true);

        RegisterAction(modName, "Stats", "Refill Health, Focus and Stamina", 1, delegate { StatPatches.Refill(slot); });
        RegisterLive(modName, "Stats", "Salt", 2, () => StatPatches.GetSalt(slot), v => StatPatches.SetSalt(slot, v));
        RegisterLive(modName, "Stats", "Gold", 3, () => StatPatches.GetGold(slot), v => StatPatches.SetGold(slot, v));
        for (var i = 0; i < cheats.StatBonus.Length; i++)
            RegisterConfig(cheats.StatBonus[i], modName, "Stats", PlayerCheats.StatNames[i] + " Bonus", 4 + i);
    }

    /// <summary>
    ///     Every per-player Dev Tools entry is a gameplay cheat for matchmaking purposes. The
    ///     values are already bound; this subscribes to later changes and reports any value that
    ///     is already non-default at startup.
    /// </summary>
    private static void HookMatchmakingGuard(ConfigFile configFile)
    {
        var settings = new Dictionary<ConfigEntryBase, string>();
        foreach (DevConfig row in RegisteredConfigs)
        {
            if (row.GlobalEntry == null || row.IsAction)
                continue;
            if (row.ModName != "Player 1" && row.ModName != "Player 2")
                continue;

            settings[row.GlobalEntry] = "DevTools " + row.ModName + " " + row.DisplayName;
        }

        SaSTogetherBridge.Hook(configFile, PluginInfo.PluginGuid, settings);
    }

    public static void RegisterConfig(ConfigEntryBase entry, string modName, string category, string displayName,
        int order, string[] acceptableValues = null, bool showAsPercent = false, double step = 0.0)
    {
        if (entry == null || string.IsNullOrEmpty(modName) || string.IsNullOrEmpty(displayName))
            return;

        RegisteredConfigs.Add(new DevConfig(entry, modName, category, displayName, order, acceptableValues,
            null, showAsPercent, null, step));
    }

    public static void RegisterKeybind(ConfigEntry<string> entry, string modName, string category,
        string displayName, int order)
    {
        if (entry == null || string.IsNullOrEmpty(modName) || string.IsNullOrEmpty(displayName))
            return;

        RegisteredConfigs.Add(new DevConfig(entry, modName, category, displayName, order, null,
            new Keybind(entry)));
    }

    private static void RegisterLive(string modName, string category, string displayName, int order,
        Func<int?> get, Action<int> set)
    {
        RegisteredConfigs.Add(new DevConfig(null, modName, category, displayName, order, step: 100.0,
            liveGet: get, liveSet: set));
    }

    private static void RegisterAction(string modName, string category, string displayName, int order,
        Action action)
    {
        RegisteredConfigs.Add(new DevConfig(null, modName, category, displayName, order, null, null, false,
            action));
    }

    private static void ResetAll(string modName)
    {
        foreach (var config in RegisteredConfigs.Where(config => config.ModName == modName && !config.IsAction))
        {
            if (config.IsKeybind)
            {
                config.Keybind.ResetToDefault();
                continue;
            }

            if (config.GlobalEntry == null)
                continue;

            try
            {
                config.GlobalEntry.BoxedValue = config.GlobalEntry.DefaultValue;
            }
            catch (Exception ex)
            {
                Instance?.Log.LogWarning("Reset failed for " + config.DisplayName + ": " + ex.Message);
            }
        }

        if (modName == "Global")
            Instance?.Global?.ResetCamera();

        Instance?.Config?.Save();
    }

    /// <summary>
    ///     Drop the visibility keybinds older versions wrote. The file keeps unknown entries, and
    ///     binding one first is the only way to remove it.
    /// </summary>
    private void RemoveOldKeybinds()
    {
        foreach (var name in new[]
                 {
                     "TogglePlayers", "ToggleNPCs", "ToggleMonsters", "ToggleBosses", "TogglePickups",
                     "ToggleSmashables", "ToggleMapEntities"
                 })
        {
            var definition = new ConfigDefinition("Keybinds", name);
            Config.Bind(definition, "");
            Config.Remove(definition);
        }
    }

    private void StartConfigWatcher()
    {
        var configDirectory = Path.GetDirectoryName(Config.ConfigFilePath);
        var configFileName = Path.GetFileName(Config.ConfigFilePath);
        if (string.IsNullOrEmpty(configDirectory) || string.IsNullOrEmpty(configFileName))
            return;

        _configWatcher = new FileSystemWatcher(configDirectory, configFileName);
        _configWatcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size;
        _configWatcher.EnableRaisingEvents = true;
        _configWatcher.Changed += OnConfigFileChanged;

        _debounceTimer = new Timer(1000.0);
        _debounceTimer.AutoReset = false;
        _debounceTimer.Elapsed += OnConfigReload;
    }

    private void OnConfigFileChanged(object sender, FileSystemEventArgs e)
    {
        if (_debounceTimer == null)
            return;

        _debounceTimer.Stop();
        _debounceTimer.Start();
    }

    private void OnConfigReload(object sender, ElapsedEventArgs e)
    {
        try
        {
            Config.Reload();
            Log.LogInfo("Configuration reloaded.");
        }
        catch (Exception ex)
        {
            Log.LogError("Configuration reload failed: " + ex);
        }
    }
}