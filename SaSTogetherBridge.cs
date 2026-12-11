using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;

namespace SaS1DevTools
{
    /// <summary>
    ///     Optional bridge to SaSTogether. The public mod only knows the plugin GUID and the API
    ///     type name, so it still loads and works when SaSTogether is not installed.
    /// </summary>
    internal static class SaSTogetherBridge
    {
        private static MethodInfo _setCheatState;

        /// <summary>
        ///     Subscribes once to the config file and reports the caller's full state. The state
        ///     is active while any covered setting is non-default. The config watcher reload also
        ///     raises this event.
        /// </summary>
        public static void Hook(ConfigFile config, string owner, IDictionary<ConfigEntryBase, string> settings)
        {
            if (config == null || settings == null)
            {
                return;
            }

            config.SettingChanged += (_, args) =>
            {
                if (args.ChangedSetting != null && settings.ContainsKey(args.ChangedSetting))
                {
                    Update(owner, settings);
                }
            };

            Update(owner, settings);
        }

        private static void Update(string owner, IDictionary<ConfigEntryBase, string> settings)
        {
            string reason = null;
            foreach (KeyValuePair<ConfigEntryBase, string> pair in settings)
            {
                if (!Equals(pair.Key.BoxedValue, pair.Key.DefaultValue))
                {
                    reason = pair.Value;
                    break;
                }
            }

            SetCheatState(owner, reason != null, reason);
        }

        private static void SetCheatState(string owner, bool active, string reason)
        {
            try
            {
                if (_setCheatState == null)
                {
                    Type api = Type.GetType("SaSTogether.Api.MatchmakingGuard, LeonUzumakiX.SaSTogether", throwOnError: false);
                    _setCheatState = api?.GetMethod("SetCheatState",
                        BindingFlags.Public | BindingFlags.Static, null,
                        new[] { typeof(string), typeof(bool), typeof(string) }, null);
                }

                _setCheatState?.Invoke(null, new object[] { owner, active, reason });
            }
            catch (Exception ex)
            {
                SaS1DevTools.Instance?.Log.LogDebug("Could not notify SaSTogether: " + ex.Message);
            }
        }
    }
}
