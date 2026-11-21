// EFT Character Toolkit - the one window: select the exported .fbx (or its folder), press Build Everything.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace EFTCharacterToolkit
{
    public sealed class ECTWindow : EditorWindow
    {
        ECTSettings _s;
        readonly List<ECTSource> _sources = new List<ECTSource>();
        readonly List<string> _log = new List<string>();
        Vector2 _scroll, _logScroll;
        bool _showSettings = true;

        [MenuItem("Tools/EFT Character Toolkit")]
        static void Open() => GetWindow<ECTWindow>("EFT Character Toolkit").Show();

        void OnEnable()
        {
            _s = ECTSettings.Load();
            Selection.selectionChanged += Repaint;
        }

        void OnDisable() => Selection.selectionChanged -= Repaint;

        void OnGUI()
        {
            EditorGUILayout.LabelField("EFT Character Toolkit v" + ECTVersion.Version, EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("1. Export from Blender with the EFT Character Toolkit add-on into this project.\n" +
                                    "2. Select the .fbx files (or their folder) in the Project window.\n" +
                                    "3. Press Build Everything.", MessageType.None);

            var selected = ECTSource.ModelsIn(Selection.assetGUIDs.Select(AssetDatabase.GUIDToAssetPath));
            using (new EditorGUILayout.HorizontalScope())
            {
                GUI.enabled = selected.Count > 0;
                if (GUILayout.Button($"Scan selection ({selected.Count} model{(selected.Count == 1 ? "" : "s")})", GUILayout.Height(24))) Scan(selected);
                GUI.enabled = true;
                if (GUILayout.Button("Clear", GUILayout.Width(60), GUILayout.Height(24))) { _sources.Clear(); _log.Clear(); }
            }

            _showSettings = EditorGUILayout.Foldout(_showSettings, "Mod settings", true);
            if (_showSettings) DrawSettings();

            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.MinHeight(120));
            foreach (var src in _sources) DrawSource(src);
            if (_sources.Count == 0) EditorGUILayout.LabelField("Nothing scanned yet.", EditorStyles.miniLabel);
            EditorGUILayout.EndScrollView();

            bool any = _sources.Count > 0;
            bool ok = any && _sources.All(x => x.Ok);
            GUI.enabled = ok;
            if (GUILayout.Button("Build Everything", GUILayout.Height(34))) Run(true, true, true);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("1. Materials")) Run(true, false, false);
                if (GUILayout.Button("2. Prefabs")) Run(false, true, false);
                if (GUILayout.Button("3. Bundles + mod")) Run(false, false, true);
            }
            GUI.enabled = true;
            if (any && !ok) EditorGUILayout.HelpBox("Fix the errors above in Blender, export again, then Scan.", MessageType.Error);

            EditorGUILayout.LabelField("Log", EditorStyles.boldLabel);
            _logScroll = EditorGUILayout.BeginScrollView(_logScroll, GUILayout.MinHeight(120));
            foreach (var l in _log)
                EditorGUILayout.LabelField(l, l.Contains("ERROR") ? Styles.Error : l.Contains("WARNING") ? Styles.Warn : EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.EndScrollView();
        }

        static class Styles
        {
            public static readonly GUIStyle Error = new GUIStyle(EditorStyles.wordWrappedMiniLabel) { normal = { textColor = new Color(0.95f, 0.35f, 0.3f) } };
            public static readonly GUIStyle Warn = new GUIStyle(EditorStyles.wordWrappedMiniLabel) { normal = { textColor = new Color(0.95f, 0.75f, 0.25f) } };
        }

        void DrawSettings()
        {
            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                _s.modsFolder = EditorGUILayout.TextField(new GUIContent("SPT mods folder", "<SPT>/SPT/user/mods"), _s.modsFolder);
                if (GUILayout.Button("...", GUILayout.Width(28)))
                {
                    string p = EditorUtility.OpenFolderPanel("SPT server mods folder (SPT/user/mods)", _s.modsFolder, "");
                    if (!string.IsNullOrEmpty(p)) { _s.modsFolder = p; GUI.FocusControl(null); }
                }
            }
            _s.modName = EditorGUILayout.TextField("Mod name", _s.modName);
            _s.author = EditorGUILayout.TextField("Author", _s.author);
            _s.version = EditorGUILayout.TextField("Version", _s.version);
            _s.license = EditorGUILayout.TextField("License", _s.license);
            _s.url = EditorGUILayout.TextField("Link (optional)", _s.url);
            _s.clothingTrader = EditorGUILayout.Popup("Clothing trader", _s.clothingTrader, ECTModCore.TraderNames);
            _s.clothingPrice = Mathf.Max(0, EditorGUILayout.IntField("Clothing price (roubles)", _s.clothingPrice));
            _s.gearTrader = EditorGUILayout.Popup("Gear trader", _s.gearTrader, ECTModCore.TraderNames);
            _s.loyaltyLevel = EditorGUILayout.IntSlider("Loyalty level", _s.loyaltyLevel, 1, 4);
            _s.resetMaterialValues = EditorGUILayout.Toggle(new GUIContent("Reset material values", "Re-apply the default shader values to materials you already tuned"), _s.resetMaterialValues);
            _s.forceRebuild = EditorGUILayout.Toggle(new GUIContent("Force bundle rebuild"), _s.forceRebuild);
            if (EditorGUI.EndChangeCheck()) _s.Save();
            EditorGUILayout.LabelField("Mod id", _s.Guid, EditorStyles.miniLabel);
            if (_s.ModFolder.Length > 0) EditorGUILayout.LabelField("Writes to", _s.ModFolder, EditorStyles.miniLabel);
        }

        void DrawSource(ECTSource src)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(Path.GetFileName(src.ModelPath), EditorStyles.boldLabel);
                foreach (var g in src.Groups)
                    Row(g.Errors.Count == 0, $"{g.Label}: {g.Slots.Count} mesh(es), {g.Slots.Select(x => x.Lod).Distinct().Count()} LOD(s) -> {g.BundleName}.bundle", g.Errors);
                foreach (var it in src.Gear)
                    Row(it.Errors.Count == 0, $"{it.Label}: {it.Rows.Count} LOD(s) -> {it.BundleName}.bundle", it.Errors);
                foreach (var e in src.Errors) EditorGUILayout.LabelField("ERROR " + e, Styles.Error);
                foreach (var w in src.AllWarnings()) EditorGUILayout.LabelField("WARNING " + w, Styles.Warn);
                if (src.Unrecognised.Count > 0)
                    EditorGUILayout.LabelField("Skipped (no suffix): " + string.Join(", ", src.Unrecognised), EditorStyles.wordWrappedMiniLabel);
            }
        }

        static void Row(bool ok, string text, List<string> errors)
        {
            EditorGUILayout.LabelField((ok ? "OK  " : "X  ") + text, ok ? EditorStyles.wordWrappedLabel : Styles.Error);
            foreach (var e in errors) EditorGUILayout.LabelField("    " + e, Styles.Error);
        }

        void Scan(List<string> models)
        {
            _sources.Clear();
            foreach (var m in models) _sources.Add(ECTSource.Load(m));
            _log.Add($"Scanned {models.Count} model(s): {_sources.Sum(x => x.Groups.Count)} clothing part(s), {_sources.Sum(x => x.Gear.Count)} gear item(s).");
        }

        void Run(bool materials, bool prefabs, bool mod)
        {
            _log.Clear();
            try
            {
                Execute(_s, _sources, materials, prefabs, mod, _log);
            }
            finally { EditorUtility.ClearProgressBar(); }
            _logScroll = new Vector2(0, float.MaxValue);
        }

        /// <summary>The whole pipeline, shared by the window and batch mode.</summary>
        public static bool Execute(ECTSettings s, List<ECTSource> sources, bool materials, bool prefabs, bool mod, List<string> log)
        {
            bool ok = true;
            for (int i = 0; i < sources.Count; i++)
            {
                var src = sources[i];
                EditorUtility.DisplayProgressBar("EFT Character Toolkit", src.Model, (float)i / sources.Count);
                if (materials)
                {
                    log.Add($"Materials - {src.Model}");
                    ok &= ECTMaterials.Setup(src, s.resetMaterialValues, log);
                }
                if (prefabs && ok)
                {
                    log.Add($"Prefabs - {src.Model}");
                    ok &= ECTBuilder.BuildAll(src, log);
                }
            }
            AssetDatabase.SaveAssets();
            if (mod && ok)
            {
                EditorUtility.DisplayProgressBar("EFT Character Toolkit", "Bundles and mod", 0.9f);
                log.Add("Bundles + mod");
                ok &= ECTModWriter.Write(s, sources, log);
            }
            log.Add(ok ? "Done." : "Stopped: see the errors above.");
            return ok;
        }

        /// <summary>
        /// Batch mode: Unity.exe -batchmode -projectPath X -executeMethod EFTCharacterToolkit.ECTWindow.BatchBuild
        ///   -ectModels Assets/a/a.fbx;Assets/b  (uses the saved settings; exit code 0 = mod written)
        /// </summary>
        public static void BatchBuild()
        {
            var args = Environment.GetCommandLineArgs();
            string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            var paths = (Arg("-ectModels") ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            string settingsFile = Arg("-ectSettings"), logFile = Arg("-ectLog");
            var log = new List<string>();
            bool ok = false;
            try
            {
                // -ectSettings <file>: the mod settings as JSON (the Blender add-on writes it); otherwise the project's saved ones
                var s = settingsFile != null ? JsonUtility.FromJson<ECTSettings>(File.ReadAllText(settingsFile)) : ECTSettings.Load();
                var sources = ECTSource.ModelsIn(paths).Select(ECTSource.Load).ToList();
                if (sources.Count == 0) log.Add("ERROR no model found in: " + string.Join(", ", paths));
                foreach (var src in sources)
                {
                    foreach (var e in src.AllErrors()) log.Add($"ERROR {src.Model}: {e}");
                    foreach (var w in src.AllWarnings()) log.Add($"WARNING {src.Model}: {w}");
                }
                ok = sources.Count > 0 && sources.All(x => x.Ok) && Execute(s, sources, true, true, true, log);
            }
            catch (Exception e) { log.Add("ERROR " + e.GetType().Name + ": " + e.Message); }
            foreach (var l in log) Debug.Log("[EFT Character Toolkit] " + l);
            // -ectLog <file>: the same lines as plain text, last line OK or FAILED
            if (logFile != null)
            {
                try { File.WriteAllLines(logFile, log.Concat(new[] { ok ? "OK" : "FAILED" })); }
                catch (Exception e) { Debug.LogError("[EFT Character Toolkit] could not write " + logFile + ": " + e.Message); }
            }
            EditorApplication.Exit(ok ? 0 : 1);
        }
    }
}
