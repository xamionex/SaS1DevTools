using System;
using System.Collections.Generic;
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
///     the player. Non-freecam zoom is applied around the whole game draw so post-draw
///     overlays see the same camera, then restored in the Draw finalizer.
/// </summary>
[HarmonyPatch]
internal static class CameraPatch
{
    // Edge-detected keybinds. Keyboard and gamepad are tracked separately so a controller
    // press and a keyboard press both fire exactly once.
    internal const int BindFreecam = 0;
    internal const int BindToggleHud = 1;
    private const int BindCount = 16;

    // SaS2 uses the same continuous step for the outside-freecam zoom binds.
    private const float ZoomStep = 0.015f;
    private const int SpeedThrottleMs = 100;
    private const int ZoomThrottleMs = 50;

    private static readonly bool[] KbHeld = new bool[BindCount];
    private static readonly bool[,] PadHeld = new bool[BindCount, 4];

    private static readonly GamePadState[] PrevPads = new GamePadState[4];
    private static readonly List<int> Pads = [];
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
            if (IsMenuOpen(MainPlayer()))
            {
                ResetHeld();
                for (var i = 0; i < PrevPads.Length; i++)
                    PrevPads[i] = GamePad.GetState((PlayerIndex)i);
                return;
            }

            FindPads();

            if (TogglePressed(BindFreecam, global.FreecamBind, keyboard))
                global.ToggleFreeCam();

            var visibilityChanged = false;
            if (TogglePressed(BindToggleHud, global.ToggleHudBind, keyboard))
            {
                global.ShowHud.Value = !global.ShowHud.Value;
                visibilityChanged = true;
            }

            if (visibilityChanged)
                SaS1DevTools.Instance?.Config?.Save();

            if (global.FreeCamActive)
                ProcessFreecamKeyboard(global, keyboard);
            else
                ProcessZoomKeyboard(global, keyboard);

            foreach (var index in Pads)
            {
                var pad = GamePad.GetState((PlayerIndex)index);
                if (global.FreeCamActive)
                    ProcessFreecamPad(global, pad, PrevPads[index]);
                else
                    ProcessZoomPad(global, pad);
                PrevPads[index] = pad;
            }
        }
        catch (Exception ex)
        {
            SaS1DevTools.Instance?.Log.LogError("Camera input failed: " + ex);
        }
    }

    /// <summary>
    ///     Pan distance of this frame. Scales the per-tick speed to the frame time but caps the
    ///     multiplier, so a long frame cannot throw the camera across the map.
    /// </summary>
    private static float PanStep(GlobalSettings global)
    {
        var frameScale = Game1.frameTime * 60f;
        if (float.IsNaN(frameScale) || float.IsInfinity(frameScale))
            return 0f;
        return global.CamSpeed.Value * Clamp(frameScale, 0f, 3f);
    }

    private static void ProcessFreecamKeyboard(GlobalSettings global, KeyboardState keyboard)
    {
        var tickCount = Environment.TickCount;

        // Pan with WASD.
        var pan = PanStep(global);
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
    }

    /// <summary>Controller: left stick and D-pad pan, A slower, X faster, triggers zoom.</summary>
    private static void ProcessFreecamPad(GlobalSettings global, GamePadState pad, GamePadState prevPad)
    {
        var tickCount = Environment.TickCount;
        var padPan = PanStep(global);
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

        if (pad.Buttons.A == ButtonState.Pressed && prevPad.Buttons.A == ButtonState.Released &&
            tickCount - _lastSpeedDownTime >= SpeedThrottleMs)
        {
            global.CamSpeed.Value = Clamp(global.CamSpeed.Value - 1f, 1f, 200f);
            _lastSpeedDownTime = tickCount;
        }

        if (pad.Buttons.X == ButtonState.Pressed && prevPad.Buttons.X == ButtonState.Released &&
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

    private static void ProcessZoomKeyboard(GlobalSettings global, KeyboardState keyboard)
    {
        if (global.ZoomOutBind?.HeldKeyboard(keyboard) == true)
            StepZoom(global, -ZoomStep);
        if (global.ZoomInBind?.HeldKeyboard(keyboard) == true)
            StepZoom(global, ZoomStep);
    }

    private static void StepZoom(GlobalSettings global, float step)
    {
        global.CamZoomNonFreecam.Value = Clamp(global.CamZoomNonFreecam.Value + step, 0.25f, 8f);
    }

    private static void ProcessZoomPad(GlobalSettings global, GamePadState pad)
    {
        var tickCount = Environment.TickCount;

        if (global.ZoomOutBind?.HeldGamepad(pad) == true)
            StepZoom(global, -ZoomStep);
        if (global.ZoomInBind?.HeldGamepad(pad) == true)
            StepZoom(global, ZoomStep);

        if (pad.IsConnected && pad.Buttons.RightStick == ButtonState.Pressed)
        {
            var stickX = pad.ThumbSticks.Left.X;
            if (stickX < -0.3f && tickCount - _lastZoomOutTime >= ZoomThrottleMs)
            {
                StepZoom(global, -0.05f);
                _lastZoomOutTime = tickCount;
            }
            else if (stickX > 0.3f && tickCount - _lastZoomInTime >= ZoomThrottleMs)
            {
                StepZoom(global, 0.05f);
                _lastZoomInTime = tickCount;
            }
        }
    }

    private static bool TogglePressed(int idx, Keybind bind, KeyboardState keyboard)
    {
        if (bind == null || idx < 0 || idx >= BindCount)
            return false;

        var fired = false;

        var kb = bind.HeldKeyboard(keyboard);
        if (kb && !KbHeld[idx])
            fired = true;
        KbHeld[idx] = kb;

        foreach (var padIndex in Pads)
        {
            var pad = GamePad.GetState((PlayerIndex)padIndex);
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

        Array.Clear(PrevPads, 0, PrevPads.Length);
    }

    internal static float Clamp(float value, float min, float max)
    {
        if (value < min)
            return min;
        return value > max ? max : value;
    }

    private static Player MainPlayer()
    {
        var index = GameStateManager.mainPlayerIdx;
        return index < 0 || index >= PlayerMgr.player.Length ? null : PlayerMgr.player[index];
    }

    /// <summary>
    ///     Collect the gamepads of all active players, so Player 2 can control the camera too.
    ///     A player with an open menu keeps their gamepad for the menu.
    /// </summary>
    private static void FindPads()
    {
        Pads.Clear();
        foreach (var player in PlayerMgr.player)
        {
            if (player is not { active: true } || player.gamepadIdx is < 0 or > 3 || Pads.Contains(player.gamepadIdx))
                continue;

            if (!IsMenuOpen(player))
            {
                Pads.Add(player.gamepadIdx);
                continue;
            }

            PrevPads[player.gamepadIdx] = GamePad.GetState((PlayerIndex)player.gamepadIdx);
        }
    }

    /// <summary>
    ///     True while the player has a menu or dialog open. Global camera and visibility
    ///     hotkeys are ignored there. The Dev Tools menu rows remain available.
    /// </summary>
    private static bool IsMenuOpen(Player player)
    {
        return player != null &&
               (player.playerInv?.active == true || player.dialog?.active == true ||
                player.dialog?.menuMgr?.active == true);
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
    ///     Apply the outside-freecam zoom multiplier for the whole game draw.
    ///     The multiplier is not written back to CamMgr, so the gameplay camera keeps its own
    ///     zoom state and the next frame does not feed the zoom back. The Draw finalizer restores
    ///     ScrollManager after postfix overlays have run.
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

    [HarmonyPatch(typeof(GameDraw), "Draw")]
    [HarmonyFinalizer]
    private static void Draw_Finalizer()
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
