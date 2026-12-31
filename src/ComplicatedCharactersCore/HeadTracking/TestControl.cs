using Il2CppInterop.Runtime.InteropTypes.Arrays;
// Test aid, off unless Debug / Test file control is on: a test script drives head tracking through files in
// BepInEx/CCC_test. ask.json (read 4 times a second):
//   {"seq": 3, "mode": "mouse" | "drift" | "rest" | "", "mouse": [0.2, 0.6], "screen": [866, 1232], "away": false, "picture": "tag", "hold": true, "quit": false}
// mouse: a pretend pointer on the menu camera's whole picture (0..1, not screen pixels); screen: a pretend pointer in
// screen pixels (bottom-left origin), taken through the picture's RawImage like the real mouse; away: the own player counts as seen from outside;
// picture: the menu view and a close front view of the face to pics/<tag>_view.png and _face.png; hold: the game may not
// quit until quit is set. answer.json (written 4 times a second) holds every tracked body's numbers, measured after
// every other mod's late update of the frame (kept = nothing wrote over the turn afterwards).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace ComplicatedCharactersCore.HeadTracking
{
    [DefaultExecutionOrder(32767)]
    internal sealed class TestControl : MonoBehaviour
    {
        public TestControl(System.IntPtr pointer) : base(pointer) { }

        internal static string Mode = "";
        internal static Vector2? FakeMouse, FakeScreen;
        internal static bool ForceAway;
        static bool _hold;
        static string _dir;
        static int _seq = -1;
        static float _nextRead, _nextWrite, _nextScan;
        static JArray _eyeballs = new JArray();

        // how far the head leans over sideways, as drawn (degrees, 0 = upright)
        static float Roll(HeadLook h)
        {
            if (!HeadLook.Calibrated) return 0f;
            var f = h.Head.TransformDirection(HeadLook.HeadFwdL).normalized;
            var u = h.Head.TransformDirection(HeadLook.HeadUpL);
            var level = Vector3.ProjectOnPlane(Vector3.up, f);
            if (level.sqrMagnitude < 1e-4f) return 0f;
            u = Vector3.ProjectOnPlane(u, f);
            return Vector3.SignedAngle(level, u, f);
        }

        // the enabled behaviours on the body and above it (test only): who else may move the head
        static string Behaviours(HeadLook h)
        {
            var names = new SortedSet<string>();
            foreach (var b in h.GetComponentsInChildren<Behaviour>(false)) if (b != null && b.enabled) names.Add(b.GetType().Name);
            for (var t = h.transform.parent; t != null; t = t.parent)
                foreach (var b in t.GetComponents<Behaviour>()) if (b != null && b.enabled) names.Add("^" + b.GetType().Name);
            return string.Join(",", names);
        }

        static string PathOf(Transform t)
        {
            var p = t.name + "#" + t.parent?.GetInstanceID();
            for (var q = t.parent; q != null; q = q.parent) p = q.name + "/" + p;
            return p.Length > 400 ? "..." + p.Substring(p.Length - 400) : p;
        }
        static TestControl _me;
        static readonly JArray Pictures = new JArray();
        static readonly JArray Samples = new JArray();

        public static void Start(MonoBehaviour host)
        {
            _dir = Path.Combine(BepInEx.Paths.BepInExRootPath, "CCC_test");
            Directory.CreateDirectory(Path.Combine(_dir, "pics"));
            _me = host.gameObject.AddComponent<TestControl>();
            _quitCheck = () =>
            {
                if (_hold) CccPlugin.Log.LogInfo("test aid: quit held");
                return !_hold;
            };
            Application.wantsToQuit += _quitCheck;
            // the quit check alone is not enough: a quit request makes the game put the menu character away. While a test
            // holds the game, the request itself is held (test aid only)
            try
            {
                int n = 0;
                foreach (var m in typeof(Application).GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public))
                    if (m.Name == "Quit") { try { new ComplicatedCharactersCore.QuitPatch(m).Enable(); n++; } catch (Exception ex) { CccPlugin.Log.LogWarning($"test aid: Application.Quit({m.GetParameters().Length}) not held: {ex.Message}"); } }
                CccPlugin.Log.LogInfo($"test aid: {n} Application.Quit form(s) held while a test runs");
            }
            catch (Exception ex) { CccPlugin.Log.LogWarning("test aid: quit requests not held: " + ex.Message); }
            CccPlugin.Log.LogInfo("test aid on: " + _dir);
        }

        // Unity asks each quit check in turn and stops at the first "no"; the game's own check starts closing the menu
        // (its character goes away), so while a test holds the game, the test aid's check is kept first in the list
        static Func<bool> _quitCheck;
        static System.Reflection.MemberInfo _quitField;
        static bool _quitFieldLooked;

        static void KeepQuitCheckFirst()
        {
            if (!_quitFieldLooked)
            {
                _quitFieldLooked = true;
                _quitField = Il2CppCompat.FieldOrProperty(typeof(Application), "wantsToQuit", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                if (_quitField == null)
                {
                    foreach (var f in typeof(Application).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
                        if (f.FieldType == typeof(Func<bool>) && f.Name.IndexOf("wantsToQuit", StringComparison.OrdinalIgnoreCase) >= 0) { _quitField = f; break; }
                }
                if (_quitField == null)
                {
                    foreach (var p in typeof(Application).GetProperties(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
                        if (p.PropertyType == typeof(Func<bool>) && p.Name.IndexOf("wantsToQuit", StringComparison.OrdinalIgnoreCase) >= 0 && p.CanRead && p.CanWrite) { _quitField = p; break; }
                }
                CccPlugin.Log.LogInfo("test aid: quit check list " + (_quitField != null ? "found: " + _quitField.Name : "not found, the game's own check may run first"));
            }
            if (_quitField == null || _quitCheck == null) return;
            var all = Il2CppCompat.GetValue(_quitField, null) as Func<bool>;
            if (all == null) return;
            var list = all.GetInvocationList();
            if (list.Length < 2 || list[0] == (Delegate)_quitCheck) return;
            Delegate rest = Delegate.Remove(all, _quitCheck);
            Il2CppCompat.SetValue(_quitField, null, (Func<bool>)Delegate.Combine(_quitCheck, rest));
            CccPlugin.Log.LogInfo($"test aid: quit check moved first of {list.Length}");
        }

        internal static bool AllowQuit()
        {
            if (!_hold) return true;
            CccPlugin.Log.LogInfo("test aid: quit request held (not passed on while the test runs)");
            return false;
        }

        static bool QuitPrefix() => AllowQuit();

        public static void Tick()
        {
            if (_dir == null || Time.unscaledTime < _nextRead) return;
            _nextRead = Time.unscaledTime + 0.25f;
            try { KeepQuitCheckFirst(); } catch (Exception ex) { CccPlugin.Log.LogWarning("test aid: quit check order: " + ex.Message); _quitField = null; }
            var path = Path.Combine(_dir, "ask.json");
            if (!File.Exists(path)) return;
            JObject a;
            try { a = JObject.Parse(File.ReadAllText(path)); } catch (Exception) { return; }
            int seq = a["seq"]?.ToObject<int>() ?? 0;
            if (seq == _seq) return;
            _seq = seq;
            Mode = a["mode"]?.ToObject<string>() ?? "";
            var m = a["mouse"] as JArray;
            FakeMouse = m != null && m.Count == 2 ? new Vector2(m[0].ToObject<float>(), m[1].ToObject<float>()) : (Vector2?)null;
            var sc = a["screen"] as JArray;
            FakeScreen = sc != null && sc.Count == 2 ? new Vector2(sc[0].ToObject<float>(), sc[1].ToObject<float>()) : (Vector2?)null;
            ForceAway = a["away"]?.ToObject<bool>() ?? false;
            _hold = a["hold"]?.ToObject<bool>() ?? false;
            var pic = a["picture"]?.ToObject<string>();
            CccPlugin.Log.LogInfo($"test aid: ask {seq}: mode '{Mode}', mouse {(FakeMouse.HasValue ? FakeMouse.Value.ToString("F2") : "none")}, screen {(FakeScreen.HasValue ? FakeScreen.Value.ToString("F0") : "none")}, away {ForceAway}, hold {_hold}{(pic != null ? ", picture " + pic : "")}");
            if (a["cfg"] is JObject cfg) foreach (var kv in cfg) SetCfg(kv.Key, kv.Value?.ToString());
            // "gizmo": "<slot>": the gear gizmo takes that worn item on the CCC tab's body, as a click on it would
            var gz = a["gizmo"]?.ToObject<string>();
            if (!string.IsNullOrEmpty(gz)) CccPlugin.Log.LogInfo("test aid: gizmo " + gz + ": " + ComplicatedCharactersCore.CccTab.TestGizmo(gz));
            // "eartuck": false holds the headset's cups out of the hair tuck (true lets them back in)
            var et = a["eartuck"];
            if (et != null) { RetargetProto.GearFit.EarTuckHeld = !et.ToObject<bool>(); CccPlugin.Log.LogInfo("test aid: ear tuck " + (RetargetProto.GearFit.EarTuckHeld ? "held" : "on")); }
            // "measure": "<item name part>|<head mesh name part>": the item's cups and her hair beside them, in her head mesh's bind space
            var ms = a["measure"]?.ToObject<string>();
            if (!string.IsNullOrEmpty(ms)) CccPlugin.Log.LogInfo("test aid: measure " + ms + ": " + ComplicatedCharactersCore.CccTab.TestMeasure(ms));
            if (!string.IsNullOrEmpty(pic) && _me != null) _me.StartCoroutine(Picture(pic));
            if (a["quit"]?.ToObject<bool>() ?? false) { _hold = false; Application.Quit(); }
        }

        static IEnumerator MasterLater()
        {
            yield return new WaitForSecondsRealtime(5f);
            CccPlugin.Log.LogInfo("test aid: master 5 s later: " + MasterState());
        }

        /// <summary>Test only: what CCC holds now, for the master switch's proof.</summary>
        static string MasterState()
        {
            int rigs = 0, heads = 0, faces = 0, phys = 0, fx = 0;
            foreach (var r in RetargetProto.RetargetPlugin.Rigs) if (r != null) rigs++;
            foreach (var h in HeadLook.All) if (h != null && h.Active) heads++;
            foreach (var f in ComplicatedCharactersCore.Faces.FaceRig.All) if (f != null) faces++;
            foreach (var r in UnityEngine.Object.FindObjectsOfType<ComplicatedCharactersCore.Physics.PhysicsRig>()) if (r.enabled) phys++;
            foreach (var fa in UnityEngine.Object.FindObjectsOfType<ComplicatedCharactersCore.Faces.FxAttach>()) fx++;
            string fem = "no Fem";
            try
            {
                var t = BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.Plugins.TryGetValue("com.trappuss.femreshapeeverything", out var info) && info.Instance != null
                    ? info.Instance.GetType().Assembly.GetType("FemReshapeEverything.PageTabs", false) : null;
                var list = t?.GetField("Entries", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(null) as IEnumerable;
                if (list != null)
                {
                    var ids = new List<string>();
                    foreach (var e in list) { var id = e.GetType().GetField("Id")?.GetValue(e) as string; if (id != null && id.StartsWith("ccc")) ids.Add(id); }
                    fem = ids.Count + " CCC page(s) on Fem's page" + (ids.Count > 0 ? " (" + string.Join(" ", ids) + ")" : "");
                }
            }
            catch (Exception e) { fem = "Fem's pages not read: " + e.Message; }
            var bodies = new List<string>();
            foreach (var b in Bodies.All)
            {
                if (b == null) continue;
                int drawn = 0, all = 0;
                foreach (var smr in b.GetComponentsInChildren<SkinnedMeshRenderer>(false)) { all++; if (smr.enabled && !smr.forceRenderingOff && smr.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly) drawn++; }
                bodies.Add($"{b.name} game renderers drawn {drawn}/{all} retargeted {RetargetProto.RetargetApi.IsRetargeted(b)}");
            }
            return $"off {CccApi.MasterOff}, Enabled(all) {CccApi.Enabled("all")}, retarget rigs {rigs}, heads turning {heads}, faces {faces}, physics rigs on {phys}, " +
                   $"effect holders {fx}, CCC tab hooked {ComplicatedCharactersCore.CccTab.Hooked}, {fem}; " + string.Join("; ", bodies);
        }

        /// <summary>Test only: "cfg": { "plugin guid|section|key": "value" } sets that loaded plugin's setting while the game runs,
        /// so a run can compare settings without a relaunch.</summary>
        static void SetCfg(string key, string value)
        {
            // CCC 1.0.9: the master switch, as another mod's test switch sets it, and its state now and 5 s later
            if (key == "ccc|MASTER|off")
            {
                CccApi.SetMasterOff(string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));
                CccPlugin.Log.LogInfo("test aid: master now: " + MasterState());
                if (_me != null) _me.StartCoroutine(MasterLater());
                return;
            }
            if (key == "ccc|MASTER|state") { CccPlugin.Log.LogInfo("test aid: master state: " + MasterState()); return; }
            // the FACES page's "Reset previews" button, pressed as a setting
            if (key == "ccc|FACES|Reset previews") { ComplicatedCharactersCore.Faces.FaceTiles.ResetPictures(); CccPlugin.Log.LogInfo("test aid: FACES Reset previews"); return; }
            var p = key.Split('|');
            if (p.Length != 3) { CccPlugin.Log.LogWarning("test aid: cfg key '" + key + "' is not guid|section|key"); return; }
            var def = new BepInEx.Configuration.ConfigDefinition(p[1], p[2]);
            // the plugins' object is hidden from FindObjectsOfType: the chainloader's list holds them
            if (BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.Plugins.TryGetValue(p[0], out var info) && info.Instance is BepInEx.Unity.IL2CPP.BasePlugin pl)
            {
                if (pl.Config.ContainsKey(def))
                {
                    pl.Config[def].SetSerializedValue(value);
                    CccPlugin.Log.LogInfo("test aid: cfg " + key + " = " + pl.Config[def].GetSerializedValue());
                    return;
                }
                CccPlugin.Log.LogWarning("test aid: cfg " + key + ": " + p[0] + " has no such setting");
                return;
            }
            CccPlugin.Log.LogWarning("test aid: cfg " + key + ": no loaded plugin " + p[0]);
        }

        void LateUpdate()
        {
            if (Time.unscaledTime < _nextWrite) return;
            _nextWrite = Time.unscaledTime + 0.25f;
            var bodies = new JArray();
            foreach (var h in HeadLook.All)
            {
                if (h == null || h.Head == null) continue;
                var e = h.GetComponent<EyeLook>();
                // face bones anywhere under the head bone, and under the whole body (COD Faces parents them to the head's
                // skin bones); the first upper lid's turn shows the face clip playing
                int fb = 0, fbBody = 0;
                float lid = 0f;
                string lidName = "";
                foreach (var c in h.Head.GetComponentsInChildren<Transform>(true))
                {
                    if (!c.name.StartsWith("FB_", StringComparison.Ordinal)) continue;
                    fb++;
                    var ln = c.name.ToLowerInvariant();
                    if (lidName == "" && ln.Contains("lid") && (ln.Contains("top") || ln.Contains("upper") || ln.Contains("_up")))
                    { lidName = c.name; lid = Quaternion.Angle(Quaternion.identity, c.localRotation); }
                }
                foreach (var c in h.GetComponentsInChildren<Transform>(true)) if (c.name.StartsWith("FB_", StringComparison.Ordinal)) fbBody++;
                bool physics = false;
                foreach (var mb in h.GetComponentsInChildren<MonoBehaviour>(true)) if (mb != null && mb.GetType().Name == "PhysicsRig") { physics = true; break; }
                var hd = HeadLook.Calibrated ? h.Head.TransformDirection(HeadLook.HeadFwdL) : Vector3.zero;
                bodies.Add(new JObject
                {
                    ["who"] = h.Who, ["name"] = h.Body != null ? h.Body.name : "", ["mode"] = h.ModeText, ["detail"] = h.Tier.ToString(), ["distance"] = Detail.DistanceOf(h.Body), ["enabled"] = h.enabled, ["weight"] = h.Weight,
                    ["active"] = h.Active, ["kept"] = h.Kept(),
                    ["gameHead"] = new JArray(h.AnimYaw, h.AnimPitch), ["wanted"] = new JArray(h.WantYaw, h.WantPitch),
                    ["shown"] = new JArray(h.AppliedYaw, h.AppliedPitch),
                    ["headDir"] = new JArray(hd.x, hd.y, hd.z),
                    ["chestYaw"] = h.ChestWorldYaw, ["headYaw"] = h.HeadWorldYaw,
                    ["headRoll"] = Roll(h),
                    ["yield"] = h.Yield,
                    ["behaviours"] = h.Who == "menu" ? Behaviours(h) : "",
                    ["eyes"] = e != null ? e.EyeCount : 0, ["eyesApplied"] = e != null && e.Applied, ["eyesKept"] = e == null || e.Kept(),
                    ["eye"] = new JArray(e != null ? e.EyeYaw : 0f, e != null ? e.EyePitch : 0f), ["eyeOffTarget"] = e != null ? e.WorstError : 0f,
                    ["eyeStatus"] = e != null ? e.Describe() : "",
                    ["faceBones"] = fb, ["faceBonesBody"] = fbBody, ["eyesAlive"] = e != null ? e.EyesAlive : 0,
                    ["eyeParent"] = e != null ? e.EyeParent : "-", ["head"] = h.Head.name + "#" + h.Head.GetInstanceID(),
                    ["lid"] = lidName, ["lidTurn"] = lid, ["physics"] = physics,
                    ["camera"] = h.ViewCam != null ? h.ViewCam.name : "", ["viewport"] = new JArray(MenuPointer.LastViewport.x, MenuPointer.LastViewport.y),
                });
            }
            if (Time.unscaledTime >= _nextScan)
            {
                // where every left eyeball object of COD Faces is, scene-wide (test only, every 2 s)
                _nextScan = Time.unscaledTime + 2f;
                _eyeballs = new JArray();
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    if (t != null && t.name == "FB_j_eyeball_le" && t.gameObject.scene.IsValid())
                        _eyeballs.Add((t.gameObject.activeInHierarchy ? "" : "(off) ") + PathOf(t));
            }
            var ans = new JObject
            {
                ["eyeballsInScene"] = _eyeballs,
                ["time"] = Time.time, ["seq"] = _seq, ["mode"] = Mode, ["calibrated"] = HeadLook.Calibrated, ["calibratedBy"] = HeadLook.CalibratedBy,
                ["axes"] = HeadLook.Calibrated ? $"head fwd {HeadLook.HeadFwdL:F3} up {HeadLook.HeadUpL:F3}; chest fwd {HeadLook.ChestFwdL:F3} up {HeadLook.ChestUpL:F3}" : "",
                ["pictures"] = Pictures, ["bodies"] = bodies,
                ["registry"] = new JObject { ["bodies"] = Bodies.All.Count, ["source"] = Bodies.Source, ["full"] = Detail.CountFull, ["reduced"] = Detail.CountReduced, ["off"] = Detail.CountOff, ["inRaid"] = Bodies.InRaid },
            };
            try
            {
                var tmp = Path.Combine(_dir, "answer.json.tmp");
                File.WriteAllText(tmp, ans.ToString(Formatting.Indented));
                var dst = Path.Combine(_dir, "answer.json");
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(tmp, dst);
            }
            catch (Exception) { }
        }

        static IEnumerator Picture(string tag)
        {
            yield return new WaitForEndOfFrame();
            HeadLook h = null;
            foreach (var x in HeadLook.All) if (x != null && x.Head != null && x.ViewCam != null) { h = x; break; }
            if (h == null) { Pictures.Add(tag + ": no menu body with a camera"); yield break; }
            var cam = h.ViewCam;
            var was = RenderTexture.active;
            Texture2D screen = null;
            try
            {
                // the finished screen, as the player sees it
                RenderTexture.active = null;
                screen = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
                screen.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0);
                screen.Apply();
                // where the menu camera's picture sits on the screen, and the head in it
                Rect panel = new Rect(0, 0, Screen.width, Screen.height);
                var vp = MenuPointer.OnPicture(cam, h.Head.position + (HeadLook.Calibrated ? h.Head.TransformDirection(HeadLook.HeadUpL) * 0.08f : Vector3.up * 0.08f));
                if (cam.targetTexture != null)
                {
                    RawImage img = null;
                    foreach (var ri in FindObjectsOfType<RawImage>()) if (ri != null && ri.isActiveAndEnabled && ri.texture == cam.targetTexture) { img = ri; break; }
                    if (img == null) throw new Exception("no picture on screen shows the menu camera");
                    var canvas = img.canvas;
                    Camera uiCam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                    var corners = new Il2CppStructArray<Vector3>(4);
                    img.rectTransform.GetWorldCorners(corners);
                    Vector2 lo = RectTransformUtility.WorldToScreenPoint(uiCam, corners[0]), hi = RectTransformUtility.WorldToScreenPoint(uiCam, corners[2]);
                    var uv = img.uvRect;
                    panel = Rect.MinMaxRect(lo.x, lo.y, hi.x, hi.y);
                    vp = new Vector3((vp.x - uv.x) / uv.width, (vp.y - uv.y) / uv.height, vp.z);
                }
                Crop(screen, panel, 1f, tag + "_view.png");
                float size = Mathf.Max(48f, panel.height * 0.12f);
                var at = new Vector2(panel.x + vp.x * panel.width, panel.y + vp.y * panel.height);
                Crop(screen, new Rect(at.x - size / 2f, at.y - size / 2f, size, size), 512f / size, tag + "_face.png");
                Pictures.Add(tag);
                CccPlugin.Log.LogInfo($"test aid: picture {tag}: {h.Describe()}; panel {panel}, head at {at}, camera rect {cam.rect}, head on picture {vp}");
            }
            catch (Exception ex) { Pictures.Add(tag + ": " + ex.Message); }
            finally
            {
                RenderTexture.active = was;
                if (screen != null) Destroy(screen);
            }
        }

        // a part of the screen picture, scaled by a whole factor or more (nearest pixel)
        static void Crop(Texture2D screen, Rect r, float scale, string file)
        {
            int x0 = Mathf.Clamp(Mathf.FloorToInt(r.xMin), 0, screen.width - 1), y0 = Mathf.Clamp(Mathf.FloorToInt(r.yMin), 0, screen.height - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt(r.xMax), x0 + 1, screen.width), y1 = Mathf.Clamp(Mathf.CeilToInt(r.yMax), y0 + 1, screen.height);
            int w = x1 - x0, ht = y1 - y0;
            var src = screen.GetPixels(x0, y0, w, ht);
            int k = Mathf.Max(1, Mathf.RoundToInt(scale));
            var tex = new Texture2D(w * k, ht * k, TextureFormat.RGB24, false);
            var dst = new Color[w * k * ht * k];
            for (int y = 0; y < ht * k; y++)
                for (int x = 0; x < w * k; x++)
                    dst[y * w * k + x] = src[(y / k) * w + x / k];
            tex.SetPixels(dst);
            tex.Apply();
            File.WriteAllBytes(Path.Combine(_dir, "pics", file), tex.EncodeToPNG());
            Destroy(tex);
        }

        static void Save(RenderTexture rt, string file)
        {
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            File.WriteAllBytes(Path.Combine(_dir, "pics", file), tex.EncodeToPNG());
            Destroy(tex);
        }
    }
}
