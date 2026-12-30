// The FACES page's expression tiles: one tile per expression of the shown character, its picture the character's own face
// making that expression. Pictures are taken one per frame, only for the tiles near the view, from the page's character
// itself (the face is posed for one frame, drawn by a small camera of our own, and goes back). A click picks the expression
// for the moment being edited, as the Expression row does.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ComplicatedCharactersCore.Faces
{
    internal sealed class FaceTiles : MonoBehaviour
    {
        public FaceTiles(System.IntPtr pointer) : base(pointer) { }

        const float Tile = 104f, TextRoom = 30f, Gap = 6f, Width = 996f, LabelRoom = 300f;
        const int Rows = 3, PictureSize = 144;

        static readonly Color Lit = new Color(0.85f, 0.75f, 0.35f, 1f), Plain = new Color(0f, 0f, 0f, 0.35f), Ink = new Color(0.9f, 0.89f, 0.84f, 1f);

        // pictures by face and expression, kept while the same face is shown
        static readonly Dictionary<string, RenderTexture> Pictures = new Dictionary<string, RenderTexture>();
        static string _picturesOf;

        // CCC 1.0.8: the tile blocks alive now; the last one destroyed frees every kept picture (taken again when the page opens)
        static int _live;

        // CCC 1.0.8: Own is the tile's own picture (the Default tile's, not kept in Pictures), known without its image
        sealed class Cell { public RectTransform Rt; public RawImage Pic; public Image Frame; public TextMeshProUGUI Label; public FaceClip Clip; public RenderTexture Own; }

        readonly List<Cell> _cells = new List<Cell>();
        ScrollRect _scroll;
        RectTransform _content;
        TMP_FontAsset _font;
        string _face, _editing;
        int _clips = -1;
        Camera _cam;
        RenderTexture _draw;   // CCC 1.0.8: the one multisampled picture the tile camera draws into
        bool _busy;

        /// <summary>The tile block, made right under the Expression row in Fem's section (laid out as Fem's own wide rows).</summary>
        internal static void Build(RectTransform area, TMP_FontAsset font)
        {
            var block = Il2CppCompat.UiObject("faces row Expression tiles");
            block.transform.SetParent(area, false);
            var le = block.AddComponent<LayoutElement>();
            le.preferredHeight = le.minHeight = Rows * (Tile + TextRoom + Gap) + 4f;
            le.preferredWidth = 696f;
            var inner = NewRect("Inner", block.transform);
            Stretch(inner);
            inner.offsetMin = new Vector2(-LabelRoom, 0f);

            var view = NewRect("View", inner);
            Stretch(view);
            view.gameObject.AddComponent<RectMask2D>();
            view.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.2f);
            var content = NewRect("Content", view);
            content.anchorMin = new Vector2(0f, 1f); content.anchorMax = new Vector2(1f, 1f); content.pivot = new Vector2(0.5f, 1f);
            content.offsetMin = content.offsetMax = Vector2.zero;
            var grid = content.gameObject.AddComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(Tile, Tile + TextRoom);
            grid.spacing = new Vector2(Gap, Gap);
            grid.padding = new RectOffset(4, 4, 4, 4);
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var scroll = inner.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = view; scroll.content = content; scroll.horizontal = false; scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped; scroll.scrollSensitivity = 30f;

            var tiles = block.AddComponent<FaceTiles>();
            tiles._scroll = scroll; tiles._content = content; tiles._font = font;
        }

        void OnDisable()
        {
            StopAllCoroutines();
            _busy = false;
            FacePreview.Snap = null;
            PreviewHold.Release();
            if (_cam != null) _cam.enabled = false;
        }

        void Awake() => _live++;

        void OnDestroy()
        {
            FacePreview.Snap = null;
            PreviewHold.Release();
            if (_cam != null) Destroy(_cam.gameObject);
            // CCC 1.0.8: each tile's own picture (the Default tile's) is freed with the block
            foreach (var c in _cells) Forget(c);
            _cells.Clear();
            // CCC 1.0.8: the shared multisampled picture the camera draws into
            if (_draw != null) { _draw.Release(); Destroy(_draw); _draw = null; }
            // CCC 1.0.8: with the last block gone the kept pictures are freed too
            if (--_live <= 0) { _live = 0; DropPictures(); _picturesOf = null; }
        }

        float _next;

        void Update()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.2f;
            var r = FaceMenu.First();
            string face = r?.Face;
            if (face != _face || (r != null && r.Data.Clips.Count != _clips)) Fill(r);
            if (r == null) return;
            if (_reset) { _reset = false; if (!_busy) { DropPictures(); Fill(r); } else _reset = true; }
            if (_editing != FaceMenu.Editing) { _editing = FaceMenu.Editing; if (_cells.Count > 0) Forget(_cells[0]); }
            int lit = FaceMenu.ChosenIndex(r);
            for (int i = 0; i < _cells.Count; i++) _cells[i].Frame.color = i == lit ? Lit : Plain;
            if (_cells.Count > 0) _cells[0].Label.text = FaceMenu.DefaultLabel(r);
            if (!_busy && Due() != null) StartCoroutine(TakeAll(r));
        }

        // CCC 0.4.12: "Reset previews" on the page: every picture of the shown face is dropped and taken again
        static bool _reset;
        internal static void ResetPictures() => _reset = true;

        static void DropPictures()
        {
            foreach (var p in Pictures.Values) if (p != null) { p.Release(); Destroy(p); }
            Pictures.Clear();
        }

        void Fill(FaceRig r)
        {
            _face = r?.Face;
            _clips = r?.Data.Clips.Count ?? -1;
            foreach (var c in _cells) { Forget(c); Destroy(c.Rt.gameObject); }
            _cells.Clear();
            if (_picturesOf != _face) { DropPictures(); _picturesOf = _face; }
            if (r == null) return;
            Add(r, 0, "Default", null);
            Add(r, 1, "None", FaceRig.NoneClipShared);
            for (int i = 0; i < r.Data.Clips.Count; i++) Add(r, i + 2, FaceMenu.Pretty(r.Data.Clips[i].Info.name, r.Data), r.Data.Clips[i]);
            _content.anchoredPosition = Vector2.zero;
            Fit(_cells.Count);
        }

        // CCC 0.4.8: the block is as tall as the rows its tiles take, up to Rows (more scroll inside it). It always kept three rows,
        // and a character with 11 expressions left a row's gap above the rows under it, which then fell off the bottom of the page.
        void Fit(int tiles)
        {
            int perRow = Mathf.Max(1, Mathf.FloorToInt((Width - 8f + Gap) / (Tile + Gap)));
            int rows = Mathf.Clamp((tiles + perRow - 1) / perRow, 1, Rows);
            var le = GetComponent<LayoutElement>();
            float h = rows * (Tile + TextRoom + Gap) + 4f;
            if (le == null || Mathf.Approximately(le.preferredHeight, h)) return;
            le.preferredHeight = le.minHeight = h;
            if (transform.parent is RectTransform parent) LayoutRebuilder.MarkLayoutForRebuild(parent);
        }

        void Add(FaceRig r, int index, string text, FaceClip clip)
        {
            var rt = NewRect("tile " + index, _content);
            var frame = rt.gameObject.AddComponent<Image>();
            frame.color = Plain;
            var btn = rt.gameObject.AddComponent<Button>();
            btn.targetGraphic = frame;
            btn.onClick.AddListener(() => FaceMenu.Choose(index));
            var pic = NewRect("Picture", rt);
            pic.anchorMin = new Vector2(0f, 1f); pic.anchorMax = new Vector2(1f, 1f); pic.pivot = new Vector2(0.5f, 1f);
            pic.sizeDelta = new Vector2(-6f, Tile - 6f); pic.anchoredPosition = new Vector2(0f, -3f);
            var raw = pic.gameObject.AddComponent<RawImage>();
            raw.color = new Color(1f, 1f, 1f, 0f);
            raw.raycastTarget = false;
            var lab = NewRect("Label", rt);
            lab.anchorMin = Vector2.zero; lab.anchorMax = new Vector2(1f, 0f); lab.pivot = new Vector2(0.5f, 0f);
            lab.sizeDelta = new Vector2(-4f, TextRoom); lab.anchoredPosition = new Vector2(0f, 1f);
            var tmp = lab.gameObject.AddComponent<TextMeshProUGUI>();
            if (_font != null) tmp.font = _font;
            tmp.fontSize = 12f; tmp.color = Ink; tmp.alignment = TextAlignmentOptions.Center;
            tmp.enableWordWrapping = true; tmp.overflowMode = TextOverflowModes.Ellipsis; tmp.raycastTarget = false;
            tmp.text = text;
            var cell = new Cell { Rt = rt, Pic = raw, Frame = frame, Label = tmp, Clip = clip };
            _cells.Add(cell);
            if (clip != null && Pictures.TryGetValue(clip.Info.name, out var had) && had != null) Show(cell, had);
        }

        static void Show(Cell c, Texture t) { c.Pic.texture = t; c.Pic.color = Color.white; }

        void Forget(Cell c)
        {
            // CCC 1.0.8: the tile's own picture is freed even when its image is already gone (the page being destroyed)
            var kept = c.Own;
            c.Own = null;
            if (c.Pic != null)
            {
                // a picture not kept by expression (the Default tile's) is the tile's own
                if (c.Pic.texture is RenderTexture own && own != kept && !Pictures.ContainsValue(own)) { own.Release(); Destroy(own); }
                c.Pic.texture = null;
                c.Pic.color = new Color(1f, 1f, 1f, 0f);
            }
            if (kept != null && !Pictures.ContainsValue(kept)) { kept.Release(); Destroy(kept); }
        }

        /// <summary>The first tile in or near the view that has no picture yet.</summary>
        Cell Due()
        {
            if (_scroll == null) return null;
            var view = (RectTransform)_scroll.viewport;
            float top = _content.anchoredPosition.y - (Tile + TextRoom), bottom = _content.anchoredPosition.y + view.rect.height + (Tile + TextRoom);
            foreach (var c in _cells)
            {
                if (c.Pic.texture != null) continue;
                float y = -c.Rt.anchoredPosition.y;
                if (y < top || y > bottom) continue;
                return c;
            }
            return null;
        }

        // CCC 0.4.12: the due pictures are taken in one go, one per frame, while head tracking and physics leave the characters at
        // rest (PreviewHold); they go on again when the last one is taken. Before, a picture caught the head wherever the look
        // around had turned it, and the hair wherever it had swung.
        IEnumerator TakeAll(FaceRig r)
        {
            _busy = true;
            PreviewHold.Keep();
            int taken = 0;
            float from = Time.unscaledTime;
            try
            {
                yield return null;                        // a frame for the head and the hair to come to rest
                for (int n = 0; n < 200; n++)
                {
                    if (r == null || FaceMenu.First() != r) yield break;
                    var cell = Due();
                    if (cell == null) yield break;
                    PreviewHold.Keep();
                    yield return Take(r, cell);
                    taken++;
                }
            }
            finally
            {
                PreviewHold.Release();
                _busy = false;
                if (taken > 0) FacesPlugin.Log.LogInfo($"FACES tiles: {taken} picture(s) of {_face} in {Time.unscaledTime - from:0.00} s, head tracking and physics at rest and worn gear hidden meanwhile");
            }
        }

        IEnumerator Take(FaceRig r, Cell cell)
        {
            try
            {
                var clip = cell.Clip ?? FaceMenu.DefaultClip(r);
                if (clip == null) clip = FaceRig.NoneClipShared;
                FacePreview.Snap = clip;
                FacePreview.SnapT = clip.Info.loop ? clip.Length * 0.5f : clip.Length * 0.45f;
                yield return null;                        // this frame's LateUpdate poses the face
                yield return new WaitForEndOfFrame();     // and its skinning is done: draw it
                if (r == null || cell.Rt == null || FaceMenu.First() != r) yield break;
                // CCC 1.0.8: drawn into one shared multisampled picture, then copied into a plain one that is kept: the same
                // smooth edges, without a multisampled picture (and its depth) kept per expression
                if (_draw == null) _draw = new RenderTexture(PictureSize, PictureSize, 16) { antiAliasing = 4, name = "CCC face tile draw" };
                if (Draw(r, _draw))
                {
                    var rt = new RenderTexture(PictureSize, PictureSize, 0) { antiAliasing = 1, name = "CCC face tile" };
                    var was = RenderTexture.active;
                    Graphics.Blit(_draw, rt);
                    RenderTexture.active = was;
                    string key = cell.Clip != null ? cell.Clip.Info.name : null;
                    if (key != null) { if (Pictures.TryGetValue(key, out var old) && old != null && old != rt) { old.Release(); Destroy(old); } Pictures[key] = rt; }
                    else { Forget(cell); cell.Own = rt; }   // CCC 1.0.8: known as the tile's own, freed with it
                    Show(cell, rt);
                }
                else Show(cell, Texture2D.blackTexture);
            }
            finally
            {
                FacePreview.Snap = null;
            }
        }

        // the face from the front, as the page's camera sees the character: aimed from the head toward the nearest camera
        // that draws the head's layer, 75 cm out, 24 degrees wide. The menu's own lights leave the face dark without the
        // menu camera's exposure, so a key and a fill light on the head's layer are switched on for this render only.
        bool Draw(FaceRig r, RenderTexture rt)
        {
            var head = r.HeadBone;
            var smr = r.Smr;
            if (head == null || smr == null) return false;
            Camera near = null;
            float best = 100f;
            int layer = smr.gameObject.layer;
            foreach (var c in Camera.allCameras)
            {
                if (c == null || c == _cam || (c.cullingMask & (1 << layer)) == 0) continue;
                float d = (c.transform.position - head.position).sqrMagnitude;
                if (d < best) { best = d; near = c; }
            }
            var dir = near != null ? Vector3.ProjectOnPlane(near.transform.position - head.position, Vector3.up) : Vector3.zero;
            dir = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.ProjectOnPlane(r.transform.root.forward, Vector3.up).normalized;
            if (_cam == null)
            {
                var go = new GameObject("CCC face tile camera");
                _cam = go.AddComponent<Camera>();
                _cam.enabled = false;
                _cam.clearFlags = CameraClearFlags.SolidColor;
                _cam.backgroundColor = new Color(0.1f, 0.1f, 0.1f, 1f);
                _cam.fieldOfView = 24f;
                _cam.nearClipPlane = 0.05f;
                _cam.farClipPlane = 5f;
            }
            if (_key == null) { _key = TileLight("CCC face tile key", 1.15f); _fill = TileLight("CCC face tile fill", 0.45f); }
            _cam.cullingMask = 1 << layer;
            var face = head.position + Vector3.up * 0.01f + dir * 0.06f;
            _cam.transform.position = face + dir * 0.75f;
            _cam.transform.LookAt(face, Vector3.up);
            var side = Vector3.Cross(Vector3.up, dir);
            _key.transform.rotation = Quaternion.LookRotation(-(dir + side * 0.5f + Vector3.up * 0.45f));
            _fill.transform.rotation = Quaternion.LookRotation(-(dir - side * 0.8f));
            _key.cullingMask = _fill.cullingMask = 1 << layer;
            _cam.targetTexture = rt;
            _key.enabled = _fill.enabled = true;
            var hidden = HideHeadGear(r);
            try { _cam.Render(); }
            finally
            {
                _key.enabled = _fill.enabled = false;
                _cam.targetTexture = null;
                foreach (var h in hidden) if (h != null) h.forceRenderingOff = false;
            }
            return true;
        }

        // CCC 0.4.9: the tiles show the face, so what is worn (0.4.9 the head's gear: a mask drew over every expression; 0.4.12
        // all of it, a vest's collar or a slung weapon came into the picture too) is left out of their pictures. Its renderers, and
        // the retarget's copies of them, are off for this one render; those already off (Fem Reshape's HIDE GEAR) are left as they are.
        static readonly string[] GearSlots = SlotNames();
        static string[] SlotNames()
        {
            try { return Enum.GetNames(typeof(EFT.InventoryLogic.EquipmentSlot)); }
            catch (Exception)
            {
                return new[] { "FirstPrimaryWeapon", "SecondPrimaryWeapon", "Holster", "Scabbard", "Backpack", "SecuredContainer", "TacticalVest",
                               "ArmorVest", "Pockets", "Eyewear", "FaceCover", "Headwear", "Earpiece", "Dogtag", "ArmBand" };
            }
        }
        static readonly List<Renderer> _gear = new List<Renderer>();
        static List<Renderer> HideHeadGear(FaceRig r)
        {
            var off = new List<Renderer>();
            try
            {
                var body = ComplicatedCharactersCore.Physics.HeadGear.BodyOf(r.transform);
                if (body == null) return off;
                ComplicatedCharactersCore.Physics.HeadGear.SlotRenderers(body, _gear, true, GearSlots);
                var pb = body as EFT.PlayerBody;
                if (pb != null) foreach (var s in GearSlots) _gear.AddRange(RetargetProto.RetargetApi.SlotRenderers(pb, s));
                foreach (var g in _gear)
                {
                    if (g == null || g.forceRenderingOff || off.Contains(g)) continue;
                    g.forceRenderingOff = true;
                    off.Add(g);
                }
            }
            catch (Exception e) { FacesPlugin.Log.LogWarning("FACES tiles: gear not hidden for the picture: " + e.Message); }
            return off;
        }

        Light _key, _fill;

        Light TileLight(string name, float intensity)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var l = go.AddComponent<Light>();
            l.type = LightType.Directional;
            l.intensity = intensity;
            l.color = new Color(1f, 0.97f, 0.92f);
            l.shadows = LightShadows.None;
            l.enabled = false;
            return l;
        }

        static RectTransform NewRect(string name, Transform parent)
        {
            var go = Il2CppCompat.UiObject(name);
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = rt.offsetMax = Vector2.zero; rt.pivot = new Vector2(0.5f, 0.5f);
        }
    }
}
