using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace FemReshapeEverything
{
    /// <summary>
    /// What Complicated Characters Core supports for a piece of clothing or gear, asked of CCC by reflection (a soft
    /// dependency) through its CccApi.Tags(kind, key): letters P physics, R retarget, F faces, H head tracking (when
    /// CCC finds eyes on the head), or "CCC" when all four apply. Answers are kept until CCC learns more (its TagsChanged event).
    /// </summary>
    internal static class CccSupport
    {
        private const string ApiType = "ComplicatedCharactersCore.CccApi";
        private static bool _looked;
        private static MethodInfo _tags;
        private static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Each letter's name and colour (rich-text hex), in the order the tags show them.</summary>
        internal static readonly (char Letter, string Name, string Colour)[] Letters =
        {
            ('P', "Physics", "#5fd3c6"),
            ('R', "Retarget", "#b48cff"),
            ('F', "Faces", "#ffa04d"),
            ('H', "Head tracking", "#6fb2ff"),
        };

        // The letters "CCC" stands for: all of these apply.
        private const string Full = "PRFH";
        private const string FullColour = "#8fe37a";

        /// <summary>Goes up whenever CCC learns more, so kept answers are asked again.</summary>
        internal static int Generation { get; private set; } = 1;

        /// <summary>Raised (on CCC's thread of the moment) when CCC learns more; the catalogue redraws.</summary>
        internal static event Action Changed;

        public static bool Installed
        {
            get
            {
                if (Hidden)
                {
                    return false;
                }
                Look();
                return _tags != null;
            }
        }

        /// <summary>"Disable CCC (test)" is on: Fem acts as though CCC is not installed and makes no call to it but SetMasterOff.</summary>
        internal static bool Hidden => Plugin.DisableCcc != null && Plugin.DisableCcc.Value;

        /// <summary>
        /// Tells CCC to stand down (or come back) for "Disable CCC (test)", if this CCC has the switch. Sent at start and on
        /// each change; the one call made while CCC is hidden.
        /// </summary>
        public static void SendMasterOff()
        {
            Call("SetMasterOff", Hidden);
            Plugin.Log.LogInfo(_api == null ? "CCC master switch: CCC not installed"
                : Methods.TryGetValue(new KeyValuePair<string, int>("SetMasterOff", 1), out var m) && m != null
                    ? $"CCC master switch: sent {(Hidden ? "off" : "on")}" : "CCC master switch: this CCC has none, only hidden in Fem");
        }

        /// <summary>The letters the filter offers.</summary>
        public static IEnumerable<(char Letter, string Name, string Colour)> Offered => Letters.Where(l => Full.IndexOf(l.Letter) >= 0);

        /// <summary>What CCC supports for any of the keys of one tile, letters in tag order; "" for nothing.</summary>
        public static string Of(string kind, IEnumerable<string> keys)
        {
            if (Hidden)
            {
                return "";
            }
            Look();
            if (_tags == null)
            {
                return "";
            }
            var found = new HashSet<char>();
            foreach (var key in keys.Where(k => !string.IsNullOrEmpty(k)).Distinct())
            {
                string memo = kind + "|" + key;
                if (!Known.TryGetValue(memo, out var tags))
                {
                    try
                    {
                        tags = _tags.Invoke(null, new object[] { kind, key }) as string ?? "";
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.LogWarning($"CCC tags for {key} not read: {ex.InnerException?.Message ?? ex.Message}");
                        tags = "";
                    }
                    Known[memo] = tags;
                }
                string upper = tags.ToUpperInvariant();
                if (upper.Contains("CCC"))
                {
                    found.UnionWith(Full);
                    upper = upper.Replace("CCC", "");
                }
                found.UnionWith(upper);
            }
            return new string(Letters.Select(l => l.Letter).Where(found.Contains).ToArray());
        }

        /// <summary>The tag a tile shows: "CCC" when everything applies, else the letters, each in its colour.</summary>
        public static string Tag(string letters)
        {
            if (string.IsNullOrEmpty(letters))
            {
                return "";
            }
            if (IsFull(letters))
            {
                return $"<color={FullColour}>CCC</color>";
            }
            return string.Concat(letters.Select(c => $"<color={ColourOf(c)}>{c}</color>"));
        }

        /// <summary>A tag's letters in words, for its tooltip.</summary>
        public static string Explain(string letters)
        {
            if (string.IsNullOrEmpty(letters))
            {
                return "";
            }
            // One line: the help bar under the page shows three at most.
            var names = Letters.Where(l => letters.IndexOf(l.Letter) >= 0).Select(l => $"<color={l.Colour}>{l.Letter}</color> {l.Name.ToLowerInvariant()}");
            string head = IsFull(letters) ? $"<color={FullColour}>CCC</color>: full Complicated Characters Core support" : "Complicated Characters Core support";
            return head + ": " + string.Join(", ", names) + ".";
        }

        public static bool IsFull(string letters) => !string.IsNullOrEmpty(letters) && Full.All(letters.Contains);

        private static string ColourOf(char c) => Letters.FirstOrDefault(l => l.Letter == c).Colour ?? "#ffffff";

        private static void Look()
        {
            if (_looked)
            {
                return;
            }
            _looked = true;
            try
            {
                var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(ApiType, false)).FirstOrDefault(t => t != null);
                _tags = type?.GetMethod("Tags", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string), typeof(string) }, null);
                if (_tags != null && _tags.ReturnType != typeof(string))
                {
                    _tags = null;
                }
                var changed = type?.GetEvent("TagsChanged", BindingFlags.Public | BindingFlags.Static);
                if (_tags != null && changed != null && changed.EventHandlerType == typeof(Action))
                {
                    changed.AddEventHandler(null, new Action(OnTagsChanged));
                }
                Plugin.Log.LogInfo(_tags != null ? "CCC tags: found" : "CCC tags: not found (no tags in the catalogue)");
            }
            catch (Exception ex)
            {
                _tags = null;
                Plugin.Log.LogWarning($"CCC tags not read: {ex.Message}");
            }
        }

        // CCC's switches, pause and shared gear setting (CccApi 0.4.6), all read by reflection.
        private static bool _hooksLooked;
        private static Type _api;
        private static readonly Dictionary<KeyValuePair<string, int>, MethodInfo> Methods = new Dictionary<KeyValuePair<string, int>, MethodInfo>();

        private static object Invoke(string name, params object[] args) => Hidden ? null : Call(name, args);

        private static object Call(string name, params object[] args)
        {
            if (!_hooksLooked)
            {
                _hooksLooked = true;
                _api = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(ApiType, false)).FirstOrDefault(t => t != null);
                Plugin.Log.LogInfo(_api?.GetMethod("ToggleIds") != null ? "CCC switches: found" : "CCC switches: not found");
            }
            if (_api == null)
            {
                return null;
            }
            // Looked up once per name and argument count (CccApi has no overloads), not on every call.
            var key = new KeyValuePair<string, int>(name, args.Length);
            if (!Methods.TryGetValue(key, out var method))
            {
                method = _api.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, args.Select(a => a.GetType()).ToArray(), null);
                Methods[key] = method;
            }
            if (method == null)
            {
                return null;
            }
            try
            {
                return method.Invoke(null, args);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"CCC {name}: {ex.InnerException?.Message ?? ex.Message}");
                return null;
            }
        }

        /// <summary>Whether CCC offers its switches.</summary>
        public static bool HasSwitches => Main().Length > 0;

        /// <summary>CCC's main switches (retarget, tracking, faces, physics, ...), each with its name and help.</summary>
        public static string[] Main()
        {
            if (Hidden)
            {
                return new string[0];
            }
            if (_main == null)
            {
                var ids = Invoke("ToggleIds") as string[];
                if (ids == null)
                {
                    return new string[0];
                }
                _main = ids.Where(id => Invoke("ToggleMain", id) as bool? == true).ToArray();
            }
            return _main;
        }

        private static string[] _main;

        public static string Label(string id) => Invoke("ToggleLabel", id) as string ?? id;

        public static string Help(string id) => Invoke("ToggleHelp", id) as string ?? "";

        // CCC's four systems. Its other main switches ("On bots", "On Fika players") say where the systems run, not
        // whether CCC is on, so "all" leaves them as they are.
        private static readonly string[] Systems = { "retarget", "tracking", "faces", "physics" };

        private static string[] SystemsHere() => Main().Where(m => Systems.Contains(m)).ToArray();

        /// <summary>Whether a CCC switch is on; "all" is on while any of CCC's systems is.</summary>
        public static bool Enabled(string id) =>
            id == "all" ? SystemsHere().Any(m => Enabled(m)) : Invoke("GetToggle", id) as bool? != false;

        /// <summary>Sets a CCC switch; "all" sets each of CCC's systems.</summary>
        public static void SetEnabled(string id, bool on)
        {
            foreach (var one in id == "all" ? SystemsHere() : new[] { id })
            {
                Invoke("SetToggle", one, on);
            }
        }

        /// <summary>Tells CCC the page's pose is paused or running again.</summary>
        public static void SetPaused(bool paused) => Invoke("SetPaused", paused);

        /// <summary>Gives CCC Fem's gear switch: one setting for both mods. CCC does not keep it, so it is sent at start and on each change.</summary>
        public static void SendGearReshape() => Invoke("SetGearReshape", Plugin.ReshapeGear.Value);

        private static MethodInfo _busy;
        private static bool _busyLooked;

        /// <summary>
        /// Whether CCC still has work to do on a character (its retarget, the retarget's gear fit): the loading cover waits
        /// for it. False when CCC has no such question (older CCC, or not installed).
        /// </summary>
        public static bool Busy(UnityEngine.GameObject character)
        {
            if (Hidden)
            {
                return false;
            }
            if (!_busyLooked)
            {
                _busyLooked = true;
                Invoke("ToggleIds");
                _busy = _api?.GetMethod("Busy", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(UnityEngine.GameObject) }, null);
                if (_busy != null && _busy.ReturnType != typeof(bool))
                {
                    _busy = null;
                }
                Plugin.Log.LogInfo(_busy != null ? "CCC busy check: found, the loading cover waits for CCC" : "CCC busy check: not found");
            }
            if (_busy == null || character == null)
            {
                return false;
            }
            try
            {
                return (bool)_busy.Invoke(null, new object[] { character });
            }
            catch (Exception ex)
            {
                // Not waited for this time; asked again next time (one throw does not end the wait for CCC).
                if (!_busyFailLogged)
                {
                    _busyFailLogged = true;
                    Plugin.Log.LogWarning($"CCC busy check threw, not waited for: {(ex.InnerException ?? ex).Message}");
                }
                return false;
            }
        }


        private static bool _busyFailLogged;

        private static void OnTagsChanged()
        {
            Known.Clear();
            Generation++;
            Changed?.Invoke();
        }
    }
}
