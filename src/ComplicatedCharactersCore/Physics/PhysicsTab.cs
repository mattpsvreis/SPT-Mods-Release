// Physics module of Complicated Characters Core (moved from the Character Physics plugin 0.2.11 in CCC 0.2.0).
// 0.2.5: with Fem Reshape (0.5.2+, PageTabs ApiVersion 1) the plugin's settings are a PHYSICS tab on Fem's RESHAPE page,
// made of Fem's own row helpers and found by reflection only (no reference to Fem). Without Fem they stay in the F12
// config. Every row reads and writes the same config entries, so a change shows at once and is saved like an F12 one.
// Text choices are Fem's Choice rows; how they are drawn (a select row or a dropdown) is Fem's.
// In CCC: BuildSection(area) puts the same rows into an area the CCC tab gives it. Until the CCC tab calls it
// (PhysicsModule.OwnTab = false before the module starts), the module adds its own PHYSICS tab as before.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using BepInEx.Configuration;
using UnityEngine;
using CharacterPhysics;

namespace ComplicatedCharactersCore.Physics
{
    static class PhysicsTab
    {
        const string FemGuid = "com.trappuss.femreshapeeverything";
        public const string TabId = "charphysics";
        static Type _api;

        /// <summary>Fem Reshape's PageTabs (ApiVersion 1), or null.</summary>
        static Type Api()
        {
            if (_api != null) return _api;
            if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(FemGuid, out var info) || info.Instance == null) { PhysicsPlugin.Log.LogInfo("Fem Reshape not loaded: settings in the F12 config only"); return null; }
            var t = info.Instance.GetType().Assembly.GetType("FemReshapeEverything.PageTabs", false);
            var ver = t?.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (t == null || !(ver is int v) || v != 1) { PhysicsPlugin.Log.LogInfo($"Fem Reshape {info.Metadata.Version} has no PageTabs ApiVersion 1 (found {ver ?? "none"}): settings in the F12 config only"); return null; }
            return _api = t;
        }

        /// <summary>The physics rows in an area of the CCC tab (Fem's row helpers).</summary>
        internal static void BuildSection(RectTransform area)
        {
            if (Api() == null) return;
            Build(area);
        }

        public static void Hook()
        {
            try
            {
                var t = Api();
                if (t == null) return;
                var info = IL2CPPChainloader.Instance.Plugins[FemGuid];
                var reg = t.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(m => m.Name == "Register" && m.GetParameters().Length == 5);
                if (reg == null) { PhysicsPlugin.Log.LogWarning("PageTabs.Register not as expected: settings in the F12 config only"); return; }
                reg.Invoke(null, new object[] { TabId, "PHYSICS", (Action<RectTransform>)Build, null, null });
                PhysicsPlugin.Log.LogInfo($"PHYSICS tab added to Fem Reshape {info.Metadata.Version}'s page");
            }
            catch (Exception e) { PhysicsPlugin.Log.LogWarning("PHYSICS tab not added to Fem Reshape: " + e); }
        }

        static MethodInfo M(string name, params Type[] p) => _api.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, p, null);

        static void Build(RectTransform area)
        {
            var R = typeof(RectTransform);
            var header = M("Header", R, typeof(string));
            var note = M("Note", R, typeof(Func<string>));
            var choice = M("Choice", R, typeof(string), typeof(string), typeof(Func<string[]>), typeof(Func<int>), typeof(Action<int>));
            var slider = M("Slider", R, typeof(string), typeof(string), typeof(float), typeof(float), typeof(string), typeof(Func<float>), typeof(Action<float>));
            var buttons = M("Buttons", R, typeof(string[]), typeof(Action[]));
            var refresh = M("Refresh", R);
            if (header == null || note == null || choice == null || slider == null || buttons == null || refresh == null)
            {
                PhysicsPlugin.Log.LogWarning("Fem Reshape's row helpers not as expected: the PHYSICS tab is empty, settings in the F12 config");
                return;
            }

            void Header(string text) => header.Invoke(null, new object[] { area, text });
            void Note(Func<string> text) => note.Invoke(null, new object[] { area, text });
            object Choice(string name, string tip, string[] options, Func<int> get, Action<int> set) =>
                choice.Invoke(null, new object[] { area, name, tip, (Func<string[]>)(() => options), get, set });
            // CCC 1.0.3: in Fem's frame each setting's row says when it differs from its default
            void OnOff(ConfigEntry<bool> e, string[] words) =>
                CccTab.Mark(Choice(e.Definition.Key, e.Description.Description, words, () => e.Value ? 0 : 1, i => e.Value = i == 0), e);
            void Slide(ConfigEntry<float> e, string format)
            {
                float min = 0f, max = 1f;
                if (e.Description.AcceptableValues is AcceptableValueRange<float> r) { min = r.MinValue; max = r.MaxValue; }
                CccTab.Mark(slider.Invoke(null, new object[] { area, e.Definition.Key, e.Description.Description, min, max, format, (Func<float>)(() => e.Value), (Action<float>)(x => e.Value = x) }), e);
            }

            Header("Physics");
            Note(Readout);
            OnOff(PhysicsPlugin.On, new[] { "On", "Off" });
            OnOff(PhysicsPlugin.Colliders, new[] { "On", "Off" });
            OnOff(PhysicsPlugin.HairOutOfHead, new[] { "On", "Off" });

            Header("Head gear");
            var modes = PhysicsPlugin.HairModes;
            CccTab.Mark(Choice(PhysicsPlugin.HairMode.Definition.Key, PhysicsPlugin.HairMode.Description.Description, modes,
                () => Math.Max(0, Array.IndexOf(modes, PhysicsPlugin.HairMode.Value)), i => PhysicsPlugin.HairMode.Value = modes[Mathf.Clamp(i, 0, modes.Length - 1)]), PhysicsPlugin.HairMode);
            Slide(PhysicsPlugin.HairHold, "0.00");
            OnOff(PhysicsPlugin.HairFaceCovers, new[] { "Yes", "No" });

            Header("Swing");
            Slide(PhysicsPlugin.Damping, "0.00");
            Slide(PhysicsPlugin.Elasticity, "0.00");
            Slide(PhysicsPlugin.Stiffness, "0.00");
            Slide(PhysicsPlugin.Inertia, "0.00");
            Slide(PhysicsPlugin.Gravity, "0.0");
            Slide(PhysicsPlugin.DefaultCone, "0");
            Slide(PhysicsPlugin.MaxDistance, "0");
            Note(() => "The default swing limit applies to characters set up after it is changed.");
            // in Fem's frame the page's RESET does it
            if (!CccTab.Framed) buttons.Invoke(null, new object[] { area, new[] { "Defaults" }, new Action[] { Defaults } });

            // the readout follows the body the page shows: read the rows again while the tab is shown
            var view = area.gameObject.AddComponent<Reread>();
            view.Again = () => refresh.Invoke(null, new object[] { area });
            PhysicsPlugin.Log.LogInfo("PHYSICS tab built with Fem's rows");
        }

        internal static void Defaults()
        {
            foreach (var e in new ConfigEntryBase[]
                     {
                         PhysicsPlugin.On, PhysicsPlugin.Colliders, PhysicsPlugin.HairOutOfHead, PhysicsPlugin.HairMode, PhysicsPlugin.HairHold, PhysicsPlugin.HairFaceCovers,
                         PhysicsPlugin.Damping, PhysicsPlugin.Elasticity, PhysicsPlugin.Stiffness, PhysicsPlugin.Inertia, PhysicsPlugin.Gravity,
                         PhysicsPlugin.DefaultCone, PhysicsPlugin.MaxDistance,
                     })
                e.BoxedValue = e.DefaultValue;
        }

        /// <summary>What the page's character swings now.</summary>
        static string Readout()
        {
            Component body = null;
            try { body = _api?.GetProperty("ActiveBody", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as Component; }
            catch { }
            if (body == null) return "No character shown.";
            var lines = new List<string>();
            foreach (var rig in PhysicsRig.All)
                if (rig != null && rig.Body == body) lines.Add(rig.Status());
            return lines.Count == 0 ? "This character has no physics bones." : "This character: " + string.Join("; ", lines);
        }

        class Reread : MonoBehaviour
        {

            public Reread(System.IntPtr pointer) : base(pointer) { }

            public Action Again;
            float _next;

            void Update()
            {
                if (Time.unscaledTime < _next) return;
                _next = Time.unscaledTime + 0.5f;
                try { Again?.Invoke(); }
                catch (Exception e) { PhysicsPlugin.Log.LogWarning("PHYSICS tab: " + (e.InnerException ?? e).Message); enabled = false; }
            }
        }
    }
}
