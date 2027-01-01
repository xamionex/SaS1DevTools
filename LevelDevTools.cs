using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx.Configuration;
using MapEdit;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using ProjectTower;
using ProjectTower.config;
using ProjectTower.gamestate;
using ProjectTower.hud;
using ProjectTower.menu.levels;
using ProjectTower.player;

namespace SaS1DevTools;

/// <summary>
///     The Dev Tools menu. It is a plain MenuLevel that replaces the vanilla item list with a
///     custom tabbed settings browser. Draw and Update are fully overridden, but the alpha and
///     transition handling mirrors MenuLevel.Update so the level fades in and out like vanilla.
/// </summary>
public class LevelDevTools : MenuLevel
{
    private const float BasePanelHeight = 400f;
    private const float BaseTabHeight = 24f;
    private const float BaseItemHeight = 30f;
    private const float BaseFooterLine = 17f;
    private const int FooterLines = 2;
    private const int MaxTooltipLines = 2;

    // Small menu heights are raised until this many options fit.
    private const int MinVisibleRows = 3;

    // Last-position memory is shared across instances so reopening the menu returns to the
    // same mod, category and option.
    private static int _lastModIndex;
    private static readonly Dictionary<string, int> LastCatByMod = new();
    private static readonly Dictionary<string, int> LastSelectedByCat = new();

    private static readonly Action<Player> CloseCoopPlayers = CreateCloseCoopPlayers();
    private readonly List<ItemHit> _itemHitRects = [];

    // Set when the menu entered the pause host itself from normal gameplay, so closing returns
    // to gameplay instead of leaving the player on the pause screen.
    internal bool CloseToGameplay;

    private List<DevConfig> _allConfigs = [];

    private Rectangle[] _catTabHitRects = [];
    private List<string> _catTabs = [];
    private bool _ctrlHeld;
    private int _currentCatIndex;

    private int _currentModIndex;

    private int _currentPlayerId;

    private List<DevConfig> _displayedConfigs = [];

    private bool _fast;
    private int _lastInputFrame = -1;
    private Vector2 _lastMousePos;

    private Rectangle[] _modTabHitRects = [];

    private List<string> _modTabs = [];
    private Keybind.Capture _rebindCapture;

    private DevConfig _rebindingConfig;
    private int _scrollIndex;
    private int _selectedIndex;
    private bool _shiftHeld;
    private bool _switchHeld;

    private TabFocus _tabFocus = TabFocus.List;
    private int _visibleRows = 8;
    private int _lastSelectedIndex = -1;
    private int _edgeNextMs;
    private bool _edgeScrolling;
    private bool _xHeld;
    private bool _zHeld;

    public LevelDevTools()
    {
        item = [];
        hijackDraw = true;
        showParent = -1;
    }

    /// <summary>
    ///     Called before the level transition starts.
    ///     Rebuilds the tab and option lists from whatever mods registered before this point.
    /// </summary>
    public void Prepare(Player p, int parentLevel)
    {
        showParent = parentLevel;
        _currentPlayerId = p.ID;
        _rebindingConfig = null;
        _rebindCapture = null;
        _fast = false;
        _tabFocus = TabFocus.List;
        _lastInputFrame = -1;
        _switchHeld = false;
        _selectedIndex = 0;
        _scrollIndex = 0;
        _lastSelectedIndex = -1;
        _edgeNextMs = 0;
        _edgeScrolling = false;
        CloseToGameplay = false;

        var keyboard = GlobalInputMgr.ks;
        _shiftHeld = IsShift(keyboard);
        _ctrlHeld = IsCtrl(keyboard);
        _zHeld = keyboard.IsKeyDown(Keys.Z);
        _xHeld = keyboard.IsKeyDown(Keys.X);

        _allConfigs = [.. SaS1DevTools.RegisteredConfigs];
        _allConfigs.Sort(CompareConfigs);

        _modTabs = [];
        foreach (var config in _allConfigs.Where(config => !_modTabs.Contains(config.ModName)))
            _modTabs.Add(config.ModName);

        _currentModIndex = 0;
        if (SaS1DevTools.RememberLastPosition.Value && _lastModIndex >= 0 &&
            _lastModIndex < _modTabs.Count)
            _currentModIndex = _lastModIndex;

        _currentCatIndex = 0;
        RefreshDisplayedConfigs();

        
        if (!SaS1DevTools.RememberLastPosition.Value || _modTabs.Count <= 0 ||
            _currentModIndex >= _modTabs.Count) return;
        
        if (!LastCatByMod.TryGetValue(_modTabs[_currentModIndex], out var lastCat) ||
            lastCat < 0 || lastCat >= _catTabs.Count) return;
        
        _currentCatIndex = lastCat;
        RefreshDisplayedConfigs();
    }

    private static int CompareConfigs(DevConfig a,
        DevConfig b)
    {
        var result = string.Compare(a.ModName, b.ModName, StringComparison.OrdinalIgnoreCase);
        if (result != 0)
            return result;

        result = a.Order.CompareTo(b.Order);
        return result != 0 ? result : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshDisplayedConfigs()
    {
        _lastSelectedIndex = -1;
        _edgeNextMs = 0;
        _edgeScrolling = false;
        if (_modTabs.Count == 0)
        {
            _catTabs.Clear();
            _displayedConfigs.Clear();
            _selectedIndex = 0;
            _scrollIndex = 0;
            return;
        }

        if (_currentModIndex < 0)
            _currentModIndex = 0;
        if (_currentModIndex >= _modTabs.Count)
            _currentModIndex = _modTabs.Count - 1;

        var mod = _modTabs[_currentModIndex];
        _catTabs = [];
        foreach (var cfg in _allConfigs.Where(cfg => cfg.ModName == mod && !_catTabs.Contains(cfg.Category)))
            _catTabs.Add(cfg.Category);

        if (_currentCatIndex < 0)
            _currentCatIndex = 0;
        if (_currentCatIndex >= _catTabs.Count)
            _currentCatIndex = 0;

        if (_catTabs.Count == 0)
        {
            _displayedConfigs.Clear();
            _selectedIndex = 0;
            _scrollIndex = 0;
            return;
        }

        var cat = _catTabs[_currentCatIndex];
        _displayedConfigs = [.. _allConfigs.Where(cfg => cfg.ModName == mod && cfg.Category == cat)];

        var selectedIndex = 0;
        if (SaS1DevTools.RememberLastPosition.Value)
        {
            if (LastSelectedByCat.TryGetValue(mod + "/" + cat, out var last) &&
                last >= 0 && last < _displayedConfigs.Count)
                selectedIndex = last;
        }

        _selectedIndex = selectedIndex;
        _scrollIndex = 0;
        _fast = false;
    }

    private void SwitchMod(int direction)
    {
        if (_modTabs.Count == 0)
            return;

        _currentModIndex = (_currentModIndex + direction + _modTabs.Count) % _modTabs.Count;
        _lastModIndex = _currentModIndex;
        _currentCatIndex = 0;
        RememberCategory();
        RefreshDisplayedConfigs();
        EnsureVisible();
    }

    private void CycleCategories(int direction)
    {
        if (_catTabs.Count > 1)
        {
            var next = _currentCatIndex + direction;
            if (next < 0 || next >= _catTabs.Count)
            {
                SwitchMod(direction);
                return;
            }

            _currentCatIndex = next;
            RememberCategory();
            RefreshDisplayedConfigs();
            EnsureVisible();
            return;
        }

        SwitchMod(direction);
    }

    private void SwitchTab(int direction)
    {
        var hasCategories = _catTabs.Count > 1;

        if (_tabFocus == TabFocus.Mods)
            SwitchMod(direction);
        else if (hasCategories)
            CycleCategories(direction);
        else
            SwitchMod(direction);

        MenuSound.PlaySelect();
    }

    private void RememberCategory()
    {
        if (_modTabs.Count > 0 && _currentModIndex >= 0 && _currentModIndex < _modTabs.Count)
            LastCatByMod[_modTabs[_currentModIndex]] = _currentCatIndex;
    }

    private ConfigEntryBase GetActiveEntry(DevConfig config)
    {
        return config.GetEntryForPlayer(_currentPlayerId);
    }

    private static int Clamp(int value, int min, int max)
    {
        if (value < min)
            return min;
        return value > max ? max : value;
    }

    public override void Update(Player p, int id)
    {
        if (p.menuMgr.curLev == id)
        {
            if (showParent > -1)
                p.menuMgr.menuLevel[showParent].alpha = 1f;

            switch (p.menuMgr.transMode)
            {
                case 0:
                    alpha = 1f;
                    break;
                case 1:
                case 3:
                    alpha = 1f - p.menuMgr.transFrame;
                    break;
                case 2:
                case 4:
                    alpha = p.menuMgr.transFrame;
                    return;
                default:
                    return;
            }
        }
        else
        {
            alpha = 0f;
            return;
        }

        if (HUD.IsDialogActive(p))
            return;

        // Game updates normally call a menu once per frame, but several inventory paths can call the same menu manager twice.
        // Only act on the first call of each frame.
        if (MenuClock.Frame == _lastInputFrame)
            return;
        _lastInputFrame = MenuClock.Frame;

        if (_rebindCapture != null)
        {
            HandleRebindCapture(p);
            return;
        }

        if (p.menuMgr.transMode != 0)
            return;

        _currentPlayerId = p.ID;

        HandleInput(p);
    }

    private void HandleInput(Player p)
    {
        if (_allConfigs.Count == 0)
        {
            if (p.keyBCancel)
                Close(p);
            return;
        }

        if (HandleMouseInput(p))
            return;

        var switchKey = SaS1DevTools.SwitchModKeyBind;
        if (switchKey != null && _modTabs.Count > 1)
        {
            var held = switchKey.Held(GlobalInputMgr.ks, GetPlayerGamePad(p));
            switch (held)
            {
                case true when !_switchHeld:
                    _switchHeld = true;
                    SwitchMod(1);
                    MenuSound.PlaySelect();
                    return;
                case false:
                    _switchHeld = false;
                    break;
            }
        }

        var keyboard = GlobalInputMgr.ks;
        var shift = IsShift(keyboard);
        var ctrl = IsCtrl(keyboard);
        var shiftPressed = shift && !_shiftHeld;
        var ctrlPressed = ctrl && !_ctrlHeld;
        _shiftHeld = shift;
        _ctrlHeld = ctrl;

        if ((shiftPressed || ctrlPressed) && _modTabs.Count > 1)
        {
            SwitchMod(shiftPressed ? -1 : 1);
            MenuSound.PlaySelect();
            return;
        }

        if ((p.keyStatsLeft || p.keyStatsRight) && _modTabs.Count > 1)
        {
            SwitchMod(p.keyStatsRight ? 1 : -1);
            MenuSound.PlaySelect();
            return;
        }

        var z = keyboard.IsKeyDown(Keys.Z);
        var x = keyboard.IsKeyDown(Keys.X);
        var zPressed = z && !_zHeld;
        var xPressed = x && !_xHeld;
        _zHeld = z;
        _xHeld = x;

        if (zPressed || xPressed)
        {
            SwitchTab(xPressed ? 1 : -1);
            return;
        }

        if (p.keyCatLeft || p.keyCatRight)
        {
            SwitchTab(p.keyCatRight ? 1 : -1);
            return;
        }

        if (p.keyUp || p.keyDown)
        {
            var up = p.keyUp;
            switch (_tabFocus)
            {
                case TabFocus.Mods:
                    if (up)
                    {
                        if (!SaS1DevTools.WrapUp.Value || _displayedConfigs.Count == 0)
                            return;

                        _tabFocus = TabFocus.List;
                        SetSelected(_displayedConfigs.Count - 1);
                    }
                    else
                    {
                        _tabFocus = _catTabs.Count > 1 ? TabFocus.Cats : TabFocus.List;
                    }

                    MenuSound.PlaySelect();
                    EnsureVisible();
                    return;

                case TabFocus.Cats:
                    _tabFocus = up ? TabFocus.Mods : TabFocus.List;
                    MenuSound.PlaySelect();
                    return;

                case TabFocus.List:
                    if (_displayedConfigs.Count == 0)
                        return;

                    if (up && _selectedIndex == 0)
                    {
                        _tabFocus = _catTabs.Count > 1 ? TabFocus.Cats : TabFocus.Mods;
                        MenuSound.PlaySelect();
                        return;
                    }

                    break;
            }

            if (_displayedConfigs.Count == 0)
                return;

            if (up)
            {
                if (_selectedIndex > 0)
                    SetSelected(_selectedIndex - 1);
                else if (SaS1DevTools.WrapUp.Value)
                    SetSelected(_displayedConfigs.Count - 1);
                else
                    return;
            }
            else
            {
                if (_selectedIndex < _displayedConfigs.Count - 1)
                    SetSelected(_selectedIndex + 1);
                else if (SaS1DevTools.WrapDown.Value)
                    SetSelected(0);
                else
                    return;
            }

            _fast = false;
            MenuSound.PlaySelect();
            EnsureVisible();
            return;
        }

        if (p.keyBCancel)
        {
            Close(p);
            return;
        }

        if (_displayedConfigs.Count == 0)
            return;

        var config = _displayedConfigs[_selectedIndex];

        if (config.IsAction)
        {
            if (!p.keyAccept) return;
            
            config.Action();
            MenuSound.PlayAccept();

            return;
        }

        // Backspace and the controller X button both raise keyXInfo.
        // Keyboard Tab also raises it, but that case was consumed by the tab handling above.
        if (p.keyXInfo)
        {
            ResetOption(config);
            MenuSound.PlaySelect();
            return;
        }

        if (config.IsKeybind)
        {
            if (p.keyAccept)
            {
                BeginRebind(p, config);
                return;
            }

            if (p.keyYToggle)
            {
                config.Keybind.ToggleEnabled();
                MenuSound.PlaySelect();
                return;
            }
        }

        if (p.keyAccept)
        {
            if (config.IsKeybind)
                return;

            if (IsBool(config) || IsEnumOrList(config))
            {
                ChangeValue(config, true, false);
                return;
            }

            _fast = !_fast;
            MenuSound.PlaySelect();
            return;
        }

        if (!p.keyLeft && !p.keyRight) return;
        
        if (config.IsKeybind)
            return;

        ChangeValue(config, p.keyRight, _fast);
    }

    private bool HandleMouseInput(Player p)
    {
        if (p.ID != GameStateManager.mainPlayerIdx)
            return false;

        var mouse = MouseMgr.mLoc;
        var moved = mouse != _lastMousePos;
        _lastMousePos = mouse;

        var leftClick = MouseMgr.isClick;
        var rightClick = MouseMgr.isRightClick;

        if (MouseMgr.isScrollUp > 0f || MouseMgr.isScrollDown > 0f)
        {
            var up = MouseMgr.isScrollUp > 0f;
            MouseMgr.isScrollUp = 0f;
            MouseMgr.isScrollDown = 0f;

            if (_displayedConfigs.Count > 0)
            {
                var rows = Math.Max(1, _visibleRows);
                var maxScroll = Math.Max(0, _displayedConfigs.Count - rows);
                _scrollIndex = Clamp(_scrollIndex + (up ? 1 : -1), 0, maxScroll);
                _tabFocus = TabFocus.List;
                _fast = false;
                _edgeNextMs = unchecked(Environment.TickCount + 140);
            }

            return true;
        }

        if (!MouseMgr.isActive)
            return false;

        if (leftClick && _modTabHitRects != null)
            for (var t = 0; t < _modTabHitRects.Length && t < _modTabs.Count; t++)
            {
                if (!PointInRect(mouse, _modTabHitRects[t]))
                    continue;

                MouseMgr.isClick = false;
                if (t != _currentModIndex)
                {
                    _currentModIndex = t;
                    _lastModIndex = t;
                    _currentCatIndex = 0;
                    RememberCategory();
                    RefreshDisplayedConfigs();
                    MenuSound.PlaySelect();
                }

                _tabFocus = TabFocus.Mods;
                EnsureVisible();
                return true;
            }

        if (leftClick && _catTabHitRects != null)
            for (var t = 0; t < _catTabHitRects.Length && t < _catTabs.Count; t++)
            {
                if (!PointInRect(mouse, _catTabHitRects[t]))
                    continue;

                MouseMgr.isClick = false;
                if (t != _currentCatIndex)
                {
                    _currentCatIndex = t;
                    RememberCategory();
                    RefreshDisplayedConfigs();
                    MenuSound.PlaySelect();
                }

                _tabFocus = TabFocus.Cats;
                EnsureVisible();
                return true;
            }

        if (moved && !leftClick && !rightClick)
        {
            if (_catTabHitRects != null && _catTabs.Count > 1)
                for (var t = 0; t < _catTabHitRects.Length && t < _catTabs.Count; t++)
                    if (PointInRect(mouse, _catTabHitRects[t]))
                    {
                        _tabFocus = TabFocus.Cats;
                        return false;
                    }

            if (_modTabHitRects != null)
                for (var t = 0; t < _modTabHitRects.Length && t < _modTabs.Count; t++)
                    if (PointInRect(mouse, _modTabHitRects[t]))
                    {
                        _tabFocus = TabFocus.Mods;
                        return false;
                    }
        }

        foreach (var hit in _itemHitRects.Where(hit => PointInRect(mouse, hit.Rect)))
        {
            var hoverMoved = moved || _edgeScrolling;
            switch (hoverMoved)
            {
                case true when hit.Index != _selectedIndex:
                    SetSelected(hit.Index);
                    _tabFocus = TabFocus.List;
                    MenuSound.PlaySelect();
                    break;
                case true:
                    _tabFocus = TabFocus.List;
                    break;
            }

            switch (leftClick)
            {
                case false when !rightClick:
                    return false;
                case true:
                    MouseMgr.isClick = false;
                    break;
            }

            if (rightClick)
                MouseMgr.isRightClick = false;

            if (hit.Index != _selectedIndex)
            {
                SetSelected(hit.Index);
                _tabFocus = TabFocus.List;
            }

            if (_displayedConfigs.Count == 0)
                return true;

            var config = _displayedConfigs[_selectedIndex];
            if (config.IsAction)
            {
                if (leftClick)
                {
                    config.Action();
                    MenuSound.PlayAccept();
                }

                EnsureVisible();
                return true;
            }

            if (config.IsKeybind)
            {
                if (leftClick)
                {
                    BeginRebind(p, config);
                }
                else
                {
                    config.Keybind.ResetToDefault();
                    MenuSound.PlaySelect();
                }
            }
            else
            {
                ChangeValue(config, leftClick, _fast);
            }

            EnsureVisible();
            return true;
        }

        return false;
    }

    private static bool PointInRect(Vector2 point, Rectangle rect)
    {
        return point.X > rect.X && point.X < rect.Right && point.Y > rect.Y && point.Y < rect.Bottom;
    }

    // A player without a controller gets none, and Player 1 gets none while sharing a controller with the co-op player, because the game gives a shared controller to the co-op player.
    private static GamePadState GetPlayerGamePad(Player p)
    {
        var index = p.gamepadIdx;
        if (index is < 0 or > 3 ||
            GameStateManager.IsGamepadUsedByCoopPlayer(p.ID == GameStateManager.mainPlayerIdx ? 0 : 1, index))
            return default;

        return GamePad.GetState((PlayerIndex)index);
    }

    private void SetSelected(int index)
    {
        if (_displayedConfigs.Count == 0)
        {
            _selectedIndex = 0;
            return;
        }

        _selectedIndex = Clamp(index, 0, _displayedConfigs.Count - 1);

        if (_modTabs.Count > 0 && _currentModIndex < _modTabs.Count &&
            _catTabs.Count > 0 && _currentCatIndex < _catTabs.Count)
            LastSelectedByCat[_modTabs[_currentModIndex] + "/" + _catTabs[_currentCatIndex]] =
                _selectedIndex;
    }

    private void EnsureVisible()
    {
        if (_displayedConfigs.Count == 0)
        {
            _scrollIndex = 0;
            return;
        }

        var rows = Math.Max(1, _visibleRows);
        if (_selectedIndex < _scrollIndex)
            _scrollIndex = _selectedIndex;
        if (_selectedIndex >= _scrollIndex + rows)
            _scrollIndex = _selectedIndex - rows + 1;

        var maxScroll = Math.Max(0, _displayedConfigs.Count - rows);
        _scrollIndex = Clamp(_scrollIndex, 0, maxScroll);
    }

    internal void Close(Player p)
    {
        if (CloseToGameplay)
        {
            CloseToGameplay = false;
            LeaveToGameplay(p);
            return;
        }

        // In game, PlayerInv.Update already plays the cancel sound for keyBCancel while the inventory menu is open, so only the main menu path needs an explicit sound.
        if (GameStateManager.gameState != 1)
            MenuSound.PlayCancel();

        var parent = showParent;
        if (parent >= 0 && parent < p.menuMgr.menuLevel.Length)
            p.menuMgr.DoLevelTrans(parent);
    }

    private void LeaveToGameplay(Player p)
    {
        var parent = showParent;
        if (parent < 0 || parent >= p.menuMgr.menuLevel.Length)
            parent = 17;

        p.playerInv.invPicker.active = false;
        p.playerInv.invPicker.category = 0;
        p.playerInv.invPicker.alpha = 0f;
        p.playerInv.selCategory = 0;
        p.playerInv.pickMode = 0;
        p.playerInv.alpha = 0f;
        p.playerInv.active = false;

        foreach (var menuLevel in p.menuMgr.menuLevel)
            menuLevel.alpha = 0f;

        p.menuMgr.curLev = parent;
        p.menuMgr.transMode = 0;
        p.menuMgr.transFrame = 0f;

        CloseCoopPlayers(p);
    }

    private static Action<Player> CreateCloseCoopPlayers()
    {
        try
        {
            var method = typeof(PlayerMgr).GetMethod("CloseCoopPlayers",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (method == null)
                return null;

            return (Action<Player>)Delegate.CreateDelegate(typeof(Action<Player>), method);
        }
        catch
        {
            return null;
        }
    }

    private void BeginRebind(Player p, DevConfig config)
    {
        _rebindingConfig = config;
        _rebindCapture = new Keybind.Capture(GlobalInputMgr.ks, GetPlayerGamePad(p));
        MenuSound.PlayAccept();
    }

    private void HandleRebindCapture(Player p)
    {
        var keyboard = GlobalInputMgr.ks;
        _shiftHeld = IsShift(keyboard);
        _ctrlHeld = IsCtrl(keyboard);
        _zHeld = keyboard.IsKeyDown(Keys.Z);
        _xHeld = keyboard.IsKeyDown(Keys.X);

        if (keyboard.IsKeyDown(Keys.Escape))
        {
            EndRebind();
            if (GameStateManager.gameState != 1)
                MenuSound.PlayCancel();
            return;
        }

        if (!_rebindCapture.Poll(keyboard, GetPlayerGamePad(p), _rebindingConfig.Keybind)) return;
        
        _rebindingConfig.Keybind.Save();
        EndRebind();
        MenuSound.PlayAccept();
    }

    private void EndRebind()
    {
        _rebindingConfig = null;
        _rebindCapture = null;
    }

    private void ResetOption(DevConfig config)
    {
        if (config == null || config.IsAction || config.IsLive)
            return;

        if (config.IsKeybind)
        {
            config.Keybind.ResetToDefault();
            return;
        }

        var entry = GetActiveEntry(config);
        entry.BoxedValue = config.GlobalEntry.DefaultValue;
        entry.ConfigFile.Save();
        _fast = false;
    }

    private void ChangeValue(DevConfig config, bool increase, bool fast)
    {
        if (config == null)
            return;

        if (config.IsAction)
        {
            config.Action();
            MenuSound.PlayAccept();
            return;
        }

        if (config.IsLive)
        {
            if (config.LiveGet() is not { } live)
                return;
            var change = (long)(config.Step * (fast ? 10.0 : 1.0)) * (increase ? 1 : -1);
            config.LiveSet((int)Math.Max(0L, Math.Min(int.MaxValue, live + change)));
            MenuSound.PlaySelect();
            return;
        }

        var entry = GetActiveEntry(config);
        if (entry == null)
            return;

        if (entry.SettingType == typeof(bool))
        {
            entry.BoxedValue = !(bool)entry.BoxedValue;
        }
        else if (entry.SettingType.IsEnum)
        {
            CycleEnum(entry, increase);
        }
        else if (entry.SettingType == typeof(string))
        {
            if (!CycleString(config, entry, increase))
                return;
        }
        else if (IsNumeric(entry.SettingType))
        {
            StepNumber(config, entry, increase, fast);
        }
        else
        {
            return;
        }

        entry.ConfigFile.Save();
        MenuSound.PlaySelect();
    }

    private static bool IsNumeric(Type type)
    {
        return type == typeof(int) || type == typeof(long) || type == typeof(short) ||
               type == typeof(byte) || type == typeof(uint) || type == typeof(ulong) ||
               type == typeof(ushort) || type == typeof(sbyte) || type == typeof(float) ||
               type == typeof(double) || type == typeof(decimal);
    }

    private static void CycleEnum(ConfigEntryBase entry, bool forward)
    {
        var values = Enum.GetValues(entry.SettingType);
        if (values.Length == 0)
            return;

        var index = Array.IndexOf(values, entry.BoxedValue);
        if (index < 0)
            index = 0;
        else
            index = forward ? (index + 1) % values.Length : (index - 1 + values.Length) % values.Length;

        entry.BoxedValue = values.GetValue(index);
    }

    private bool CycleString(DevConfig config, ConfigEntryBase entry,
        bool forward)
    {
        var values = config.AcceptableValues;
        if (values == null || values.Length == 0)
            return false;

        var current = entry.BoxedValue as string;
        var index = Array.IndexOf(values, current);
        if (index < 0)
            index = 0;
        else
            index = forward ? (index + 1) % values.Length : (index - 1 + values.Length) % values.Length;

        entry.BoxedValue = values[index];
        return true;
    }

    private void StepNumber(DevConfig config, ConfigEntryBase entry,
        bool increase, bool fast)
    {
        double current;
        try
        {
            current = Convert.ToDouble(entry.BoxedValue, CultureInfo.InvariantCulture);
        }
        catch
        {
            return;
        }

        var step = GetStep(entry.SettingType, config);
        var next = current + step * (increase ? 1.0 : -1.0) * (fast ? 10.0 : 1.0);

        double min;
        double max;
        if (TryGetRange(entry, out min, out max))
        {
            if (next < min)
                next = min;
            if (next > max)
                next = max;
        }

        object value;
        try
        {
            value = Convert.ChangeType(next, entry.SettingType, CultureInfo.InvariantCulture);
        }
        catch
        {
            return;
        }

        entry.BoxedValue = value;
    }

    private static double GetStep(Type type, DevConfig config)
    {
        if (config != null && config.Step > 0.0)
            return config.Step;

        if (type == typeof(float) || type == typeof(double) || type == typeof(decimal))
        {
            return config != null && config.IsPercent ? 0.01 : 0.05;
        }

        return 1.0;
    }

    private static bool TryGetRange(ConfigEntryBase entry, out double min, out double max)
    {
        min = 0.0;
        max = 0.0;

        var acceptable = entry.Description.AcceptableValues;
        if (acceptable == null)
            return false;

        var type = acceptable.GetType();
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(AcceptableValueRange<>))
            return false;

        try
        {
            var minProperty = type.GetProperty("MinValue");
            var maxProperty = type.GetProperty("MaxValue");
            if (minProperty == null || maxProperty == null)
                return false;

            min = Convert.ToDouble(minProperty.GetValue(acceptable, null), CultureInfo.InvariantCulture);
            max = Convert.ToDouble(maxProperty.GetValue(acceptable, null), CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool IsBool(DevConfig config)
    {
        if (config == null || config.IsAction)
            return false;

        var entry = GetActiveEntry(config);
        return entry != null && entry.SettingType == typeof(bool);
    }

    private bool IsEnumOrList(DevConfig config)
    {
        if (config == null || config.IsAction)
            return false;

        var entry = GetActiveEntry(config);
        if (entry == null)
            return false;

        if (entry.SettingType.IsEnum)
            return true;

        return entry.SettingType == typeof(string) && config.AcceptableValues != null &&
               config.AcceptableValues.Length > 0;
    }

    private bool IsNumericConfig(DevConfig config)
    {
        if (config == null || config.IsAction || config.IsKeybind || IsBool(config) || IsEnumOrList(config))
            return false;
        if (config.IsLive)
            return true;

        var entry = GetActiveEntry(config);
        return entry != null && IsNumeric(entry.SettingType);
    }

    private string FormatValue(DevConfig config)
    {
        if (config.IsAction)
            return "Press Accept";

        if (config.IsKeybind)
        {
            return _rebindingConfig == config ? "Press input... (Esc cancels)" : config.Keybind.DisplayString();
        }

        if (config.IsLive)
            return config.LiveGet()?.ToString(CultureInfo.InvariantCulture) ?? "Not in game";

        var entry = GetActiveEntry(config);
        if (entry == null)
            return "None";
        if (entry.SettingType == typeof(bool))
            return (bool)entry.BoxedValue ? "On" : "Off";

        if (entry.SettingType == typeof(float))
        {
            var value = Convert.ToSingle(entry.BoxedValue, CultureInfo.InvariantCulture);
            if (config.IsPercent)
                return Math.Round(value * 100f).ToString(CultureInfo.InvariantCulture) + "%";

            var step = config.Step;
            if (step >= 1.0)
                return value.ToString("F0", CultureInfo.InvariantCulture);
            if (step >= 0.1)
                return value.ToString("F1", CultureInfo.InvariantCulture);
            return value.ToString("F2", CultureInfo.InvariantCulture);
        }

        if (entry.SettingType == typeof(double) || entry.SettingType == typeof(decimal))
        {
            var value = Convert.ToDouble(entry.BoxedValue, CultureInfo.InvariantCulture);
            return config.IsPercent
                ? Math.Round(value * 100.0).ToString(CultureInfo.InvariantCulture) + "%"
                : value.ToString("F2", CultureInfo.InvariantCulture);
        }

        if (entry.SettingType == typeof(string) && config.AcceptableValues != null &&
            config.AcceptableValues.Length > 0)
        {
            var current = entry.BoxedValue as string;
            var index = Array.IndexOf(config.AcceptableValues, current);
            var position = index >= 0 ? index + 1 : 1;
            return (current ?? "None") + " (" + position + "/" + config.AcceptableValues.Length + ")";
        }

        var boxed = entry.BoxedValue;
        return boxed == null ? "None" : boxed.ToString();
    }

    public override void Draw(Player p, float scale, Rectangle dRect)
    {
        if (alpha <= 0f)
            return;

        var panel = GetPanelRect(dRect, p, out var s);
        var pad = Math.Max(4, (int)(8f * s));

        var inner = new Rectangle(panel.X + pad, panel.Y + pad, panel.Width - pad * 2,
            panel.Height - pad * 2);
        if (inner.Width < 40 || inner.Height < 40)
            return;

        var description = SelectedDescription();
        var tooltipLineHeight = Math.Max(10, (int)(BaseFooterLine * s));
        var tooltipLines = WrapText(description, 0.40f * s, panel.Width - 20f * s, p, MaxTooltipLines);
        var tooltipHeight = tooltipLines.Length == 0 ? 0 : tooltipLines.Length * tooltipLineHeight + (int)(22f * s);
        var tooltipGap = Math.Max(4, (int)(8f * s));
        var tooltipOverflow = panel.Bottom + tooltipGap + tooltipHeight - (int)ScrollManager.screenSize.Y;
        if (tooltipOverflow > 0)
        {
            var shift = Math.Min(tooltipOverflow, Math.Max(0, panel.Y - 8));
            panel.Y -= shift;
            inner.Y -= shift;
        }

        SpriteTools.sprite.Draw(Game1.nullTex, panel,
            new Color(0.02f, 0.02f, 0.03f, 0.94f * alpha));
        InterfaceRender.DrawRect(panel, alpha, 1);

        var tabHeight = Math.Max(14, (int)(BaseTabHeight * s));
        var gap = Math.Max(1, (int)(3f * s));
        var y = inner.Y;

        if (_modTabs.Count == 0)
        {
            DrawText("No settings registered.", new Vector2(inner.Center.X, inner.Center.Y),
                new Color(0.8f, 0.8f, 0.8f, alpha), 0.55f * s, 1, inner.Width, p);
            return;
        }

        PrepareTabHitRects();

        DrawTabs(_modTabs, _currentModIndex, _tabFocus == TabFocus.Mods, inner, ref y, tabHeight,
            s, p, _modTabHitRects);

        if (_catTabs.Count > 1)
        {
            y += gap;
            DrawTabs(_catTabs, _currentCatIndex, _tabFocus == TabFocus.Cats, inner, ref y,
                tabHeight, s, p, _catTabHitRects);
        }

        y += gap;

        var keyboard = IsKeyboardActive(p);
        var footerHeight = Math.Max(30, (int)((BaseFooterLine * FooterLines + 6f) * s));
        var footerTop = inner.Bottom - footerHeight;
        var listTop = y;
        var listBottom = footerTop - gap;
        var listHeight = Math.Max(0, listBottom - listTop);
        var rowHeight = Math.Max(14, (int)(BaseItemHeight * s));
        _visibleRows = Math.Max(1, listHeight / rowHeight);

        if (_selectedIndex != _lastSelectedIndex)
        {
            _lastSelectedIndex = _selectedIndex;
            EnsureVisible();
        }

        var maxScroll = Math.Max(0, _displayedConfigs.Count - _visibleRows);
        _scrollIndex = Clamp(_scrollIndex, 0, maxScroll);

        _edgeScrolling = false;
        if (MouseMgr.isActive && _rebindCapture == null && _displayedConfigs.Count > _visibleRows)
        {
            var mouse = MouseMgr.mLoc;
            if (mouse.X > inner.X && mouse.X < inner.Right)
            {
                var band = Math.Max(16, rowHeight * 3 / 2);
                var dir = 0;
                if (mouse.Y >= listTop && mouse.Y <= listTop + band)
                    dir = -1;
                else if (mouse.Y >= listBottom - band && mouse.Y <= listBottom)
                    dir = 1;

                if (dir != 0)
                {
                    _edgeScrolling = true;
                    var now = Environment.TickCount;
                    if (unchecked(now - _edgeNextMs) >= 0)
                    {
                        _scrollIndex = Clamp(_scrollIndex + dir, 0, maxScroll);
                        _edgeNextMs = unchecked(now + 140);
                    }
                }
            }
        }
        if (!_edgeScrolling)
            _edgeNextMs = 0;

        _itemHitRects.Clear();
        var listWidth = inner.Width;
        var showScrollbar = _displayedConfigs.Count > _visibleRows;
        if (showScrollbar)
            listWidth -= Math.Max(3, (int)(5f * s));

        for (var i = _scrollIndex; i < _displayedConfigs.Count && i < _scrollIndex + _visibleRows; i++)
        {
            var rowY = listTop + (i - _scrollIndex) * rowHeight;
            var row = new Rectangle(inner.X, rowY, listWidth, rowHeight);
            _itemHitRects.Add(new ItemHit { Index = i, Rect = row });

            var isSelected = i == _selectedIndex;
            if (isSelected)
            {
                SpriteTools.sprite.Draw(Game1.nullTex, row,
                    new Color(0.95f, 0.85f, 0.55f, 0.16f * alpha));
                if (_tabFocus == TabFocus.List)
                    InterfaceRender.DrawRect(row, 0.8f * alpha, 1);
            }

            var config = _displayedConfigs[i];
            var color = isSelected
                ? new Color(1f, 0.9f, 0.4f, alpha)
                : new Color(0.88f, 0.88f, 0.88f, alpha);

            var valueWidth = (int)(listWidth * 0.42f);
            var nameWidth = listWidth - valueWidth - (int)(16f * s);
            var size = 0.55f * s;
            var textY = row.Y + row.Height * 0.5f;

            DrawText(config.DisplayName, new Vector2(row.X + 8f * s, textY), color, size, 0,
                nameWidth, p);
            DrawText(FormatValue(config), new Vector2(row.Right - 8f * s, textY), color, size, 2,
                valueWidth, p);
        }

        if (showScrollbar && _displayedConfigs.Count > 0)
        {
            var trackX = inner.Right - Math.Max(2, (int)(3f * s));
            var trackHeight = listHeight;
            var thumbHeight = Math.Max((int)(8f * s),
                trackHeight * _visibleRows / _displayedConfigs.Count);
            var remaining = Math.Max(1, _displayedConfigs.Count - _visibleRows);
            var thumbY = listTop + (trackHeight - thumbHeight) * _scrollIndex / remaining;
            SpriteTools.sprite.Draw(Game1.nullTex, new Rectangle(trackX, thumbY, 2, thumbHeight),
                new Color(1f, 1f, 1f, 0.35f * alpha));
        }

        DrawFooter(inner, footerTop, s, p, keyboard);
        DrawTooltip(panel, tooltipLines, tooltipLineHeight, s, p);
    }

    private string SelectedDescription()
    {
        if (_displayedConfigs.Count == 0 || _selectedIndex < 0 || _selectedIndex >= _displayedConfigs.Count)
        {
            return string.Empty;
        }
        var entry = GetActiveEntry(_displayedConfigs[_selectedIndex]);
        return entry?.Description?.Description ?? string.Empty;
    }

    private void DrawTooltip(Rectangle panel, string[] lines, int lineHeight, float s, Player p)
    {
        if (lines.Length == 0)
        {
            return;
        }
        var pad = (int)(10f * s);
        var height = lines.Length * lineHeight + (int)(22f * s);
        var y = panel.Bottom + (int)(8f * s);
        var bottom = (int)ScrollManager.screenSize.Y - 8;
        if (y + height > bottom)
        {
            y = Math.Max(8, bottom - height);
        }
        var box = new Rectangle(panel.X, y, panel.Width, height);
        SpriteTools.sprite.Draw(Game1.nullTex, box, new Color(0f, 0f, 0f, 0.82f * alpha));
        InterfaceRender.DrawRect(box, alpha * 0.9f, 1);
        for (var i = 0; i < lines.Length; i++)
        {
            DrawText(lines[i], new Vector2(box.X + pad, y + (int)(18f * s) + i * lineHeight),
                new Color(0.92f, 0.9f, 0.82f, alpha), 0.40f * s, 0, box.Width - pad * 2, p);
        }
    }

    /// <summary>
    ///     The panel and the scale of its text and spacing.
    ///     The width and height options only change the panel.
    /// </summary>
    private Rectangle GetPanelRect(Rectangle dRect, Player p, out float s)
    {
        if (dRect is { Width: > 0, Height: > 0 })
        {
            s = Math.Max(0.5f, dRect.Height / BasePanelHeight);
            return dRect;
        }

        var hd = ScrollManager.GetHdFactor();
        var defaultHeight = 600f * hd;
        s = Math.Max(0.5f, Math.Min(defaultHeight, ScrollManager.screenSize.Y - 40f) / BasePanelHeight);

        var width = Math.Min(760f * hd * SaS1DevTools.MenuWidth.Value, ScrollManager.screenSize.X - 40f);
        // The description is drawn below the panel and needs its own space.
        var maxHeight = ScrollManager.screenSize.Y - 16f - (BaseFooterLine * MaxTooltipLines + 22f + 8f) * s;
        var height = Math.Min(maxHeight,
            Math.Max(defaultHeight * SaS1DevTools.MenuHeight.Value, GetMinHeight(width, s, p)));

        var x = (int)((ScrollManager.screenSize.X - width) / 2f);
        var y = (int)((ScrollManager.screenSize.Y - height) / 2f);
        return new Rectangle(x, y, (int)width, (int)height);
    }

    /// <summary>
    ///     Panel height that leaves room for a few options.
    ///     Uses the mod with the most tab rows so the menu does not change size when switching mods.
    /// </summary>
    private float GetMinHeight(float width, float s, Player p)
    {
        var innerWidth = width - 16f * s;
        var tabRows = CountTabRows(_modTabs, innerWidth, s, p) + _allConfigs.GroupBy(config => config.ModName)
            .Select(mod => mod.Select(config => config.Category).Distinct().ToList())
            .Where(cats => cats.Count > 1)
            .Select(cats => CountTabRows(cats, innerWidth, s, p))
            .DefaultIfEmpty(0).Max();

        // The padding is 8 on both sides, and there are 3 gaps of 3 between the tabs, the list and the footer.
        return (16f + 9f + tabRows * BaseTabHeight + MinVisibleRows * BaseItemHeight +
                BaseFooterLine * FooterLines + 6f) * s + tabRows;
    }

    /// <summary>
    ///     Number of rows that DrawTabs needs.
    /// </summary>
    private static int CountTabRows(List<string> tabs, float innerWidth, float s, Player p)
    {
        var rows = 1;
        var x = 0f;
        foreach (var tab in tabs)
        {
            var width = MeasureTab(tab, s, p);
            if (x + width > innerWidth && x > 0f)
            {
                x = 0f;
                rows++;
            }

            x += width + 2f * s;
        }

        return rows;
    }

    private static float MeasureTab(string tab, float s, Player p)
    {
        return Measure(tab, 0.5f * s, p) + 16f * s;
    }

    private void PrepareTabHitRects()
    {
        if (_modTabHitRects.Length != _modTabs.Count)
            _modTabHitRects = new Rectangle[_modTabs.Count];
        if (_catTabHitRects.Length != _catTabs.Count)
            _catTabHitRects = new Rectangle[_catTabs.Count];
    }

    private void DrawTabs(List<string> tabs, int selectedIndex, bool focused, Rectangle inner,
        ref int y, int tabHeight, float s, Player p, Rectangle[] hitRects)
    {
        if (tabs.Count == 0)
            return;

        var fontSize = 0.5f * s;
        float x = inner.X;

        for (var t = 0; t < tabs.Count; t++)
        {
            var width = MeasureTab(tabs[t], s, p);
            if (x + width > inner.Right && x > inner.X)
            {
                x = inner.X;
                y += tabHeight + 1;
            }

            var rect = new Rectangle((int)x, y, (int)width, tabHeight);
            if (t < hitRects.Length)
                hitRects[t] = rect;

            var isSelected = t == selectedIndex;
            var color = isSelected
                ? new Color(1f, 0.9f, 0.4f, alpha)
                : new Color(0.65f, 0.65f, 0.65f, alpha);

            if (isSelected)
            {
                SpriteTools.sprite.Draw(Game1.nullTex, rect,
                    new Color(1f, 0.9f, 0.4f, 0.12f * alpha));
                SpriteTools.sprite.Draw(Game1.nullTex,
                    new Rectangle(rect.X, rect.Bottom - 1, rect.Width, 1),
                    new Color(1f, 0.9f, 0.4f, 0.8f * alpha));
            }

            if (focused && isSelected)
                InterfaceRender.DrawRect(rect, 0.6f * alpha, 1);

            DrawText(tabs[t], new Vector2(rect.Center.X, rect.Center.Y), color,
                fontSize, 1, rect.Width - 4, p);

            x += width + 2f * s;
        }

        y += tabHeight;
    }

    private void DrawFooter(Rectangle inner, int footerTop, float s, Player p, bool keyboard)
    {
        var line = BaseFooterLine * s;
        var size = 0.45f * s;
        var y = footerTop + line * 0.7f;
        var left = inner.X + 4f * s;
        var width = inner.Width - 8f * s;

        var selectedConfig = _displayedConfigs.Count > 0 && _selectedIndex >= 0 &&
                             _selectedIndex < _displayedConfigs.Count
            ? _displayedConfigs[_selectedIndex]
            : null;

        var controls1 = keyboard
            ? "Shift/Ctrl: Mod Tabs   |   Tab/Z/X: Tabs"
            : "[lt]  [rt]: Mod Tabs   |   [lb]  [rb]: Tabs";

        var fastHint = "Fast (" + (_fast ? "On" : "Off") + ")";
        var controls2 = IsNumericConfig(selectedConfig)
            ? keyboard
                ? "Enter: " + fastHint + "   |   Backspace: Reset   |   Esc: Back"
                : "[a] : " + fastHint + "   |   [x] : Reset   |   [b] : Back"
            : keyboard
                ? "Enter: Change   |   Backspace: Reset   |   Esc: Back"
                : "[a] : Change   |   [x] : Reset   |   [b] : Back";

        // Tab switching uses the hardcoded shoulder and trigger buttons, so draw those glyphs
        // statically. Resolving them through the player's keybinds (replaceIcons = 6) can show
        // an unrelated button after a remap.
        DrawText(controls1, new Vector2(left, y),
            new Color(0.68f, 0.68f, 0.68f, alpha), size, 0, width, p, 0);
        y += line;

        DrawText(controls2, new Vector2(left, y),
            new Color(0.68f, 0.68f, 0.68f, alpha), size, 0, width, p,
            keyboard ? 1 : 6);
    }

    private static string[] WrapText(string text, float size, float maxWidth, Player p, int maxLines)
    {
        if (string.IsNullOrEmpty(text) || maxLines <= 0 || maxWidth <= 0f)
            return [];

        var words = text.Split([' '], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return [];

        var lines = new List<string>();
        var current = "";
        var i = 0;
        var overflow = false;

        while (i < words.Length)
        {
            if (lines.Count == maxLines)
            {
                overflow = true;
                break;
            }

            var candidate = current.Length == 0 ? words[i] : current + " " + words[i];
            if (current.Length == 0 || Measure(candidate, size, p) <= maxWidth)
            {
                current = candidate;
                i++;
            }
            else
            {
                lines.Add(current);
                current = "";
            }
        }

        if (current.Length > 0)
        {
            if (lines.Count < maxLines)
                lines.Add(current);
            else
                overflow = true;
        }

        if (i < words.Length)
            overflow = true;

        if (overflow && lines.Count > 0)
            lines[lines.Count - 1] += "...";

        return [.. lines];
    }

    private static bool IsKeyboardActive(Player p)
    {
        if (p == null || p.ID < 0 || InputMgr.inputProfile == null ||
            p.ID >= InputMgr.inputProfile.Length || InputMgr.inputProfile[p.ID] == null)
            return false;

        return InputMgr.inputProfile[p.ID].keyMouseEnable;
    }

    private static bool IsShift(KeyboardState keyboard)
    {
        return keyboard.IsKeyDown(Keys.LeftShift) || keyboard.IsKeyDown(Keys.RightShift);
    }

    private static bool IsCtrl(KeyboardState keyboard)
    {
        return keyboard.IsKeyDown(Keys.LeftControl) || keyboard.IsKeyDown(Keys.RightControl);
    }

    private static float Measure(string text, float size, Player p)
    {
        return Text.GetStringSpace(new StringBuilder(text), size * 0.8f, p, 1);
    }

    private static void DrawText(string text, Vector2 position, Color color, float size, int align,
        float maxLength, Player p, int replaceIcons = 1)
    {
        Text.DrawText(new StringBuilder(text ?? ""), position, color, size, align, maxLength, p,
            replaceIcons);
    }

    private enum TabFocus
    {
        Mods,
        Cats,
        List
    }

    private struct ItemHit
    {
        public int Index;
        public Rectangle Rect;
    }
}