using BepInEx.Configuration;

namespace SaS1DevTools;

/// <summary>
///     The cheat entries for one player slot. Two instances are created, one for each section.
///     All entries are read every frame, so changes take effect immediately.
/// </summary>
internal sealed class PlayerCheats
{
    public readonly ConfigEntry<int> ExtraJumps;
    public readonly ConfigEntry<bool> Godmode;
    public readonly ConfigEntry<bool> IncreaseJumps;
    public readonly ConfigEntry<bool> InfiniteJumps;
    public readonly ConfigEntry<bool> InfinitePoise;
    public readonly ConfigEntry<bool> InfiniteStamina;
    public readonly ConfigEntry<bool> Invulnerable;
    public readonly ConfigEntry<float> MovementSpeedMult;
    public readonly ConfigEntry<bool> NoClip;
    public readonly ConfigEntry<float> NoClipSpeed;
    public readonly ConfigEntry<bool> NoFallDamage;
    public readonly ConfigEntry<bool> OneHitKill;
    public readonly ConfigEntry<bool> PlayJumpSound;
    public readonly ConfigEntry<bool> Unstaggerable;

    public PlayerCheats(ConfigFile config, string section, int orderBase)
    {
        Godmode = config.Bind(section, "Godmode", false,
            "Refill HP and MP every frame, matching the built-in god mode.");
        Invulnerable = config.Bind(section, "Invulnerable", false,
            "Block incoming damage and direct health loss.");
        InfiniteStamina = config.Bind(section, "InfiniteStamina", false,
            "Refill stamina every frame.");
        InfinitePoise = config.Bind(section, "InfinitePoise", false,
            "Refill poise every frame.");
        Unstaggerable = config.Bind(section, "Unstaggerable", false,
            "Skip the hit stagger and hit launch animation chosen by HitAnim.");
        OneHitKill = config.Bind(section, "OneHitKill", false,
            "Kill any non-player character with a single damaging hit. This includes bosses and NPCs.");
        PlayJumpSound = config.Bind(section, "PlayJumpSound", true,
            "Play the jump sound when an extra jump is used.");
        InfiniteJumps = config.Bind(section, "InfiniteJumps", false,
            "Allow unlimited extra jumps in the air.");
        IncreaseJumps = config.Bind(section, "IncreaseJumps", false,
            "Allow a limited number of extra jumps.");
        ExtraJumps = config.Bind(section, "ExtraJumps", 0,
            new ConfigDescription("Extra jumps per airtime when IncreaseJumps is on.",
                new AcceptableValueRange<int>(0, 10)));
        NoFallDamage = config.Bind(section, "NoFallDamage", false,
            "Cancel fall damage and fall death.");
        NoClip = config.Bind(section, "NoClip", false,
            "Fly through walls with the walk and run keys, and move up or down with W and S. Hold Shift or a shoulder button for a speed boost.");
        NoClipSpeed = config.Bind(section, "NoClipSpeed", 400f,
            new ConfigDescription("NoClip movement speed in units per second.",
                new AcceptableValueRange<float>(50f, 3000f)));
        MovementSpeedMult = config.Bind(section, "MovementSpeedMult", 1f,
            new ConfigDescription("Horizontal run speed multiplier.",
                new AcceptableValueRange<float>(0.25f, 5f)));
    }
}