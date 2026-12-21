using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using ProjectTower.audio;
using ProjectTower.character;
using ProjectTower.character.update;
using ProjectTower.debug;
using ProjectTower.gamestate;
using ProjectTower.hit;
using ProjectTower.particles;
using ProjectTower.player;

namespace SaS1DevTools;

/// <summary>
///     All runtime cheat behavior. Every patch looks up the cheat set by player slot, so two local
///     players can use different settings and the built-in global DebugMgr flags are never flipped.
/// </summary>
[HarmonyPatch]
internal static class CheatPatches
{
    private static readonly AccessTools.FieldRef<CharUpdate, Character> UpdateChar =
        AccessTools.FieldRefAccess<CharUpdate, Character>("c");

    private static readonly AccessTools.FieldRef<CharUpdateDeath, Character> DeathChar =
        AccessTools.FieldRefAccess<CharUpdateDeath, Character>("c");

    private static readonly AccessTools.FieldRef<CharMovement, Character> MovementChar =
        AccessTools.FieldRefAccess<CharMovement, Character>("c");

    private static readonly Dictionary<int, int> ExtraJumpsUsed = new();
    private static readonly Dictionary<int, Vector2> NoClipHold = new();
    private static readonly Dictionary<int, float> LastHp = new();

    private static bool _hotkeyHeld;

    private static PlayerCheats GetCheats(Character c)
    {
        if (c == null || c.playerIdx < 0 || SaS1DevTools.Instance == null)
            return null;

        if (c.playerIdx >= PlayerMgr.player.Length)
            return null;

        var player = PlayerMgr.player[c.playerIdx];
        return player is not { active: true } ? null : SaS1DevTools.Instance.GetCheats(player.ID);
    }

    private static PlayerCheats GetCheats(Player player)
    {
        if (player is not { active: true } || SaS1DevTools.Instance == null)
            return null;

        return SaS1DevTools.Instance.GetCheats(player.ID);
    }

    private static Character GetCharacter(Player player)
    {
        if (player == null || player.charIdx < 0 || player.charIdx >= CharMgr.character.Length)
            return null;

        var character = CharMgr.character[player.charIdx];
        return character is not { exists: true } ? null : character;
    }

    [HarmonyPatch(typeof(PlayerMgr), "Update")]
    [HarmonyPostfix]
    private static void PlayerMgr_Update_Postfix()
    {
        try
        {
            ApplyGlobals();
            HandleHotkey();
            StatPatches.Refresh();

            if (GameStateManager.gameState != 1)
                return;

            foreach (var player in PlayerMgr.player)
            {
                if (player is not { active: true })
                    continue;

                var character = GetCharacter(player);
                var cheats = GetCheats(player);
                if (character == null || cheats == null)
                    continue;

                ApplyPerFrame(character, cheats);
            }
        }
        catch (Exception ex)
        {
            SaS1DevTools.Instance.Log.LogError("Cheat update failed: " + ex);
        }
    }

    private static void ApplyPerFrame(Character c, PlayerCheats cheats)
    {
        if (c.hp <= 0f)
            return;

        if (cheats.Godmode.Value)
        {
            c.hp = c.stats.GetMaxHP();
            c.mp = c.stats.GetMaxMP();
        }

        LastHp[c.playerIdx] = c.hp;

        if (cheats.InfiniteStamina.Value)
            c.stamina = c.stats.GetMaxSP();

        if (cheats.InfinitePoise.Value)
            c.poise = Math.Max(c.stats.GetMaxPoise(), 1000f);
    }

    private static void ApplyGlobals()
    {
        if (SaS1DevTools.Instance == null || SaS1DevTools.Instance.Global == null)
            return;

        var global = SaS1DevTools.Instance.Global;

        // Reassert every frame so the config wins if the game's debug menu changes these flags.
        DebugMgr.hudMode = global.ShowHud.Value;
        DebugMgr.showFPS = global.ShowFps.Value;
        DebugMgr.monsterInfoMode = global.MonsterInfo.Value;
    }

    private static void HandleHotkey()
    {
        if (SaS1DevTools.Instance == null || SaS1DevTools.Instance.Global == null)
            return;

        if (ModInterop.IsExplorerActive())
        {
            _hotkeyHeld = false;
            return;
        }

        var mainIdx = GameStateManager.mainPlayerIdx;
        if (mainIdx < 0 || mainIdx >= PlayerMgr.player.Length)
        {
            _hotkeyHeld = false;
            return;
        }

        var player = PlayerMgr.player[mainIdx];
        if (player is not { active: true } || player.menuMgr == null)
        {
            _hotkeyHeld = false;
            return;
        }

        var current = player.menuMgr.curLev;

        var pad = GetPlayerGamePad(player);
        var held = SaS1DevTools.Instance.Global.ToggleDevMenu.Held(GlobalInputMgr.ks, pad);
        var pressed = held && !_hotkeyHeld;
        _hotkeyHeld = held;

        if (!pressed)
            return;

        if (current == MenuPatch.DevToolsLevel &&
            player.menuMgr.menuLevel.Length > MenuPatch.DevToolsLevel)
        {
            if (player.menuMgr.transMode != 0)
                return;

            if (player.menuMgr.menuLevel[MenuPatch.DevToolsLevel] is LevelDevTools level)
                level.Close(player);
        }
        else
        {
            MenuPatch.OpenFromAnywhere(player);
        }
    }

    // A player without a controller gets none, and Player 1 gets none while sharing a controller with the co-op player, because the game gives a shared controller to the co-op player.
    private static GamePadState GetPlayerGamePad(Player player)
    {
        var index = player.gamepadIdx;
        if (index is < 0 or > 3 ||
            GameStateManager.IsGamepadUsedByCoopPlayer(player.ID == GameStateManager.mainPlayerIdx ? 0 : 1, index))
            return default;

        return GamePad.GetState((PlayerIndex)index);
    }

    private static bool IsNoClipBoost(Character c)
    {
        var keyboard = GlobalInputMgr.ks;
        if (keyboard.IsKeyDown(Keys.LeftShift) || keyboard.IsKeyDown(Keys.RightShift))
            return true;

        var player = c.GetPlayer();
        if (player == null)
            return false;

        var pad = GetPlayerGamePad(player);
        return pad.IsButtonDown(Buttons.LeftShoulder) || pad.IsButtonDown(Buttons.RightShoulder) ||
               pad.IsButtonDown(Buttons.LeftTrigger) || pad.IsButtonDown(Buttons.RightTrigger);
    }

    /// <summary>
    ///     Extra jumps and NoClip run on the character update. The prefix fires after the game has
    ///     read the current input but before movement, the postfix fires after collision.
    /// </summary>
    [HarmonyPatch(typeof(CharUpdate), "Update", typeof(float))]
    [HarmonyPrefix]
    // ReSharper disable once InconsistentNaming
    private static bool CharUpdate_Update_Prefix(CharUpdate __instance, float frameTime)
    {
        try
        {
            var c = UpdateChar(__instance);
            if (c == null || c.playerIdx < 0)
                return true;

            var cheats = GetCheats(c);
            if (cheats == null)
                return true;

            var player = c.GetPlayer();
            if (player == null)
                return true;

            if (cheats.NoClip.Value)
            {
                // Skip the character update entirely while a menu or dialog is open.
                // The postfix only restores position after the update, which would still let the camera drift.
                // NoClip owns movement, so extra jumps are disabled while it is on.
                if (!player.CheckingInv()) return true;
                FreezeNoClip(c);
                return false;
            }

            if (player.CheckingInv())
                return true;

            var infinite = cheats.InfiniteJumps.Value;
            var limited = cheats.IncreaseJumps.Value;
            if (!infinite && !limited)
                return true;

            if (c.state != 1)
            {
                ExtraJumpsUsed[c.ID] = 0;
                return true;
            }

            if (!c.keys.keyJump || c.dyingFrame > 0f || c.grabbedBy > -1 || c.grabbing > -1)
                return true;

            var anim = c.anim.animName;
            if (anim is "walljump" or "ladder" or "ladderup" or "ladderdown" or "ladderupoff" or "ladderupon" or "slided" or "slidedstart" or "dart")
                return true;

            ExtraJumpsUsed.TryGetValue(c.ID, out var used);
            if (!infinite && used >= cheats.ExtraJumps.Value)
                return true;

            ExtraJumpsUsed[c.ID] = used + 1;

            c.traj.Y = -850f;
            var runSpeed = c.update.GetRunSpeed();
            if (runSpeed < 380f)
                runSpeed = 380f;

            if (c.keys.keyRightRun)
                c.traj.X = runSpeed;
            else if (c.keys.keyLeftRun)
                c.traj.X = -runSpeed;

            c.state = 1;
            c.anim.SetAnimation("fly");

            if (cheats.PlayJumpSound.Value)
                Sound.Play3DSound("dart", c.loc, 0);

            return true;
        }
        catch (Exception ex)
        {
            SaS1DevTools.Instance.Log.LogError("Extra jump failed: " + ex);
            return true;
        }
    }

    private static void FreezeNoClip(Character c)
    {
        if (!NoClipHold.TryGetValue(c.ID, out var hold))
        {
            hold = c.loc;
            NoClipHold[c.ID] = hold;
        }

        c.loc = hold;
        c.state = 1;
        c.traj = default;
        c.platform = -1;
        c.update.lastGroundedLoc = hold;
    }

    [HarmonyPatch(typeof(CharUpdate), "Update", typeof(float))]
    [HarmonyPostfix]
    // ReSharper disable once InconsistentNaming
    private static void CharUpdate_Update_Postfix(CharUpdate __instance, float frameTime)
    {
        try
        {
            var c = UpdateChar(__instance);
            if (c == null || c.playerIdx < 0)
                return;

            var cheats = GetCheats(c);
            if (cheats == null)
                return;

            if (!cheats.NoClip.Value)
            {
                NoClipHold.Remove(c.ID);
                return;
            }

            var player = c.GetPlayer();
            if (player == null)
                return;

            // Keep the character suspended while a menu or dialog is open.
            // The postfix is a fallback for the case where another patch lets the update run.
            if (player.CheckingInv())
            {
                FreezeNoClip(c);
                return;
            }

            NoClipHold.Remove(c.ID);

            if (c.hp <= 0f || c.dyingFrame > 0f || c.grabbedBy > -1 || c.grabbing > -1)
                return;

            var speed = cheats.NoClipSpeed.Value;
            if (IsNoClipBoost(c))
                speed *= 3f;

            var loc = c.loc;

            c.state = 1;
            c.traj = default;
            c.platform = -1;

            if (c.keys.keyUp)
                loc.Y -= speed * frameTime;
            else if (c.keys.keyDown)
                loc.Y += speed * frameTime;

            if (c.keys.keyRightRun || c.keys.keyRightWalk)
                loc.X += speed * frameTime;
            else if (c.keys.keyLeftRun || c.keys.keyLeftWalk)
                loc.X -= speed * frameTime;

            c.loc = loc;
            c.update.lastGroundedLoc = loc;

            var anim = c.anim.animName;
            if (anim is "idle" or "run" or "walk" or "sprint" or "sprintrun" or "runstart" or "land" or "sit" or "hit" or "lhit" or "stagger" or "jmid" or "jfall")
                c.anim.SetAnimation("fly");
        }
        catch (Exception ex)
        {
            SaS1DevTools.Instance.Log.LogError("NoClip failed: " + ex);
        }
    }

    [HarmonyPatch(typeof(CharUpdate), "GetRunSpeed")]
    [HarmonyPostfix]
    // ReSharper disable InconsistentNaming
    private static void GetRunSpeed_Postfix(CharUpdate __instance, ref float __result)
        // ReSharper restore InconsistentNaming
    {
        try
        {
            var c = UpdateChar(__instance);
            if (c == null || c.playerIdx < 0)
                return;

            var cheats = GetCheats(c);
            if (cheats == null)
                return;

            var mult = cheats.MovementSpeedMult.Value;
            if (Math.Abs(mult - 1f) > 0.001f)
                __result *= mult;
        }
        catch
        {
            // Movement speed must never break character updates.
        }
    }

    [HarmonyPatch(typeof(HitDamage), "Damage")]
    [HarmonyPrefix]
    private static bool HitDamage_Damage_Prefix(Character c, bool block)
    {
        var cheats = GetCheats(c);
        if (cheats == null)
            return true;

        // A blocked big hit gets a longer recoil than other blocked hits. Use the normal one.
        if (block && cheats.Unstaggerable.Value && c.anim.animName == "bblockabs")
        {
            c.anim.SetAnimation("blockabs", true, true);
            c.traj.X = (c.face - 0.5f) * -500f;
        }

        return !cheats.Invulnerable.Value && !cheats.Godmode.Value;
    }

    /// <summary>
    ///     Runs before the hit's death check, so kills award loot and salt like any other.
    ///     Blocked hits skip that check and fall back to the game's per-update death handling.
    /// </summary>
    [HarmonyPatch(typeof(HitDamage), "Damage")]
    [HarmonyPostfix]
    private static void HitDamage_Damage_Postfix(Character c, Particle p)
    {
        if (c == null || c.playerIdx >= 0 || c.hp <= 0f || p.owner < 0 || p.owner >= CharMgr.character.Length)
            return;

        var cheats = GetCheats(CharMgr.character[p.owner]);
        if (cheats == null || !cheats.OneHitKill.Value)
            return;

        // Some hits carry only status effects and must stay harmless.
        if (HitManager.hVal.Any(value => value > 0f))
            c.hp = 0f;
    }

    [HarmonyPatch(typeof(CharUpdate), "ReduceHealth")]
    [HarmonyPrefix]
    // ReSharper disable once InconsistentNaming
    private static void ReduceHealth_Prefix(CharUpdate __instance, ref float p)
    {
        var c = UpdateChar(__instance);
        var cheats = GetCheats(c);
        if (cheats == null || p <= 0f)
            return;

        if (cheats.Invulnerable.Value || cheats.Godmode.Value)
            p = 0f;
    }

    /// <summary>
    ///     Fall kills, traps and finishers set health to zero directly, past the damage patches.
    ///     Undo that right before the game starts the death.
    /// </summary>
    [HarmonyPatch(typeof(CharUpdateDeath), "UpdateDeath")]
    [HarmonyPrefix]
    // ReSharper disable once InconsistentNaming
    private static void UpdateDeath_Prefix(CharUpdateDeath __instance)
    {
        var c = DeathChar(__instance);
        if (c == null || c.hp > 0f || c.dyingFrame > 0f)
            return;

        var cheats = GetCheats(c);
        if (cheats == null || (!cheats.Invulnerable.Value && !cheats.Godmode.Value))
            return;

        var max = c.stats.GetMaxHP();
        var restored = LastHp.TryGetValue(c.playerIdx, out var last) && last > 0f ? Math.Min(last, max) : max;
        c.hp = cheats.Godmode.Value ? max : restored;

        // These animations end in a corpse and never return control.
        if (c.anim.animName is "hitlanddie" or "stomped" or "eatenend" or "devouredend")
            c.anim.SetAnimation("idle");
    }

    /// <summary>A broken guard keeps the block instead of staggering.</summary>
    [HarmonyPatch(typeof(HitAnim), "DoStagger")]
    [HarmonyPrefix]
    // ReSharper disable once InconsistentNaming
    private static bool DoStagger_Prefix(Character c, bool block, ref bool __result)
    {
        var cheats = GetCheats(c);
        if (cheats == null || !cheats.Unstaggerable.Value)
            return true;

        __result = block;
        return false;
    }

    [HarmonyPatch(typeof(HitAnim), "DoHitAnim")]
    [HarmonyPrefix]
    private static bool DoHitAnim_Prefix(Character c, ref bool hit)
    {
        var cheats = GetCheats(c);
        if (cheats == null || !cheats.Unstaggerable.Value)
            return true;

        c.poise = Math.Max(c.stats.GetMaxPoise(), 1000f);
        hit = false;
        return false;
    }

    [HarmonyPatch(typeof(CharMovement), "Land")]
    [HarmonyPrefix]
    // ReSharper disable once InconsistentNaming
    private static void Land_Prefix(CharMovement __instance)
    {
        var c = MovementChar(__instance);
        var cheats = GetCheats(c);
        if (cheats == null)
            return;

        if (cheats.NoFallDamage.Value || cheats.Invulnerable.Value || cheats.Godmode.Value)
            c.update.lastGroundedLoc = c.loc;
    }
}