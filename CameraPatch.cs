using System;
using System.Text;
using HarmonyLib;
using MapEdit;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using ProjectTower;
using ProjectTower.character;
using ProjectTower.config;
using ProjectTower.director;
using ProjectTower.game;
using ProjectTower.gamestate;
using ProjectTower.hud;
using ProjectTower.map;
using ProjectTower.player;

namespace SaS1DevTools;

/// <summary>
///     Free camera, camera zoom and camera input.
///     CamMgr still owns the normal follow camera. The free camera is applied as a postfix so
///     the game's own camera state is not destroyed and closing freecam smoothly returns to
///     the player. Non-freecam zoom is applied only around the world draw so the gameplay
///     camera never converges to a zoomed value.
/// </summary>
[HarmonyPatch]
internal static class CameraPatch
{
    // Edge-detected keybinds. Keyboard and gamepad are tracked separately so a controller
    // press and a keyboard press both fire exactly once.
    internal const int BindFreecam = 0;
    internal const int BindToggleHud = 1;
    internal const int BindTogglePlayers = 2;
    internal const int BindToggleNpcs = 3;
    internal const int BindToggleMonsters = 4;
    internal const int BindToggleBosses = 5;
    internal const int BindTogglePickups = 6;
    internal const int BindToggleSmashables = 7;
    internal const int BindToggleMapEntities = 8;
    private const int BindCount = 16;

    // SaS2 uses the same continuous step for the outside-freecam zoom binds.
    private const float ZoomStep = 0.015f;
    private const int SpeedThrottleMs = 100;
    private const int ZoomThrottleMs = 50;

    private static readonly bool[] KbHeld = new bool[BindCount];
    private static readonly bool[,] PadHeld = new bool[BindCount, 4];

    private static GamePadState _prevPad;
    private static int _lastInputFrame = -1;
    private static int _lastSpeedDownTime;
    private static int _lastSpeedUpTime;
    private static int _lastZoomOutTime;
    private static int _lastZoomInTime;

    // Saved values for the non-freecam zoom that is applied only during the world draw.
    private static bool _zoomApplied;
    private static float _savedZoom;
    private static Vector2 _savedTopLeft;
    private static Vector2 _savedBottomRight;

    private static GlobalSettings Global => SaS1DevTools.Instance?.Global;

    /// <summary>
    ///     Per-frame camera and global visibility input. Runs before Player.Update so the
    ///     camera override in CamMgr sees this frame's pan and zoom.
    /// </summary>
    internal static void UpdateInput()
    {
        try
        {
            var global = Global;
            if (global == null)
                return;

            if (ModInterop.IsExplorerActive())
            {
                ResetHeld();
                return;
            }

            // PlayerMgr.Update can run twice in one frame during the quit transition.
            // Camera pan is continuous, so only process the first call of each frame.
            if (MenuClock.Frame == _lastInputFrame)
                return;
            _lastInputFrame = MenuClock.Frame;

            if (GameStateManager.gameState != 1)
            {
                ResetHeld();
                return;
            }

            if (!GameStateManager.activeFocus)
            {
                ResetHeld();
                return;
            }

            var keyboard = GlobalInputMgr.ks;
            var pad = GetMainGamePad();
            var padIndex = GetMainGamePadIndex();

            if (IsMenuOpen())
            {
                ResetHeld();
                _prevPad = pad;
                return;
            }

            if (TogglePressed(BindFreecam, global.FreecamBind, keyboard, pad, padIndex))
                global.ToggleFreeCam();

            var visibilityChanged = false;
            if (TogglePressed(BindToggleHud, global.ToggleHudBind, keyboard, pad, padIndex))
            {
                global.ShowHud.Value = !global.ShowHud.Value;
                visibilityChanged = true;
            }

            if (TogglePressed(BindTogglePlayers, global.TogglePlayersBind, keyboard, pad, padIndex))
            {
                global.ShowPlayers.Value = !global.ShowPlayers.Value;
                visibilityChanged = true;
            }

            if (TogglePressed(BindToggleNpcs, global.ToggleNpcsBind, keyboard, pad, padIndex))
            {
                global.ShowNpcs.Value = !global.ShowNpcs.Value;
                visibilityChanged = true;
            }

            if (TogglePressed(BindToggleMonsters, global.ToggleMonstersBind, keyboard, pad, padIndex))
            {
                global.ShowMonsters.Value = !global.ShowMonsters.Value;
                visibilityChanged = true;
            }

            if (TogglePressed(BindToggleBosses, global.ToggleBossesBind, keyboard, pad, padIndex))
            {
                global.ShowBosses.Value = !global.ShowBosses.Value;
                visibilityChanged = true;
            }

            if (TogglePressed(BindTogglePickups, global.TogglePickupsBind, keyboard, pad, padIndex))
            {
                global.ShowPickups.Value = !global.ShowPickups.Value;
                visibilityChanged = true;
            }

            if (TogglePressed(BindToggleSmashables, global.ToggleSmashablesBind, keyboard, pad, padIndex))
            {
                global.ShowSmashables.Value = !global.ShowSmashables.Value;
                visibilityChanged = true;
            }

            if (TogglePressed(BindToggleMapEntities, global.ToggleMapEntitiesBind, keyboard, pad, padIndex))
            {
                global.ShowMapEntities.Value = !global.ShowMapEntities.Value;
                visibilityChanged = true;
            }

            if (visibilityChanged)
                SaS1DevTools.Instance?.Config?.Save();

            ProcessFreecamInput(global, keyboard, pad);
            ProcessNonFreecamZoomInput(global, keyboard, pad);

            _prevPad = pad;
        }
        catch (Exception ex)
        {
            SaS1DevTools.Instance?.Log.LogError("Camera input failed: " + ex);
        }
    }

    private static void ProcessFreecamInput(GlobalSettings global, KeyboardState keyboard, GamePadState pad)
    {
        if (!global.FreeCamActive)
            return;

        var tickCount = Environment.TickCount;

        // Pan with WASD. Scale the per-tick speed to the frame time but cap the multiplier
        // so a long frame cannot throw the camera across the map.
        var frameScale = Game1.frameTime * 60f;
        if (float.IsNaN(frameScale) || float.IsInfinity(frameScale))
            frameScale = 0f;
        else if (frameScale > 3f)
            frameScale = 3f;
        else if (frameScale < 0f)
            frameScale = 0f;

        var pan = global.CamSpeed.Value * frameScale;
        if (keyboard.IsKeyDown(Keys.W))
            global.CamOffsetY -= pan;
        if (keyboard.IsKeyDown(Keys.S))
            global.CamOffsetY += pan;
        if (keyboard.IsKeyDown(Keys.A))
            global.CamOffsetX -= pan;
        if (keyboard.IsKeyDown(Keys.D))
            global.CamOffsetX += pan;

        // Speed: Q slower, E faster.
        if (keyboard.IsKeyDown(Keys.Q) && tickCount - _lastSpeedDownTime >= SpeedThrottleMs)
        {
            global.CamSpeed.Value = Clamp(global.CamSpeed.Value - 1f, 1f, 200f);
            _lastSpeedDownTime = tickCount;
        }

        if (keyboard.IsKeyDown(Keys.E) && tickCount - _lastSpeedUpTime >= SpeedThrottleMs)
        {
            global.CamSpeed.Value = Clamp(global.CamSpeed.Value + 1f, 1f, 200f);
            _lastSpeedUpTime = tickCount;
        }

        // Freecam zoom: F closer, R further. Ctrl is a coarse step, Alt is a fine step.
        var ctrl = keyboard.IsKeyDown(Keys.LeftControl) || keyboard.IsKeyDown(Keys.RightControl);
        var alt = keyboard.IsKeyDown(Keys.LeftAlt) || keyboard.IsKeyDown(Keys.RightAlt);
        var zoomStep = ctrl ? 10f : alt ? 0.1f : 1f;
        var zoom = global.CamZoom.Value;
        if (keyboard.IsKeyDown(Keys.F))
            zoom -= zoomStep;
        if (keyboard.IsKeyDown(Keys.R))
            zoom += zoomStep;
        zoom = Clamp(zoom, 0.5f, 200f);
        if (Math.Abs(zoom - global.CamZoom.Value) > 0.0001f)
            global.CamZoom.Value = zoom;

        // Controller: left stick and D-pad pan, A slower, X faster, triggers zoom.
        var padPan = global.CamSpeed.Value * frameScale;
        global.CamOffsetX += pad.ThumbSticks.Left.X * padPan;
        global.CamOffsetY -= pad.ThumbSticks.Left.Y * padPan;

        if (pad.DPad.Left == ButtonState.Pressed)
            global.CamOffsetX -= padPan;
        if (pad.DPad.Right == ButtonState.Pressed)
            global.CamOffsetX += padPan;
        if (pad.DPad.Up == ButtonState.Pressed)
            global.CamOffsetY -= padPan;
        if (pad.DPad.Down == ButtonState.Pressed)
            global.CamOffsetY += padPan;

        if (pad.Buttons.A == ButtonState.Pressed && _prevPad.Buttons.A == ButtonState.Released &&
            tickCount - _lastSpeedDownTime >= SpeedThrottleMs)
        {
            global.CamSpeed.Value = Clamp(global.CamSpeed.Value - 1f, 1f, 200f);
            _lastSpeedDownTime = tickCount;
        }

        if (pad.Buttons.X == ButtonState.Pressed && _prevPad.Buttons.X == ButtonState.Released &&
            tickCount - _lastSpeedUpTime >= SpeedThrottleMs)
        {
            global.CamSpeed.Value = Clamp(global.CamSpeed.Value + 1f, 1f, 200f);
            _lastSpeedUpTime = tickCount;
        }

        var padZoom = global.CamZoom.Value;
        if (pad.Triggers.Left > 0.3f)
            padZoom -= pad.Triggers.Left * 0.3f;
        if (pad.Triggers.Right > 0.3f)
            padZoom += pad.Triggers.Right * 0.3f;
        padZoom = Clamp(padZoom, 0.5f, 200f);
        if (Math.Abs(padZoom - global.CamZoom.Value) > 0.0001f)
            global.CamZoom.Value = padZoom;
    }

    private static void ProcessNonFreecamZoomInput(GlobalSettings global, KeyboardState keyboard, GamePadState pad)
    {
        if (global.FreeCamActive)
            return;

        var tickCount = Environment.TickCount;

        if (global.ZoomOutBind != null &&
            global.ZoomOutBind.Held(keyboard, pad))
            global.CamZoomNonFreecam.Value =
                Clamp(global.CamZoomNonFreecam.Value - ZoomStep, 0.25f, 8f);

        if (global.ZoomInBind != null &&
            global.ZoomInBind.Held(keyboard, pad))
            global.CamZoomNonFreecam.Value =
                Clamp(global.CamZoomNonFreecam.Value + ZoomStep, 0.25f, 8f);

        if (pad.IsConnected && pad.Buttons.RightStick == ButtonState.Pressed)
        {
            var stickX = pad.ThumbSticks.Left.X;
            if (stickX < -0.3f && tickCount - _lastZoomOutTime >= ZoomThrottleMs)
            {
                global.CamZoomNonFreecam.Value =
                    Clamp(global.CamZoomNonFreecam.Value - 0.05f, 0.25f, 8f);
                _lastZoomOutTime = tickCount;
            }
            else if (stickX > 0.3f && tickCount - _lastZoomInTime >= ZoomThrottleMs)
            {
                global.CamZoomNonFreecam.Value =
                    Clamp(global.CamZoomNonFreecam.Value + 0.05f, 0.25f, 8f);
                _lastZoomInTime = tickCount;
            }
        }
    }

    private static bool TogglePressed(int idx, Keybind bind, KeyboardState keyboard, GamePadState pad,
        int padIndex)
    {
        if (bind == null || idx < 0 || idx >= BindCount)
            return false;

        var fired = false;

        var kb = bind.HeldKeyboard(keyboard);
        if (kb && !KbHeld[idx])
            fired = true;
        KbHeld[idx] = kb;

        if (padIndex is >= 0 and < 4)
        {
            var padHeldNow = pad.IsConnected && bind.HeldGamepad(pad);
            if (padHeldNow && !PadHeld[idx, padIndex])
                fired = true;
            PadHeld[idx, padIndex] = padHeldNow;
        }

        return fired;
    }

    private static void ResetHeld()
    {
        for (var i = 0; i < BindCount; i++)
        {
            KbHeld[i] = false;
            for (var j = 0; j < 4; j++)
                PadHeld[i, j] = false;
        }

        _prevPad = default;
    }

    internal static float Clamp(float value, float min, float max)
    {
        if (value < min)
            return min;
        return value > max ? max : value;
    }

    private static int GetMainGamePadIndex()
    {
        var index = GameStateManager.mainPlayerIdx;
        if (index < 0 || index >= PlayerMgr.player.Length)
            return -1;

        var player = PlayerMgr.player[index];
        if (player is not { active: true })
            return -1;

        var padIndex = player.gamepadIdx;
        return padIndex is >= 0 and <= 3 ? padIndex : -1;
    }

    /// <summary>
    ///     True while the main player has a menu or dialog open. Global camera and visibility
    ///     hotkeys are ignored there; the Dev Tools menu rows remain available.
    /// </summary>
    private static bool IsMenuOpen()
    {
        var index = GameStateManager.mainPlayerIdx;
        if (index < 0 || index >= PlayerMgr.player.Length)
            return false;

        var player = PlayerMgr.player[index];
        return player != null &&
               (player.playerInv?.active == true || player.dialog?.active == true ||
                player.dialog?.menuMgr?.active == true);
    }

    private static GamePadState GetMainGamePad()
    {
        var index = GetMainGamePadIndex();
        return index < 0 ? default : GamePad.GetState((PlayerIndex)index);
    }

    [HarmonyPatch(typeof(PlayerMgr), "Update")]
    [HarmonyPrefix]
    // ReSharper disable once InconsistentNaming
    private static void PlayerMgr_Update_Prefix()
    {
        UpdateInput();
    }

    /// <summary>
    ///     Blocks character input while freecam is active. The mapping states are cleared so a
    ///     key held during the transition does not leave a stale pressed edge behind.
    /// </summary>
    [HarmonyPatch(typeof(InputProfile), "Update", typeof(int))]
    [HarmonyPrefix]
    // ReSharper disable once InconsistentNaming
    private static bool InputProfile_Update_Prefix(InputProfile __instance)
    {
        try
        {
            var global = Global;
            if (global == null || !global.FreeCamActive || !global.BlockInputInFreecam.Value)
                return true;

            if (GameStateManager.gameState != 1)
                return true;

            var mappings = __instance.inputMapping;
            if (mappings == null)
                return false;

            for (var i = 0; i < mappings.Length; i++)
            {
                var mapping = mappings[i];
                if (mapping == null)
                    continue;

                mapping.prevPressed = mapping.pressed;
                mapping.pressed = false;
                mapping.pressedVal = 0f;
            }

            return false;
        }
        catch (Exception ex)
        {
            SaS1DevTools.Instance?.Log.LogError("Freecam input block failed: " + ex);
            return true;
        }
    }

    /// <summary>
    ///     Override the scroll and zoom values written by CamMgr. GameDraw copies the camera
    ///     manager fields when it sets up coop and split-screen draws, so both the globals and
    ///     the instance fields are updated.
    /// </summary>
    [HarmonyPatch(typeof(CamMgr), "Update")]
    [HarmonyPostfix]
    // ReSharper disable once InconsistentNaming
    private static void CamMgr_Update_Postfix(CamMgr __instance)
    {
        try
        {
            var global = Global;
            if (global == null || !global.FreeCamActive)
                return;

            if (GameStateManager.gameState != 1 || ScrollManager.cannedDepth == null)
                return;

            var scroll = new Vector2(global.CamOffsetX, global.CamOffsetY);
            var zoom = -Clamp(global.CamZoom.Value, 0.5f, 200f);

            ScrollManager.scroll = scroll;
            ScrollManager.zoom = zoom;
            ScrollManager.UpdateCannedValues();
            ScrollManager.tL = ScrollManager.GetRealLoc(default(Vector2), 1f);
            ScrollManager.bR = ScrollManager.GetRealLoc(ScrollManager.screenSize, 1f);

            __instance.scroll = scroll;
            __instance.zoom = zoom;
            __instance.tL = ScrollManager.tL;
            __instance.bR = ScrollManager.bR;

            ApplyFreecamLayer(__instance, scroll);
        }
        catch (Exception ex)
        {
            SaS1DevTools.Instance?.Log.LogError("Freecam camera override failed: " + ex);
        }
    }

    /// <summary>
    ///     The game picks the indoor and outdoor map layer from the player's position. Freecam
    ///     has to pick it from the camera position instead, otherwise panning into another layer
    ///     keeps the player's tint and can draw the wrong layer.
    /// </summary>
    private static void ApplyFreecamLayer(CamMgr cam, Vector2 scroll)
    {
        if (MapMgr.map == null || MapMgr.map.col == null)
            return;

        var data = LayerTintCatalog.layerTintData;
        if (data == null)
            return;

        int layer;
        try
        {
            layer = CharCols.GetLayer(scroll + new Vector2(0f, -10f));
        }
        catch
        {
            return;
        }

        if (layer < 0 || layer >= data.Length)
            return;

        cam.prevLayer = layer;
        cam.curLayer = layer;
        cam.layerTransitionFrame = 0f;
        cam.indoors = data[layer].indoorf;
        cam.ocean = layer is 6 or 7;
    }

    /// <summary>
    ///     Apply the outside-freecam zoom multiplier for the duration of one world draw.
    ///     The multiplier is not written back to CamMgr or ScrollManager, so the gameplay
    ///     camera keeps its own zoom state and the next frame does not feed the zoom back.
    /// </summary>
    [HarmonyPatch(typeof(GameDraw), "DrawGame")]
    [HarmonyPrefix]
    private static void DrawGame_Prefix()
    {
        _zoomApplied = false;
        _savedZoom = ScrollManager.zoom;
        _savedTopLeft = ScrollManager.tL;
        _savedBottomRight = ScrollManager.bR;

        try
        {
            var global = Global;
            if (global == null || global.FreeCamActive)
                return;

            if (GameStateManager.gameState != 1 || ScrollManager.cannedDepth == null)
                return;

            var multiplier = global.CamZoomNonFreecam.Value;
            if (Math.Abs(multiplier - 1f) < 0.0001f)
                return;

            ScrollManager.zoom = _savedZoom / multiplier;
            ScrollManager.UpdateCannedValues();
            ScrollManager.tL = ScrollManager.GetRealLoc(default(Vector2), 1f);
            ScrollManager.bR = ScrollManager.GetRealLoc(ScrollManager.screenSize, 1f);
            _zoomApplied = true;
        }
        catch (Exception ex)
        {
            SaS1DevTools.Instance?.Log.LogError("Camera zoom draw failed: " + ex);
            RestoreZoom();
        }
    }

    [HarmonyPatch(typeof(GameDraw), "DrawGame")]
    [HarmonyFinalizer]
    private static void DrawGame_Finalizer()
    {
        if (_zoomApplied)
            RestoreZoom();
    }

    private static void RestoreZoom()
    {
        _zoomApplied = false;

        try
        {
            ScrollManager.zoom = _savedZoom;
            ScrollManager.UpdateCannedValues();
            ScrollManager.tL = _savedTopLeft;
            ScrollManager.bR = _savedBottomRight;
        }
        catch (Exception ex)
        {
            SaS1DevTools.Instance?.Log.LogError("Camera zoom restore failed: " + ex);
        }
    }

    /// <summary>
    ///     Draw the freecam status and the entity filter legend. Only active while the HUD and
    ///     the debug HUD are both on so it never appears by default.
    /// </summary>
    [HarmonyPatch(typeof(GameDraw), "Draw")]
    [HarmonyPostfix]
    private static void GameDraw_Draw_Postfix()
    {
        try
        {
            var global = Global;
            if (global == null || GameStateManager.gameState != 1)
                return;

            if (!global.ShowHud.Value || !global.ShowDebugHud.Value)
                return;

            var hd = ScrollManager.GetHdFactor();
            var x = 100f * hd;
            var y = 300f * hd;
            var line = 26f * hd;
            var size = 0.42f * hd;
            var headerSize = 0.5f * hd;

            SpriteTools.BeginAlpha();
            try
            {
                if (global.FreeCamActive)
                {
                    DrawLine("[FREE-CAM] X:" + global.CamOffsetX.ToString("F0") + " Y:" +
                             global.CamOffsetY.ToString("F0"), x, ref y, line, headerSize,
                        new Color(0.4f, 1f, 0.5f, 1f));
                    DrawLine("Zoom:" + global.CamZoom.Value.ToString("F1") + "  Speed:" +
                             global.CamSpeed.Value.ToString("F1") + "  WASD:Pan  Q/E:Speed  F/R:Zoom",
                        x, ref y, line, size, new Color(0.4f, 1f, 0.5f, 1f));
                }
                else
                {
                    DrawLine("Camera zoom: " + global.CamZoomNonFreecam.Value.ToString("F2") + "x",
                        x, ref y, line, headerSize, Color.White);
                }

                DrawLine("Players:" + OnOff(global.ShowPlayers.Value) +
                         "  NPCs:" + OnOff(global.ShowNpcs.Value) +
                         "  Monsters:" + OnOff(global.ShowMonsters.Value) +
                         "  Bosses:" + OnOff(global.ShowBosses.Value),
                    x, ref y, line, size, Color.White);
                DrawLine("Pickups:" + OnOff(global.ShowPickups.Value) +
                         "  Smashables:" + OnOff(global.ShowSmashables.Value) +
                         "  Map entities:" + OnOff(global.ShowMapEntities.Value),
                    x, ref y, line, size, Color.White);
            }
            finally
            {
                SpriteTools.End();
            }
        }
        catch (Exception ex)
        {
            SaS1DevTools.Instance?.Log.LogError("Debug HUD draw failed: " + ex);
        }
    }

    private static string OnOff(bool value)
    {
        return value ? "on" : "off";
    }

    private static void DrawLine(string text, float x, ref float y, float line, float size, Color color)
    {
        Text.DrawText(new StringBuilder(text), new Vector2(x, y), color, size, 0);
        y += line;
    }
}
