using BepInEx.Configuration;
using MapEdit;
using ProjectTower.character;
using ProjectTower.gamestate;

namespace SaS1DevTools;

/// <summary>
///     Global settings that do not belong to a single player slot.
///     Covers the camera, the HUD and the per-entity visibility filters.
///     Runtime camera state (offset and active flag) is kept in plain fields so it resets
///     every session, while the user's speed and zoom live in config entries.
/// </summary>
internal sealed class GlobalSettings
{
    // Fixed pad codes used by the default keybinds, matching Keybind.PadXxx.
    private const int PadRs = Keybind.PadRs;
    private const int PadLs = Keybind.PadLs;
    private const int PadB = Keybind.PadB;
    private const int PadDLeft = Keybind.PadDLeft;
    private const int PadDRight = Keybind.PadDRight;

    public readonly ConfigEntry<bool> MonsterInfo;
    public readonly ConfigEntry<bool> ShowFps;
    public readonly ConfigEntry<bool> ShowHud;
    public readonly ConfigEntry<bool> ShowPlayers;
    public readonly ConfigEntry<bool> ShowNpcs;
    public readonly ConfigEntry<bool> ShowMonsters;
    public readonly ConfigEntry<bool> ShowBosses;
    public readonly ConfigEntry<bool> ShowPickups;
    public readonly ConfigEntry<bool> ShowSmashables;
    public readonly ConfigEntry<bool> ShowMapEntities;
    public readonly ConfigEntry<bool> ShowDebugHud;

    public readonly ConfigEntry<bool> BlockInputInFreecam;
    public readonly ConfigEntry<float> CamSpeed;
    public readonly ConfigEntry<float> CamZoom;
    public readonly ConfigEntry<float> CamZoomNonFreecam;

    public readonly Keybind ToggleDevMenu;
    public readonly Keybind FreecamBind;
    public readonly Keybind ToggleHudBind;
    public readonly Keybind ZoomOutBind;
    public readonly Keybind ZoomInBind;

    /// <summary>True while the free camera owns the scroll position.</summary>
    public bool FreeCamActive;

    /// <summary>Free camera center in world space.</summary>
    public float CamOffsetX;

    public float CamOffsetY;

    public GlobalSettings(ConfigFile config)
    {
        const string visibility = "Visibility";
        const string camera = "Camera";
        const string keybinds = "Keybinds";

        ShowHud = config.Bind(visibility, "ShowHUD", true, "Show the in-game HUD.");
        ShowFps = config.Bind(visibility, "ShowFPS", false, "Show the FPS counter.");
        MonsterInfo = config.Bind(visibility, "MonsterInfo", false,
            "Show monster and player health bars.");
        ShowPlayers = config.Bind(visibility, "ShowPlayers", true,
            "Draw player characters.");
        ShowNpcs = config.Bind(visibility, "ShowNPCs", true,
            "Draw friendly NPC characters.");
        ShowMonsters = config.Bind(visibility, "ShowMonsters", true,
            "Draw monsters and other characters that are not players, NPCs or bosses, including chests and traps.");
        ShowBosses = config.Bind(visibility, "ShowBosses", true,
            "Draw bosses and their attached parts.");
        ShowPickups = config.Bind(visibility, "ShowPickups", true,
            "Draw dropped loot and item pickups in the world.");
        ShowSmashables = config.Bind(visibility, "ShowSmashables", true,
            "Draw smashable objects such as crates and barrels.");
        ShowMapEntities = config.Bind(visibility, "ShowMapEntities", true,
            "Draw map entities such as moving platforms and rotating wood.");
        ShowDebugHud = config.Bind(visibility, "ShowDebugHUD", false,
            "Draw the Dev Tools camera status and visibility legend over the game.");

        BlockInputInFreecam = config.Bind(camera, "BlockInputInFreecam", true,
            "While freecam is active, stop the player character from moving or using actions.");
        CamSpeed = config.Bind(camera, "CameraSpeed", 10f,
            new ConfigDescription("Free camera pan speed in world units per frame at 60 Hz.",
                new AcceptableValueRange<float>(1f, 200f)));
        CamZoom = config.Bind(camera, "CameraZoom", 10f,
            new ConfigDescription(
                "Free camera distance. Smaller values zoom in, larger values zoom out. 10 matches the default view.",
                new AcceptableValueRange<float>(0.5f, 200f)));
        CamZoomNonFreecam = config.Bind(camera, "CameraZoomNonFreecam", 1f,
            new ConfigDescription(
                "Camera zoom multiplier outside freecam. 100 percent matches the default view.",
                new AcceptableValueRange<float>(0.25f, 8f)));

        ToggleDevMenu = new Keybind(config.Bind(keybinds, "ToggleDevMenu", "None|F9|0|0|1",
            "Open the Dev Tools menu from the main menu or the pause menu."));
        FreecamBind = new Keybind(config.Bind(keybinds, "ToggleFreecam",
            "None|F5|" + PadRs + "|" + PadLs + "|1",
            "Toggle freecam. Default keyboard F5, gamepad RS+LS."));
        ToggleHudBind = new Keybind(config.Bind(keybinds, "ToggleHUD",
            "None|F6|" + PadLs + "|" + PadB + "|1",
            "Toggle the HUD. Default keyboard F6, gamepad LS+B."));
        ZoomOutBind = new Keybind(config.Bind(keybinds, "ZoomOut",
            "None|F7|" + PadRs + "|" + PadDLeft + "|1",
            "Zoom the camera out outside freecam. Default keyboard F7, gamepad RS+D-pad left."));
        ZoomInBind = new Keybind(config.Bind(keybinds, "ZoomIn",
            "None|F8|" + PadRs + "|" + PadDRight + "|1",
            "Zoom the camera in outside freecam. Default keyboard F8, gamepad RS+D-pad right."));
    }

    /// <summary>
    ///     Turn freecam on or off. Turning it on snaps the offset to the current view so the
    ///     camera does not jump. Turning it off lets CamMgr smooth the camera back to the player.
    /// </summary>
    public void ToggleFreeCam()
    {
        FreeCamActive = !FreeCamActive;
        if (FreeCamActive)
            SnapToCurrentView();
    }

    /// <summary>Snap the free camera to the current game camera view.</summary>
    public void SnapToCurrentView()
    {
        CamOffsetX = ScrollManager.scroll.X;
        CamOffsetY = ScrollManager.scroll.Y;
    }

    /// <summary>Snap the free camera to the main player character.</summary>
    public void ResetCamToPlayer()
    {
        var character = GameStateManager.GetMainCharacter();
        if (character == null)
        {
            SnapToCurrentView();
            return;
        }

        CamOffsetX = character.loc.X;
        CamOffsetY = character.loc.Y - 100f;
    }

    /// <summary>Persist the current camera speed and zoom.</summary>
    public void SaveDefaults()
    {
        CamSpeed.ConfigFile.Save();
        SaS1DevTools.Instance?.Log.LogInfo("Camera defaults saved.");
    }

    /// <summary>Stop freecam and forget the runtime offset.</summary>
    public void ResetCamera()
    {
        FreeCamActive = false;
        CamOffsetX = 0f;
        CamOffsetY = 0f;
    }

    /// <summary>True when the character should be drawn under the active filters.</summary>
    public bool ShouldDrawCharacter(Character c)
    {
        if (c == null || !c.exists)
            return true;

        if (c.playerIdx >= 0)
            return ShowPlayers.Value;

        if (c.npcIdx >= 0)
            return ShowNpcs.Value;

        if (c.boss || c.bossParentIdx >= 0)
            return ShowBosses.Value;

        return ShowMonsters.Value;
    }
}
