using System;
using DialogEdit;
using HarmonyLib;
using Microsoft.Xna.Framework;
using ProjectTower.character;
using ProjectTower.gamestate;
using ProjectTower.hud;
using ProjectTower.menu;
using ProjectTower.menu.levels;
using ProjectTower.player;

namespace SaS1DevTools;

/// <summary>
///     Injects the Dev Tools level at index 45 and adds a Dev Tools entry above the exit entries in
///     the main menu and the pause menu. Level 44 belongs to Mod Options when that mod is installed,
///     so this class never overwrites it. Any null slot created by resizing is filled with a
///     placeholder because MenuMgr.Update calls every entry of the array.
///     The item is found by text at selection time, so the other menu mod can insert its own entry
///     before or after this one without invalidating an index.
/// </summary>
[HarmonyPatch]
internal static class MenuPatch
{
    public const int DevToolsLevel = 45;
    public const string MenuItemText = "Dev Tools";
    private const string ModsItemText = "Mods";
    private const int RequiredLevelCount = 46;

    private const int MainLevel = 1;
    private const int PauseLevel = 17;
    private const int PausePanelCategory = 26;

    private static readonly Action<MenuMgr, float, Rectangle> DrawMenus =
        AccessTools.MethodDelegate<Action<MenuMgr, float, Rectangle>>(AccessTools.Method(typeof(MenuMgr), "Draw"));

    [HarmonyPatch(typeof(MenuMgr), "Init")]
    [HarmonyPostfix]
    // ReSharper disable once InconsistentNaming
    public static void Init_Postfix(MenuMgr __instance)
    {
        try
        {
            if (__instance.menuLevel.Length < RequiredLevelCount)
                Array.Resize(ref __instance.menuLevel, RequiredLevelCount);

            if (__instance.menuLevel[DevToolsLevel] is not LevelDevTools)
                __instance.menuLevel[DevToolsLevel] = new LevelDevTools();

            // Mod Options uses 44. When it is absent, the resize leaves that slot null and
            // MenuMgr would dereference it. A bare level is safe as long as it never becomes
            // current, and Mod Options replaces it when it loads.
            __instance.menuLevel[DevToolsLevel - 1] ??= new MenuLevel();

            if (__instance.menuLevel.Length > MainLevel)
                EnsureDevToolsItem(__instance.menuLevel[MainLevel], LocStrings.GetLocStr(240));
            if (__instance.menuLevel.Length > PauseLevel)
                EnsureDevToolsItem(__instance.menuLevel[PauseLevel], LocStrings.GetLocStr(1124));

            if (SaS1DevTools.Instance != null)
                SaS1DevTools.Instance.Log.LogInfo("Menu injection complete.");
        }
        catch (Exception ex)
        {
            if (SaS1DevTools.Instance != null)
                SaS1DevTools.Instance.Log.LogError("Menu injection failed: " + ex);
        }
    }

    private static int EnsureDevToolsItem(MenuLevel level, string beforeText)
    {
        if (level?.item == null)
            return -1;

        var existing = FindItemIndex(level, MenuItemText);
        if (existing >= 0)
            return existing;

        var insertAt = FindItemIndex(level, beforeText);
        if (insertAt < 0)
            insertAt = level.item.Length;

        // Keep Mods first when both menus are installed, regardless of load order.
        var mods = FindItemIndex(level, ModsItemText);
        if (mods >= 0 && mods < insertAt)
            insertAt = mods + 1;

        if (insertAt > level.item.Length)
            insertAt = level.item.Length;

        var items = new MenuItem[level.item.Length + 1];
        for (var i = 0; i < insertAt; i++)
            items[i] = level.item[i];

        items[insertAt] = new MenuItem(insertAt, MenuItemText);

        for (var i = insertAt; i < level.item.Length; i++)
            items[i + 1] = level.item[i];

        level.item = items;
        Reindex(level);
        return insertAt;
    }

    private static void Reindex(MenuLevel level)
    {
        for (var i = 0; i < level.item.Length; i++)
            level.item[i].idx = i;
    }

    private static int FindItemIndex(MenuLevel level, string text)
    {
        if (level?.item == null || text == null)
            return -1;

        for (var i = 0; i < level.item.Length; i++)
        {
            var item = level.item[i];
            if (item?.str == null || item.str.Length == 0 || item.str[0] == null)
                continue;

            if (item.str[0].ToString() == text)
                return i;
        }

        return -1;
    }

    private static bool IsSelected(MenuLevel level, string text)
    {
        var index = FindItemIndex(level, text);
        return index >= 0 && level.selected == index;
    }

    [HarmonyPatch(typeof(Main), "Select")]
    [HarmonyPrefix]
    // ReSharper disable once InconsistentNaming
    public static bool Main_Select_Prefix(Main __instance, Player p)
    {
        if (IsSelected(__instance, MenuItemText))
        {
            Open(p, MainLevel);
            return false;
        }

        // The vanilla switch uses fixed indices.
        // The new entry sits above Exit, so handle the shifted exit by text and keep the original action.
        if (!IsSelected(__instance, LocStrings.GetLocStr(240))) return true;
        
        p?.menuMgr.DoLevelTrans(2);
        return false;

    }

    [HarmonyPatch(typeof(Pause), "Select")]
    [HarmonyPrefix]
    // ReSharper disable once InconsistentNaming
    public static bool Pause_Select_Prefix(Pause __instance, Player p)
    {
        if (IsSelected(__instance, MenuItemText))
        {
            Open(p, PauseLevel);
            return false;
        }

        if (IsSelected(__instance, LocStrings.GetLocStr(1124)))
        {
            p?.menuMgr.DoLevelTrans(18);
            return false;
        }

        if (!IsSelected(__instance, LocStrings.GetLocStr(240))) return true;
        
        p?.menuMgr.DoLevelTrans(42);
        return false;

    }

    /// <summary>
    ///     The pause panel draws the vanilla select and back hint below any menu it hosts, under the Dev Tools tooltip.
    ///     While this menu is visible, draw only the panel and its menus because the menu has its own controls footer.
    ///     __runOriginal is false when another menu mod already drew the panel.
    /// </summary>
    [HarmonyPatch(typeof(InvPicker), "Draw")]
    [HarmonyPrefix]
    // ReSharper disable InconsistentNaming
    public static bool InvPicker_Draw_Prefix(InvPicker __instance, float scale, Rectangle dRect, Player ___p,
        bool __runOriginal)
    // ReSharper restore InconsistentNaming
    {
        if (!__runOriginal)
            return false;

        var levels = ___p?.menuMgr?.menuLevel;
        if (__instance.category != PausePanelCategory || levels == null || levels.Length <= DevToolsLevel ||
            levels[DevToolsLevel].alpha <= 0f)
            return true;

        dRect.X += (int)(__instance.alpha * 20f);
        InterfaceRender.DrawRect(dRect, __instance.alpha * 0.7f, 4);
        DrawMenus(___p.menuMgr, scale, dRect);
        return false;
    }

    /// <summary>
    ///     Opens the menu from gameplay, an in-game menu, the main menu or the pause menu.
    ///     From normal gameplay it enters the pause host first so the game's panel, input routing and cancel behavior stay intact.
    ///     Closing in that case returns to gameplay.
    /// </summary>
    internal static bool OpenFromAnywhere(Player p)
    {
        if (p?.menuMgr?.menuLevel == null)
            return false;

        var mgr = p.menuMgr;
        if (mgr.menuLevel.Length <= DevToolsLevel || mgr.curLev == DevToolsLevel)
            return false;

        switch (GameStateManager.gameState)
        {
            case 1 when p.dialog.active || p.dialog.menuMgr.active || HUD.IsDialogActive(p):
                return false;
            case 1:
            {
                var character = GetPlayerCharacter(p);
                if (character == null || character.hp <= 0f || character.dyingFrame > 0f ||
                    p.respawnFrame > 0f || p.fastTravelFrame > 2f)
                    return false;

                var hostReady = p.playerInv.active && p.playerInv.invPicker.category == 26;
                var closeToGameplay = false;

                if (!hostReady)
                {
                    // In gameplay the menu state machine is not ticking, so transMode can be left over from the last menu transition.
                    // Entering the pause host resets it.
                    PrepareGameplayHost(p);
                    closeToGameplay = true;
                }
                else if (mgr.transMode != 0)
                {
                    return false;
                }

                var parent = mgr.curLev;
                if (parent < 0 || parent >= mgr.menuLevel.Length)
                    parent = PauseLevel;

                Open(p, parent, closeToGameplay);
                return true;
            }
            case 0:
            case 2:
            {
                if (mgr.transMode != 0)
                    return false;

                var parent = mgr.curLev;
                if (parent < 0 || parent >= mgr.menuLevel.Length)
                    return false;

                Open(p, parent);
                return true;
            }
            default:
                return false;
        }
    }

    private static void PrepareGameplayHost(Player p)
    {
        if (!p.playerInv.active)
        {
            p.playerInv.active = true;
            p.playerInv.selCategory = 9;
            p.playerInv.pickMode = 0;
            p.playerInv.invPicker.alpha = 0f;
            p.playerInv.invPicker.active = false;

            if (p.playerInv.catAlpha != null)
                for (var i = 0; i < p.playerInv.catAlpha.Length; i++)
                    p.playerInv.catAlpha[i] = 0f;

            MenuSound.PlayAccept();
        }

        p.playerInv.selCategory = 9;
        p.playerInv.pickMode = 0;
        p.playerInv.invPicker.Activate(26, null);

        p.menuMgr.curLev = PauseLevel;
        p.menuMgr.transMode = 0;
        p.menuMgr.transFrame = 0f;

        if (p.menuMgr.menuLevel.Length > PauseLevel)
            p.menuMgr.menuLevel[PauseLevel].alpha = 1f;
    }

    private static Character GetPlayerCharacter(Player p)
    {
        if (p == null || p.charIdx < 0 || p.charIdx >= CharMgr.character.Length)
            return null;

        var character = CharMgr.character[p.charIdx];
        if (character is not { exists: true })
            return null;

        return character;
    }

    /// <summary>
    ///     Opens the Dev Tools level.
    ///     The parent is the menu level that should be restored on cancel.
    ///     Safe to call from a Harmony prefix because it only starts a transition.
    /// </summary>
    public static void Open(Player p, int parentLevel, bool closeToGameplay = false)
    {
        if (p?.menuMgr?.menuLevel == null)
            return;

        if (p.menuMgr.menuLevel.Length <= DevToolsLevel)
            return;

        if (p.menuMgr.menuLevel[DevToolsLevel] is not LevelDevTools level)
        {
            level = new LevelDevTools();
            p.menuMgr.menuLevel[DevToolsLevel] = level;
        }

        level.Prepare(p, parentLevel);
        level.CloseToGameplay = closeToGameplay;

        // DoLevelTrans reads showParent to decide whether the child becomes current immediately.
        level.showParent = parentLevel;
        p.menuMgr.DoLevelTrans(DevToolsLevel);
    }
}