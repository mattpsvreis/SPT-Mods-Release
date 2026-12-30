using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using Comfort.Common;
using Diz.Skinning;
using EFT;
using EFT.Visual;
using HarmonyLib;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// Reshapes clothing and gear the game has loaded but nobody wears yet (menus load previews), so the result is
    /// waiting in the disk cache when it is put on. Bone names come from each skin's bone paths, or for gear from the
    /// prefab's own bones (named like the body's), so no skeleton is needed.
    ///
    /// Searching every loaded object is slow, so it only happens after the game finishes loading bundles, and the
    /// sorting afterwards is spread over frames. A raid load already fills memory with the map and the bots, so
    /// prewarm stays off from the moment the raid exists until the menu is back.
    /// </summary>
    internal static class Prewarmer
    {
        // Loads come in bursts; one search after a burst is enough.
        private const float MinGap = 2f;
        // Sorting work per frame; each object search gets a frame of its own.
        private const double FrameBudgetMs = 2.0;

        private static readonly MemberInfo BonePathsField = Il2CppCompat.Field(typeof(Skin), "_bonePaths");
        private static readonly MemberInfo RendererField = Il2CppCompat.Field(typeof(Skin), "_skinnedMeshRenderer");
        private static readonly HashSet<LoddedSkin> Seen = new HashSet<LoddedSkin>();
        private static readonly HashSet<Dress> SeenGear = new HashSet<Dress>();
        private static readonly List<Reshaper.MeshSlot> Slots = new List<Reshaper.MeshSlot>();
        private static readonly HashSet<Mesh> Looked = new HashSet<Mesh>();

        private static volatile bool _wanted = true;
        private static volatile string _reason = "game start";
        private static float _lastSearch = -100f;
        private static IEnumerator<bool> _job;
        private static string _jobReason;

        // The running search's figures, logged when it ends.
        private static int _outfits, _gear, _queued, _cached, _frames;
        private static double _findMs, _totalMs, _longestMs;

        // What the last search found: a settings change sorts these again instead of searching every loaded object
        // again (a search stalls one frame for up to 0.7 s). The next real search (a bundle load, the game start)
        // replaces them.
        private static LoddedSkin[] _lastLodded;
        private static Dress[] _lastDresses;
        private static bool _reuse;

        public static void Reset()
        {
            Seen.Clear();
            SeenGear.Clear();
            Looked.Clear();
            _job = null;
            _reuse = _lastLodded != null;
            Request("a settings change");
        }

        /// <summary>Any thread: asks for a search on the next quiet chance.</summary>
        public static void Request(string reason)
        {
            _reason = reason;
            _wanted = true;
        }

        /// <summary>Main thread, every frame. known: meshes the reshaper already has, is building or gave up on.</summary>
        public static void Tick(Func<Mesh, bool> known)
        {
            if (!Plugin.Prewarm.Value || BonePathsField == null || RendererField == null)
            {
                _job = null;
                return;
            }

            float now = Time.realtimeSinceStartup;
            if (_job == null)
            {
                if (!_wanted || now < _lastSearch + MinGap)
                {
                    return;
                }
                _wanted = false;
                if (InPlay())
                {
                    // A raid load, a raid, and the hideout wear outfits as they appear. Searching and rebuilding
                    // every loaded outfit there adds memory on top of the map.
                    BuildQueue.DropPrewarm();
                    return;
                }
                _lastSearch = now;
                _jobReason = _reason;
                _outfits = _gear = _queued = _cached = _frames = 0;
                _findMs = _totalMs = _longestMs = 0.0;
                _job = Search(known);
            }
            else if (InPlay())
            {
                // A search begun in the menu stops once a raid or the hideout starts.
                Plugin.Log.LogInfo($"Prewarm after {_jobReason}: stopped as the raid or hideout began, after {_frames} frames");
                _job = null;
                _wanted = true;
                BuildQueue.DropPrewarm();
                return;
            }

            var sw = Stopwatch.StartNew();
            bool more;
            // Current is true right after an object search: that frame has had its share.
            while ((more = _job.MoveNext()) && !_job.Current && sw.Elapsed.TotalMilliseconds < FrameBudgetMs)
            {
            }
            double ms = sw.Elapsed.TotalMilliseconds;
            _frames++;
            _totalMs += ms;
            _longestMs = Math.Max(_longestMs, ms);

            if (!more)
            {
                _job = null;
                Plugin.Log.LogInfo($"Prewarm after {_jobReason}: {_outfits} outfits and {_gear} gear loaded, {_queued} meshes queued, " +
                                   $"{_cached} already cached; {_findMs:0.0} ms searching, {_totalMs - _findMs:0.0} ms sorting, " +
                                   $"{_frames} frames, longest {_longestMs:0.0} ms");
            }
        }

        private static bool InRaid()
        {
            // The raid object exists while the map and the bots load, before the raid is marked started.
            return Singleton<AbstractGame>.Instantiated && Singleton<AbstractGame>.Instance != null;
        }

        /// <summary>A raid is loading or playing, or the hideout is open: a full search of loaded outfits would add memory and a hitch.</summary>
        private static bool InPlay()
        {
            if (InRaid())
            {
                return true;
            }
            if (!Singleton<GameWorld>.Instantiated || Singleton<GameWorld>.Instance == null)
            {
                return false;
            }
            return Singleton<GameWorld>.Instance.GetType().Name.IndexOf("Hideout", StringComparison.Ordinal) >= 0;
        }

        /// <summary>One search, stepped by Tick. Yields true after each object search, false after each smaller step.</summary>
        private static IEnumerator<bool> Search(Func<Mesh, bool> known)
        {
            var sw = Stopwatch.StartNew();
            Seen.RemoveWhere(s => s == null);
            Looked.RemoveWhere(m => m == null);
            bool reuse = _reuse;
            _reuse = false;
            LoddedSkin[] lodded;
            if (!Plugin.ReshapeBody.Value)
            {
                lodded = new LoddedSkin[0];
            }
            else if (reuse && _lastLodded != null)
            {
                lodded = _lastLodded;
            }
            else
            {
                lodded = _lastLodded = Resources.FindObjectsOfTypeAll<LoddedSkin>();
            }
            _outfits = lodded.Length;
            _findMs += sw.Elapsed.TotalMilliseconds;
            yield return true;

            foreach (var root in lodded)
            {
                if (root == null || !Seen.Add(root))
                {
                    continue;
                }
                foreach (var skin in root.GetComponentsInChildren<Skin>(true))
                {
                    if (skin == null)
                    {
                        continue;
                    }
                    var paths = Il2CppCompat.Strings(Il2CppCompat.GetValue(BonePathsField, skin));
                    var smr = Il2CppCompat.GetValue(RendererField, skin) as SkinnedMeshRenderer;
                    if (paths == null || paths.Length == 0 || smr == null)
                    {
                        continue;
                    }
                    NamesFromPaths(paths, out var names, out var head);
                    Consider(smr.sharedMesh, names, head, known, false);
                    // Variant meshes next to it (a top's plain / chest-rig / armor versions).
                    ConsiderVariants(skin.gameObject, names, head, known, false);
                    yield return false;
                }
            }

            if (!Plugin.ReshapeGear.Value || !Plugin.FitGear.Value)
            {
                yield break;
            }
            sw.Restart();
            SeenGear.RemoveWhere(d => d == null);
            var dresses = reuse && _lastDresses != null ? _lastDresses : (_lastDresses = Resources.FindObjectsOfTypeAll<Dress>());
            _gear = dresses.Length;
            _findMs += sw.Elapsed.TotalMilliseconds;
            yield return true;

            foreach (var dress in dresses)
            {
                if (dress == null || !SeenGear.Add(dress))
                {
                    continue;
                }
                foreach (var smr in dress.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (smr == null)
                    {
                        continue;
                    }
                    string[] names;
                    bool[] head;
                    var bones = smr.bones;
                    if (bones != null && bones.Length > 0 && !Array.Exists(Il2CppCompat.ToManaged(bones), b => b == null))
                    {
                        // Armor prefabs carry their own bones, named like the body's.
                        names = new string[bones.Length];
                        for (int i = 0; i < bones.Length; i++)
                        {
                            names[i] = bones[i].name;
                        }
                        head = MeshBuilder.HeadBones(bones);
                    }
                    else if (smr.GetComponent<Skin>() is Skin skin && Il2CppCompat.Strings(Il2CppCompat.GetValue(BonePathsField, skin)) is string[] paths && paths.Length > 0)
                    {
                        // Armbands and the like are bound to the body when worn: the bone paths say where.
                        NamesFromPaths(paths, out names, out head);
                    }
                    else
                    {
                        continue;
                    }
                    Consider(smr.sharedMesh, names, head, known, true);
                    yield return false;
                }
                // Meshes held for later (an armband's version for each body type), bound to the same bones.
                foreach (var smr in dress.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (smr != null && smr.GetComponent<Skin>() is Skin skin && Il2CppCompat.Strings(Il2CppCompat.GetValue(BonePathsField, skin)) is string[] paths && paths.Length > 0)
                    {
                        NamesFromPaths(paths, out var names, out var head);
                        ConsiderVariants(dress.gameObject, names, head, known, true);
                    }
                }
                yield return false;
            }
        }

        private static void NamesFromPaths(string[] paths, out string[] names, out bool[] head)
        {
            names = new string[paths.Length];
            head = new bool[paths.Length];
            for (int i = 0; i < paths.Length; i++)
            {
                var parts = (paths[i] ?? "").Split('/');
                names[i] = parts[parts.Length - 1];
                head[i] = Array.IndexOf(parts, "Base HumanHead") >= 0;
            }
        }

        /// <summary>Every mesh the scripts under root hold in fields; those with the same bone count are built.</summary>
        private static void ConsiderVariants(GameObject root, string[] names, bool[] head, Func<Mesh, bool> known, bool gear)
        {
            Slots.Clear();
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb != null)
                {
                    Reshaper.AddMeshSlots(mb, Slots, true);
                }
            }
            foreach (var slot in Slots)
            {
                Consider(slot.Get(), names, head, known, gear);
            }
            Slots.Clear();
        }

        private static void Consider(Mesh mesh, string[] names, bool[] head, Func<Mesh, bool> known, bool gear)
        {
            if (mesh == null || !Looked.Add(mesh) || known(mesh) || mesh.bindposes.Length != names.Length)
            {
                return;
            }
            if (FemCache.Exists(FemCache.PathFor(mesh.name, mesh.vertexCount, names.Length, gear)))
            {
                _cached++;
                return;
            }
            BuildQueue.Request(mesh, names, head, false, gear);
            _queued++;
        }
    }
}
