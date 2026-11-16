// Every character body in the game, found once for all of CCC's modules instead of each one searching the scene.
// A body is picked up when the game sets it up (a postfix on PlayerBody.Init: raid players, bots, Fika players, menu
// and preview characters). In a raid the game's own player list is read as a safety net; outside a raid a slow scene
// search, which backs off by the time it takes, catches anything the postfix missed. No scene search ever runs in a raid.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using Comfort.Common;
using EFT;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace ComplicatedCharactersCore
{
    internal static class Bodies
    {
        /// <summary>Living bodies, nulls pruned each refresh. Read only.</summary>
        internal static readonly List<PlayerBody> All = new List<PlayerBody>();
        /// <summary>Goes up whenever a body is added or removed.</summary>
        internal static int Version;
        internal static string Source = "-";

        static readonly HashSet<int> Known = new HashSet<int>();
        static float _nextList, _nextSearch;
        static float _searchGap = 5f;
        static bool _patched, _missed, _started;
        static int _searchesLeft = 2;   // after start and after each scene load: two searches, then none while the set-up is followed

        internal static void Start()
        {
            SceneManager.sceneLoaded += (s, m) => { _nextSearch = Time.unscaledTime + 1f; _searchesLeft = 2; };
            try
            {
                var h = new HarmonyLib.Harmony(CccPlugin.Guid + ".bodies");
                var post = new HarmonyLib.HarmonyMethod(typeof(Bodies).GetMethod(nameof(InitPostfix), BindingFlags.Static | BindingFlags.NonPublic));
                int n = 0;
                foreach (var m in typeof(PlayerBody).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (m.Name == "Init") { h.Patch(m, postfix: post); n++; }
                _patched = n > 0;
                CccPlugin.Log.LogInfo(_patched ? $"bodies: picked up as the game sets them up ({n} set-up call(s) followed)" : "bodies: PlayerBody.Init not found, found by a slow search instead");
            }
            catch (Exception e) { CccPlugin.Log.LogWarning("bodies: set-up not followed, found by a slow search instead: " + e.Message); }
        }

        static void InitPostfix(PlayerBody __instance) => Add(__instance);

        static void Add(PlayerBody b)
        {
            if (b == null || !Known.Add(b.GetInstanceID())) return;
            All.Add(b);
            Version++;
        }

        internal static bool InRaid => Singleton<GameWorld>.Instantiated && Singleton<GameWorld>.Instance != null;

        internal static void Tick()
        {
            float now = Time.unscaledTime;
            if (now >= _nextList)
            {
                _nextList = now + 1f;
                for (int i = All.Count - 1; i >= 0; i--)
                {
                    var b = All[i];
                    if (b != null) continue;
                    All.RemoveAt(i);
                    Version++;
                }
                if (Known.Count > All.Count * 2 + 64) { Known.Clear(); foreach (var b in All) Known.Add(b.GetInstanceID()); }
                if (InRaid)
                {
                    Source = "game's player list";
                    try
                    {
                        foreach (var p in Singleton<GameWorld>.Instance.AllAlivePlayersList)
                            if (p != null && p.PlayerBody != null) Add(p.PlayerBody);
                    }
                    catch (Exception) { }
                }
            }
            // outside a raid only: a slow scene search (about 50 ms in the menus). While the set-up is followed it runs twice after
            // start and after each scene load, then not again; it keeps running, backing off by its cost, only without the set-up or
            // once a later search found a body the set-up missed.
            if (!InRaid && now >= _nextSearch)
            {
                int before = Version;
                var sw = Stopwatch.StartNew();
                foreach (var b in Object.FindObjectsOfType<PlayerBody>()) Add(b);
                sw.Stop();
                float ms = (float)sw.Elapsed.TotalMilliseconds;
                bool first = !_started;
                _started = true;
                if (_patched && !first && _searchesLeft < 2 && Version != before && !_missed)
                {
                    _missed = true;
                    CccPlugin.Log.LogWarning("bodies: the scene search found a body the set-up missed: searching every few seconds from now on");
                }
                if (_searchesLeft > 0) _searchesLeft--;
                bool keep = !_patched || _missed;
                _searchGap = keep ? Mathf.Max(_patched ? 10f : 3f, ms * 0.25f) : 5f;
                _nextSearch = keep || _searchesLeft > 0 ? now + _searchGap : float.MaxValue;
                Source = keep ? $"{(_patched ? "set-up + search" : "search")}, search {ms:0} ms every {_searchGap:0} s"
                    : $"set-up, search {ms:0} ms after a scene load only";
            }
        }

        // ------------------------------------------------------------------ who a body belongs to

        internal enum Kind { Menu, Own, Player, Bot }

        static readonly Dictionary<Type, PropertyInfo> ObservedAi = new Dictionary<Type, PropertyInfo>();

        /// <summary>Bots say so in IsAI; Fika's copies of bots run by the host say so in IsObservedAI.</summary>
        internal static bool IsBot(Player p)
        {
            if (p == null) return false;
            if (p.IsAI) return true;
            var t = p.GetType();
            if (!ObservedAi.TryGetValue(t, out var prop))
                ObservedAi[t] = prop = t.GetProperty("IsObservedAI", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            try { return prop != null && prop.GetValue(p) is bool b && b; } catch (Exception) { return false; }
        }

        static readonly Dictionary<Type, bool> FikaTypes = new Dictionary<Type, bool>();

        /// <summary>A player that Fika plays for someone else (another person, or a bot the host runs).</summary>
        internal static bool IsFika(Player p)
        {
            if (p == null || p.IsYourPlayer) return false;
            var t = p.GetType();
            if (!FikaTypes.TryGetValue(t, out var f))
            {
                var an = t.Assembly.GetName().Name ?? "";
                FikaTypes[t] = f = an.StartsWith("Fika", StringComparison.OrdinalIgnoreCase) || t.Name.StartsWith("Observed", StringComparison.Ordinal);
            }
            return f;
        }

        internal static Kind KindOf(Player p) => p == null ? Kind.Menu : p.IsYourPlayer ? Kind.Own : IsBot(p) ? Kind.Bot : Kind.Player;

        // ------------------------------------------------------------------ bones by name, from the game's skeleton

        static FieldInfo _skel, _bones;

        /// <summary>A bone of the body's skeleton by its name, from the game's own bone table (no search), or null.</summary>
        internal static Transform Bone(PlayerBody body, string name)
        {
            if (body == null) return null;
            try
            {
                if (_skel == null) _skel = typeof(PlayerBody).GetField("SkeletonRootJoint", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var sk = _skel?.GetValue(body);
                if (sk == null) return null;
                if (_bones == null) _bones = sk.GetType().GetField("Bones", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                return _bones?.GetValue(sk) is Dictionary<string, Transform> d && d.TryGetValue(name, out var t) ? t : null;
            }
            catch (Exception) { return null; }
        }
    }
}
