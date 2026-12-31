using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using EFT;
using EFT.UI;
using EFT.Utilities;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace FemReshapeEverything
{
    /// <summary>
    /// Shaping on the Reshape page's character itself. The body region under the mouse is lit and named. Dragging on it
    /// moves that region's slider (the cursor hides and the label stays put while dragging, Shift for fine steps, a right
    /// click cancels), a click shows its slider in the list. A right drag, or a left drag that starts off the body, turns
    /// the character, and the wheel zooms in and out about the middle of the view. The region is read from the
    /// reshaped meshes' own region shapes, so it is the one the slider moves.
    /// </summary>
    internal sealed class ReshapeSculpt : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IBeginDragHandler,
        IDragHandler, IEndDragHandler, IScrollHandler, IPointerClickHandler
    {
        public ReshapeSculpt(System.IntPtr pointer) : base(pointer) { }

        // Slider steps per pixel dragged, and with Shift held.
        private const float Step = 0.25f, FineStep = 0.05f;
        // How near the mouse a vertex must be, in pixels, to count as under it.
        private const float PickRadius = 14f;
        // How far the highlight sits out from the surface, in the mesh's own units (metres).
        private const float LiftOff = 0.004f;
        // How long the highlight stays off after a reset or a drag, so the shape itself can be seen.
        private const float QuietTime = 0.8f;
        // Zoom: the most, the step per wheel notch, and how fast it eases there.
        private const float MaxZoom = 2.5f, ZoomStep = 1.15f, ZoomSpeed = 14f;

        internal static InventoryPlayerModelWithStatsWindow Sculpting;

        private static readonly Dictionary<Mesh, int[]> RegionOfVertex = new Dictionary<Mesh, int[]>();
        private static readonly Dictionary<(Mesh, int), int[]> RegionTriangles = new Dictionary<(Mesh, int), int[]>();
        private static Material _lit;
        private static bool _litMissing;

        public InventoryPlayerModelWithStatsWindow Window;
        public ReshapePreview Preview;
        public Func<Vector2> Range;
        /// <summary>A region was clicked, or its drag began: the page shows its slider.</summary>
        public Action<int> Picked;
        /// <summary>
        /// Whether body parts can be lit, picked and shaped on the character now (only on the tab with the body sliders);
        /// turning and zoom always work. Null: always.
        /// </summary>
        public Func<bool> Allowed;
        private bool CanPick => Allowed == null || Allowed();
        /// <summary>The region whose slider the mouse is over in the list (lit on the character), -1 for none.</summary>
        internal int RowRegion = -1;

        private RectTransform _label;
        private TextMeshProUGUI _labelText;
        private Canvas _labelCanvas;
        private Camera _eventCamera;
        private bool _over, _dragging, _wasPaused, _warp;
        private int _region = -1, _startValue;
        private float _value, _quietUntil, _cancelTime = -1f;
        private Vector2 _pinned;
        private Point _anchor, _returnTo;
        private Vector3 _lastMouse = new Vector3(-1f, -1f);
        private float _nextPick;
        private readonly List<Baked> _baked = new List<Baked>();
        private readonly HashSet<Renderer> _farLods = new HashSet<Renderer>();
        // Zoom: the middle of the character's picture shown larger.
        private RawImage _image;
        private Rect _fullUv;
        private float _zoom = 1f, _zoomTarget = 1f;
        private Vector2 _zoomAt = new Vector2(0.5f, 0.5f);

        public bool Dragging => _dragging;

        [StructLayout(LayoutKind.Sequential)]
        private struct Point
        {
            public int X, Y;
        }

        // While shaping, the cursor is held where the drag began, so it never runs into the screen's edge.
        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out Point point);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        private sealed class Baked
        {
            public SkinnedMeshRenderer Renderer;
            public Mesh Mesh = new Mesh();
            public Mesh Lit = new Mesh();
            public readonly List<Vector3> Vertices = new List<Vector3>();
            public readonly List<Vector3> Normals = new List<Vector3>();
            public readonly List<Color32> White = new List<Color32>();
        }

        /// <summary>The label that follows the mouse, in the window's canvas.</summary>
        public void Build(TMP_Text style)
        {
            var go = Il2CppCompat.UiObject("Sculpt Label");
            go.layer = Window.gameObject.layer;
            _label = (RectTransform)go.transform;
            _label.SetParent(Window.transform, false);
            // The window lays out its children: left in, the label would squeeze the character's picture when shown.
            go.AddComponent<LayoutElement>().ignoreLayout = true;
            // Its own canvas, sorted above the page, so the settings panel beside the character does not cover it.
            _labelCanvas = go.AddComponent<Canvas>();
            _label.anchorMin = _label.anchorMax = new Vector2(0.5f, 0.5f);
            _label.pivot = new Vector2(0f, 1f);
            _label.sizeDelta = new Vector2(420f, 60f);
            var background = go.AddComponent<Image>();
            background.color = new Color(0f, 0f, 0f, 0.6f);
            background.raycastTarget = false;
            var text = Il2CppCompat.UiObject("Text");
            text.layer = go.layer;
            var rt = (RectTransform)text.transform;
            rt.SetParent(_label, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(8f, 4f);
            rt.offsetMax = new Vector2(-8f, -4f);
            _labelText = text.AddComponent<TextMeshProUGUI>();
            _labelText.font = style.font;
            _labelText.fontSize = style.fontSize;
            _labelText.color = style.color;
            _labelText.alignment = TextAlignmentOptions.TopLeft;
            _labelText.raycastTarget = false;
            var fitter = go.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var layout = go.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(8, 8, 4, 4);
            layout.childControlWidth = layout.childControlHeight = true;
            _label.SetAsLastSibling();
            go.SetActive(false);
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            _over = true;
            _eventCamera = eventData.enterEventCamera;
            _nextPick = 0f;
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _over = false;
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            // A left drag that starts on a region shapes it; off the body, with another button or on a locked page it turns.
            if (eventData.button != PointerEventData.InputButton.Left || Plugin.PageLocked.Value || !CanPick)
            {
                return;
            }
            _region = Pick(eventData.pressPosition);
            if (_region < 0)
            {
                return;
            }
            var moved = eventData.position - eventData.pressPosition;
            _dragging = true;
            Sculpting = Window;
            _value = _startValue = Plugin.RegionSliders[_region].Value;
            _wasPaused = Preview.Paused;
            Preview.SetPaused(true);
            _pinned = eventData.pressPosition;
            // Only a real press holds the cursor (the mouse is read from the system while it is held).
            _warp = Input.GetMouseButton(0) && GetCursorPos(out _anchor);
            if (_warp)
            {
                _returnTo = new Point { X = _anchor.X - Mathf.RoundToInt(moved.x), Y = _anchor.Y + Mathf.RoundToInt(moved.y) };
                Cursor.visible = false;
                Move(moved.x);
            }
            else
            {
                // OnDrag follows at once with this frame's movement; the rest of the way from the press counts here.
                Move(moved.x - eventData.delta.x);
            }
            Picked?.Invoke(_region);
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (_dragging && !_warp)
            {
                Move(eventData.delta.x);
            }
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            Stop(false);
            if (Sculpting == Window)
            {
                Sculpting = null;
            }
        }

        public void OnScroll(PointerEventData eventData)
        {
            if (Mathf.Abs(eventData.scrollDelta.y) < 0.01f || _dragging)
            {
                return;
            }
            Zoom(eventData.position, eventData.scrollDelta.y);
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.dragging || _dragging || !CanPick)
            {
                return;
            }
            try
            {
                if (eventData.button == PointerEventData.InputButton.Left)
                {
                    int region = Pick(eventData.position);
                    if (region >= 0)
                    {
                        Picked?.Invoke(region);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Reshape page: {ex}");
            }
        }

        private void Move(float pixels)
        {
            bool fine = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            var range = Range();
            _value = Mathf.Clamp(_value + pixels * (fine ? FineStep : Step), range.x, range.y);
            var entry = Plugin.RegionSliders[_region];
            int value = Mathf.RoundToInt(_value);
            if (entry.Value != value)
            {
                entry.Value = value;
            }
            ShowLabel(_pinned);
        }

        private int Clamp(int value)
        {
            var range = Range();
            return Mathf.Clamp(value, (int)range.x, (int)range.y);
        }

        /// <summary>
        /// Ends a shaping drag: the region keeps its new value, or goes back to where it was (cancel). The turn stays off
        /// until the button is let go.
        /// </summary>
        public void Stop(bool cancel)
        {
            if (!_dragging)
            {
                return;
            }
            _dragging = false;
            if (cancel && _region >= 0)
            {
                Plugin.RegionSliders[_region].Value = _startValue;
            }
            Preview.SetPaused(_wasPaused);
            if (_warp)
            {
                _warp = false;
                SetCursorPos(_returnTo.X, _returnTo.Y);
                Cursor.visible = true;
            }
            _quietUntil = Time.unscaledTime + QuietTime * 0.5f;
            _nextPick = 0f;
        }

        /// <summary>The whole character again, zoomed out.</summary>
        public void ResetView()
        {
            _zoomTarget = 1f;
            _zoomAt = new Vector2(0.5f, 0.5f);
        }

        private void Zoom(Vector2 mouse, float notches)
        {
            var body = Window._playerModelView != null ? Window._playerModelView.PlayerBody : null;
            if (body == null || !View(body, out _, out var screen, out var image) || image == null || !screen.Contains(mouse))
            {
                return;
            }
            if (_image != image)
            {
                _image = image;
                _fullUv = image.uvRect;
            }
            _zoomTarget = Mathf.Clamp(_zoomTarget * Mathf.Pow(ZoomStep, notches), 1f, MaxZoom);
            _zoomAt = new Vector2(0.5f, 0.5f);
        }

        private void UpdateZoom()
        {
            if (_image == null || Mathf.Abs(_zoom - _zoomTarget) < 0.0005f)
            {
                return;
            }
            _zoom = Mathf.Abs(_zoom - _zoomTarget) < 0.002f ? _zoomTarget : Mathf.Lerp(_zoom, _zoomTarget, 1f - Mathf.Exp(-ZoomSpeed * Time.unscaledDeltaTime));
            // The middle of the picture stays the middle as it grows.
            var uv = _image.uvRect;
            float u = uv.x + _zoomAt.x * uv.width, v = uv.y + _zoomAt.y * uv.height;
            float w = _fullUv.width / _zoom, h = _fullUv.height / _zoom;
            float x = Mathf.Clamp(u - _zoomAt.x * w, _fullUv.xMin, _fullUv.xMax - w);
            float y = Mathf.Clamp(v - _zoomAt.y * h, _fullUv.yMin, _fullUv.yMax - h);
            _image.uvRect = new Rect(x, y, w, h);
        }

        private void OnDisable()
        {
            Stop(false);
            if (Sculpting == Window)
            {
                Sculpting = null;
            }
            _over = false;
            _region = -1;
            RowRegion = -1;
            if (_label != null)
            {
                _label.gameObject.SetActive(false);
            }
            if (_image != null)
            {
                _image.uvRect = _fullUv;
                _image = null;
            }
            _zoom = _zoomTarget = 1f;
        }

        private void Update()
        {
            try
            {
                UpdateZoom();
                if (_dragging && _warp)
                {
                    if (!Input.GetMouseButton(0) || !Application.isFocused)
                    {
                        Stop(false);
                    }
                    else if (Input.GetMouseButtonDown(1))
                    {
                        _cancelTime = Time.unscaledTime;
                        Stop(true);
                    }
                    else if (GetCursorPos(out var now))
                    {
                        Cursor.visible = false;
                        if (now.X != _anchor.X || now.Y != _anchor.Y)
                        {
                            SetCursorPos(_anchor.X, _anchor.Y);
                            Move(now.X - _anchor.X);
                        }
                    }
                }
                if (!_dragging)
                {
                    var mouse = Input.mousePosition;
                    if (!_over || !CanPick)
                    {
                        _region = -1;
                    }
                    else if (mouse != _lastMouse && Time.unscaledTime >= _nextPick)
                    {
                        // Looked up at most ten times a second, and only when the mouse moved.
                        _lastMouse = mouse;
                        _nextPick = Time.unscaledTime + 0.1f;
                        _region = Pick(mouse);
                    }
                }
                if (_region >= 0)
                {
                    ShowLabel(_dragging ? _pinned : (Vector2)Input.mousePosition);
                }
                else
                {
                    _label.gameObject.SetActive(false);
                }
                // The highlight is off while a region is being shaped, so the shape itself can be seen.
                int lit = _region >= 0 ? _region : Input.GetMouseButton(0) ? -1 : RowRegion;
                if (!_dragging && lit >= 0 && Time.unscaledTime >= _quietUntil)
                {
                    Highlight(lit);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Reshape page: {ex}");
                enabled = false;
            }
        }

        private void ShowLabel(Vector2 mouse)
        {
            if (_region < 0 || _label == null)
            {
                return;
            }
            int value = Plugin.RegionSliders[_region].Value;
            string text = $"<b>{Regions.Names[_region].ToUpperInvariant()}</b>  {value}";
            if (_dragging)
            {
                int change = value - _startValue;
                if (change != 0)
                {
                    text += $"  <alpha=#80>({(change > 0 ? "+" : "")}{change})";
                }
                text += "\n<size=80%><alpha=#B0>Shift: fine steps   Right-click: cancel</size>";
            }
            _labelText.text = text;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)Window.transform, mouse, _eventCamera, out var local))
            {
                var parent = ((RectTransform)Window.transform).rect;
                _label.anchoredPosition = local - parent.center + new Vector2(18f, -18f);
            }
            _label.gameObject.SetActive(true);
            // Set once active: an inactive canvas counts as a root one and keeps no sorting of its own.
            var page = Window.GetComponentInParent<Canvas>();
            if (page != null && _labelCanvas != null && !_labelCanvas.overrideSorting)
            {
                var root = page.rootCanvas;
                _labelCanvas.overrideSorting = true;
                _labelCanvas.sortingLayerID = root.sortingLayerID;
                _labelCanvas.sortingOrder = Mathf.Min(root.sortingOrder + 100, 32000);
            }
            // Kept on the screen: to the left of the mouse near the right edge, above it near the bottom.
            LayoutRebuilder.ForceRebuildLayoutImmediate(_label);
            if (page != null)
            {
                var screen = new Il2CppStructArray<Vector3>(4);
                var corners = new Il2CppStructArray<Vector3>(4);
                ((RectTransform)page.rootCanvas.transform).GetWorldCorners(screen);
                _label.GetWorldCorners(corners);
                var size = _label.rect.size;
                var moved = _label.anchoredPosition;
                if (corners[2].x > screen[2].x)
                {
                    moved.x -= size.x + 36f;
                }
                if (corners[0].y < screen[0].y)
                {
                    moved.y += size.y + 36f;
                }
                _label.anchoredPosition = moved;
            }
        }

        // ---- which region is under the mouse ----

        /// <summary>
        /// The camera drawing the character, where on the screen its picture is (the whole screen when it draws there),
        /// and the image showing it when it draws into a texture.
        /// </summary>
        private bool View(PlayerBody body, out Camera camera, out Rect screen, out RawImage shown)
        {
            camera = null;
            shown = null;
            screen = new Rect(0f, 0f, Screen.width, Screen.height);
            int bit = 1 << body.gameObject.layer;
            float depth = float.MinValue;
            foreach (var c in Camera.allCameras)
            {
                if ((c.cullingMask & bit) == 0 || c.depth < depth)
                {
                    continue;
                }
                var v = c.WorldToViewportPoint(body.transform.position);
                if (v.z <= 0f)
                {
                    continue;
                }
                camera = c;
                depth = c.depth;
            }
            if (camera == null)
            {
                return false;
            }
            if (camera.targetTexture == null)
            {
                screen = camera.pixelRect;
                return true;
            }
            // Drawn into a texture that the window shows.
            foreach (var image in Window.GetComponentsInChildren<RawImage>(true))
            {
                if (image.texture == camera.targetTexture && image.isActiveAndEnabled)
                {
                    var corners = new Il2CppStructArray<Vector3>(4);
                    image.rectTransform.GetWorldCorners(corners);
                    var canvas = image.canvas;
                    var eventCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                    Vector2 a = RectTransformUtility.WorldToScreenPoint(eventCamera, corners[0]);
                    Vector2 b = RectTransformUtility.WorldToScreenPoint(eventCamera, corners[2]);
                    screen = Rect.MinMaxRect(a.x, a.y, b.x, b.y);
                    shown = image;
                    return true;
                }
            }
            return false;
        }

        /// <summary>Where on the screen the character stands, once it is drawn.</summary>
        public bool CharacterOnScreen(out Vector2 point)
        {
            point = default;
            var body = Window._playerModelView != null ? Window._playerModelView.PlayerBody : null;
            if (body == null)
            {
                return false;
            }
            // The character's root is not on the layer its camera draws, so the camera is found by the picture it fills.
            foreach (var image in Window.GetComponentsInChildren<RawImage>(false))
            {
                if (!(image.texture is RenderTexture texture) || !image.isActiveAndEnabled)
                {
                    continue;
                }
                foreach (var camera in Camera.allCameras)
                {
                    if (camera.targetTexture != texture)
                    {
                        continue;
                    }
                    var corners = new Il2CppStructArray<Vector3>(4);
                    image.rectTransform.GetWorldCorners(corners);
                    var canvas = image.canvas;
                    var eventCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                    Vector2 a = RectTransformUtility.WorldToScreenPoint(eventCamera, corners[0]);
                    Vector2 b = RectTransformUtility.WorldToScreenPoint(eventCamera, corners[2]);
                    var v = camera.WorldToViewportPoint(body.transform.position);
                    var uv = image.uvRect;
                    point = new Vector2(Mathf.LerpUnclamped(a.x, b.x, (v.x - uv.x) / uv.width), Mathf.LerpUnclamped(a.y, b.y, (v.y - uv.y) / uv.height));
                    return true;
                }
            }
            return false;
        }

        private int Pick(Vector2 mouse)
        {
            var body = Window._playerModelView != null ? Window._playerModelView.PlayerBody : null;
            if (body == null || !View(body, out var camera, out var screen, out var image) || !screen.Contains(mouse))
            {
                return -1;
            }
            var viewProjection = camera.projectionMatrix * camera.worldToCameraMatrix;
            // The part of the camera's picture the image shows (less of it when zoomed).
            var uv = image != null ? image.uvRect : new Rect(0f, 0f, 1f, 1f);
            var target = new Vector2(uv.x + (mouse.x - screen.x) / screen.width * uv.width,
                uv.y + (mouse.y - screen.y) / screen.height * uv.height);
            float toX = screen.width / uv.width, toY = screen.height / uv.height;
            float nearest = float.MaxValue;
            int region = -1;
            Bake(body);
            foreach (var baked in _baked)
            {
                var regions = RegionsOf(baked.Renderer.sharedMesh);
                if (regions == null)
                {
                    continue;
                }
                var toClip = viewProjection * baked.Renderer.transform.localToWorldMatrix;
                var vertices = baked.Vertices;
                for (int i = 0; i < vertices.Count && i < regions.Length; i++)
                {
                    if (regions[i] < 0)
                    {
                        continue;
                    }
                    var p = toClip * new Vector4(vertices[i].x, vertices[i].y, vertices[i].z, 1f);
                    if (p.w <= 0f)
                    {
                        continue;
                    }
                    // Distance from the mouse in screen pixels.
                    float x = ((p.x / p.w + 1f) * 0.5f - target.x) * toX, y = ((p.y / p.w + 1f) * 0.5f - target.y) * toY;
                    if (x * x + y * y > PickRadius * PickRadius)
                    {
                        continue;
                    }
                    // The nearest one to the camera among those under the mouse: the surface seen there.
                    if (p.w < nearest)
                    {
                        nearest = p.w;
                        region = regions[i];
                    }
                }
            }
            return region;
        }

        /// <summary>
        /// The reshaped meshes being drawn, in their pose now. With a region, only the meshes that have triangles in it
        /// (the highlight, each frame), so the rest are not skinned on the CPU for nothing.
        /// </summary>
        private void Bake(PlayerBody body, int region = -1)
        {
            int count = 0;
            // Every LOD of a mesh stays enabled (its LOD group picks one to draw); only the closest is lit and picked,
            // or the see-through highlight is drawn once per LOD.
            _farLods.Clear();
            foreach (var group in body.GetComponentsInChildren<LODGroup>(false))
            {
                var lods = group.GetLODs();
                for (int l = 1; l < lods.Length; l++)
                {
                    foreach (var renderer in lods[l].renderers)
                    {
                        if (renderer != null)
                        {
                            _farLods.Add(renderer);
                        }
                    }
                }
            }
            foreach (var smr in body.GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                if (smr.sharedMesh == null || !smr.enabled || smr.forceRenderingOff || _farLods.Contains(smr) ||
                    RegionsOf(smr.sharedMesh) == null)
                {
                    continue;
                }
                if (region >= 0)
                {
                    var some = Triangles(smr.sharedMesh, region);
                    if (some == null || some.Length == 0)
                    {
                        continue;
                    }
                }
                if (count == _baked.Count)
                {
                    _baked.Add(new Baked());
                }
                var baked = _baked[count++];
                baked.Renderer = smr;
                smr.BakeMesh(baked.Mesh, true);
                var verts = new Il2CppSystem.Collections.Generic.List<Vector3>();
                var norms = new Il2CppSystem.Collections.Generic.List<Vector3>();
                baked.Mesh.GetVertices(verts);
                baked.Mesh.GetNormals(norms);
                baked.Vertices.Clear();
                baked.Normals.Clear();
                baked.Vertices.AddRange(verts.ToManagedList());
                baked.Normals.AddRange(norms.ToManagedList());
            }
            for (int i = count; i < _baked.Count; i++)
            {
                _baked[i].Renderer = null;
                _baked[i].Vertices.Clear();
            }
            // Kept (not freed) after a highlight-only bake, as the next full bake for picking fills them again.
            if (region < 0)
            {
                _baked.RemoveAll(b => b.Renderer == null && Free(b));
            }
        }

        private void OnDestroy()
        {
            foreach (var baked in _baked)
            {
                Free(baked);
            }
            _baked.Clear();
        }

        private static bool Free(Baked baked)
        {
            UnityEngine.Object.Destroy(baked.Mesh);
            UnityEngine.Object.Destroy(baked.Lit);
            return true;
        }

        /// <summary>Each vertex's region: the region shape that moves it most, -1 where none does. Null for meshes without them.</summary>
        private static int[] RegionsOf(Mesh mesh)
        {
            mesh = GearFit.BaseOf(mesh); // a copy fitted under gear has the same regions
            if (RegionOfVertex.TryGetValue(mesh, out var regions))
            {
                return regions;
            }
            if (RegionOfVertex.Count > 64)
            {
                // Meshes made again (another outfit, the cache rebuilt) leave their old entries behind.
                foreach (var gone in new List<Mesh>(RegionOfVertex.Keys))
                {
                    if (gone == null)
                    {
                        RegionOfVertex.Remove(gone);
                    }
                }
                RegionTriangles.Clear();
            }
            var index = new int[Regions.Count];
            bool any = false;
            for (int r = 0; r < index.Length; r++)
            {
                index[r] = mesh.GetBlendShapeIndex(MeshBuilder.ShapeName + "_" + Regions.Keys[r]);
                any |= index[r] >= 0;
            }
            if (any)
            {
                int n = mesh.vertexCount;
                regions = new int[n];
                var most = new float[n];
                for (int i = 0; i < n; i++)
                {
                    regions[i] = -1;
                    most[i] = 1e-10f;
                }
                for (int r = 0; r < index.Length; r++)
                {
                    if (index[r] < 0)
                    {
                        continue;
                    }
                    int frame = mesh.GetBlendShapeFrameCount(index[r]) - 1;
                    if (frame < 0)
                    {
                        continue;
                    }
                    var deltas = Il2CppCompat.FrameDeltas(mesh, index[r], frame, n);
                    for (int i = 0; i < n; i++)
                    {
                        float m = deltas[i].sqrMagnitude;
                        if (m > most[i])
                        {
                            most[i] = m;
                            regions[i] = r;
                        }
                    }
                }
            }
            RegionOfVertex[mesh] = regions;
            return regions;
        }

        // ---- the highlight ----

        private void Highlight(int region)
        {
            var material = Lit();
            if (material == null || Window._playerModelView == null || Window._playerModelView.PlayerBody == null)
            {
                return;
            }
            var body = Window._playerModelView.PlayerBody;
            // Drawn by the page's camera only: other cameras that see the character would each add a layer.
            if (!View(body, out var camera, out _, out _))
            {
                return;
            }
            // The pose and the shape move, so the meshes are baked again for the frame.
            Bake(body, region);
            foreach (var baked in _baked)
            {
                if (baked.Renderer == null)
                {
                    continue;
                }
                var mesh = baked.Renderer.sharedMesh;
                var triangles = Triangles(mesh, region);
                if (triangles == null || triangles.Length == 0 || baked.Normals.Count != baked.Vertices.Count)
                {
                    continue;
                }
                for (int i = 0; i < baked.Vertices.Count; i++)
                {
                    baked.Vertices[i] += baked.Normals[i] * LiftOff;
                }
                baked.Lit.Clear();
                baked.Lit.indexFormat = baked.Vertices.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
                baked.Lit.SetVertices(baked.Vertices.ToIl2CppList());
                while (baked.White.Count < baked.Vertices.Count)
                {
                    baked.White.Add(new Color32(255, 255, 255, 255));
                }
                baked.Lit.SetColors(baked.White.ToIl2CppList(), 0, baked.Vertices.Count);
                baked.Lit.SetTriangles(triangles, 0, false);
                baked.Lit.bounds = new Bounds(Vector3.zero, Vector3.one * 10f);
                Graphics.DrawMesh(baked.Lit, baked.Renderer.transform.localToWorldMatrix, material, body.gameObject.layer, camera);
                // Put back, as the picking reads them.
                for (int i = 0; i < baked.Vertices.Count; i++)
                {
                    baked.Vertices[i] -= baked.Normals[i] * LiftOff;
                }
            }
        }

        /// <summary>The mesh's triangles whose corners are all in the region.</summary>
        private static int[] Triangles(Mesh mesh, int region)
        {
            if (RegionTriangles.TryGetValue((mesh, region), out var triangles))
            {
                return triangles;
            }
            var regions = RegionsOf(mesh);
            var list = new List<int>();
            if (regions != null)
            {
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    var t = mesh.GetTriangles(s);
                    for (int i = 0; i + 2 < t.Length; i += 3)
                    {
                        if (regions[t[i]] == region && regions[t[i + 1]] == region && regions[t[i + 2]] == region)
                        {
                            list.Add(t[i]);
                            list.Add(t[i + 1]);
                            list.Add(t[i + 2]);
                        }
                    }
                }
            }
            triangles = list.ToArray();
            RegionTriangles[(mesh, region)] = triangles;
            return triangles;
        }

        private static Material Lit()
        {
            if (_lit == null && !_litMissing)
            {
                // Sprites/Default tests depth as usual (UI/Default takes its test from the canvas being drawn).
                var shader = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default");
                if (shader == null)
                {
                    _litMissing = true;
                    Plugin.Log.LogWarning("Reshape page: no shader for the region highlight, the label only");
                    return null;
                }
                _lit = new Material(shader) { color = new Color(1f, 0.85f, 0.45f, 0.13f), renderQueue = 3100 };
            }
            return _lit;
        }
    }

    /// <summary>
    /// On the Reshape page's character: a right drag turns it (or a left drag that starts off the body), the middle
    /// button does not, and a drag that shapes a region does not also turn it. Other windows turn as the game has them.
    /// </summary>
    internal static class SculptTurnPatch
    {
        public static void Enable() => new DragPatch().Enable();

        private sealed class DragPatch : SPTushonka.Reflection.Patching.ModulePatch
        {
            protected override MethodBase GetTargetMethod() =>
                AccessTools.Method(typeof(XCoordRotation), nameof(XCoordRotation.SetRotation));

            [SPTushonka.Reflection.Patching.PatchPrefix]
            public static bool Prefix(XCoordRotation __instance)
            {
                if (ReshapeSculpt.Sculpting != null && ReshapeSculpt.Sculpting._rotator == __instance)
                {
                    return false;
                }
                return !ReshapePreview.HoldsTurn(__instance) || !Input.GetMouseButton(2);
            }
        }
    }
}
