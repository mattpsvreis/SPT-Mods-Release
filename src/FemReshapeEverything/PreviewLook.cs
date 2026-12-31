using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT.UI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace FemReshapeEverything
{
    /// <summary>
    /// How the RESHAPE page's 3D character view is drawn, while the page shows: a sharper picture, edges of see-through
    /// parts (hair cards) that do not glow white, and the lighting presets of the light button. It only changes the
    /// view's own camera, its picture and lights that light the view alone; all of it is put back when the page hides.
    /// No material, mesh or setting of the character is touched.
    /// </summary>
    internal sealed class PreviewLook : MonoBehaviour
    {
        public PreviewLook(System.IntPtr pointer) : base(pointer) { }

        internal static readonly string[] Presets = { "Vanilla", "Studio", "Hero", "Hard side", "Soft front", "Top", "Night" };

        // Drawn at twice the pixels it fills on the screen, then shown smaller: smooth edges and fine detail.
        private const float Supersample = 2f;
        private const int MaxSide = 4096;

        private static readonly MemberInfo CameraImageTexture = Il2CppCompat.Field(typeof(CameraImage), "_renderTexture");

        internal InventoryPlayerModelWithStatsWindow Window;

        private Camera _camera;
        private RawImage _image;
        private RenderTexture _made;
        private RenderTexture _gameOwn; // the game's picture, kept when no CameraImage frees ours
        private bool _hdr;
        private bool _hdrSet;
        private float _next;
        private string _applied;
        private readonly List<(Light Light, bool Enabled)> _muted = new List<(Light, bool)>();
        private readonly List<Light> _own = new List<Light>();
        // The view's camera turns its own lights on only while it draws; a preset puts its lights in that list instead.
        private CameraLightSwitcher _switcher;
        private List<Light> _switcherLights;

        internal static PreviewLook Instance { get; private set; }

        private void OnEnable()
        {
            Instance = this;
            _next = 0f;
            _applied = null;
        }

        private void OnDisable()
        {
            Undo();
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void OnDestroy() => Undo();

        private void Update()
        {
            if (Time.unscaledTime < _next)
            {
                return;
            }
            _next = Time.unscaledTime + 0.25f;
            try
            {
                if (!FindView())
                {
                    return;
                }
                Sharpen();
                CleanEdges();
                ApplyLighting(false);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Reshape page view: {ex}");
                _next = Time.unscaledTime + 10f;
            }
        }

        /// <summary>The camera that draws the page's character, and the picture on the page that shows it.</summary>
        private bool FindView()
        {
            if (Window == null)
            {
                return false;
            }
            if (_camera != null && _image != null && _image.isActiveAndEnabled && _camera.targetTexture != null && _image.texture == _camera.targetTexture)
            {
                return true;
            }
            if (_image != null || _camera != null)
            {
                // Said once each time the page loses its picture: what the camera and the picture on the page were left with.
                Plugin.Log.LogInfo("Reshape page view: lost; camera " + (_camera == null ? "gone" : $"{_camera.name} on {_camera.enabled} into {(_camera.targetTexture == null ? "nothing" : _camera.targetTexture.name)}")
                                   + ", picture " + (_image == null ? "gone" : $"active {_image.isActiveAndEnabled} showing {(_image.texture == null ? "nothing" : _image.texture.name)}")
                                   + $", ours {(_made == null ? "none" : _made.name)}");
            }
            _camera = null;
            _image = null;
            foreach (var image in Window.GetComponentsInChildren<RawImage>(false))
            {
                if (!(image.texture is RenderTexture texture) || !image.isActiveAndEnabled)
                {
                    continue;
                }
                foreach (var camera in Camera.allCameras)
                {
                    if (camera.targetTexture == texture)
                    {
                        _camera = camera;
                        _image = image;
                        return true;
                    }
                }
            }
            return false;
        }

        private Vector2 ScreenSize()
        {
            var corners = new Il2CppStructArray<Vector3>(4);
            _image.rectTransform.GetWorldCorners(corners);
            var canvas = _image.canvas;
            var eventCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            Vector2 a = RectTransformUtility.WorldToScreenPoint(eventCamera, corners[0]);
            Vector2 b = RectTransformUtility.WorldToScreenPoint(eventCamera, corners[2]);
            return new Vector2(Mathf.Abs(b.x - a.x), Mathf.Abs(b.y - a.y));
        }

        /// <summary>
        /// The game draws the view at twice its layout size, which is fewer pixels than it fills on a large screen (and
        /// far fewer once the page shows it bigger): it is drawn again at twice the screen pixels instead.
        /// </summary>
        private void Sharpen()
        {
            var size = ScreenSize();
            float scale = Mathf.Min(Supersample, MaxSide / Mathf.Max(1f, Mathf.Max(size.x, size.y)));
            int width = Mathf.RoundToInt(size.x * scale), height = Mathf.RoundToInt(size.y * scale);
            var current = _camera.targetTexture;
            if (width < 16 || height < 16 || current == null)
            {
                return;
            }
            if (current == _made && Mathf.Abs(current.width - width) <= 8 && Mathf.Abs(current.height - height) <= 8)
            {
                return;
            }
            if (current != _made && current.width >= width - 8 && current.height >= height - 8)
            {
                return; // the game's own picture is already as sharp
            }
            var made = new RenderTexture(width, height, current.depth, current.format, current.sRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear)
            {
                name = "Fem preview",
                antiAliasing = 1,
                anisoLevel = 4,
                filterMode = FilterMode.Bilinear,
            };
            made.Create();
            _camera.targetTexture = made;
            _image.texture = made;
            // The game's CameraImage owns the picture it shows: given ours, it frees ours when it is done with the view.
            var owner = _image.GetComponent<CameraImage>();
            // Only a picture the CameraImage held (and now holds ours in its place) is freed here; any other is the game's,
            // kept and put back when the page goes, as it may give it to the camera again.
            bool owned = owner != null && CameraImageTexture != null && ReferenceEquals(Il2CppCompat.GetValue(CameraImageTexture, owner), current);
            if (owned)
            {
                Il2CppCompat.SetValue(CameraImageTexture, owner, made);
            }
            if (current == _made)
            {
                current.Release();
                Destroy(current);
            }
            else if (owned)
            {
                current.Release();
                Destroy(current);
            }
            else
            {
                _gameOwn = current;
            }
            Plugin.Log.LogInfo($"Reshape page view: drawn at {width}x{height} (was {current.width}x{current.height}, on screen {size.x:0}x{size.y:0})");
            _made = made;
        }

        /// <summary>
        /// The view is cleared to a see-through colour before the character is drawn; the soft edges of hair cards blend
        /// with that colour, so a light one shows as a white rim around the hair. Cleared to see-through black instead,
        /// the edges blend to the hair's own darker colour, as they would over the dark page.
        /// </summary>
        /// <summary>
        /// The view's camera draws without HDR, and then a deferred hair's soft edge, blended over the empty background,
        /// leaves its light still in the buffer's encoded form, which shows as a white outline. With HDR on the light is
        /// stored plainly and the edge fades into the background as it should. The hair's materials are not touched.
        /// </summary>
        private void CleanEdges()
        {
            if (!_hdrSet)
            {
                _hdr = _camera.allowHDR;
                _hdrSet = true;
            }
            if (!_camera.allowHDR)
            {
                _camera.allowHDR = true;
            }
        }

        // ---- lighting presets ----

        internal static string Current
        {
            get
            {
                string name = Plugin.PreviewLighting?.Value;
                return Presets.Contains(name) ? name : Presets[0];
            }
        }

        /// <summary>The next (step 1) or the last (step -1) preset; step 0 goes back to the default.</summary>
        internal static void Step(int step)
        {
            int at = Array.IndexOf(Presets, Current);
            at = step == 0 ? 0 : (at + step + Presets.Length) % Presets.Length;
            Plugin.PreviewLighting.Value = Presets[at];
            Instance?.ApplyLighting(true);
        }

        private struct Lamp
        {
            public Vector3 From; // where the light comes from, seen from the camera: x right, y up, z away from the camera
            public float Intensity;
            public Color Color;

            public Lamp(float x, float y, float z, float intensity, float r = 1f, float g = 1f, float b = 1f)
            {
                From = new Vector3(x, y, z);
                Intensity = intensity;
                Color = new Color(r, g, b);
            }
        }

        private static Lamp[] LampsOf(string preset)
        {
            switch (preset)
            {
                case "Studio":
                    return new[]
                    {
                        new Lamp(-0.6f, 0.5f, -0.8f, 1.1f, 1f, 0.97f, 0.92f), // key
                        new Lamp(0.8f, 0.1f, -0.6f, 0.45f),                    // fill
                        new Lamp(0.3f, 0.6f, 1f, 0.8f),                        // rim
                        new Lamp(0f, 0f, -1f, 0.15f),
                    };
                case "Hero":
                    return new[]
                    {
                        new Lamp(0.5f, 0.35f, -0.8f, 1.4f, 1f, 0.93f, 0.82f),
                        new Lamp(-0.8f, 0.3f, 0.7f, 1.3f, 0.75f, 0.85f, 1f),
                        new Lamp(0.8f, 0.3f, 0.8f, 0.9f),
                        new Lamp(0f, -0.3f, -1f, 0.2f),
                    };
                case "Hard side":
                    return new[]
                    {
                        new Lamp(1f, 0.15f, -0.1f, 1.8f),
                        new Lamp(-0.5f, 0f, -1f, 0.08f),
                    };
                case "Soft front":
                    return new[]
                    {
                        new Lamp(0f, 0.2f, -1f, 0.8f),
                        new Lamp(-0.7f, 0.3f, -0.7f, 0.35f),
                        new Lamp(0.7f, 0.3f, -0.7f, 0.35f),
                        new Lamp(0f, 0.5f, 1f, 0.3f),
                    };
                case "Top":
                    return new[]
                    {
                        new Lamp(0f, 1f, -0.2f, 1.5f),
                        new Lamp(0f, -0.2f, -1f, 0.12f),
                    };
                case "Night":
                    return new[]
                    {
                        new Lamp(-0.4f, 0.4f, -0.9f, 0.7f, 0.6f, 0.7f, 1f),
                        new Lamp(0.6f, 0.5f, 0.8f, 1.1f, 0.55f, 0.9f, 1f),
                    };
                default:
                    return null;
            }
        }

        /// <summary>
        /// Puts the chosen preset on the view. Vanilla leaves the game's own lights as they are; any other turns off the
        /// lights that light only the view and lights it with its own, which light nothing but what the view's camera draws.
        /// </summary>
        private void ApplyLighting(bool force)
        {
            string preset = Current;
            if (!force && preset == _applied)
            {
                return;
            }
            var lamps = LampsOf(preset);
            if (lamps == null)
            {
                Unlight();
                _applied = preset;
                return;
            }
            if (_camera == null)
            {
                return;
            }
            int mask = _camera.cullingMask;
            if (_muted.Count == 0)
            {
                foreach (var light in ViewLights(mask))
                {
                    _muted.Add((light, light.enabled));
                    light.enabled = false;
                }
            }
            while (_own.Count < lamps.Length)
            {
                var go = new GameObject("Fem preview light") { hideFlags = HideFlags.DontSave };
                go.transform.SetParent(transform, false);
                var made = go.AddComponent<Light>();
                made.type = LightType.Directional;
                made.shadows = LightShadows.None;
                made.renderMode = LightRenderMode.ForcePixel;
                _own.Add(made);
            }
            var view = _camera.transform;
            for (int i = 0; i < _own.Count; i++)
            {
                var light = _own[i];
                if (i >= lamps.Length)
                {
                    light.enabled = false;
                    continue;
                }
                var from = view.TransformDirection(lamps[i].From.normalized);
                light.transform.rotation = Quaternion.LookRotation(-from, view.up);
                light.cullingMask = mask;
                light.intensity = lamps[i].Intensity;
                light.color = lamps[i].Color;
                light.enabled = true;
            }
            _switcher = _camera.GetComponent<CameraLightSwitcher>();
            if (_switcher != null)
            {
                if (_switcherLights == null)
                {
                    _switcherLights = _switcher.Lights.ToManagedList();
                    foreach (var light in _switcherLights ?? new List<Light>())
                    {
                        if (light != null)
                        {
                            light.enabled = false;
                        }
                    }
                }
                // Only while this camera draws, so nothing else on the view's layer is lit by them.
                _switcher.Lights = _own.Take(lamps.Length).ToList().ToIl2CppList();
            }
            _applied = preset;
        }

        /// <summary>
        /// The game's lights that light the view and nothing else: they light the view's layers and none of the layers
        /// the world is drawn on, or they sit inside the view's own camera setup. The hideout's and the world's lights
        /// are never among them.
        /// </summary>
        private IEnumerable<Light> ViewLights(int mask)
        {
            int world = 1 << 0;
            var root = _camera.transform.root;
            foreach (var light in UnityEngine.Object.FindObjectsOfType<Light>())
            {
                if (!light.enabled || _own.Contains(light) || (light.cullingMask & mask) == 0)
                {
                    continue;
                }
                if ((light.cullingMask & world) == 0 || light.transform.root == root)
                {
                    yield return light;
                }
            }
        }

        private void Unlight()
        {
            foreach (var light in _own)
            {
                if (light != null)
                {
                    light.enabled = false;
                }
            }
            foreach (var (light, enabled) in _muted)
            {
                if (light != null)
                {
                    light.enabled = enabled;
                }
            }
            _muted.Clear();
            if (_switcher != null && _switcherLights != null)
            {
                _switcher.Lights = _switcherLights.ToIl2CppList();
            }
            _switcherLights = null;
        }

        /// <summary>Everything back as the game had it.</summary>
        private void Undo()
        {
            try
            {
                Unlight();
                _applied = null;
                if (_camera != null && _hdrSet)
                {
                    _camera.allowHDR = _hdr;
                }
                _hdrSet = false;
                // With a CameraImage our picture stays with it, which frees it with the view (it makes its own again
                // when the view next opens or changes size); without one the game's picture goes back.
                if (_gameOwn != null && _camera != null && _image != null && _made != null && _camera.targetTexture == _made)
                {
                    _camera.targetTexture = _gameOwn;
                    _image.texture = _gameOwn;
                    _made.Release();
                    Destroy(_made);
                    _made = null;
                }
                _gameOwn = null;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Reshape page view: {ex}");
            }
            _camera = null;
            _image = null;
        }
    }
}
