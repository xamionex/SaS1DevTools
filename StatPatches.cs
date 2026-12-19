using System;
using HarmonyLib;
using ProjectTower;
using ProjectTower.character;
using ProjectTower.gamestate;
using ProjectTower.player;

namespace SaS1DevTools;

/// <summary>
///     Attribute bonuses and the live salt, gold and refill rows. The game rebuilds attributes
///     from the skill tree, so the bonus is added after each rebuild and never reaches the save.
/// </summary>
[HarmonyPatch]
internal static class StatPatches
{
    private static readonly AccessTools.FieldRef<PlayerStats, Player> StatsPlayer =
        AccessTools.FieldRefAccess<PlayerStats, Player>("p");

    /// <summary>Set from the config watcher thread too, so the rebuild waits for the next game update.</summary>
    internal static volatile bool Changed;

    internal static void Refresh()
    {
        if (!Changed)
            return;

        Changed = false;
        foreach (var player in PlayerMgr.player)
            if (player is { active: true, stats: not null })
                player.stats.UpdateStats();
    }

    [HarmonyPatch(typeof(PlayerStats), "UpdateStats")]
    [HarmonyPostfix]
    [HarmonyPriority(Priority.Last)]
    // ReSharper disable once InconsistentNaming
    private static void UpdateStats_Postfix(PlayerStats __instance)
    {
        var player = StatsPlayer(__instance);
        var cheats = player == null ? null : SaS1DevTools.Instance?.GetCheats(player.ID);
        if (cheats == null)
            return;

        for (var i = 0; i < cheats.StatBonus.Length && i < __instance.stat.Length; i++)
            if (cheats.StatBonus[i].Value != 0)
                __instance.stat[i] = Math.Max(1, __instance.stat[i] + cheats.StatBonus[i].Value);
    }

    /// <summary>The active player of the Player 1 or Player 2 tab, or null.</summary>
    private static Player Find(int slot)
    {
        return Array.Find(PlayerMgr.player,
            player => player is { active: true } && SaS1DevTools.PlayerSlot(player.ID) == slot);
    }

    internal static int? GetSalt(int slot) => Find(slot)?.salt;

    internal static void SetSalt(int slot, int value)
    {
        if (Find(slot) is { } player)
            player.salt = value;
    }

    internal static int? GetGold(int slot) => Find(slot)?.gold;

    internal static void SetGold(int slot, int value)
    {
        if (Find(slot) is { } player)
            player.gold = value;
    }

    internal static void Refill(int slot)
    {
        var player = Find(slot);
        if (GameStateManager.gameState != 1 || player == null || player.charIdx < 0 ||
            player.charIdx >= CharMgr.character.Length)
            return;

        var c = CharMgr.character[player.charIdx];
        if (c is not { exists: true } || c.hp <= 0f)
            return;

        c.hp = c.stats.GetMaxHP();
        c.mp = c.stats.GetMaxMP();
        c.stamina = c.stats.GetMaxSP();
    }
}
