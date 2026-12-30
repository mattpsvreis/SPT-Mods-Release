// Gear gizmo on the menu previews: a click on a worn item on her selects it; three arrows move it and three boxes scale it along her
// right, up and forward (the middle box all ways), live while dragged, saved to gear_adjust.txt when let go. Shift drags finely; a click
// off the gear or Escape lets it go. The turntable is held still while a handle is dragged.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using EFT;
using EFT.UI;
using EFT.Utilities;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RetargetProto
{
    public partial class GearFit
    {
        // what is drawn for a worn slot now: its skins on our bones and its rigid parts (our copy where one draws in its place)
        internal List<Renderer> SlotRenderers(string slot)
        {
            var o = new List<Renderer>();
            var seen = new HashSet<Renderer>();
            void Add(Renderer r) { if (r != null && r.enabled && !r.forceRenderingOff && r.gameObject.activeInHierarchy && seen.Add(r)) o.Add(r); }
            foreach (var kv in _bound) if (kv.Key != null && kv.Value.Slot == slot) Add(kv.Key);
            foreach (var r in _rigid.Values)
            {
                if (r.T == null || r.Slot != slot) continue;
                if (r.Copy != null) { Add(r.Copy); continue; }
                foreach (var mr in r.T.GetComponentsInChildren<Renderer>(false)) Add(mr);
            }
            return o;
        }

        // whether SlotRenderers(slot) would have any, without making the lists
        internal bool AnyDrawn(string slot)
        {
            bool Drawn(Renderer r) => r != null && r.enabled && !r.forceRenderingOff && r.gameObject.activeInHierarchy;
            foreach (var kv in _bound) if (kv.Key != null && kv.Value.Slot == slot && Drawn(kv.Key)) return true;
            foreach (var r in _rigid.Values)
            {
                if (r.T == null || r.Slot != slot) continue;
                if (r.Copy != null) { if (Drawn(r.Copy)) return true; continue; }
                foreach (var mr in r.T.GetComponentsInChildren<Renderer>(false)) if (Drawn(mr)) return true;
            }
            return false;
        }
    }

    public class GearGizmo : MonoBehaviour
    {

        public GearGizmo(System.IntPtr pointer) : base(pointer) { }

        // bodies a page turned the gizmo on for (RetargetApi.SetGizmo), whatever the setting says
        internal static readonly HashSet<int> Asked = new HashSet<int>();

        static RetargetRig _rig;
        static string _slot, _tpl;
        internal static string Selected(PlayerBody body) => _rig != null && _rig.Body == body ? _tpl : null;
        internal static void Select(RetargetRig rig, string slot)
        {
            _rig = rig;
            _slot = slot;
            _tpl = rig != null && slot != null && rig.Gear.Items.TryGetValue(slot, out var t) ? t : null;
            if (_tpl == null) { _rig = null; _slot = null; }
        }

        Camera _cam;
        RetargetRig _camRig;
        float _nextCam;
        readonly Dictionary<RenderTexture, RawImage> _images = new Dictionary<RenderTexture, RawImage>();
        float _nextImages;
        Material _mat;
        Mesh _bake;

        // handles: 0-2 move along right, up, forward; 3-5 scale along them; 6 scale all ways
        int _hover = -1, _drag = -1;
        Vector2 _downAt, _dragFrom;
        float _downTime;
        bool _down;
        Vector3 _offFrom, _scaleFrom;
        Vector2 _axisPx;      // the dragged axis on the screen, pixels per metre along it
        float _len;
        readonly List<Behaviour> _held = new List<Behaviour>();
        bool _loggedPath;

        // CCC 0.4.10: only while the CCC tab shows its RETARGET page
        static bool Wanted(RetargetRig r) =>
            r != null && r.Ready && r.Body != null && r.Gear != null && ComplicatedCharactersCore.CccTab.RetargetPageOpen &&
            (Asked.Contains(r.Body.GetInstanceID()) || (RetargetPlugin.GearGizmoOn.Value && RetargetPlugin.Watched.Contains(r.Body)));

        Camera.CameraCallback _draw;
        void OnEnable() { _draw ??= (Camera.CameraCallback)Draw; Camera.onPostRender += _draw; }
        void OnDisable() { if (_draw != null) Camera.onPostRender -= _draw; Release(); }

        // test only (gizmo_test.txt beside the DLL): the mouse as the test drives it
        static bool _faking, _fakeHeld, _fakeWas;
        static Vector2 _fakeAt;
        static Vector2 Mouse => _faking ? _fakeAt : (Vector2)Input.mousePosition;
        static bool Held => _faking ? _fakeHeld : Input.GetMouseButton(0);
        static bool Pressed => _faking ? _fakeHeld && !_fakeWas : Input.GetMouseButtonDown(0);
        static bool Lifted => _faking ? !_fakeHeld && _fakeWas : Input.GetMouseButtonUp(0);

        void Start()
        {
            if (File.Exists(Path.Combine(RetargetPlugin.Dir, "gizmo_test.txt"))) StartCoroutine(Test());
            if (File.Exists(Path.Combine(RetargetPlugin.Dir, "gaze_test.txt"))) StartCoroutine(GazeTest());
        }

        void Update()
        {
            try { Step(); }
            catch (Exception e) { RetargetPlugin.Log.LogWarning("gear gizmo: " + e.Message); Release(); Select(null, null); }
            _fakeWas = _fakeHeld;
        }

        void Step()
        {
            // CCC 1.0.9: standing aside (the master switch), no gizmo and no camera search
            if (ComplicatedCharactersCore.CccApi.MasterOff) { if (_rig != null) { Release(); Select(null, null); } _hover = -1; return; }
            if (_rig != null && (!Wanted(_rig) || !_rig.Gear.Items.TryGetValue(_slot, out var t) || t != _tpl)) { Release(); Select(null, null); }
            if (Time.realtimeSinceStartup >= _nextCam || (_cam != null && !_cam.isActiveAndEnabled)) { _nextCam = Time.realtimeSinceStartup + 1f; FindCamera(); }
            if (_cam == null || _camRig == null) { _hover = -1; return; }
            bool over = MouseRay(_cam, out var ray, out var mouse);

            if (_drag >= 0)
            {
                if (!Held) { Release(); return; }
                DragTo(mouse);
                return;
            }
            _hover = _rig != null && over ? HandleAt(mouse) : -1;
            if (Input.GetKeyDown(KeyCode.Escape) && _rig != null) { Select(null, null); return; }
            if (Pressed && over)
            {
                if (_hover >= 0) { BeginDrag(_hover, mouse); return; }
                _down = true;
                _downAt = mouse;
                _downTime = Time.realtimeSinceStartup;
            }
            if (_down && Lifted)
            {
                _down = false;
                // a click, not a turn of the turntable
                if (over && (mouse - _downAt).magnitude < 6f && Time.realtimeSinceStartup - _downTime < 0.5f) Pick(ray);
            }
        }

        // the camera drawing a watched body with her on: a preview camera that has her layer and her in view
        void FindCamera()
        {
            _cam = null;
            _camRig = null;
            float best = float.MaxValue;
            foreach (var r in RetargetPlugin.Rigs)
            {
                if (!Wanted(r) || r.OwnRenderers.Count == 0 || r.OwnRenderers[0] == null) continue;
                int layer = r.OwnRenderers[0].gameObject.layer;
                var at = r.Anchor.position + Vector3.up;
                foreach (var c in Camera.allCameras)
                {
                    if (c == null || !c.isActiveAndEnabled || (c.cullingMask & (1 << layer)) == 0) continue;
                    var v = c.WorldToViewportPoint(at);
                    if (v.z <= 0f || v.z > 8f || v.x < -0.2f || v.x > 1.2f || v.y < -0.2f || v.y > 1.2f) continue;
                    if (v.z < best) { best = v.z; _cam = c; _camRig = r; }
                }
            }
            if (_rig != null && _camRig != _rig) Select(null, null);
        }

        RawImage ImageOf(RenderTexture rt)
        {
            if (_images.TryGetValue(rt, out var img) && img != null && img.isActiveAndEnabled && img.texture == rt) return img;
            if (Time.realtimeSinceStartup < _nextImages) return null;
            _nextImages = Time.realtimeSinceStartup + 1f;
            _images.Clear();
            foreach (var i in FindObjectsOfType<RawImage>())
                if (i != null && i.isActiveAndEnabled && i.texture is RenderTexture t && !_images.ContainsKey(t)) _images[t] = i;
            return _images.TryGetValue(rt, out img) ? img : null;
        }

        static Camera UiCamera(Graphic g)
        {
            var c = g.canvas != null ? g.canvas.rootCanvas : null;
            return c != null && c.renderMode != RenderMode.ScreenSpaceOverlay ? c.worldCamera : null;
        }

        // the mouse as a ray from the preview camera; mouse: the mouse on the screen, in pixels. A camera drawing into a texture is
        // looked through the picture showing that texture.
        bool MouseRay(Camera cam, out Ray ray, out Vector2 mouse)
        {
            mouse = Mouse;
            ray = default;
            if (cam.targetTexture == null)
            {
                if (!cam.pixelRect.Contains(mouse)) return false;
                if (!_loggedPath) { _loggedPath = true; RetargetPlugin.Log.LogInfo($"gear gizmo: preview camera {cam.name} draws to the screen"); }
                ray = cam.ScreenPointToRay(mouse);
                return true;
            }
            var img = ImageOf(cam.targetTexture);
            if (img == null) return false;
            if (!_loggedPath) { _loggedPath = true; RetargetPlugin.Log.LogInfo($"gear gizmo: preview camera {cam.name} draws into {img.name}"); }
            var rt = img.rectTransform;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, mouse, UiCamera(img), out var local)) return false;
            var r = rt.rect;
            var n = new Vector2((local.x - r.xMin) / r.width, (local.y - r.yMin) / r.height);
            if (n.x < 0f || n.x > 1f || n.y < 0f || n.y > 1f) return false;
            var uv = img.uvRect;
            ray = cam.ViewportPointToRay(new Vector3(uv.x + n.x * uv.width, uv.y + n.y * uv.height, 0f));
            return true;
        }

        // a world point where the mouse would be over it, in screen pixels; false behind the camera
        bool ToScreen(Vector3 p, out Vector2 s)
        {
            s = default;
            var v = _cam.WorldToViewportPoint(p);
            if (v.z <= 0f) return false;
            if (_cam.targetTexture == null) { s = _cam.ViewportToScreenPoint(v); return true; }
            var img = ImageOf(_cam.targetTexture);
            if (img == null) return false;
            var uv = img.uvRect;
            var n = new Vector2((v.x - uv.x) / uv.width, (v.y - uv.y) / uv.height);
            var r = img.rectTransform.rect;
            var world = img.rectTransform.TransformPoint(new Vector3(r.xMin + n.x * r.width, r.yMin + n.y * r.height, 0f));
            s = RectTransformUtility.WorldToScreenPoint(UiCamera(img), world);
            return true;
        }

        // ---------------------------------------------------------------- picking

        void Pick(Ray ray)
        {
            string slot = SlotOn(_camRig, ray, out float best, out string why);
            if (slot == null) { RetargetPlugin.Log.LogInfo($"gear gizmo: nothing taken ({why}){(_rig != null ? ", let go" : "")}"); Select(null, null); return; }
            Select(_camRig, slot);
            RetargetPlugin.Log.LogInfo($"gear gizmo: {slot} {_tpl} taken, {best:0.000} m from the camera");
        }

        // the worn item the ray meets first, or null: no item met, or her own body met nearer (why says which)
        string SlotOn(RetargetRig rig, Ray ray, out float best, out string why)
        {
            string slot = null;
            best = float.MaxValue;
            int boxes = 0, read = 0;
            foreach (var kv in rig.Gear.Items)
                foreach (var r in rig.Gear.SlotRenderers(kv.Key))
                {
                    if (!r.bounds.IntersectRay(ray, out float boxAt)) continue;
                    boxes++;
                    bool got = Hit(r, ray, out float at);
                    if (got) read++;
                    if (got && at == float.MaxValue) continue;     // read, and missed
                    if (!got) at = boxAt;
                    if (at < best) { best = at; slot = kv.Key; }
                }
            // her own body nearer than any gear: a click on her, nothing taken
            float her = float.MaxValue;
            _herAt = float.MaxValue;
            foreach (var s in rig.OwnRenderers)
                if (s != null && s.enabled && s.bounds.IntersectRay(ray, out _) && Hit(s, ray, out float at) && at < her) her = at;
            why = slot == null ? $"no worn item met: {boxes} item boxes on the ray, {read} read" : her < best ? $"her body met first, {her:0.000} m against {slot} at {best:0.000} m" : "";
            _herAt = her;
            return slot != null && her < best ? null : slot;
        }

        float _herAt = float.MaxValue;     // her body's distance on the last SlotOn ray, MaxValue when not met

        // the ray against a renderer's triangles as drawn: true when they could be read (at the distance, or MaxValue for a miss)
        bool Hit(Renderer r, Ray ray, out float at)
        {
            at = float.MaxValue;
            Vector3[] v;
            int[] tri;
            Matrix4x4 m = r.transform.localToWorldMatrix;
            try
            {
                if (r is SkinnedMeshRenderer s)
                {
                    if (s.sharedMesh == null) return false;
                    if (_bake == null) _bake = new Mesh();
                    // baked with the renderer's scale in it: into the world by its place and turn only
                    s.BakeMesh(_bake, true);
                    m = Matrix4x4.TRS(r.transform.position, r.transform.rotation, Vector3.one);
                    v = _bake.vertices;
                    tri = _bake.triangles;
                }
                else
                {
                    var f = r.GetComponent<MeshFilter>();
                    if (f == null || f.sharedMesh == null) return false;
                    // read from the GPU when the item has no CPU copy: EFT's newer helmets could not be picked before
                    v = MeshRead.Positions(f.sharedMesh);
                    tri = MeshRead.Triangles(f.sharedMesh);
                    if (v == null || tri == null) { MeshRead.Unread(f.sharedMesh, "gizmo pick", "it can't be picked on the body"); return false; }
                }
            }
            catch { return false; }
            if (v == null || v.Length == 0 || tri == null) return false;
            // into the mesh's space, so its many vertices need no transform
            var inv = m.inverse;
            var o = inv.MultiplyPoint3x4(ray.origin);
            var d = inv.MultiplyVector(ray.direction);
            float best = float.MaxValue;
            for (int i = 0; i + 2 < tri.Length; i += 3)
            {
                var a = v[tri[i]];
                var e1 = v[tri[i + 1]] - a;
                var e2 = v[tri[i + 2]] - a;
                var p = Vector3.Cross(d, e2);
                float det = Vector3.Dot(e1, p);
                if (det > -1e-12f && det < 1e-12f) continue;
                float inv1 = 1f / det;
                var tv = o - a;
                float u = Vector3.Dot(tv, p) * inv1;
                if (u < 0f || u > 1f) continue;
                var q = Vector3.Cross(tv, e1);
                float w = Vector3.Dot(d, q) * inv1;
                if (w < 0f || u + w > 1f) continue;
                float t = Vector3.Dot(e2, q) * inv1;
                if (t > 0f && t < best) best = t;
            }
            if (best < float.MaxValue) at = (m.MultiplyPoint3x4(o + d * best) - ray.origin).magnitude;
            return true;
        }

        // ---------------------------------------------------------------- the handles

        bool Frame(out Vector3 centre, out Quaternion facing, out float len)
        {
            centre = default; facing = Quaternion.identity; len = 0f;
            if (_rig == null || _cam == null) return false;
            var rs = _rig.Gear.SlotRenderers(_slot);
            if (rs.Count == 0) return false;
            var b = rs[0].bounds;
            for (int i = 1; i < rs.Count; i++) b.Encapsulate(rs[i].bounds);
            centre = b.center;
            facing = _rig.Anchor.rotation;
            len = Mathf.Clamp(b.extents.magnitude * 0.9f, 0.08f, 0.35f);
            return true;
        }

        static readonly Vector3[] Axes = { Vector3.right, Vector3.up, Vector3.forward };
        bool Scales => _rig != null && _rig.Gear.TakesScale(_tpl);

        // where each handle sits: the move arrows' tips on her right, up and forward; the scale boxes the other way, and one at the middle
        Vector3 HandlePoint(int h, Vector3 c, Quaternion f, float len) =>
            h < 3 ? c + f * Axes[h] * len : h < 6 ? c - f * Axes[h - 3] * len * 0.7f : c;

        int HandleAt(Vector2 mouse)
        {
            if (!Frame(out var c, out var f, out var len) || !ToScreen(c, out var sc)) return -1;
            int best = -1;
            float bestD = 12f;
            int n = Scales ? 7 : 3;
            for (int h = 0; h < n; h++)
            {
                if (!ToScreen(HandlePoint(h, c, f, len), out var sp)) continue;
                float d;
                if (h < 3)
                {
                    // the arrow's shaft from a fifth of the way out to its tip
                    var a = Vector2.Lerp(sc, sp, 0.2f);
                    var ab = sp - a;
                    float k = ab.sqrMagnitude > 1e-4f ? Mathf.Clamp01(Vector2.Dot(mouse - a, ab) / ab.sqrMagnitude) : 0f;
                    d = (mouse - (a + ab * k)).magnitude;
                }
                else d = (mouse - sp).magnitude;
                if (d < bestD) { bestD = d; best = h; }
            }
            return best;
        }

        void BeginDrag(int h, Vector2 mouse)
        {
            if (!Frame(out var c, out var f, out var len)) return;
            _drag = h;
            _dragFrom = mouse;
            _len = len;
            var a = GearAdjust.Get(_tpl);
            _offFrom = a.Offset;
            _scaleFrom = a.Scale;
            _axisPx = Vector2.zero;
            if (h < 6)
            {
                var dir = h < 3 ? f * Axes[h] : -(f * Axes[h - 3]);
                if (ToScreen(c, out var s0) && ToScreen(c + dir * len, out var s1)) _axisPx = (s1 - s0) / len;
            }
            // the turntable turns the character on a drag: held still while a handle is dragged
            _held.Clear();
            foreach (var t in FindObjectsOfType<XCoordRotation>()) if (t != null && t.enabled) { t.enabled = false; _held.Add(t); }
            RetargetPlugin.Log.LogInfo($"gear gizmo: {(h < 3 ? "move" : "scale")} {_tpl} along {(h < 3 ? "xyz"[h].ToString() : h < 6 ? "xyz"[h - 3].ToString() : "all")}, from {a.Offset} {a.Scale}");
        }

        void DragTo(Vector2 mouse)
        {
            var d = mouse - _dragFrom;
            float fine = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? 0.2f : 1f;
            var off = _offFrom;
            var scale = _scaleFrom;
            if (_drag < 6)
            {
                float px = _axisPx.magnitude;
                if (px < 1e-3f) return;
                float along = Vector2.Dot(d, _axisPx / px) / px * fine;    // metres along the handle's own direction
                if (_drag < 3) off[_drag] += along;
                else
                {
                    int i = _drag - 3;
                    scale[i] = _scaleFrom[i] * Mathf.Max(0.05f, 1f + along / (_len * 0.7f));
                }
            }
            else scale = _scaleFrom * Mathf.Max(0.05f, 1f + d.y / 300f * fine);
            GearAdjust.Set(_tpl, off, scale, false);
        }

        void Release()
        {
            foreach (var b in _held) if (b != null) b.enabled = true;
            _held.Clear();
            if (_drag >= 0)
            {
                GearAdjust.Flush();
                var a = GearAdjust.Get(_tpl);
                RetargetPlugin.Log.LogInfo($"gear gizmo: {_tpl} now {a.Offset} {a.Scale}, saved");
            }
            _drag = -1;
            _down = false;
        }

        // ---------------------------------------------------------------- the test

        // test only (gaze_test.txt beside the DLL): once a preview shows her for 20 s, Complicated Characters Core's test file
        // (BepInEx/CCC_test/ask.json, its [Debug] test file control on, the point in screen pixels) holds the mouse beside her head, to her left, to her right, then
        // in front of her face; after 3 s at each, her head and eyes against EFT's are logged and a picture taken. Then the mouse is let go.
        IEnumerator GazeTest()
        {
            RetargetPlugin.Log.LogInfo("gaze test: waiting for a preview with her on");
            float seen = -1f, until = Time.realtimeSinceStartup + 900f;
            while (Time.realtimeSinceStartup < until)
            {
                yield return new WaitForSecondsRealtime(1f);
                if (_cam == null || _camRig == null) { seen = -1f; continue; }
                if (seen < 0f) seen = Time.realtimeSinceStartup;
                if (Time.realtimeSinceStartup - seen >= 20f) break;
            }
            if (seen < 0f || _camRig == null) { RetargetPlugin.Log.LogWarning("gaze test: no preview with her in 900 s"); yield break; }
            var dir = Path.Combine(BepInEx.Paths.BepInExRootPath, "CCC_test");
            Directory.CreateDirectory(dir);
            int seq = 1;
            void Ask(Vector2 at, bool hold)
            {
                var tmp = Path.Combine(dir, "ask.json.tmp");
                File.WriteAllText(tmp, $"{{\"seq\":{seq++},\"screen\":[{at.x:0},{at.y:0}],\"hold\":{(hold ? "true" : "false")}}}");
                var to = Path.Combine(dir, "ask.json");
                if (File.Exists(to)) File.Delete(to);
                File.Move(tmp, to);
            }
            // read after the frame's late updates: Complicated Characters Core turns the head there and the animator puts it back next frame
            yield return new WaitForEndOfFrame();
            RetargetPlugin.Log.LogInfo($"gaze test: start, {_camRig.GazeNote()}");
            Shot("gaze_0_start");
            var head = _camRig.Anchor.position + Vector3.up * 1.65f;
            foreach (var (name, side) in new[] { ("left", -1f), ("right", 1f), ("front", 0f) })
            {
                // her left is the camera's right while she faces it; "front" is in front of her face, nearer the camera
                var p = side == 0f ? head + _camRig.Anchor.forward * 0.6f : head + _cam.transform.right * (side < 0 ? 1f : -1f) * 0.8f;
                if (!ToScreen(p, out var at)) { RetargetPlugin.Log.LogWarning($"gaze test: {name} is not on the screen"); continue; }
                Ask(at, true);
                yield return new WaitForSecondsRealtime(3f);
                yield return new WaitForEndOfFrame();
                var ans = Path.Combine(dir, "answer.json");
                string got = "no answer.json";
                if (File.Exists(ans)) { File.Copy(ans, Path.Combine(dir, $"answer_{name}.json"), true); got = $"answer_{name}.json kept"; }
                RetargetPlugin.Log.LogInfo($"gaze test: mouse {name} of her at {at}: {_camRig.GazeNote()}; CCC: {got}");
                Shot("gaze_" + seq + "_" + name);
                yield return new WaitForSecondsRealtime(1f);
            }
            Ask(Vector2.zero, false);
            RetargetPlugin.Log.LogInfo("gaze test: done, the mouse let go");
        }

        // once a preview shows her with gear for 20 s: a click on the headwear (or the first worn item), a drag of the up arrow, a drag of
        // the middle box, a click off her; a picture after each, then the item's adjust is cleared
        IEnumerator Test()
        {
            RetargetPlugin.Log.LogInfo("gizmo test: waiting for a preview with her on and gear worn");
            float seen = -1f, until = Time.realtimeSinceStartup + 900f;
            while (Time.realtimeSinceStartup < until)
            {
                yield return new WaitForSecondsRealtime(1f);
                bool ready = _cam != null && _camRig != null && _camRig.Gear.Items.Count > 0;
                if (!ready) { seen = -1f; continue; }
                if (seen < 0f) seen = Time.realtimeSinceStartup;
                if (Time.realtimeSinceStartup - seen >= 20f) break;
            }
            if (seen < 0f || _camRig == null) { RetargetPlugin.Log.LogWarning("gizmo test: no preview with her and gear in 900 s"); yield break; }
            string slot = null;
            foreach (var want in new[] { "Headwear", "ArmorVest", "TacticalVest", "Backpack" })
                if (_camRig.Gear.Items.ContainsKey(want) && _camRig.Gear.AnyDrawn(want)) { slot = want; break; }
            if (slot == null) foreach (var kv in _camRig.Gear.Items) if (_camRig.Gear.AnyDrawn(kv.Key)) { slot = kv.Key; break; }
            RetargetPlugin.Log.LogInfo($"gizmo test: camera {_cam.name} ({(_cam.targetTexture != null ? "into a texture" : "to the screen")}), worn {string.Join(", ", new List<string>(_camRig.Gear.Items.Keys))}, clicking {slot}");
            if (slot == null) yield break;
            var rs = _camRig.Gear.SlotRenderers(slot);
            var b = rs[0].bounds;
            foreach (var r in rs) b.Encapsulate(r.bounds);
            if (!ToScreen(b.center, out var at)) { RetargetPlugin.Log.LogWarning("gizmo test: the item is not on the screen"); yield break; }
            _faking = true;
            // the item's box on the screen, tried on a 9 x 9 grid from its middle out: the click goes where a ray meets the item first
            {
                var lo = new Vector2(float.MaxValue, float.MaxValue);
                var hi = new Vector2(float.MinValue, float.MinValue);
                for (int k = 0; k < 8; k++)
                {
                    var corner = new Vector3((k & 1) == 0 ? b.min.x : b.max.x, (k & 2) == 0 ? b.min.y : b.max.y, (k & 4) == 0 ? b.min.z : b.max.z);
                    if (ToScreen(corner, out var cs)) { lo = Vector2.Min(lo, cs); hi = Vector2.Max(hi, cs); }
                }
                int hits = 0, tried = 0;
                bool found = false;
                float bestMargin = 0f;
                string firstWhy = "";
                var pts = new List<Vector2>();
                for (int gx = 0; gx < 9; gx++) for (int gy = 0; gy < 9; gy++) pts.Add(new Vector2(Mathf.Lerp(lo.x, hi.x, (gx + 0.5f) / 9f), Mathf.Lerp(lo.y, hi.y, (gy + 0.5f) / 9f)));
                var mid = (lo + hi) * 0.5f;
                pts.Sort((p1, p2) => (p1 - mid).sqrMagnitude.CompareTo((p2 - mid).sqrMagnitude));
                foreach (var pt in pts)
                {
                    _fakeAt = pt;
                    if (!MouseRay(_cam, out var tr, out _)) continue;
                    tried++;
                    // the point where the item is furthest in front of her, so her idle sway cannot put her face first by the click
                    if (SlotOn(_camRig, tr, out float itemAt, out var why) == slot)
                    {
                        hits++;
                        float margin = Mathf.Min(_herAt, itemAt + 1f) - itemAt;
                        if (!found || margin > bestMargin) { found = true; at = pt; bestMargin = margin; }
                    }
                    else if (firstWhy == "") firstWhy = why;
                }
                RetargetPlugin.Log.LogInfo($"gizmo test: {slot} on the screen {lo} to {hi}, middle {mid}; {hits} of {tried} grid points meet it first{(found ? $", clicking {at}, {bestMargin * 1000f:0} mm in front of her" : $", none (first miss: {firstWhy})")}");
            }
            Shot("gizmo_0_before");
            yield return Wait(10);
            yield return Click(at);
            yield return Wait(10);
            RetargetPlugin.Log.LogInfo($"gizmo test: clicked {at} on {slot}: taken {(_tpl != null ? _slot + " " + _tpl : "nothing")}");
            Shot("gizmo_1_taken");
            yield return Wait(10);
            if (_tpl == null) { _faking = false; yield break; }
            string tpl = _tpl;
            var was = GearAdjust.Get(tpl);
            // the up arrow, from two thirds along its shaft, 60 pixels further out along it
            if (Frame(out var c, out var f, out var len) && ToScreen(c, out var sc) && ToScreen(HandlePoint(1, c, f, len), out var tip))
            {
                var from = Vector2.Lerp(sc, tip, 0.66f);
                var dir = (tip - sc).normalized;
                yield return Drag(from, from + dir * 60f);
                var now = GearAdjust.Get(tpl);
                RetargetPlugin.Log.LogInfo($"gizmo test: up arrow dragged 60 px: offset {was.Offset} -> {now.Offset}, {(now.Offset - was.Offset).magnitude * 1000f:0.0} mm, arrow {(tip - sc).magnitude:0} px for {len:0.000} m");
                yield return Wait(20);
                Shot("gizmo_2_moved");
                yield return Wait(10);
            }
            if (Scales && Frame(out c, out f, out len) && ToScreen(c, out sc))
            {
                var before = GearAdjust.Get(tpl);
                yield return Drag(sc, sc + new Vector2(0f, 45f));
                var now = GearAdjust.Get(tpl);
                RetargetPlugin.Log.LogInfo($"gizmo test: middle box dragged 45 px up: scale {before.Scale} -> {now.Scale}");
                yield return Wait(20);
                Shot("gizmo_3_scaled");
                yield return Wait(10);
            }
            else RetargetPlugin.Log.LogInfo($"gizmo test: {tpl} takes no scale, no boxes drawn");
            // off her, beside her head on the preview: the first point either side, nearest first, inside the preview and on no item
            var off = new Vector2(float.NaN, float.NaN);
            foreach (float d in new[] { 0.4f, -0.4f, 0.6f, -0.6f, 0.8f, -0.8f })
            {
                if (!ToScreen(_camRig.Anchor.position + _cam.transform.right * d + Vector3.up * 1.6f, out var cand)) continue;
                _fakeAt = cand;
                if (!MouseRay(_cam, out var cr, out _) || SlotOn(_camRig, cr, out _, out _) != null) continue;
                off = cand;
                break;
            }
            if (float.IsNaN(off.x)) RetargetPlugin.Log.LogWarning("gizmo test: no point beside her on the preview meets nothing");
            else yield return Click(off);
            yield return Wait(10);
            RetargetPlugin.Log.LogInfo($"gizmo test: clicked off her at {off}: taken {(_tpl ?? "nothing")}");
            Shot("gizmo_4_let_go");
            yield return Wait(10);
            GearAdjust.Clear(tpl);
            _faking = false;
            RetargetPlugin.Log.LogInfo($"gizmo test: done, {tpl}'s adjust cleared ({(GearAdjust.Has(tpl) ? "still there" : "gone")})");
        }

        static IEnumerator Wait(int frames) { for (int i = 0; i < frames; i++) yield return null; }

        IEnumerator Click(Vector2 at)
        {
            _fakeAt = at; _fakeHeld = false;
            yield return Wait(2);
            _fakeHeld = true;
            yield return Wait(2);
            _fakeHeld = false;
            yield return Wait(2);
        }

        IEnumerator Drag(Vector2 from, Vector2 to)
        {
            _fakeAt = from; _fakeHeld = false;
            yield return Wait(3);
            _fakeHeld = true;
            yield return Wait(2);
            for (int i = 1; i <= 15; i++) { _fakeAt = Vector2.Lerp(from, to, i / 15f); yield return null; }
            yield return Wait(2);
            _fakeHeld = false;
            yield return Wait(3);
        }

        static void Shot(string name)
        {
            var dir = Path.Combine(RetargetPlugin.Dir, "out");
            Directory.CreateDirectory(dir);
            ScreenCapture.CaptureScreenshot(Path.Combine(dir, name + ".png"));
        }

        // ---------------------------------------------------------------- drawing

        static readonly Color[] AxisColour = { new Color(0.95f, 0.25f, 0.25f), new Color(0.3f, 0.9f, 0.3f), new Color(0.3f, 0.5f, 1f), Color.white };
        static readonly Color Lit = new Color(1f, 0.9f, 0.2f);

        void Draw(Camera cam)
        {
            if (cam != _cam || _rig == null || !Frame(out var c, out var f, out var len)) return;
            if (_mat == null)
            {
                var sh = Shader.Find("Hidden/Internal-Colored");
                if (sh == null) return;
                _mat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
                _mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                _mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                _mat.SetInt("_Cull", (int)CullMode.Off);
                _mat.SetInt("_ZWrite", 0);
                _mat.SetInt("_ZTest", (int)CompareFunction.Always);
            }
            // a pixel at the item's distance, in metres
            float px = 2f * Vector3.Distance(cam.transform.position, c) * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, cam.pixelHeight);
            var view = cam.transform.forward;
            GL.PushMatrix();
            _mat.SetPass(0);
            GL.Begin(GL.QUADS);
            int lit = _drag >= 0 ? _drag : _hover;
            for (int h = 0; h < 3; h++)
            {
                var dir = f * Axes[h];
                var col = lit == h ? Lit : AxisColour[h];
                Bar(c + dir * len * 0.2f, c + dir * len * 0.82f, 3f * px, view, col);
                // the head: a few bars narrowing to the tip
                for (int k = 0; k < 4; k++)
                {
                    float t0 = 0.82f + k * 0.045f;
                    Bar(c + dir * len * t0, c + dir * len * (t0 + 0.045f), (9f - k * 2f) * px, view, col);
                }
            }
            if (Scales)
                for (int h = 3; h < 7; h++)
                {
                    var p = HandlePoint(h, c, f, len);
                    var col = lit == h ? Lit : AxisColour[h - 3];
                    if (h < 6) Bar(c, p, 2f * px, view, new Color(col.r, col.g, col.b, 0.6f));
                    Box(p, 6f * px, cam.transform, col);
                }
            GL.End();
            GL.PopMatrix();
        }

        // a bar from a to b, width w, turned to face the camera
        static void Bar(Vector3 a, Vector3 b, float w, Vector3 view, Color col)
        {
            var side = Vector3.Cross(b - a, view);
            if (side.sqrMagnitude < 1e-12f) return;
            side = side.normalized * (w * 0.5f);
            GL.Color(col);
            GL.Vertex(a - side); GL.Vertex(a + side); GL.Vertex(b + side); GL.Vertex(b - side);
        }

        static void Box(Vector3 p, float half, Transform cam, Color col)
        {
            var r = cam.right * half;
            var u = cam.up * half;
            GL.Color(col);
            GL.Vertex(p - r - u); GL.Vertex(p + r - u); GL.Vertex(p + r + u); GL.Vertex(p - r + u);
        }
    }
}
