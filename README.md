# SaS1DevTools

Note: AI was used for writing some of the code in this mod

When SaSTogether is installed, changing a per-player cheat setting, or starting with one already non-default, locks quick match and random invasions while it is non-default. Turning the setting back to its default unlocks immediately. Friends can still join, and the mod works without SaSTogether.

A dedicated developer and cheat menu for Salt and Sanctuary. It is separate from the built-in
debug carousel and has its own config. The settings live in the in-game Dev Tools menu, not a
Mod Options tab.

This mod is part of the Salt and Sacrifice mod port for Salt and Sanctuary. It requires
[SaltedBepInEx](https://github.com/xamionex/SaltedBepInEx).

## Features

Per player:

- Godmode, invulnerable, infinite stamina, infinite poise, unstaggerable and one hit kill.
- Infinite jumps, extra jumps, no fall damage, NoClip and movement speed.
- NoClip speed and a speed boost while Shift or a shoulder button is held.
- Refill health, focus and stamina, edit salt and gold, and add a bonus to each attribute.

Global:

- HUD, FPS, monster info and a debug HUD.
- Show or hide players, NPCs, monsters, bosses, pickups, smashables and map entities.
- Free camera with WASD pan, Q/E speed and F/R zoom.
- Camera zoom outside freecam.
- Keybinds for the menu, freecam, HUD and zoom.

## Install

1. Install SaltedBepInEx and check that the game starts through `run_bepinex.sh`.
2. Copy `amione.SaS1DevTools.dll` into `BepInEx/plugins/SaS1DevTools/`.
3. Start the game. Open "Dev Tools" above Exit in the main or pause menu, or press F9.

Settings are in `BepInEx/config/amione.SaS1DevTools.cfg` and in the Dev Tools menu.

## Controls

- F9: toggle the menu.
- F5: toggle freecam. WASD pan, Q/E speed, F/R zoom, Ctrl coarse, Alt fine. Gamepad RS+LS.
- Both players' gamepads control the camera.
- F6: toggle the HUD. Gamepad LS+B.
- F7 and F8: zoom out and in outside freecam. Gamepad RS+D-pad left and RS+D-pad right.
- Visibility filters are changed in the menu's Visibility category.
- The menu uses the same navigation as SaS1ModOptions. The Keybinds category changes every
  binding, including the gamepad defaults.

## Limits

- Attribute bonuses are not saved. Equipment that needs the bonus can become unusable without it.
- Freecam is global. In split-screen both halves use the same view.
- Visibility filters are visual only. They do not remove collision, interaction or damage.
- Hiding pickups skips their world glint spawn, but the pickups remain collectable.
- One Hit Kill also works on bosses and NPCs you can damage. Boss phases may be skipped, and a killed NPC may stay dead in your save.
- No Fall Damage does not stop instant-death map columns.
- HUD, FPS and monster info are reasserted every frame, so these settings win over the game's
  built-in debug toggles while DevTools is loaded.
- Godmode and Invulnerable block damage events, but scripted grabs can still play.
- Strong non-freecam zoom can reveal black beyond the map edge and shift background parallax.

## Build

The `lib/` folder must contain the game and BepInEx assemblies and is ignored by git.

    mkdir -p lib
    GAME="/path/to/Salt and Sanctuary"
    cp "$GAME/Salt.exe" "$GAME/FNA.dll" "$GAME/Steamworks.NET.dll" lib/
    cp "$GAME/BepInEx/core/"*.dll lib/
    dotnet build -c Release

The release is written to `SaS1DevTools.zip`.
