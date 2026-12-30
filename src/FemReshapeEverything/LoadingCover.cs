using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT;
using EFT.UI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace FemReshapeEverything
{
    /// <summary>
    /// "Loading cover on characters": a menu character (the character screen, the RESHAPE page, a trader's preview) is
    /// hidden behind the game's own loading spinner from the moment it starts loading until it is finished: the model is
    /// loaded, the reshape has swapped every mesh and fitted the gear, and every other mod that asked to be waited for
    /// (faces, physics and the like, through <see cref="RegisterBusy"/>) says it is done. Only the picture of the
    /// character is hidden; nothing about the character itself changes. It never waits longer than <see cref="Longest"/>.
    /// </summary>
    public static class LoadingCover
    {
        // Never covered longer than this, whatever is still loading.
        private const float Longest = 15f;
        // How long everything must have stayed done before the character shows, so a late swap is not seen.
        private const float Quiet = 0.3f;

        private sealed class Cover
        {
            public float Since, LoadedAt = -1f, NextLook;
            public RawImage Image;
            public Color Color;
            public bool Hidden;
            // The last moment each check still held the cover, for the log line when it is shown.
            public readonly Dictionary<string, float> HeldUntil = new Dictionary<string, float>();
        }

        private static readonly Dictionary<PlayerModelView, Cover> Covers = new Dictionary<PlayerModelView, Cover>();
        // Each covered picture's own colour, taken before any cover hid it: two views can find the same picture, and the
        // second must not take the first one's see-through colour for the one to put back.
        private static readonly Dictionary<RawImage, Color> Originals = new Dictionary<RawImage, Color>();
        private static readonly List<KeyValuePair<string, Func<PlayerBody, bool>>> Busy = new List<KeyValuePair<string, Func<PlayerBody, bool>>>();
        private static readonly List<PlayerModelView> Done = new List<PlayerModelView>();
        private static readonly MemberInfo SpinnerField = Il2CppCompat.Field(typeof(PlayerModelView), "_progressSpinner");

        /// <summary>
        /// For other mods: <paramref name="busy"/> is asked each frame while a menu character is covered, with that
        /// character's body, and the cover stays while it returns true. Registering the same name again replaces it.
        /// </summary>
        public static void RegisterBusy(string name, Func<PlayerBody, bool> busy)
        {
            if (string.IsNullOrEmpty(name) || busy == null)
            {
                return;
            }
            Busy.RemoveAll(b => b.Key == name);
            Busy.Add(new KeyValuePair<string, Func<PlayerBody, bool>>(name, busy));
        }

        public static void UnregisterBusy(string name) => Busy.RemoveAll(b => b.Key == name);

        // Every menu character view shown, so a body can be told to be one (and its view covered again on a gear change).
        private static readonly List<PlayerModelView> Views = new List<PlayerModelView>();

        /// <summary>The menu view showing this body, or null (a body in a raid, or one no menu shows).</summary>
        internal static PlayerModelView ViewOf(PlayerBody body)
        {
            if (body == null)
            {
                return null;
            }
            for (int i = Views.Count - 1; i >= 0; i--)
            {
                var v = Views[i];
                if (v == null)
                {
                    Views.RemoveAt(i);
                }
                else if (v.PlayerBody == body)
                {
                    return v;
                }
            }
            return null;
        }

        /// <summary>
        /// A shown menu character is about to change (gear put on or taken off, the retarget turned on or off): hidden
        /// again until the reshape has fitted it, as when it first loaded.
        /// </summary>
        /// <summary>This body's menu character is hidden under the cover now.</summary>
        internal static bool Covering(PlayerBody body)
        {
            var view = ViewOf(body);
            return view != null && Covers.ContainsKey(view);
        }

        internal static void Raise(PlayerBody body, string why)
        {
            var view = ViewOf(body);
            if (view == null || !Plugin.LoadingCoverOn.Value || Covers.ContainsKey(view))
            {
                return;
            }
            // Moving gear with the retarget's gizmo changes the gear on every drag: the cover would hide what is being moved.
            if (RetargetCompat.GizmoActive(body))
            {
                return;
            }
            Started(view);
            Plugin.Log.LogInfo($"Loading cover: raised again for {why}");
        }

        internal static void Started(PlayerModelView view)
        {
            if (view != null && !Views.Contains(view))
            {
                Views.Add(view);
            }
            if (view == null || !Plugin.LoadingCoverOn.Value)
            {
                return;
            }
            if (!Covers.TryGetValue(view, out var cover))
            {
                cover = new Cover();
                Covers[view] = cover;
            }
            cover.Since = Time.realtimeSinceStartup;
            cover.LoadedAt = -1f;
            Hide(view, cover);
        }

        internal static void Update()
        {
            if (Covers.Count == 0)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            Done.Clear();
            foreach (var kv in Covers)
            {
                var view = kv.Key;
                var cover = kv.Value;
                if (view == null || !Plugin.LoadingCoverOn.Value)
                {
                    Done.Add(view);
                    continue;
                }
                if (view.PlayerBody != null && RetargetCompat.GizmoActive(view.PlayerBody))
                {
                    // The gizmo holds a piece of gear: the player is adjusting it and has to see it.
                    Done.Add(view);
                    continue;
                }
                if (!cover.Hidden)
                {
                    Hide(view, cover);
                }
                bool loaded = view.LoadingComplete && view.PlayerBody != null;
                if (loaded && cover.LoadedAt < 0f)
                {
                    cover.LoadedAt = now;
                }
                if (now - cover.Since >= Longest)
                {
                    Plugin.Log.LogInfo($"Loading cover: shown after {Longest:0} s while still waiting: {Why(view, cover, now)}");
                    Done.Add(view);
                }
                else if (!loaded)
                {
                    cover.HeldUntil["the game's loading"] = now;
                    Spin(view);
                }
                else if (Finished(view.PlayerBody, cover, now))
                {
                    Done.Add(view);
                }
                else
                {
                    Spin(view);
                }
            }
            foreach (var view in Done)
            {
                if (Covers.TryGetValue(view, out var cover))
                {
                    Covers.Remove(view);
                    if (view != null)
                    {
                        Show(view, cover, now);
                    }
                    else
                    {
                        // The view went first: its picture, if still there, is shown again all the same.
                        Restore(cover);
                    }
                }
            }
        }

        // A waited-for mod whose check threw: dropped on the next frame (not while the list is being read).
        private static string Failed;

        /// <summary>What a cover that ran out of time was still waiting for, in words, for the log.</summary>
        private static string Why(PlayerModelView view, Cover cover, float now)
        {
            var why = new List<string>();
            if (!view.LoadingComplete || view.PlayerBody == null)
            {
                why.Add($"the game's loading (complete {view.LoadingComplete}, body {view.PlayerBody != null})");
            }
            if (Reshaper.IsActive)
            {
                if (Reshaper.LastPassAt < cover.LoadedAt + Quiet * 0.5f)
                {
                    why.Add($"a reshape pass (last {now - Reshaper.LastPassAt:0.00} s ago)");
                }
                string building = Building(view.PlayerBody);
                if (building != null)
                {
                    why.Add($"{building} still being built");
                }
                if (now - Reshaper.BusyAt < Quiet)
                {
                    why.Add($"the reshape (busy {now - Reshaper.BusyAt:0.00} s ago, worn meshes building: {BuildQueue.WornWaitingNames()})");
                }
                if (GearFit.Pending(view.PlayerBody, now))
                {
                    why.Add("the gear fit");
                }
            }
            foreach (var b in Busy)
            {
                try
                {
                    if (view.PlayerBody != null && b.Value(view.PlayerBody))
                    {
                        why.Add(b.Key);
                    }
                }
                catch
                {
                }
            }
            return why.Count > 0 ? string.Join(", ", why) : "nothing left (it finished on the last frame)";
        }

        private static bool Finished(PlayerBody body, Cover cover, float now)
        {
            float loadedAt = cover.LoadedAt;
            if (Failed != null)
            {
                UnregisterBusy(Failed);
                Failed = null;
            }
            if (now - loadedAt < Quiet)
            {
                cover.HeldUntil["quiet after loading"] = now;
                return false;
            }
            // The reshape has looked at the bodies since this one loaded, has had nothing to do for a moment, and none of
            // this character's own meshes is still in the build queue (a clothing change can be built before the reshape
            // has looked at the new piece).
            if (Reshaper.IsActive && (Reshaper.LastPassAt < loadedAt + Quiet * 0.5f || now - Reshaper.BusyAt < Quiet || Building(body) != null))
            {
                cover.HeldUntil["the reshape"] = now;
                return false;
            }
            // Its gear fit (vests following her, the body easing in under gear) waiting to settle or being worked out:
            // shown only once it is on.
            if (Reshaper.IsActive && GearFit.Pending(body, now))
            {
                cover.HeldUntil["the gear fit"] = now;
                return false;
            }
            foreach (var b in Busy)
            {
                try
                {
                    if (b.Value(body))
                    {
                        cover.HeldUntil[b.Key] = now;
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"Loading cover: {b.Key} failed and is no longer waited for: {ex.Message}");
                    Failed = b.Key;
                    return false;
                }
            }
            return true;
        }

        private static readonly List<SkinnedMeshRenderer> Renderers = new List<SkinnedMeshRenderer>();

        /// <summary>The first of the character's meshes still being built, or null.</summary>
        private static string Building(PlayerBody body)
        {
            if (body == null)
            {
                return null;
            }
            Renderers.Clear();
            foreach (var r in body.GetComponentsInChildren<SkinnedMeshRenderer>(true)) Renderers.Add(r);
            foreach (var r in Renderers)
            {
                var mesh = r != null ? r.sharedMesh : null;
                if (mesh != null && BuildQueue.IsPending(mesh))
                {
                    return mesh.name;
                }
            }
            return null;
        }

        /// <summary>The picture the view's camera draws into, found once: the nearest RawImage showing a camera's texture.</summary>
        private static RawImage FindImage(PlayerModelView view)
        {
            var t = view.transform;
            for (int up = 0; up < 4 && t != null; up++, t = t.parent)
            {
                var image = t.GetComponentsInChildren<RawImage>(true).FirstOrDefault(i => i.texture is RenderTexture);
                if (image != null)
                {
                    return image;
                }
            }
            return null;
        }

        private static void Hide(PlayerModelView view, Cover cover)
        {
            if (cover.Image == null)
            {
                // Not there yet: looked for again twice a second, not every frame.
                if (Time.realtimeSinceStartup < cover.NextLook)
                {
                    return;
                }
                cover.NextLook = Time.realtimeSinceStartup + 0.5f;
                cover.Image = FindImage(view);
                if (cover.Image == null)
                {
                    return;
                }
                if (!Originals.TryGetValue(cover.Image, out cover.Color))
                {
                    Originals[cover.Image] = cover.Color = cover.Image.color;
                }
                Plugin.Log.LogInfo($"Loading cover: covering {cover.Image.name} under {cover.Image.transform.parent?.name}");
            }
            var c = cover.Color;
            cover.Image.color = new Color(c.r, c.g, c.b, 0f);
            cover.Hidden = true;
        }

        /// <summary>The cover's picture back to its own colour, unless another cover still hides the same picture.</summary>
        private static void Restore(Cover cover)
        {
            var image = cover.Image;
            if (ReferenceEquals(image, null))
            {
                return;
            }
            foreach (var other in Covers.Values)
            {
                if (ReferenceEquals(other.Image, image))
                {
                    return;
                }
            }
            Originals.Remove(image);
            if (image != null)
            {
                image.color = cover.Color;
            }
        }

        private static void Show(PlayerModelView view, Cover cover, float now)
        {
            Restore(cover);
            var spinner = Il2CppCompat.GetValue(SpinnerField, view) as ProgressSpinner;
            if (spinner != null)
            {
                spinner.gameObject.SetActive(false);
            }
            string held = cover.HeldUntil.Count == 0 ? "" : "; held by " + string.Join(", ",
                cover.HeldUntil.OrderBy(kv => kv.Value).Select(kv => $"{kv.Key} until {kv.Value - cover.Since:0.00} s"));
            Plugin.Log.LogInfo($"Loading cover: character shown after {now - cover.Since:0.00} s{held}");
        }

        /// <summary>The game's own spinner over the hidden character, turning.</summary>
        private static void Spin(PlayerModelView view)
        {
            var spinner = Il2CppCompat.GetValue(SpinnerField, view) as ProgressSpinner;
            if (spinner == null)
            {
                return;
            }
            if (!spinner.gameObject.activeSelf)
            {
                spinner.gameObject.SetActive(true);
            }
            spinner.transform.localRotation = Quaternion.Euler(0f, 0f, -Time.realtimeSinceStartup * 360f);
        }

        /// <summary>Everything shown again at once (the setting turned off).</summary>
        internal static void ShowAll()
        {
            float now = Time.realtimeSinceStartup;
            foreach (var kv in Covers.ToList())
            {
                if (kv.Key != null)
                {
                    Show(kv.Key, kv.Value, now);
                }
            }
            Covers.Clear();
        }
    }

    internal static class LoadingCoverPatch
    {
        public static void Enable()
        {
            foreach (var method in AccessTools.GetDeclaredMethods(typeof(PlayerModelView)).Where(m => m.Name == nameof(PlayerModelView.Show)))
            {
                new ShowPatch(method).Enable();
            }
        }

        private sealed class ShowPatch : SPTushonka.Reflection.Patching.ModulePatch
        {
            private readonly MethodBase _method;
            public ShowPatch(MethodBase method) { _method = method; }
            protected override MethodBase GetTargetMethod() => _method;

            [SPTushonka.Reflection.Patching.PatchPrefix]
            public static void Prefix(PlayerModelView __instance)
            {
                try
                {
                    LoadingCover.Started(__instance);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"Loading cover: {ex}");
                }
            }
        }
    }
}
