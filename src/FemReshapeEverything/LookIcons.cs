using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using Diz.DependencyManager;
using Diz.Jobs;
using Diz.Resources;
using EFT;
using EFT.Customization;
using EFT.InventoryLogic;
using EFT.PlayerIcons;
using Il2CppInterop.Runtime.Injection;
using PlayerIcons;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// Pictures for the dev browser's tiles, made by the game's own player picture maker (the one behind the face cards
    /// of character creation) on a copy of the customization and a bare copy of the equipment. One picture is made at a
    /// time, off the frame, and each is kept on disk under its own folder, so a tile seen once comes back at once.
    /// </summary>
    internal static class LookIcons
    {
        internal enum Framing { Head, Upper, Lower, Full }

        // How far the hands picture looks down onto the back of the hand, in degrees (0: the game's own side view).
        internal static float HandTilt = -35f;

        /// <summary>
        /// A body picture maker. The game's own pieces are pictured on the game's character picture camera, the only one
        /// that draws its clothes and heads (on the item camera they come out empty); pieces from mods on the item and
        /// clothing pictures' camera and light (the hands tiles' light), where their shaders are not washed out white.
        /// Each has its own folder of saved pictures; the number after the name is for the framing and camera (5: mods'
        /// pieces, G2: the game's own, lit by the item camera's light).
        /// </summary>
        private sealed class BodyIcons : PlayerIconCreator
        {
            public BodyIcons(IntPtr pointer) : base(pointer) { }

            public BodyIcons() : base(ClassInjector.DerivedConstructorPointer<BodyIcons>())
            {
                ClassInjector.DerivedConstructorBody(this);
                ClassInjector.InvokeBaseConstructor<PlayerIconCreator>(this);
            }

            // The game's constructor reads the folder and camera name, so they are set by field initializers (which run
            // before it) from the values NewBody leaves here.
            private static string _nextFolder;
            private static bool _nextGame;
            private readonly string _folder = _nextFolder;
            private readonly bool _game = _nextGame;
            private RenderingPath? _path;

            internal static BodyIcons Make(string name, bool game, float half, float middle)
            {
                _nextFolder = "FemReshape" + name + (game ? "G2" : "5");
                _nextGame = game;
                var icons = new BodyIcons();
                Frame(icons, half, middle, 300f, 300f);
                return icons;
            }

            public override string Folder => _folder;

            public override string IconCameraName => _game ? base.IconCameraName : "IconCamera";

            public override void PoseModelByBounds(GameObject model, Camera camera, ref Bounds bounds)
            {
                if (_path == null)
                {
                    _path = camera.renderingPath;
                }
                base.PoseModelByBounds(model, camera, ref bounds);
                if (!_game)
                {
                    // The item camera keeps its own rendering path.
                    camera.renderingPath = _path.Value;
                }
                else
                {
                    UseItemLight(camera);
                }
            }

            // The item camera's lights, copied onto the game's character picture camera: its own light leaves the game's
            // clothes and heads dark, where the hands and gear pictures (item camera) are lit well.
            private Light[] _itemLights;

            private void UseItemLight(Camera camera)
            {
                if (_itemLights == null)
                {
                    var own = _renderCamera != null && _renderCamera._cameraLights != null ? Il2CppCompat.ToManaged(_renderCamera._cameraLights) : new Light[0];
                    var lights = new List<Light>();
                    var item = Resources.Load<Camera>("IconCamera");
                    if (item != null)
                    {
                        var turn = Quaternion.Inverse(item.transform.rotation);
                        foreach (var light in item.GetComponentsInParent<Light>(true).Concat(item.GetComponentsInChildren<Light>(true)).Distinct())
                        {
                            var copy = new GameObject("Fem item light " + light.name) { layer = camera.gameObject.layer };
                            copy.transform.SetParent(camera.transform, false);
                            copy.transform.localPosition = turn * (light.transform.position - item.transform.position);
                            copy.transform.localRotation = turn * light.transform.rotation;
                            var to = copy.AddComponent<Light>();
                            to.type = light.type;
                            to.color = light.color;
                            to.intensity = light.intensity;
                            to.bounceIntensity = light.bounceIntensity;
                            to.range = light.range;
                            to.spotAngle = light.spotAngle;
                            to.renderMode = light.renderMode;
                            to.shadows = LightShadows.None;
                            to.cullingMask = camera.cullingMask;
                            to.enabled = false;
                            lights.Add(to);
                        }
                    }
                    _itemLights = lights.ToArray();
                    Plugin.Log.LogInfo($"Catalogue: {Folder} pictures: game light {string.Join(", ", own.Select(l => $"{l.type} {l.intensity:0.##} {l.color}"))}; " +
                                       (_itemLights.Length > 0 ? $"item light {string.Join(", ", _itemLights.Select(l => $"{l.type} {l.intensity:0.##} {l.color}"))} used instead" : "no item light found, the game's own kept"));
                    if (_itemLights.Length > 0)
                    {
                        foreach (var l in own)
                        {
                            if (l != null)
                            {
                                l.enabled = false;
                            }
                        }
                        // The picture maker turns on these, and only these, before each picture.
                        if (_renderCamera != null) _renderCamera._cameraLights = _itemLights;
                    }
                }
            }
        }

        private static BodyIcons NewBody(Framing framing, bool game)
        {
            switch (framing)
            {
                case Framing.Head: return BodyIcons.Make("Heads", game, 0.17f, 1.64f);
                case Framing.Upper: return BodyIcons.Make("Uppers", game, 0.5f, 1.2f);
                case Framing.Lower: return BodyIcons.Make("Lowers", game, 0.58f, 0.52f);
                default: return BodyIcons.Make("Looks", game, 0.98f, 0.93f);
            }
        }

        // Hands are pictured as their own mesh: the third-person body does not wear the hands piece (it is the
        // first-person arms), so a picture on the body would look the same for every hands piece. The game's own framing
        // puts the top of the mesh's box at the top of the picture, which on long arms leaves the hand out of sight: here
        // the picture is framed on the right hand itself, with every part and material of the piece drawn.
        private sealed class HandIcons : ClothingIconCreator
        {
            public override string Folder => "FemReshapeHands" + (HandTilt == 0f ? "4" : "5t" + Mathf.RoundToInt(HandTilt));
            public HandIcons(IntPtr pointer) : base(pointer) { }

            public HandIcons(IEasyAssets assets) : base(ClassInjector.DerivedConstructorPointer<HandIcons>())
            {
                ClassInjector.DerivedConstructorBody(this);
                ClassInjector.InvokeBaseConstructor<ClothingIconCreator>(this, assets);
            }

            // Where to look (in the mesh's own space) and how much to show, for the piece being drawn now.
            private Vector3 _focus;
            private float _half;
            private bool _framed;
            private static int _logged;
            private readonly List<GameObject> _extra = new List<GameObject>();

            public override Il2CppSystem.Threading.Tasks.Task<RenderModelResult> RenderModel(CustomizationClothing clothing, SpriteFactory spriteFactory)
            {
                return RenderModelManaged(clothing, spriteFactory).ToIl2Cpp();
            }

            private async Task<RenderModelResult> RenderModelManaged(CustomizationClothing clothing, SpriteFactory spriteFactory)
            {
                var asset = _easyAssets.GetAsset<GameObject>(clothing.Prefab.path, clothing.Prefab.rcid);
                var skins = asset != null ? asset.GetComponentsInChildren<SkinnedMeshRenderer>(true) : new SkinnedMeshRenderer[0];
                SkinnedMeshRenderer main = null;
                foreach (var s in skins)
                {
                    if (s != null && s.sharedMesh != null && (main == null || s.sharedMesh.vertexCount > main.sharedMesh.vertexCount))
                    {
                        main = s;
                    }
                }
                if (main == null)
                {
                    return default;
                }
                if (!_clothingMeshContainer.activeSelf)
                {
                    _clothingMeshContainer.SetActive(true);
                }
                while (_containerIsBusy)
                {
                    await Task.Yield();
                }
                _containerIsBusy = true;
                try
                {
                    _filter.sharedMesh = main.sharedMesh;
                    _renderer.sharedMaterials = main.sharedMaterials;
                    foreach (var s in skins)
                    {
                        if (s == null || s == main || s.sharedMesh == null)
                        {
                            continue;
                        }
                        var part = new GameObject("Part") { layer = _clothingMeshContainer.layer };
                        part.transform.SetParent(_clothingMeshContainer.transform, false);
                        part.AddComponent<MeshFilter>().sharedMesh = s.sharedMesh;
                        part.AddComponent<MeshRenderer>().sharedMaterials = s.sharedMaterials;
                        _extra.Add(part);
                    }
                    _framed = Focus(main, out _focus, out _half);
                    if (_logged++ < 3)
                    {
                        Plugin.Log.LogInfo($"Catalogue: hand picture {main.name}: {skins.Length} skins, {(main.bones?.Length ?? 0)} bones, " +
                                           (_framed ? $"framed on the right hand at {_focus}" : "no right hand found, whole piece"));
                    }
                    // No pivot: the framing below is used for every piece.
                    var sprite = await spriteFactory.Invoke(_clothingMeshContainer, null).AsManaged();
                    return new RenderModelResult { sprite = sprite, zeroMipWasLoaded = true };
                }
                finally
                {
                    foreach (var part in _extra)
                    {
                        UnityEngine.Object.Destroy(part);
                    }
                    _extra.Clear();
                    _containerIsBusy = false;
                }
            }

            public override void PoseModelByBounds(GameObject model, Camera camera, ref Bounds bounds)
            {
                // Turned about the camera's own sideways line, so the camera looks down onto the back of the hand and
                // the fingers and the glove show together.
                var rotation = Quaternion.AngleAxis(HandTilt, Vector3.right) * _defaultRotation;
                model.transform.rotation = rotation;
                Vector3 center;
                float half;
                if (_framed)
                {
                    center = rotation * _focus;
                    half = _half;
                }
                else
                {
                    // No hand found: the whole piece, fitted.
                    center = rotation * bounds.center;
                    var size = rotation * bounds.size;
                    half = Mathf.Max(0.05f, Mathf.Max(Mathf.Abs(size.x), Mathf.Abs(size.y)) * 0.55f);
                }
                model.transform.localPosition = new Vector3(-center.x, -center.y, DEFAULT_Z_POSITION);
                camera.orthographic = true;
                camera.orthographicSize = half;
            }

            /// <summary>The middle of the right hand, from the wrist to the finger tips, from the bones the mesh was made on.</summary>
            private static bool Focus(SkinnedMeshRenderer skin, out Vector3 focus, out float half)
            {
                focus = Vector3.zero;
                half = 0.17f;
                var bones = skin.bones;
                var binds = skin.sharedMesh.bindposes;
                if (bones == null || binds == null || bones.Length != binds.Length)
                {
                    return false;
                }
                int palm = -1, arm = -1;
                for (int i = 0; i < bones.Length; i++)
                {
                    string name = bones[i] != null ? bones[i].name : "";
                    if (name.EndsWith("RPalm"))
                    {
                        palm = i;
                    }
                }
                if (palm < 0)
                {
                    return FocusByBinds(binds, out focus);
                }
                var parent = bones[palm].parent;
                for (int i = 0; i < bones.Length && parent != null; i++)
                {
                    if (bones[i] == parent)
                    {
                        arm = i;
                    }
                }
                var wrist = (Vector3)binds[palm].inverse.GetColumn(3);
                var along = arm >= 0 ? wrist - (Vector3)binds[arm].inverse.GetColumn(3) : Vector3.zero;
                along = along.sqrMagnitude > 1e-6f ? along.normalized : Vector3.zero;
                focus = wrist + along * 0.07f;
                return true;
            }

            /// <summary>
            /// The right hand found from where the mesh's bones sit, for hands whose bones carry no names: the bones furthest
            /// out on the right side are the hand and the forearm's end, and the fingers, the most of them, sit around their
            /// middle.
            /// </summary>
            private static bool FocusByBinds(Matrix4x4[] binds, out Vector3 focus)
            {
                focus = Vector3.zero;
                if (binds == null || binds.Length < 10)
                {
                    return false;
                }
                var at = new Vector3[binds.Length];
                float far = 0f;
                for (int i = 0; i < binds.Length; i++)
                {
                    at[i] = binds[i].inverse.GetColumn(3);
                    far = Mathf.Max(far, -at[i].x);
                }
                if (far < 0.1f)
                {
                    return false;
                }
                var side = new List<Vector3>();
                foreach (var p in at)
                {
                    if (-p.x > far * 0.6f)
                    {
                        side.Add(p);
                    }
                }
                if (side.Count < 5)
                {
                    return false;
                }
                float Median(Func<Vector3, float> axis)
                {
                    var values = side.Select(axis).OrderBy(v => v).ToList();
                    return values[values.Count / 2];
                }
                var middle = new Vector3(Median(p => p.x), Median(p => p.y), Median(p => p.z));
                var near = side.Where(p => (p - middle).magnitude < 0.12f).ToList();
                if (near.Count < 3)
                {
                    focus = middle;
                    return true;
                }
                var box = new Bounds(near[0], Vector3.zero);
                foreach (var p in near)
                {
                    box.Encapsulate(p);
                }
                focus = box.center;
                return true;
            }
        }

        // The saved pictures are keyed on the look only, so a framing change needs a new folder name (the number after it).
        /// <summary>Half the picture's height in metres, and the height on the body its middle is at.</summary>
        private static void Frame(PlayerIconCreator creator, float half, float middle, float width, float height)
        {
            var settings = UnityEngine.Object.Instantiate(creator._settings);
            settings.isOrthographic = true;
            settings.orthographicSize = half;
            settings.orthographicLocalPosition = new Vector3(0f, -middle, 3f);
            settings.textureSize = new Vector2(width, height);
            // The game makes its own clothes shine more for its pictures; clothes made for other shaders come out white with
            // it, so every material keeps its own shine.
            var materials = new List<MeshMaterialSetting>();
            foreach (var m in settings.meshMaterialSettings)
            {
                if (m != null)
                {
                    materials.Add(new MeshMaterialSetting { meshType = m.meshType, isChanged = false, specularityMesh = m.specularityMesh, glossnessMesh = m.glossnessMesh });
                }
            }
            settings.meshMaterialSettings = materials.ToIl2CppList();
            creator._settings = settings;
            creator._materialChanger = new PlayerIconCreatorMaterialChanger(settings);
        }

        private static readonly Dictionary<(Framing, bool), PlayerIconCreator> Creators = new Dictionary<(Framing, bool), PlayerIconCreator>();
        private static readonly Dictionary<(Framing, bool), Il2CppSystem.Threading.Tasks.Task> Ready = new Dictionary<(Framing, bool), Il2CppSystem.Threading.Tasks.Task>();
        private static HandIcons _hands;
        private static Il2CppSystem.Threading.Tasks.Task _handsReady;
        private static readonly Dictionary<string, Il2CppSystem.Threading.Tasks.Task> HandBundles = new Dictionary<string, Il2CppSystem.Threading.Tasks.Task>();
        private static readonly List<DependencyGraph<IEasyBundle>.Token> HandTokens = new List<DependencyGraph<IEasyBundle>.Token>();
        private static bool _failed;

        /// <summary>A picture of the given look, or null while the maker is not ready (ask again next frame).</summary>
        internal static ItemIcon Look(Framing framing, BodyCustomization customization, InventoryEquipment bare, bool game)
        {
            if (_failed || customization == null || bare == null)
            {
                return null;
            }
            try
            {
                var key = (framing, game);
                if (!Creators.TryGetValue(key, out var creator))
                {
                    creator = NewBody(framing, game);
                    Creators[key] = creator;
                    Ready[key] = creator.Init();
                }
                if (!Ready[key].IsCompleted)
                {
                    return null;
                }
                var request = new PlayerIconRequest(bare, customization);
                if (!game)
                {
                    DropIfBundleChanged(key, creator, request.hash, customization);
                }
                return creator.GetIcon(request);
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log.LogError($"Catalogue: pictures could not be made, tiles stay without them: {ex}");
                return null;
            }
        }

        // The game keys saved pictures on the pieces' ids only, so a mod's bundle rebuilt under the same ids kept showing
        // the picture of the old one. Beside each folder of mods' pictures, the size and date of the bundles each picture
        // was made from; a picture whose bundles changed (or that has no record yet) is made again.
        private const string StampFile = "fem_bundles.json";
        private static readonly Dictionary<(Framing, bool), Dictionary<int, string>> Stamps = new Dictionary<(Framing, bool), Dictionary<int, string>>();
        // The stamp files changed since last written, with where each goes: written together when the page closes, not one
        // whole file per new picture while scrolling.
        private static readonly Dictionary<(Framing, bool), string> StampsToWrite = new Dictionary<(Framing, bool), string>();

        private static void WriteStamps()
        {
            foreach (var kv in StampsToWrite)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(kv.Value));
                    SavedSettings.WriteWhole(kv.Value, Il2CppCompat.Json(Stamps[kv.Key]));
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"Catalogue: could not save the pictures' bundle stamps: {ex.Message}");
                }
            }
            StampsToWrite.Clear();
        }
        private static readonly HashSet<(Framing, bool, int)> StampChecked = new HashSet<(Framing, bool, int)>();
        private static int _redone;

        private static void DropIfBundleChanged((Framing, bool) key, PlayerIconCreator creator, int hash, BodyCustomization customization)
        {
            if (!StampChecked.Add((key.Item1, key.Item2, hash)))
            {
                return;
            }
            try
            {
                string stamp = BundleStamp(customization);
                if (stamp == null)
                {
                    return;
                }
                string file = Path.Combine(creator._cachePath, StampFile);
                if (!Stamps.TryGetValue(key, out var stamps))
                {
                    stamps = new Dictionary<int, string>();
                    if (File.Exists(file))
                    {
                        stamps = Il2CppCompat.JsonRead<Dictionary<int, string>>(File.ReadAllText(file)) ?? stamps;
                    }
                    Stamps[key] = stamps;
                }
                if (stamps.TryGetValue(hash, out var old) && old == stamp)
                {
                    return;
                }
                if (creator._fileCacheIndex.Remove(hash) && _redone++ < 5)
                {
                    Plugin.Log.LogInfo($"Catalogue: a picture is made again, its mod's bundle changed since it was made ({stamp})");
                }
                stamps[hash] = stamp;
                StampsToWrite[key] = file;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Catalogue: could not check a picture against its bundle: {ex.Message}");
            }
        }

        /// <summary>Name, size and date of the mods' bundles the pieces are loaded from; null when all are the game's own.</summary>
        private static string BundleStamp(BodyCustomization customization)
        {
            if (!Singleton<CustomizationSolver>.Instantiated)
            {
                return null;
            }
            var solver = Singleton<CustomizationSolver>.Instance;
            var parts = new List<string>();
            foreach (var kv in customization)
            {
                CustomizationClothing clothing = null;
                if (!solver._customizationClothingTemplates.TryGetValue(kv.Value, out clothing))
                {
                    solver._headTemplates.TryGetValue(kv.Value, out var head);
                    clothing = head;
                }
                string bundle = ModBundles.FileOf(clothing?.Prefab?.path);
                if (bundle != null && File.Exists(bundle))
                {
                    var info = new FileInfo(bundle);
                    parts.Add($"{info.Name}:{info.Length}:{info.LastWriteTimeUtc.Ticks}");
                }
            }
            if (parts.Count == 0)
            {
                return null;
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(";", parts);
        }

        /// <summary>A picture of a hands piece, or null while its bundle or the maker is not ready.</summary>
        internal static ClothingIcon Hands(MongoID id)
        {
            if (_failed || !Singleton<CustomizationSolver>.Instantiated || !Singleton<IEasyAssets>.Instantiated)
            {
                return null;
            }
            try
            {
                if (!Singleton<CustomizationSolver>.Instance._customizationClothingTemplates.TryGetValue(id, out var clothing) || string.IsNullOrEmpty(clothing?.Prefab?.path))
                {
                    return null;
                }
                var assets = Singleton<IEasyAssets>.Instance;
                if (_hands == null)
                {
                    _hands = new HandIcons(assets);
                    _hands.Begin();
                    _handsReady = _hands.Init();
                }
                string path = clothing.Prefab.path;
                if (!HandBundles.TryGetValue(path, out var loaded))
                {
                    var token = assets.Retain(new[] { path }.ToIl2CppList());
                    HandTokens.Add(token);
                    loaded = EasyAssetsExtensions.LoadBundles(token);
                    HandBundles[path] = loaded;
                }
                if (!_handsReady.IsCompleted || !loaded.IsCompleted)
                {
                    return null;
                }
                return _hands.GetIcon(clothing, new IntVec2(300, 300));
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log.LogError($"Catalogue: hand pictures could not be made: {ex}");
                return null;
            }
        }

        /// <summary>Forgets the picture makers, so the next picture is made with the tilt set now (tests).</summary>
        internal static void Forget()
        {
            Creators.Clear();
            Ready.Clear();
            _hands = null;
            _handsReady = null;
            _failed = false;
        }

        /// <summary>Lets go of the hand bundles loaded for pictures; the pictures stay on disk.</summary>
        internal static void Release()
        {
            WriteStamps();
            foreach (var token in HandTokens)
            {
                try
                {
                    token.Release();
                }
                catch
                {
                }
            }
            HandTokens.Clear();
            HandBundles.Clear();
        }
    }
}
