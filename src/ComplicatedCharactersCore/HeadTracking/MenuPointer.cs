// Menu characters follow the mouse. The pointer's place on the picture that shows the character (a camera drawing into a
// RawImage, or straight to the screen) becomes a ray from that camera; the point looked at sits on that ray, a set
// distance in front of the face, so the pointer on the face means eye contact and the pointer at the side a turn.
using System;
using UnityEngine;
using UnityEngine.UI;

namespace ComplicatedCharactersCore.HeadTracking
{
    internal static class MenuPointer
    {
        static Vector3 _lastMouse;
        static float _lastMove = -999f;
        static int _frame = -1;

        static void Follow()
        {
            if (_frame == Time.frameCount) return;
            _frame = Time.frameCount;
            var m = Input.mousePosition;
            if ((m - _lastMouse).sqrMagnitude > 1f) { _lastMove = Time.unscaledTime; _lastMouse = m; }
        }

        /// <summary>The camera that shows a menu body: of the enabled cameras drawing its layer, the one drawn last.</summary>
        public static Camera CameraFor(HeadLook h)
        {
            var r = h.Body != null ? h.Body.GetComponentInChildren<SkinnedMeshRenderer>() : null;
            if (r == null) return null;
            int mask = 1 << r.gameObject.layer;
            Camera best = null;
            foreach (var c in Camera.allCameras)
                if (c != null && c.enabled && (c.cullingMask & mask) != 0 && !c.name.StartsWith("CCC") && (best == null || c.depth > best.depth)) best = c;
            return best;
        }

        public static bool Point(HeadLook h, Vector3 eyes, out Vector3 point)
        {
            point = default;
            Follow();
            var cam = h.ViewCam;
            if (cam == null || !cam.isActiveAndEnabled) { h.ViewCam = CameraFor(h); cam = h.ViewCam; if (cam == null) { SetWhy(Miss.NoCamera); return false; } }
            Vector2 vp;
            if (TestControl.FakeMouse.HasValue) vp = TestControl.FakeMouse.Value;
            else if (TestControl.FakeScreen.HasValue) { if (!Viewport(h, cam, TestControl.FakeScreen.Value, out vp)) return false; }
            else
            {
                if (Time.unscaledTime - _lastMove > HT.MouseHold.Value) { SetWhy(Miss.None); return false; }   // the mouse is resting: not a fault
                if (!Viewport(h, cam, Input.mousePosition, out vp)) return false;
            }
            vp.x = Mathf.Clamp(vp.x, -0.5f, 1.5f);
            vp.y = Mathf.Clamp(vp.y, -0.5f, 1.5f);
            // vp is a place on the camera's whole picture (its target texture, or the screen); the camera may draw into
            // only part of it (its rect), so go through pixels
            var ray = cam.ScreenPointToRay(new Vector3(vp.x * TargetWidth(cam), vp.y * TargetHeight(cam), 0f));
            float depth = Vector3.Dot(eyes - ray.origin, cam.transform.forward);
            if (depth < 0.2f) { SetWhy(Miss.Behind, cam); return false; }
            // the pointer's place at the face's depth, brought toward the camera by the mouse distance
            var onPlane = ray.GetPoint(depth / Mathf.Max(0.01f, Vector3.Dot(ray.direction, cam.transform.forward)));
            point = onPlane + (cam.transform.position - eyes).normalized * HT.MouseDepth.Value;
            LastViewport = vp;
            SetWhy(Miss.None);
            return true;
        }

        internal static Vector2 LastViewport;

        internal static float TargetWidth(Camera cam) => cam.targetTexture != null ? cam.targetTexture.width : Screen.width;
        internal static float TargetHeight(Camera cam) => cam.targetTexture != null ? cam.targetTexture.height : Screen.height;

        /// <summary>A world point's place on the camera's whole picture, 0..1 (not the camera's own viewport).</summary>
        internal static Vector3 OnPicture(Camera cam, Vector3 world)
        {
            var p = cam.WorldToScreenPoint(world);
            return new Vector3(p.x / TargetWidth(cam), p.y / TargetHeight(cam), p.z);
        }

        // why the pointer was last not followed, for the log ("" = followed).
        // CCC 1.0.8: kept as a reason and the object it names; the text is built only when asked after either changed (it was
        // built anew every frame for every menu character)
        enum Miss { None, NoCamera, Behind, NoPicture, PictureMissed }
        static Miss _miss;
        static UnityEngine.Object _missOf;
        static string _whyText = "";

        static void SetWhy(Miss m, UnityEngine.Object of = null)
        {
            if (m == _miss && ReferenceEquals(of, _missOf)) return;
            _miss = m;
            _missOf = of;
            _whyText = null;
        }

        internal static string Why
        {
            get
            {
                if (_whyText != null) return _whyText;
                string n = _missOf != null ? _missOf.name : "-";
                switch (_miss)
                {
                    case Miss.NoCamera: _whyText = "no camera shows the character"; break;
                    case Miss.Behind: _whyText = $"the character is behind camera '{n}'"; break;
                    case Miss.NoPicture: _whyText = $"no picture on screen shows camera '{n}'"; break;
                    case Miss.PictureMissed: _whyText = $"the pointer misses picture '{n}'"; break;
                    default: _whyText = ""; break;
                }
                return _whyText;
            }
        }

        // the RawImage that shows the camera's picture, kept per character while it does. 0.2.3: first looked for among the
        // character's own UI parents (the screen panel the character stands in, e.g. PlayerModelView), so a second picture of the
        // same render texture elsewhere, or a picture whose texture is not the camera's own, does not lose the mouse; a whole
        // scene search only if that finds nothing, at most once a second
        static RawImage PictureFor(HeadLook h, Camera cam)
        {
            var img = h.Picture;
            if (img != null && img.isActiveAndEnabled && (img.texture == cam.targetTexture || h.PictureNear)) return img;
            h.Picture = null; h.PictureNear = false;
            if (Time.unscaledTime < h.NextPicture) return null;
            h.NextPicture = Time.unscaledTime + 1f;
            // the character's own parents: a picture of the camera's own texture first, else the closest picture of any render
            // texture (one search of the highest parent covers every level below it)
            Transform top = h.transform.parent;
            for (int up = 0; top != null && top.parent != null && up < 9; up++) top = top.parent;
            RawImage near = null;
            int nearDepth = int.MaxValue;
            if (top != null)
                foreach (var ri in top.GetComponentsInChildren<RawImage>(false))
                {
                    if (ri == null || !ri.isActiveAndEnabled || !(ri.texture is RenderTexture)) continue;
                    if (ri.texture == cam.targetTexture) { h.Picture = ri; return ri; }
                    int d = SharedDepth(h.transform, ri.transform);
                    if (d < nearDepth) { near = ri; nearDepth = d; }
                }
            // anywhere in the scene, by texture
            foreach (var ri in UnityEngine.Object.FindObjectsOfType<RawImage>())
                if (ri != null && ri.isActiveAndEnabled && ri.texture == cam.targetTexture) { h.Picture = ri; return ri; }
            if (near != null) { h.Picture = near; h.PictureNear = true; }
            return near;
        }

        /// <summary>How many parents up from `a` the first one that also holds `b` is (smaller = closer).</summary>
        static int SharedDepth(Transform a, Transform b)
        {
            int d = 0;
            for (var t = a; t != null; t = t.parent, d++) if (b.IsChildOf(t)) return d;
            return int.MaxValue;
        }

        static bool Viewport(HeadLook h, Camera cam, Vector3 mouse, out Vector2 vp)
        {
            vp = default;
            if (cam.targetTexture == null)
            {
                vp = new Vector2(mouse.x / Screen.width, mouse.y / Screen.height);
                return true;
            }
            var _img = PictureFor(h, cam);
            if (_img == null) { SetWhy(Miss.NoPicture, cam); return false; }
            var rt = _img.rectTransform;
            var canvas = _img.canvas;
            Camera uiCam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, mouse, uiCam, out var local)) { SetWhy(Miss.PictureMissed, _img); return false; }
            var rect = rt.rect;
            var uv = _img.uvRect;
            float nx = (local.x - rect.xMin) / Mathf.Max(1f, rect.width), ny = (local.y - rect.yMin) / Mathf.Max(1f, rect.height);
            vp = new Vector2(uv.x + nx * uv.width, uv.y + ny * uv.height);
            return true;
        }
    }
}
