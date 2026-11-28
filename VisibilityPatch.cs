using HarmonyLib;
using ProjectTower.character;
using ProjectTower.gamestate;
using ProjectTower.map.entities;
using ProjectTower.map.pickups;
using ProjectTower.smash;

namespace SaS1DevTools;

/// <summary>
///     Per-entity draw filters.
///     Characters are categorized by their gameplay fields: playerIdx, npcIdx, boss and
///     bossParentIdx. MonsterDef.type is deliberately not used as a category label, because
///     it describes creature and AI behavior, not the SaS2 visibility enum.
///     The remaining filters hide the draw paths that exist for pickups, smashables and map
///     entities. They are visibility filters only and never change collisions or gameplay state.
/// </summary>
[HarmonyPatch]
internal static class VisibilityPatch
{
    private static GlobalSettings Global => SaS1DevTools.Instance?.Global;

    private static bool FiltersActive()
    {
        return Global != null && GameStateManager.gameState == 1;
    }

    [HarmonyPatch(typeof(Character), "Draw")]
    [HarmonyPrefix]
    // ReSharper disable once InconsistentNaming
    private static bool Character_Draw_Prefix(Character __instance)
    {
        var global = Global;
        if (global == null || GameStateManager.gameState != 1)
            return true;

        try
        {
            return global.ShouldDrawCharacter(__instance);
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    ///     World pickups have no dedicated draw method. Their visible glints are spawned by
    ///     PickupMgr.Update, so skipping the update while the filter is off hides them. The
    ///     pickup objects themselves and their collection logic are untouched.
    /// </summary>
    [HarmonyPatch(typeof(PickupMgr), "Update")]
    [HarmonyPrefix]
    // ReSharper disable once InconsistentNaming
    private static bool PickupMgr_Update_Prefix()
    {
        return !FiltersActive() || Global.ShowPickups.Value;
    }

    [HarmonyPatch(typeof(SmashMgr), "Draw")]
    [HarmonyPrefix]
    private static bool SmashMgr_Draw_Prefix()
    {
        return !FiltersActive() || Global.ShowSmashables.Value;
    }

    [HarmonyPatch(typeof(MapEntityMgr), "Draw")]
    [HarmonyPrefix]
    // ReSharper disable once InconsistentNaming
    private static bool MapEntityMgr_Draw_Prefix()
    {
        return !FiltersActive() || Global.ShowMapEntities.Value;
    }
}
