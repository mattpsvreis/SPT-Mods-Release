// Test Box (before 0.5.0 "COD Test Room", CodTestRoom, com.codtestroom): a lit box around the player, made at run
// time, for looking at a gun. In the hideout, and from 0.6.0 in a raid on any map.
// One BepInEx plugin, no bundle, no scene, no patch: it builds six boxes and five lights, and SWITCHES OFF (never
// destroys) the scene's own renderers, lights and post-processing volumes while it is on. Off gives them back.
// Every entry of the F12 menu is read while the box is on: a slider is seen at once (0.6.0).
// Game types are reached by name only, so it compiles against BepInEx and UnityEngine alone.
//
// One class in four files: this one (entries, the player, on and off, the walls and lights), TestBox.Raid.cs (bots
// and clocks), TestBox.Looks.cs (saved looks), TestBox.Rig.cs (test hooks; not in the players' build).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.Rendering;

namespace TestBox
{
    // read by the F12 menu (ConfigurationManager) by its name and its fields' names: the order of the entries
    internal sealed class ConfigurationManagerAttributes { public int? Order; public bool? HideDefaultButton; public Action<ConfigEntryBase> CustomDrawer; }

    [BepInPlugin("com.trappuss.testbox", "trappuss-TestBox", "0.12.1")]
    public partial class TestBox : BaseUnityPlugin
    {
        private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy;

        // Off, White, Grey are the three the key asks for; the others are backdrops for pictures
        public enum RoomMode { Off, White, Grey, Black, Green, Magenta, Custom }
        public enum LightSetup { Flat, Studio, HardSide, TopDown, Custom }
        public enum MarkerMode { WhileAdjusting, Always, Never }

        private ConfigEntry<RoomMode> _mode;
        private ConfigEntry<LightSetup> _setup;
        private ConfigEntry<MarkerMode> _markerMode;
        private ConfigEntry<Color> _custom;
        private ConfigEntry<bool> _volumes, _shadows, _ceiling, _grid, _raids, _freezeAI, _freezeTime, _flatBox, _effects;
        private ConfigEntry<KeyboardShortcut> _key;
        private ConfigEntry<float> _size, _height, _ambient, _sun, _sunPitch, _sunYaw, _warmth, _white, _grey, _fill, _apart;
        // _rebuild: the walls are to be made again; _relight: only the lights are to be set again (0.10.1)
        private bool _sandbox, _changed, _rebuild, _relight, _applying; private int _scene, _rebuilt;
        // the room apart: where the player stood, and the player that was moved
        private object _owner; private Component _moved; private Vector3 _backPos; private bool _stoodLogged; private float _onAt;
        private string _notice = ""; private float _noticeUntil;

        private bool _on;
        private float _next;
        // a sweep of the whole scene stalls one frame (about 75 ms with the hideout loaded): it is made when the room goes on and
        // after a scene is loaded, not every second
        private bool _dirty;
        private GameObject _root;
        private readonly List<Renderer> _offR = new List<Renderer>();
        private readonly List<Light> _offL = new List<Light>();
        private readonly List<Behaviour> _offV = new List<Behaviour>();
        private AmbientMode _ambMode; private Color _ambLight; private float _ambIntensity; private bool _fog;
        private string _shaderNote = "";
        private Type _appType, _weaponType, _volumeType, _worldType, _gameType;
        private UnityEngine.Object _app;
        private bool _typesLooked;
        private string _lastWhy = "";

        // what is built inside the root, made again whenever an entry changes
        private Shader _shader, _unlit; private int _layer; private Texture2D _gridTex;
        private readonly List<Material> _mats = new List<Material>();
        private readonly List<Light> _lights = new List<Light>();
        // the light marker (0.7.0): a small ball on the wall the main light comes from
        private GameObject _marker; private float _markerUntil;
        private Light _main; private Color _ambientNow; private GUIStyle _noticeStyle;

        private ConfigEntry<float> Slider(string section, string key, float def, float min, float max, int order, string text)
        {
            return Config.Bind(section, key, def, new ConfigDescription(text, new AcceptableValueRange<float>(min, max), new ConfigurationManagerAttributes { Order = order }));
        }

        private ConfigEntry<T> Entry<T>(string section, string key, T def, int order, string text)
        {
            return Config.Bind(section, key, def, new ConfigDescription(text, null, new ConfigurationManagerAttributes { Order = order }));
        }

        private void Awake()
        {
            bool sandbox = _sandbox = IsSandbox();
            useGUILayout = false;       // OnGUI draws one label at a fixed place: Unity's layout pass is not needed
            // 'Test box', 'SizeMetres' and their section 'Room' are read by the test hooks' other side: not to be renamed lightly
            _mode = Entry("Room", "Test box", sandbox ? RoomMode.White : RoomMode.Off, 100,
                "In the hideout walked in first person, or in a raid. White, Grey, Black, Green, Magenta or Custom: you are moved into a lit test box with walls of that colour (Grey: neutral mid-grey for polished parts; Green and Magenta: flat colour to cut the gun out of a picture; Custom: the colour below). Off: you are put back where you stood and everything is as before. While the box is on, everything else of the scene that is drawn is switched off. The inventory's and the menus' own 3D previews are left alone and keep their own light.");
            _custom = Entry("Room", "Custom colour", new Color(0.25f, 0.35f, 0.55f, 1f), 95, "The walls' and floor's colour when 'Test box' is Custom.");
            _key = Entry("Room", "Key", KeyboardShortcut.Empty, 90, "Optional key, three steps: white box, grey box, off. Not set by default.");
            _size = Slider("Room", "SizeMetres", 12f, 3f, 60f, 80, "The box's width and depth.");
            _height = Slider("Room", "HeightMetres", 4f, 2.5f, 20f, 75, "The walls' height.");
            _ceiling = Entry("Room", "Ceiling", true, 70, "A top. Off: open, the top is then black (everything outside the box is switched off).");
            _grid = Entry("Room", "Grid", true, 65, "A 1 m grid on the floor. Not drawn on Green and Magenta.");
            _apart = Slider("Room", "ApartMetres", 200f, 0f, 500f, 60, "How far above where you stand the box is built, so that walls and furniture are not in it. 0 = the box is put around you where you stand (the scene's colliders stay inside it). Read when the box goes on.");
            // outside a test install the room never comes on by itself: every game start begins with Off
            if (!sandbox && _mode.Value != RoomMode.Off) _mode.Value = RoomMode.Off;

            _setup = Entry("Look", "Light setup", LightSetup.Flat, 100, "Sets the sliders below: Flat (even, no shadow), Studio (a key light from the front left, soft shadow), HardSide (one low light from the side, deep shadow), TopDown (from straight above). Move a slider and this goes to Custom.");
            _sun = Slider("Look", "Sun", 0.9f, 0f, 3f, 95, "The main light's strength.");
            _sunPitch = Slider("Look", "SunPitch", 55f, 0f, 90f, 90, "The main light's height in degrees: 0 = level with the floor, 90 = straight down.");
            _sunYaw = Slider("Look", "SunYaw", -35f, -180f, 180f, 85, "The main light's direction around the box, in degrees.");
            _fill = Slider("Look", "Fill", 0.45f, 0f, 2f, 80, "Four more lights without shadows, from the other sides and from below. 0 = none.");
            _ambient = Slider("Look", "Ambient", 0.55f, 0f, 2f, 75, "Even light from everywhere (flat ambient). Seen 2026-10-09: it does not reach the box's far walls; the fill lights do.");
            _warmth = Slider("Look", "Warmth", 0f, -1f, 1f, 70, "The lights' colour: -1 = cool blue, 0 = white, 1 = warm orange.");
            _shadows = Entry("Look", "Shadows", false, 65, "Soft shadows from the main light. Off: no shadow at all on the hands.");
            _white = Slider("Look", "White", 0.8f, 0f, 1f, 60, "The White box's wall and floor colour value.");
            _grey = Slider("Look", "GreyValue", 0.46f, 0f, 1f, 55, "The Grey box's wall and floor colour value. 0.46 as a colour value is about 18 percent reflectance (a grey card).");
            _markerMode = Entry("Look", "Light marker", MarkerMode.WhileAdjusting, 87, "A small yellow ball on the wall (or the top) the main light comes from. WhileAdjusting: shown for a few seconds after SunPitch, SunYaw or the light setup changes. Always: stays, and is in your pictures.");
            _flatBox = Entry("Look", "Flat box", false, 53, "On: the walls, the floor and the top are one flat colour that takes no light and no shadow, so their edges cannot be seen: you and the gun stand in a plain void of that colour. No grid then. The gun and your hands are still lit by the lights above. (Green and Magenta are always like this.)");
            _effects = Entry("Look", "Switch off effects", false, 52, "On: while the box is on, the game's own picture effects on your camera that shade or veil the picture are switched off: ambient occlusion (the dark in corners and around the hands), bloom, fog and light rays, vignette, grain, colour fringes, drops on the screen. They are switched on again when the box goes off. Colour grading, sharpening and anti-aliasing are left alone.");
            _volumes = Entry("Look", "SwitchOffVolumes", true, 50, "Switch off the post-processing volumes while the box is on (the hideout's darkening). Read when the box goes on.");


            _raids = Entry("Raid", "Use in raids", true, 100, "On: 'Test box' also works in a raid, on every map. Off: in the hideout only.");
            _freezeAI = Entry("Raid", "Freeze AI", true, 95, "In a raid, while the box is on: every bot is switched off (it does not move, see, shoot or take damage) and is switched on again when the box goes off.");
            _freezeTime = Entry("Raid", "Freeze time", true, 90, "In a raid, while the box is on: the raid's timer and the map's time of day stand still. You can still move and shoot.");

            BindLooks();
            Config.SettingChanged += Setting;
            Logger.LogInfo("TestBox: loaded; sandbox: " + sandbox + "; test box: " + _mode.Value + "; key: " + _key.Value + "; apart: " + _apart.Value + " m; colour space: " + QualitySettings.activeColorSpace + "; no patch of any game method");
        }

        // an entry was set (the F12 menu, the key, the config file)
        private void Setting(object sender, SettingChangedEventArgs a)
        {
            ConfigEntryBase e = a.ChangedSetting;
            if (e.Definition.Section == "Looks") return;
            if (e == _mode) { _changed = true; return; }
            if (e == _sunPitch || e == _sunYaw || e == _setup) _markerUntil = Time.unscaledTime + 4f;
            if (e == _setup) { if (!_applying) ApplySetup(); }      // while a saved look is loaded the sliders come from the look
            else if (!_applying && _setup.Value != LightSetup.Custom && (e == _sun || e == _sunPitch || e == _sunYaw || e == _fill || e == _ambient || e == _shadows))
                _setup.Value = LightSetup.Custom;       // a slider of the setup was moved by hand
            // 0.10.1: only what an entry changes is made again. The lights' entries set the lights that are there; the
            // box's shape, colour and floor build it again; the others (key, marker, raid, ApartMetres,
            // SwitchOffVolumes) are read where they are used and need nothing.
            if (e == _sun || e == _sunPitch || e == _sunYaw || e == _fill || e == _ambient || e == _warmth || e == _shadows || e == _setup) _relight = true;
            else if (e == _custom || e == _size || e == _height || e == _ceiling || e == _grid || e == _white || e == _grey || e == _flatBox) _rebuild = true;
        }

        private void ApplySetup()
        {
            float sun, pitch, yaw, fill, amb; bool shadows;
            switch (_setup.Value)
            {
                case LightSetup.Flat: sun = 0.9f; pitch = 55f; yaw = -35f; fill = 0.45f; amb = 0.55f; shadows = false; break;
                case LightSetup.Studio: sun = 1.3f; pitch = 40f; yaw = -45f; fill = 0.2f; amb = 0.3f; shadows = true; break;
                case LightSetup.HardSide: sun = 1.6f; pitch = 15f; yaw = -90f; fill = 0f; amb = 0.12f; shadows = true; break;
                case LightSetup.TopDown: sun = 1.4f; pitch = 88f; yaw = 0f; fill = 0.1f; amb = 0.25f; shadows = true; break;
                default: return;
            }
            bool was = _applying; _applying = true;
            try { _sun.Value = sun; _sunPitch.Value = pitch; _sunYaw.Value = yaw; _fill.Value = fill; _ambient.Value = amb; _shadows.Value = shadows; }
            finally { _applying = was; }
        }

        private void Notice(string s) { _notice = s; _noticeUntil = Time.unscaledTime + 6f; Logger.LogInfo("TestBox: notice: " + s); }

        private void OnGUI()
        {
            if (Time.unscaledTime > _noticeUntil || _notice.Length == 0) return;
            if (_noticeStyle == null) _noticeStyle = new GUIStyle(GUI.skin.box) { fontSize = 18, wordWrap = true, alignment = TextAnchor.MiddleCenter };
            GUI.Label(new Rect(Screen.width / 2f - 360f, 60f, 720f, 60f), _notice, _noticeStyle);
        }

        private static MethodInfo Method(object o, string name, int args)
        {
            for (Type k = o.GetType(); k != null; k = k.BaseType)
                foreach (MethodInfo m in k.GetMethods(All | BindingFlags.DeclaredOnly)) if (m.Name == name && m.GetParameters().Length == args) return m;
            return null;
        }

        private static MethodInfo Method(object o, string name, params Type[] args)
        {
            for (Type k = o.GetType(); k != null; k = k.BaseType)
                foreach (MethodInfo m in k.GetMethods(All | BindingFlags.DeclaredOnly))
                    if (m.Name == name && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(args)) return m;
            return null;
        }

        private static FieldInfo Field(object o, string name)
        {
            for (Type k = o.GetType(); k != null; k = k.BaseType) { FieldInfo f = k.GetField(name, All | BindingFlags.DeclaredOnly); if (f != null) return f; }
            return null;
        }

        // the game's own way to put the player somewhere (Player.Teleport(position, onServerToo: false)); the transform as the last resort
        private string Move(Component player, Vector3 to)
        {
            Vector3 from = player.transform.position;
            string how;
            MethodInfo m = Method(player, "Teleport", 2);
            if (m != null && m.GetParameters()[0].ParameterType == typeof(Vector3)) { m.Invoke(player, new object[] { to, false }); how = "the game's Teleport"; }
            else { player.transform.position = to; how = "the transform (no Teleport method found)"; }
            return "player moved by " + how + " from " + from.ToString("0.00") + " to " + player.transform.position.ToString("0.00");
        }

        private string Preset() { return _mode.Value.ToString().ToLowerInvariant(); }

        // The key's three steps. Public and without arguments so that a test driver in the same process can ask for the
        // step the key asks for (GameObject.SendMessage("Cycle")); the key itself is read in Update.
        public void Cycle()
        {
            _mode.Value = _mode.Value == RoomMode.Off ? RoomMode.White : _mode.Value == RoomMode.White ? RoomMode.Grey : RoomMode.Off;
            Logger.LogInfo("TestBox: step asked: " + (_mode.Value != RoomMode.Off ? Preset() + " room" : "off"));
        }

        private static Type T(string name)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies()) { Type t = a.GetType(name, false); if (t != null) return t; }
            return null;
        }

        // A property or a field of a game object by name. Where it is on a type is looked up once and kept (0.10.1):
        // the player, the raid and the bots are asked once a second.
        private static readonly Dictionary<Type, Dictionary<string, MemberInfo>> Members = new Dictionary<Type, Dictionary<string, MemberInfo>>();
        private static object Get(object o, string member)
        {
            Type t = o.GetType();
            Dictionary<string, MemberInfo> of;
            if (!Members.TryGetValue(t, out of)) Members[t] = of = new Dictionary<string, MemberInfo>();
            MemberInfo m;
            if (!of.TryGetValue(member, out m))
            {
                for (Type k = t; k != null && m == null; k = k.BaseType)
                    m = (MemberInfo)k.GetProperty(member, All | BindingFlags.DeclaredOnly) ?? k.GetField(member, All | BindingFlags.DeclaredOnly);
                of[member] = m;
            }
            PropertyInfo p = m as PropertyInfo;
            if (p != null) return p.GetValue(o, null);
            FieldInfo f = m as FieldInfo;
            return f != null ? f.GetValue(o) : null;
        }

        // The player the box is for. First the hideout's, only while the hideout is walked in first person (the menu keeps
        // the hideout loaded behind it); where there is no hideout, the player of a raid that has started (0.6.0).
        private Component Player(out string why)
        {
            why = "";
            if (!_typesLooked)
            {
                _typesLooked = true;
                _appType = T("EFT.TarkovApplication");
                _weaponType = T("WeaponPrefab") ?? T("EFT.WeaponPrefab");
                _volumeType = T("UnityEngine.Rendering.PostProcessing.PostProcessVolume");
                _worldType = T("EFT.GameWorld");
                _gameType = T("EFT.AbstractGame");
                Logger.LogInfo("TestBox: types by name: TarkovApplication " + (_appType != null) + ", WeaponPrefab " + (_weaponType != null) + ", PostProcessVolume " + (_volumeType != null) + ", GameWorld " + (_worldType != null) + ", AbstractGame " + (_gameType != null));
            }
            _candidateRaid = false;
            Component p = HideoutPlayer(out why);
            if (p != null || why != "no hideout") return p;
            if (!_raids.Value) return null;
            string raidWhy;
            p = RaidPlayer(out raidWhy);
            if (p != null) { _candidateRaid = true; why = ""; return p; }
            why = "no hideout; " + raidWhy;
            return null;
        }

        private Component HideoutPlayer(out string why)
        {
            why = "";
            // the application's hideout controller holds the player's owner
            if (_appType == null || !typeof(UnityEngine.Object).IsAssignableFrom(_appType)) { why = "no application type"; return null; }
            if (_app == null) _app = FindObjectOfType(_appType);
            if (_app == null) { why = "no application yet"; return null; }
            object owner = null;
            try { object c = Get(_app, "HideoutControllerAccess"); if (c != null) owner = Get(c, "_playerOwner"); } catch (Exception) { }
            if (owner == null || (owner is UnityEngine.Object && (UnityEngine.Object)owner == null)) { why = "no hideout"; return null; }
            _owner = owner;
            object fp = null;
            try { fp = Get(owner, "FirstPersonMode"); } catch (Exception) { }
            if (fp is bool && !(bool)fp) { why = "hideout not in first person"; return null; }
            Component p = null;
            try { p = Get(owner, "HideoutPlayer") as Component; } catch (Exception) { }
            if (p == null) { why = "no hideout player"; return null; }
            // the game parks the player far below the hideout while it is not walked (and says 'first person' before its first look)
            if (!_on && p.transform.position.y < -400f) { why = "the hideout's player is parked by the game"; return null; }
            return p;
        }

        // GameWorld.MainPlayer of a raid whose game says Started, and who is alive
        private Component RaidPlayer(out string why)
        {
            why = "";
            if (_worldType == null || !typeof(UnityEngine.Object).IsAssignableFrom(_worldType)) { why = "no GameWorld type"; return null; }
            if (_world == null) _world = FindObjectOfType(_worldType) as Component;
            if (_world == null) { why = "no raid"; return null; }
            Component p = null;
            try { p = Get(_world, "MainPlayer") as Component; } catch (Exception) { }
            if (p == null) { why = "no player in the raid yet"; return null; }
            if (_game == null && _gameType != null && typeof(UnityEngine.Object).IsAssignableFrom(_gameType)) _game = FindObjectOfType(_gameType) as Component;
            if (_game == null) { why = "no game object of the raid"; return null; }
            object status = null;
            try { status = Get(_game, "Status"); } catch (Exception) { }
            if (status == null || status.ToString() != "Started") { why = "the raid has not started (" + (status ?? "no status") + ")"; return null; }
            try { object h = Get(p, "HealthController"); object alive = h != null ? Get(h, "IsAlive") : null; if (alive is bool && !(bool)alive) { why = "the player is dead"; return null; } } catch (Exception) { }
            return p;
        }

        private void Update()
        {
            if (_key.Value.IsDown()) { Logger.LogInfo("TestBox: key " + _key.Value + " read"); Cycle(); }
            if (_changed)
            {
                // 'Test box' was set: Off leaves the box; another colour is built in place (0.6.0; up to 0.5.0 the box was left and entered again)
                _changed = false; _next = 0f;
                Logger.LogInfo("TestBox: entry 'Test box' is now " + _mode.Value);
                if (_on && _mode.Value == RoomMode.Off) TurnOff("switched off");
                else if (_on) _rebuild = true;
                if (_mode.Value != RoomMode.Off)
                {
                    string w; if (Player(out w) == null)
                    {
                        Notice("Test Box: only in the hideout walked in first person" + (_raids.Value ? ", or in a raid that has started" : "") + " (" + w + "). Nothing was changed.");
                        if (!_sandbox) { _mode.Value = RoomMode.Off; _changed = false; }
                    }
                }
            }
            // an entry was changed while the box is on: its lights are set again, or all of it is made again; the player stays
            if (_rebuild || _relight)
            {
                bool all = _rebuild; _rebuild = _relight = false;
                if (_on && _root != null && _mode.Value != RoomMode.Off)
                    try { if (all || !Relight()) Build(); _rebuilt++; } catch (Exception e) { Logger.LogError("TestBox: rebuild: " + e); }
            }
            if (_on && _marker != null) { bool show = MarkerShown(); if (_marker.activeSelf != show) _marker.SetActive(show); }
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1f;
            if (_mode.Value == RoomMode.Off && !_on) return;          // Off: nothing is looked at, nothing is touched
            string why;
            Component p = Player(out why);
            bool want = _mode.Value != RoomMode.Off && p != null;
            try
            {
                if (want && !_on) TurnOn(p);
                else if (!want && _on)
                {
                    TurnOff(_mode.Value != RoomMode.Off ? why : "switched off");
                    // in a player's game the room does not come back by itself after the hideout or the raid was left
                    if (!_sandbox && _mode.Value != RoomMode.Off) { _mode.Value = RoomMode.Off; _changed = false; }
                }
                else if (_on)
                {
                    if (_dirty) { _dirty = false; int n = Sweep(p); if (n > 0) Logger.LogInfo("TestBox: " + n + " more of the scene switched off (a scene was loaded)"); }
                    RigTick(p);
                    Recenter(p);
                    Effects();
                    if (_raid) Raid(p);
                    if (_otherCamNote != null) { Logger.LogInfo("TestBox: previews: a camera outside the box draws with the scene's own light: " + _otherCamNote + " (" + _otherCams.Count + " such camera(s) so far)"); _otherCamNote = null; }
                    if (_rebuilt > 0) { Logger.LogInfo("TestBox: built again " + _rebuilt + " time(s) after a change of the entries; now " + Describe()); _rebuilt = 0; }
                }
                else if (_mode.Value != RoomMode.Off && why != _lastWhy) { _lastWhy = why; Logger.LogInfo("TestBox: waiting (" + why + ")"); }
            }
            catch (Exception e)
            {
                Logger.LogError("TestBox: " + e);
                // the room threw while it was being built: what was switched off is switched on again, the player put back,
                // and the entry set to Off, so the hideout is never left dark behind a room that is not there
                if (!_on && (_offR.Count + _offL.Count + _offV.Count > 0 || _root != null))
                {
                    try { TurnOff("the room could not be built: " + e.GetType().Name); } catch (Exception e2) { Logger.LogError("TestBox: " + e2); }
                    _mode.Value = RoomMode.Off; _changed = false;
                    Notice("Test Box: could not be built (" + e.GetType().Name + "). Everything was put back; the entry is Off.");
                }
            }
        }

        // The game may write the scene's light itself (a map's sky does, every frame): the box's is put back in LateUpdate
        // and again just before every camera draws.
        //
        // 0.8.0: the box's light is for cameras that stand IN the box (the player's, a scope's). Any other camera - the
        // inventory's character, a weapon's preview, the modding screen - draws with the box's lights switched off and
        // the scene's own ambient light and fog as they were, so the game's previews look as they do without the box.
        // Which camera is which is told by where it stands, not by a name of the game's.
        private bool _lit = true;
        private readonly HashSet<int> _otherCams = new HashSet<int>(); private string _otherCamNote;
        private static readonly string[] PreviewTypes = { "EFT.UI.PlayerModelView", "EFT.UI.PlayerProfilePreview", "EFT.UI.WeaponModding.WeaponPreview" };
        private Type[] _previewTypes; private int _previewsKept;

        // A preview of the game's that is open while the scene is swept: its own object and what its fields name
        // (camera, lights, the model's holder) are kept on. Only fields of these Unity kinds are followed.
        private void KeepPreviews(List<Transform> keep)
        {
            if (_previewTypes == null) _previewTypes = PreviewTypes.Select(n => T(n)).Where(t => t != null && typeof(Component).IsAssignableFrom(t)).ToArray();
            _previewsKept = 0;
            foreach (Type t in _previewTypes)
                foreach (UnityEngine.Object o in FindObjectsOfType(t))
                {
                    Component c = o as Component; if (c == null) continue;
                    keep.Add(c.transform); _previewsKept++;
                    for (Type k = c.GetType(); k != null && k != typeof(MonoBehaviour); k = k.BaseType)
                        foreach (FieldInfo f in k.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        {
                            object v; try { v = f.GetValue(c); } catch (Exception) { continue; }
                            if (v is Camera || v is Light || v is Transform) AddKept(keep, ((Component)v).transform);
                            else if (v is GameObject) AddKept(keep, ((GameObject)v).transform);
                            else if (v is IEnumerable && !(v is string)) foreach (object e in (IEnumerable)v) { if (e is Light) AddKept(keep, ((Light)e).transform); else if (e is GameObject) AddKept(keep, ((GameObject)e).transform); }
                        }
                }
        }

        private static void AddKept(List<Transform> keep, Transform t) { if (t != null && t.parent != null) keep.Add(t); }      // never a scene's root object: that would keep a whole scene on
        private void LateUpdate() { BoxLight(null); }
        private void PreCull(Camera c) { BoxLight(c); }
        private void BoxLight(Camera c)
        {
            if (!_on || _root == null || UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle != _scene) return;   // another scene is the active one: its light is not ours to write
            bool box = true;
            if (c != null)
            {
                Vector3 d = c.transform.position - _root.transform.position; float half = _size.Value / 2f + 1f;
                box = Mathf.Abs(d.x) < half && Mathf.Abs(d.z) < half && d.y > -1f && d.y < _height.Value + 1f;
            }
            if (box != _lit) { _lit = box; foreach (Light l in _lights) if (l != null) l.enabled = box; }
            if (!box)
            {
                if (c != null && _otherCams.Add(c.GetInstanceID())) _otherCamNote = c.name + (c.targetTexture != null ? " (draws into '" + c.targetTexture.name + "')" : "");
                Ambient(_ambMode, _ambLight, _fog);
                if (RenderSettings.ambientIntensity != _ambIntensity) RenderSettings.ambientIntensity = _ambIntensity;
                return;
            }
            Ambient(AmbientMode.Flat, _ambientNow, false);
        }

        // written only where it differs (0.11.0): this runs for every camera of every frame
        private static void Ambient(AmbientMode mode, Color light, bool fog)
        {
            if (RenderSettings.ambientMode != mode) RenderSettings.ambientMode = mode;
            if (RenderSettings.ambientLight != light) RenderSettings.ambientLight = light;
            if (RenderSettings.fog != fog) RenderSettings.fog = fog;
        }

        private Color Tint()
        {
            float w = _warmth.Value;
            Color to = w >= 0f ? new Color(1f, 0.84f, 0.66f) : new Color(0.70f, 0.83f, 1f);
            Color c = Color.Lerp(Color.white, to, Mathf.Abs(w)); c.a = 1f;
            return c;
        }

        private List<Transform> Weapons(Component player)
        {
            var l = new List<Transform>();
            if (_weaponType != null && typeof(UnityEngine.Object).IsAssignableFrom(_weaponType))
                foreach (UnityEngine.Object w in FindObjectsOfType(_weaponType)) { Component c = w as Component; if (c != null) l.Add(c.transform.root == player.transform.root ? c.transform : c.transform.root); }
            return l;
        }

        private List<Transform> Kept(Component player)
        {
            var keep = new List<Transform> { player.transform };
            if (_root != null) keep.Add(_root.transform);
            if (Camera.main != null) keep.Add(Camera.main.transform);
            keep.AddRange(Weapons(player));
            try { KeepPreviews(keep); } catch (Exception e) { Logger.LogInfo("TestBox: previews: not looked for: " + e.Message); }
            return keep;
        }

        private static bool Under(Transform t, List<Transform> keep)
        {
            for (int i = 0; i < keep.Count; i++) if (keep[i] != null && t.IsChildOf(keep[i])) return true;
            return false;
        }

        // switch off what is on and not the player's, the gun's, an effect's or the room's own; returns how many
        private int Sweep(Component player)
        {
            List<Transform> keep = Kept(player);
            int n = 0;
            foreach (Renderer r in FindObjectsOfType<Renderer>())
            {
                if (!r.enabled) continue;
                if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;       // particles, trails, lines: effects stay
                if (Under(r.transform, keep)) continue;
                r.enabled = false; _offR.Add(r); n++;
            }
            foreach (Light l in FindObjectsOfType<Light>())
            {
                if (!l.enabled || Under(l.transform, keep)) continue;
                l.enabled = false; _offL.Add(l); n++;
            }
            if (_volumes.Value && _volumeType != null)
                foreach (UnityEngine.Object v in FindObjectsOfType(_volumeType))
                {
                    Behaviour b = v as Behaviour;
                    if (b == null || !b.enabled) continue;
                    b.enabled = false; _offV.Add(b); n++;
                }
            return n;
        }

        // The game's own picture effects on the player's camera that shade or veil the picture ('Switch off effects',
        // 0.11.0). Class names as the game's assemblies hold them (read from their metadata, 2026-10-10); what is not on
        // the camera is simply not found. Left alone on purpose: colour grading and tone mapping (PrismEffects, CC_*),
        // sharpening, anti-aliasing and scaling (SSAA, DLSS), night vision, thermal, visor, pain and blood.
        private static readonly HashSet<string> EffectNames = new HashSet<string>
        {
            "HBAO", "PrismSSAO", "PrismAmbientObscurance", "SSAOEffect", "UnityStandardAssets.CinematicEffects.AmbientOcclusion",
            "UnityStandardAssets.ImageEffects.ScreenSpaceAmbientOcclusion", "UnityStandardAssets.ImageEffects.ScreenSpaceAmbientObscurance",
            "UltimateBloom", "UnityStandardAssets.ImageEffects.Bloom", "UnityStandardAssets.ImageEffects.BloomAndFlares", "UnityStandardAssets.ImageEffects.BloomOptimized",
            "TOD_Scattering", "TOD_Rays", "VolumetricFog", "UnityStandardAssets.ImageEffects.GlobalFog", "UnityStandardAssets.ImageEffects.SunShafts",
            "CC_FastVignette", "CC_ContrastVignette", "UnityStandardAssets.ImageEffects.VignetteAndChromaticAberration", "ChromaticAberration",
            "UnityStandardAssets.ImageEffects.NoiseAndGrain", "SunOnGlass", "RainScreenDrops", "ScreenWater"
        };
        private static readonly Dictionary<Type, bool> IsEffect = new Dictionary<Type, bool>();
        private readonly List<Behaviour> _offFx = new List<Behaviour>(), _camParts = new List<Behaviour>();
        private bool _fxAgainSaid;

        // When the box goes on and once a second after: an effect of the list that is on is switched off and kept for
        // TurnOff. The game may switch one on again (a change of its graphics settings does): it is switched off again.
        private void Effects()
        {
            if (!_effects.Value) { EffectsBack("the entry 'Switch off effects' is off"); return; }
            Camera cam = Camera.main;
            if (cam == null) return;
            int again = 0;
            foreach (Behaviour b in _offFx) if (b != null && b.enabled) { b.enabled = false; again++; }
            if (again > 0 && !_fxAgainSaid) { _fxAgainSaid = true; Logger.LogInfo("TestBox: effects: " + again + " were switched on again by the game and are off again (said once)"); }
            cam.GetComponents(_camParts);
            string names = null;
            foreach (Behaviour b in _camParts)
            {
                if (b == null || !b.enabled) continue;
                Type t = b.GetType(); bool fx;
                if (!IsEffect.TryGetValue(t, out fx)) IsEffect[t] = fx = EffectNames.Contains(t.FullName);
                if (!fx) continue;
                b.enabled = false; _offFx.Add(b);
                names = (names == null ? "" : names + ", ") + t.Name;
            }
            _camParts.Clear();
            if (names != null) Logger.LogInfo("TestBox: effects: switched off on camera '" + cam.name + "': " + names + "; " + _offFx.Count + " in all");
        }

        private void EffectsBack(string why)
        {
            if (_offFx.Count == 0) return;
            int n = 0;
            foreach (Behaviour b in _offFx) if (b != null) { b.enabled = true; n++; }
            _offFx.Clear(); _fxAgainSaid = false;
            Logger.LogInfo("TestBox: effects: " + n + " switched on again (" + why + ")");
        }

        private Shader PickShader()
        {
            foreach (string name in new[] { "Standard", "Legacy Shaders/Diffuse", "Diffuse", "Mobile/Diffuse" })
            {
                Shader s = Shader.Find(name);
                if (s != null && s.isSupported) { _shaderNote = "'" + name + "' (Shader.Find found it in this build and it is supported; a lit shader, so the room takes the light)"; return s; }
            }
            // a lit shader the hideout itself uses: the commonest one with a _Color among what was switched off
            var count = new Dictionary<Shader, int>();
            foreach (Renderer r in _offR)
            {
                Material m = r != null ? r.sharedMaterial : null;
                if (m == null || m.shader == null || !m.HasProperty("_Color")) continue;
                int c; count.TryGetValue(m.shader, out c); count[m.shader] = c + 1;
            }
            if (count.Count > 0)
            {
                Shader s = count.OrderByDescending(kv => kv.Value).First().Key;
                _shaderNote = "'" + s.name + "' (no stock lit shader in the build; the scene's own commonest shader with a _Color, on " + count[s] + " of its renderers)";
                return s;
            }
            Shader u = PickUnlit();
            _shaderNote = u != null ? "'" + u.name + "' (the last resort: unlit, the room takes no light)" : "NONE found";
            return u;
        }

        private static Shader PickUnlit()
        {
            foreach (string name in new[] { "Unlit/Color", "Sprites/Default", "Hidden/Internal-Colored" }) { Shader s = Shader.Find(name); if (s != null) return s; }
            return null;
        }

        private Material Mat(Shader s, Color c, Texture tex, float tiles)
        {
            var m = new Material(s) { name = "TestBox" };
            if (m.HasProperty("_Color")) m.color = c;
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0f);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
            if (m.HasProperty("_SpecColor")) m.SetColor("_SpecColor", Color.black);
            if (tex != null && m.HasProperty("_MainTex")) { m.mainTexture = tex; m.mainTextureScale = new Vector2(tiles, tiles); }
            _mats.Add(m);
            return m;
        }

        private static Texture2D Grid()
        {
            const int n = 128;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, true) { name = "TestBoxGrid", wrapMode = TextureWrapMode.Repeat, anisoLevel = 8 };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    bool line = x < 2 || y < 2 || x >= n - 2 || y >= n - 2;
                    byte v = line ? (byte)120 : (byte)255;
                    px[y * n + x] = new Color32(v, v, v, 255);
                }
            t.SetPixels32(px);
            t.Apply(true);
            return t;
        }

        // a shape of the box: a mesh, a renderer and a collider
        private GameObject Piece(string name, PrimitiveType kind, Vector3 pos, Vector3 scale, Material m)
        {
            GameObject g = GameObject.CreatePrimitive(kind);
            g.name = name;
            g.transform.SetParent(_root.transform, false);
            g.transform.localPosition = pos;
            g.transform.localScale = scale;
            g.layer = _layer;
            Renderer r = g.GetComponent<Renderer>();
            r.sharedMaterial = m;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = true;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return g;
        }

        private Light Sun(string name, float pitch, float yaw, float intensity)
        {
            var g = new GameObject(name);
            g.transform.SetParent(_root.transform, false);
            g.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            Light l = g.AddComponent<Light>();
            l.type = LightType.Directional; l.color = Tint(); l.intensity = intensity; l.shadows = LightShadows.None;
            _lights.Add(l);
            return l;
        }

        private Color Backdrop(out bool flat)
        {
            flat = _flatBox.Value;
            float v;
            switch (_mode.Value)
            {
                case RoomMode.Grey: v = _grey.Value; break;
                case RoomMode.Black: v = 0.02f; break;
                case RoomMode.Green: flat = true; return new Color(0f, 0.69f, 0.25f, 1f);       // the usual keying green
                case RoomMode.Magenta: flat = true; return new Color(1f, 0f, 1f, 1f);
                case RoomMode.Custom: { Color c = _custom.Value; c.a = 1f; return c; }
                default: v = _white.Value; break;
            }
            return new Color(v, v, v, 1f);
        }

        private string Describe()
        {
            return "preset " + Preset() + ", " + _size.Value.ToString("0.#") + " x " + _size.Value.ToString("0.#") + " x " + _height.Value.ToString("0.#") + " m, ceiling " + _ceiling.Value + ", light " + _setup.Value
                + " (sun " + _sun.Value.ToString("0.##") + " at " + _sunPitch.Value.ToString("0") + "/" + _sunYaw.Value.ToString("0") + ", fill " + _fill.Value.ToString("0.##") + ", ambient " + _ambient.Value.ToString("0.##") + ", warmth " + _warmth.Value.ToString("0.##") + ", shadows " + _shadows.Value
                + ")";
        }

        // The walls, the floor, the top and the lights, from the entries as they are now. Called when the box goes on and
        // again after every change; what was there before is hidden at once and destroyed at the frame's end. A slider
        // that is dragged builds many times a second (seen in the game with 0.6.0: up to 91 in one second).
        private void Build()
        {
            for (int i = _root.transform.childCount - 1; i >= 0; i--) { GameObject g = _root.transform.GetChild(i).gameObject; g.SetActive(false); Destroy(g); }
            foreach (Material m in _mats) if (m != null) Destroy(m);
            _mats.Clear(); _lights.Clear(); _lit = true; _main = null;
            _ambientNow = Tint() * _ambient.Value;
            bool flat;
            Color c = Backdrop(out flat);
            // Green and Magenta are for cutting the gun out: one flat colour that takes no light, where the build has such a shader
            Shader s = flat && _unlit != null ? _unlit : _shader;
            if (s != null)
            {
                float S = _size.Value, H = _height.Value;
                if (_gridTex == null) _gridTex = Grid();
                Material wall = Mat(s, c, null, 1f), floor = Mat(s, c, _grid.Value && !flat ? _gridTex : null, S);
                Piece("floor", PrimitiveType.Cube, new Vector3(0f, -0.05f, 0f), new Vector3(S, 0.1f, S), floor);      // its top is at the player's feet; 1 m grid
                Piece("wall +x", PrimitiveType.Cube, new Vector3(S / 2f, H / 2f, 0f), new Vector3(0.1f, H, S), wall);
                Piece("wall -x", PrimitiveType.Cube, new Vector3(-S / 2f, H / 2f, 0f), new Vector3(0.1f, H, S), wall);
                Piece("wall +z", PrimitiveType.Cube, new Vector3(0f, H / 2f, S / 2f), new Vector3(S, H, 0.1f), wall);
                Piece("wall -z", PrimitiveType.Cube, new Vector3(0f, H / 2f, -S / 2f), new Vector3(S, H, 0.1f), wall);
                if (_ceiling.Value) Piece("top", PrimitiveType.Cube, new Vector3(0f, H + 0.05f, 0f), new Vector3(S, 0.1f, S), wall);
            }
            Light l = _main = Sun("sun", _sunPitch.Value, _sunYaw.Value, _sun.Value);
            l.shadows = _shadows.Value ? LightShadows.Soft : LightShadows.None; l.shadowStrength = 0.45f;
            if (_fill.Value > 0f)
            {
                Sun("fill 1", 20f, 145f, _fill.Value);
                Sun("fill 2", 20f, 55f, _fill.Value);
                Sun("fill 3", 20f, -125f, _fill.Value);
                Sun("fill up", -80f, 0f, _fill.Value);
            }
            LightMarker(l.transform);
        }

        // The lights' entries changed and nothing else: the lights that are there are set again and the marker is
        // moved. False: it cannot be done in place (the fill lights are to come or go, or something is missing) and
        // the box is to be built again.
        private bool Relight()
        {
            if (_main == null || _marker == null || (_fill.Value > 0f) != (_lights.Count > 1)) return false;
            foreach (Light x in _lights) if (x == null) return false;
            Color tint = Tint();
            foreach (Light x in _lights) { x.color = tint; x.intensity = x == _main ? _sun.Value : _fill.Value; }
            _main.transform.rotation = Quaternion.Euler(_sunPitch.Value, _sunYaw.Value, 0f);
            _main.shadows = _shadows.Value ? LightShadows.Soft : LightShadows.None;
            _ambientNow = tint * _ambient.Value;
            Vector3 at;
            if (MarkerPlace(_main.transform, out at)) _marker.transform.localPosition = at;
            return true;
        }

        // from eye height at the box's middle towards the main light: where that line meets a wall or the top
        private bool MarkerPlace(Transform sun, out Vector3 at)
        {
            float S = _size.Value, H = _height.Value;
            Vector3 from = new Vector3(0f, Mathf.Min(1.5f, H / 2f), 0f), d = -(sun.rotation * Vector3.forward);
            float t = float.MaxValue;
            if (Mathf.Abs(d.x) > 1e-4f) t = Mathf.Min(t, (Mathf.Sign(d.x) * S / 2f - from.x) / d.x);
            if (Mathf.Abs(d.z) > 1e-4f) t = Mathf.Min(t, (Mathf.Sign(d.z) * S / 2f - from.z) / d.z);
            if (d.y > 1e-4f) t = Mathf.Min(t, (H - from.y) / d.y);
            at = from + d * Mathf.Max(0f, t - 0.2f);
            return t != float.MaxValue && t > 0f;
        }

        // A small yellow ball there, without a collider.
        private void LightMarker(Transform sun)
        {
            _marker = null;
            Shader s = _unlit != null ? _unlit : _shader;
            Vector3 at;
            if (s == null || !MarkerPlace(sun, out at)) return;
            GameObject g = Piece("light marker", PrimitiveType.Sphere, at, Vector3.one * 0.25f, Mat(s, new Color(1f, 0.8f, 0f, 1f), null, 1f));
            Collider c = g.GetComponent<Collider>(); if (c != null) { c.enabled = false; Destroy(c); }
            g.GetComponent<Renderer>().receiveShadows = false;
            g.SetActive(MarkerShown());
            _marker = g;
        }

        private bool MarkerShown() { return _markerMode.Value == MarkerMode.Always || (_markerMode.Value == MarkerMode.WhileAdjusting && Time.unscaledTime < _markerUntil); }

        private void TurnOn(Component player)
        {
            _offR.Clear(); _offL.Clear(); _offV.Clear();
            _raid = _candidateRaid;
            _ambMode = RenderSettings.ambientMode; _ambLight = RenderSettings.ambientLight; _ambIntensity = RenderSettings.ambientIntensity; _fog = RenderSettings.fog;
            _scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle;
            Sweep(player);
            _shader = PickShader(); _unlit = PickUnlit();
            _root = new GameObject("TestBox");
            _backPos = player.transform.position;
            // the layer the player stands on in the hideout: the room's floor and walls take it, so the player collides with them
            // 0.4.4: the game's own walking layer by name. Up to 0.4.3 a ray from the player's middle took the first collider
            // below, which was the player's own 'ProneCollisionTest' (layer 10): a standing player stayed, a walking one fell
            // through. 'LowPolyCollider' is in the game's PlayerCollisionTestMask; the ray below, limited to the
            // walking layers, is the fallback.
            int layer = LayerMask.NameToLayer("LowPolyCollider"); string layerNote = "layer " + layer + " 'LowPolyCollider' (the game's walking layer, by name)";
            if (layer < 0)
            {
                layer = 0; layerNote = "layer 0 (no layer 'LowPolyCollider' and nothing under the player's feet)";
                RaycastHit hit;
                if (Physics.Raycast(_backPos + Vector3.up * 0.5f, Vector3.down, out hit, 3f, LayerMask.GetMask("Terrain", "DoorLowPolyCollider", "HighPolyCollider"), QueryTriggerInteraction.Ignore)) { layer = hit.collider.gameObject.layer; layerNote = "layer " + layer + " '" + LayerMask.LayerToName(layer) + "' (that of '" + hit.collider.name + "' under the player's feet)"; }
            }
            layerNote += "; the physics matrix lets the player's layer " + player.gameObject.layer + " '" + LayerMask.LayerToName(player.gameObject.layer) + "' collide with it: " + !Physics.GetIgnoreLayerCollision(player.gameObject.layer, layer);
            _layer = layer;
            _root.transform.position = _backPos + Vector3.up * Mathf.Max(0f, _apart.Value);
            Build();
            _moved = null; _stoodLogged = false; _onAt = Time.unscaledTime;
            string moved = "player not moved (ApartMetres 0: the room is around the player, the scene's colliders stay in it)";
            if (_apart.Value > 0f) { Physics.SyncTransforms(); moved = Move(player, _root.transform.position + Vector3.up * 0.05f); _moved = player; }
            RigThrow();
            _on = true; _rebuild = _relight = false; _rebuilt = 0;
            bool flat; Color bc = Backdrop(out flat);
            Logger.LogInfo("TestBox: on, " + _offR.Count + " hideout renderers off, " + _offL.Count + " lights off, " + _offV.Count + " volumes off; preset " + Preset() + " (colour value " + (bc.r == bc.g && bc.g == bc.b ? bc.r.ToString() : bc.ToString()) + "); shader " + _shaderNote
                + "; room " + _size.Value + " x " + _size.Value + " x " + _height.Value + " m at " + _root.transform.position + "; ambient was " + _ambMode + " " + _ambLight);
            Logger.LogInfo("TestBox: place: " + moved + "; the room's floor and walls on " + layerNote);
            Logger.LogInfo("TestBox: where: " + (_raid ? "a raid" : "the hideout") + "; " + Describe() + (flat ? "; flat colour shader: " + (_unlit != null ? "'" + _unlit.name + "'" : "none in the build, the lit one is used") : ""));
            _dirty = false; _otherCams.Clear(); _otherCamNote = null;
            Logger.LogInfo("TestBox: previews: " + _previewsKept + " open preview(s) of the game's left on (types found by name: " + (_previewTypes != null ? _previewTypes.Length : 0) + " of " + PreviewTypes.Length + "); cameras outside the box draw without the box's light");
            try { Effects(); } catch (Exception e) { Logger.LogInfo("TestBox: effects: " + e); }
            if (_raid) { try { Raid(player); } catch (Exception e) { Logger.LogInfo("TestBox: raid: " + e); } }
        }

        private void Recenter(Component player)
        {
            Vector3 d = player.transform.position - _root.transform.position;
            if (_moved != null)
            {
                // the room apart stays where it is; a player who is not in it is put back onto its floor
                bool inside = Mathf.Abs(d.x) < _size.Value / 2f && Mathf.Abs(d.z) < _size.Value / 2f && d.y > -1f && d.y < _height.Value;
                if (!_stoodLogged && Time.unscaledTime - _onAt > 2.5f) { _stoodLogged = true; Logger.LogInfo("TestBox: place: after " + (Time.unscaledTime - _onAt).ToString("0.0") + " s the player is " + d.y.ToString("0.00") + " m above the room's floor, inside the room: " + inside + (inside && Mathf.Abs(d.y) < 0.3f ? " (the floor holds)" : " (NOT standing on the floor)")); }
                if (!inside) Logger.LogInfo("TestBox: place: the player was outside the room (" + d.ToString("0.00") + "): " + Move(player, _root.transform.position + Vector3.up * 0.05f));
                return;
            }
            if (Mathf.Abs(d.x) < _size.Value / 2f - 1.5f && Mathf.Abs(d.z) < _size.Value / 2f - 1.5f && Mathf.Abs(d.y) < 0.5f) return;
            _root.transform.position = player.transform.position;
            Logger.LogInfo("TestBox: moved to the player at " + _root.transform.position);
        }

        // Back to where the player stood. When the game itself has taken the player out of the room meanwhile (leaving first
        // person, it keeps the player's place in HideoutPlayerOwner._backupPlayerPosition and parks the player far
        // below), the player is left where the game put them and the
        // place the game kept, if it is the room's, is set to where the player stood before the room: a field of the
        // game's object written by reflection, no method patched.
        private string Back()
        {
            Vector3 now = _moved.transform.position;
            bool inRoom = _root != null && (now - _root.transform.position).magnitude < 40f + _size.Value;
            if (inRoom) return Move(_moved, _backPos);
            string kept = "the game's kept place was not found";
            if (_owner != null && !_raid)
            {
                FieldInfo f = null;
                for (Type t = _owner.GetType(); t != null && f == null; t = t.BaseType) f = t.GetField("_backupPlayerPosition", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
                if (f != null && f.FieldType == typeof(Vector3))
                {
                    Vector3 k = (Vector3)f.GetValue(_owner);
                    if (_root != null && (k - _root.transform.position).magnitude < 40f + _size.Value) { f.SetValue(_owner, _backPos); kept = "the game's kept place was the room's " + k.ToString("0.00") + " and is now " + _backPos.ToString("0.00"); }
                    else kept = "the game's kept place " + k.ToString("0.00") + " is not the room's and was left";
                }
            }
            return "the game had moved the player to " + now.ToString("0.00") + " (not in the room): not moved; " + kept;
        }

        private void TurnOff(string why)
        {
            int r = 0, l = 0, v = 0;
            // first back to where the player stood, while the room's floor is still there
            if (_moved != null) { try { Logger.LogInfo("TestBox: place: back: " + Back()); } catch (Exception e) { Logger.LogInfo("TestBox: place: the player was not put back (" + e.GetType().Name + "; gone with the scene?)"); } }
            _moved = null;
            // a raid: the bots and the clocks, after the player is back on the ground
            try { EffectsBack("the box is off"); } catch (Exception e) { Logger.LogInfo("TestBox: effects: " + e.Message); _offFx.Clear(); }
            try { ThawBots("the box is off"); } catch (Exception e) { Logger.LogInfo("TestBox: raid: bots: " + e.Message); _frozen.Clear(); }
            try { ReleaseTime("the box is off"); } catch (Exception e) { Logger.LogInfo("TestBox: raid: time: " + e.Message); _timeHeld = false; }
            foreach (Renderer x in _offR) if (x != null) { x.enabled = true; r++; }
            foreach (Light x in _offL) if (x != null) { x.enabled = true; l++; }
            foreach (Behaviour x in _offV) if (x != null) { x.enabled = true; v++; }
            _offR.Clear(); _offL.Clear(); _offV.Clear();
            // the scene's light goes back onto that scene only: when another scene is the active one, its light is left alone
            bool same = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle == _scene;
            if (same) { RenderSettings.ambientMode = _ambMode; RenderSettings.ambientLight = _ambLight; RenderSettings.ambientIntensity = _ambIntensity; RenderSettings.fog = _fog; }
            else Logger.LogInfo("TestBox: another scene is the active one now: its ambient light and fog were left as they are");
            if (_root != null) Destroy(_root);
            _root = null;
            foreach (Material m in _mats) if (m != null) Destroy(m);
            _mats.Clear(); _lights.Clear(); _marker = null; _main = null;
            _on = false; _raid = false;
            Logger.LogInfo("TestBox: off (" + why + "), " + r + " hideout renderers on again, " + l + " lights, " + v + " volumes");
        }

        private void OnEnable() { UnityEngine.SceneManagement.SceneManager.sceneLoaded += SceneLoaded; Camera.onPreCull += PreCull; }
        private void OnDisable() { UnityEngine.SceneManagement.SceneManager.sceneLoaded -= SceneLoaded; Camera.onPreCull -= PreCull; }
        private void SceneLoaded(UnityEngine.SceneManagement.Scene s, UnityEngine.SceneManagement.LoadSceneMode m) { _dirty = true; }
    }
}

