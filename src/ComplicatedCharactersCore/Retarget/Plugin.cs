// Retarget module of Complicated Characters Core (moved from the Retarged System plugin 0.10.29 in CCC 0.3.0). It stays a
// plugin of its own inside CCC's DLL, under its old GUID and namespace, so its settings file (com.trappuss.retargetproto.cfg)
// and every mod that finds it by GUID or by RetargetProto.RetargetApi work as before. Its character files (bundles, place
// files, characters.txt, gear_adjust.txt) are read from CCC's Retarget folder if there is one, else from the old
// plugins/RetargedSystem folder. The standalone RetargedSystem.dll must not be installed beside it.
//
// Retarged System: loads each retarget character's bundle from its character folder and puts that character on every body that wears its clothes:
// the own player, bots and other players alike, in a raid and in the hideout. characters.txt beside the DLL says which clothes are whose.
// Other bodies (the menus) only through RetargetApi.Attach, and then by their clothes too. With retarget_test.cfg beside it the test walk runs. Settings other mods may show
// sit in the "Shared" section.
using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RetargetProto
{
    // the GUID and namespace stay as they were: Fem Reshape finds the API by them
    [BepInPlugin("com.trappuss.retargetproto", "TRAPPUSS-ComplicatedCharactersCoreRetarget", Version)]   // Forge rule: "Username-ModName"
    public class RetargetPlugin : BaseUnityPlugin
    {
        public const string Version = ComplicatedCharactersCore.CccPlugin.Version;   // 0.10.29 when it moved into CCC
        public static ComplicatedCharactersCore.CccLog Log;
        internal static RetargetPlugin Instance;
        public static string Dir;
        public static Camera PictureCam;
        public static readonly List<RetargetRig> Rigs = new List<RetargetRig>();
        // the first character loaded: the one the forced test puts on
        public static GameObject Prefab;
        // the test's shorter runs (retarget_test.cfg): quick takes the gear in use only, in a few poses; log only lets the gear settle and stops
        public static bool TestQuick, TestLogOnly, TestLook, TestBob;

        public static ConfigEntry<bool> SharedOn;
        public static ConfigEntry<int> SharedGearFit;
        public static ConfigEntry<bool> SharedLegIk;
        public static ConfigEntry<bool> SharedHairTuck;
        public static ConfigEntry<bool> SharedHairPack;
        public static ConfigEntry<bool> SharedHeadTuck;
        public static ConfigEntry<bool> SharedConform;
        public static ConfigEntry<bool> SharedConformBend;
        public static ConfigEntry<bool> SharedHeadFit;
        public static ConfigEntry<float> HandGrip;
        public static ConfigEntry<bool> HandFingers;
        public static ConfigEntry<bool> HandArms;
        public static ConfigEntry<bool> HandLog;
        public static ConfigEntry<float> HandSizeCfg;
        public static ConfigEntry<string> HandSizeBy;
        public static ConfigEntry<bool> SharedMirror;
        public static ConfigEntry<bool> SpineSide;
        public static ConfigEntry<bool> SharedLook;
        public static ConfigEntry<bool> SharedMenus;
        public static ConfigEntry<bool> GearGizmoOn;
        // the test's picture camera looks through the first-person view: her own arms, not her body
        public static bool PictureFp;
        // the hands test (hands=1) sets the grip for its own takes without writing the settings file, and logs the grip
        public static float? TestGrip;
        public static bool? TestFingers;
        public static float? TestHandSize;
        public static bool? TestHandByFingers;
        public static bool TestHands, TestGripLog;
        // test only: diag_test.txt beside the DLL, each rig logs its outfit parts and physics every 2 s
        public static bool DiagTest;
        public static float Grip => TestGrip ?? HandGrip.Value;
        public static bool Fingers => TestFingers ?? HandFingers.Value;
        public static float HandSize => TestHandSize ?? HandSizeCfg.Value;
        public static bool HandByFingers => TestHandByFingers ?? HandSizeBy.Value == "Finger length";

        // her left foot's heel and toe on the ground, in her frame: x, y up, z forward. The right is the mirror.
        // Bunny 2A's, from her source.json, unless the character's roles give its own ("heel x y z", "toe x y z")
        static readonly Vector3 BunnyHeel = new Vector3(-0.0572f, -0.0067f, -0.0884f), BunnyToe = new Vector3(-0.0893f, -0.0048f, 0.0254f);
        static Vector3 Mirror(Vector3 left, string side) => side == "L" ? left : new Vector3(-left.x, left.y, left.z);
        public static Vector3 Heel(GameObject prefab, string side) => Mirror(Find(prefab)?.Heel ?? BunnyHeel, side);
        public static Vector3 Toe(GameObject prefab, string side) => Mirror(Find(prefab)?.Toe ?? BunnyToe, side);

        // one retarget character: the clothes that put it on, its prefab, the skeleton it is drawn on and its gear placement per slot;
        // Roles: her own bone for each role the rig pairs (roles are the Bip001 names), for a skeleton named otherwise
        class Character
        {
            public string Clothes, Skeleton;
            public GameObject Prefab;
            public Dictionary<string, GearAdjust.Adjust> Place;
            public Dictionary<string, Dictionary<string, Vector3>> PlaceBones;
            public Dictionary<string, string> Roles;
            public Vector3? Heel, Toe;
            public List<FollowLine> Follows;
            public Dictionary<string, float> Tips;
            public GameObject Fp;
            // the first-person arms' own roles file, when the bundle has one; without it the arms take the body's
            public Character FpRoles;
        }

        // "follow <her bone> = <driver bone> <share>": a helper bone turns with its driver by the share (0 its parent's turn only, 1 the driver's)
        public struct FollowLine { public string Bone, Driver; public float Share; }

        public static List<FollowLine> FollowsOf(GameObject prefab, bool fp = false) => RolesFor(prefab, fp)?.Follows;
        // "tip <her bone> <metres>": her fingertip's length past its last joint, for laying the finger along the game's
        public static Dictionary<string, float> TipsOf(GameObject prefab, bool fp = false) => RolesFor(prefab, fp)?.Tips;
        // her own first-person arms: the prefab "<name>_fp" in the same bundle
        public static GameObject FpOf(GameObject prefab) => Find(prefab)?.Fp;

        static Character Find(GameObject prefab)
        {
            foreach (var c in _characters) if (c.Prefab == prefab) return c;
            return null;
        }

        public static Dictionary<string, string> RolesOf(GameObject prefab, bool fp = false) => RolesFor(prefab, fp)?.Roles;
        static Character RolesFor(GameObject prefab, bool fp)
        {
            var c = Find(prefab);
            return fp && c?.FpRoles != null ? c.FpRoles : c;
        }
        static readonly List<Character> _characters = new List<Character>();
        // players already looked at, by instance, with the top and bottom skins they wore then: a change of clothes is looked at again
        readonly Dictionary<int, long> _seen = new Dictionary<int, long>();
        // bodies with no player of their own (the menus) that RetargetApi.Attach asked for: they follow the clothes rule too, once a second
        internal static readonly List<PlayerBody> Watched = new List<PlayerBody>();
        static readonly Dictionary<int, long> _watchSeen = new Dictionary<int, long>();

        public static Dictionary<string, GearAdjust.Adjust> PlaceOf(GameObject prefab)
        {
            foreach (var c in _characters) if (c.Prefab == prefab) return c.Place;
            return null;
        }

        public static Dictionary<string, Dictionary<string, Vector3>> PlaceBonesOf(GameObject prefab)
        {
            foreach (var c in _characters) if (c.Prefab == prefab) return c.PlaceBones;
            return null;
        }
        // the test: its own player and its bots are put on whatever they wear, unless the cfg says clothes=1
        readonly HashSet<int> _done = new HashSet<int>();
        int _botsWanted;
        bool _testing, _testByClothes, _testStarted;
        // export=1: the own player's gear is written for the Blender add-on 15 s after it is dressed (on a body that is not retargeted)
        bool _testExport;
        float _exportAt = -1f;
        float _nextHideoutLook, _nextLook, _nextWatch;
        Player _hideoutMe;
        // each scene search walks every object (28-60 ms in the menus): previews and the hideout player are caught as the game makes
        // them (PreviewShown), and the scene is searched for previews only after a scene loads and then slowly
        static float _nextPreviewSearch;
        static float _previewSearchEvery = 10f;
        // tries at building a character that failed, by player or body, with the clothes tried: tried again a few times, then left
        static readonly Dictionary<int, KeyValuePair<long, int>> _failed = new Dictionary<int, KeyValuePair<long, int>>();

        /// <summary>CCC 0.3.0: the character files' folder: CCC's own Retarget folder if it exists, else the old plugin's folder
        /// (plugins/RetargedSystem, where the character bundles have always been installed), else CCC's Retarget folder.</summary>
        static string DataDir(string dllDir)
        {
            string own = Path.Combine(dllDir, "Retarget");
            if (Directory.Exists(own)) return own;
            string old = Path.Combine(BepInEx.Paths.PluginPath, "RetargedSystem");
            if (Directory.Exists(old)) return old;
            return own;
        }

        void Awake()
        {
            Log = new ComplicatedCharactersCore.CccLog(Logger);
            Instance = this;
            Dir = DataDir(Path.GetDirectoryName(Info.Location));
            Log.LogInfo($"data folder: {Dir}");
            SharedOn = Config.Bind("Shared", "Retarget on", true, "Characters wearing a retarget outfit are drawn with that outfit's own model, moved by the game's skeleton, with their gear fitted on. Off: the game's own body is shown.");
            SharedGearFit = Config.Bind("Shared", "Gear fit", 3, new ConfigDescription(
                "How worn gear follows her body. 0: the game's own bones. 1: her joints. 2: as 1, with vests and hip gear also scaled to her torso. 3: as 2, with vests 15 % less deep. The scaling waits while Gear reshape is off.",
                new AcceptableValueRange<int>(0, 3)));
            SharedLegIk = Config.Bind("Shared", "Feet on the ground", true, "Her feet are put at the height of the game's feet, so they stand on the ground instead of sinking in or floating.");
            SharedHairTuck = Config.Bind("Shared", "Hair under headwear", true, "Her hair is pulled in under a worn hat or helmet instead of showing through it.");
            SharedHairPack = Config.Bind("Shared", "Hair under packs", true, "Her hair is brought in between her back and a worn pack, and comes out below it, instead of running through it.");
            SharedHeadTuck = Config.Bind("Shared", "Head under headwear", true, "Parts of her own head that would show through a worn hat, helmet or hood, such as pointed ears or a head piece, are pulled in under it. Her face is left as it is.");
            SharedConform = Config.Bind("Shared", "Gear takes her shape", true, "Vests, rigs and packs are placed and scaled to her torso by her hip and shoulder joints, each as one piece, as the start for the finer fit.");
            SharedConformBend = Config.Bind("Shared", "Gear bends to her shape", false, "Vests and rigs are bent to lie as close to her as they do to the game's body, instead of moving as one piece. Leave off when Fem Reshape fits gear.");
            SharedHeadFit = Config.Bind("Shared", "Head gear by landmarks", true, "Hats, helmets, headsets, face covers and glasses are moved and scaled to sit on her head as they do on the game's, by the crown, brow, nose, chin, back and sides.");
            HandGrip = Config.Bind("Hands", "Grip by knuckles", 1f, new ConfigDescription(
                "0: her wrist goes where the game's wrist is. 1: her knuckle row goes where the game's knuckles are, so a hand smaller than the game's still holds the gun in its palm. Between: part way.",
                new AcceptableValueRange<float>(0f, 1f)));
            HandFingers = Config.Bind("Hands", "Fingers along the game fingers", false, "Each finger of hers, thumb too, is laid along the game's finger by her own segment lengths, so her fingers touch where the game's do.");
            HandArms = Config.Bind("Hands", "Own arms in first person", true, "A character with first-person arms of its own draws them in the player's first-person view in place of the game's hands.");
            HandLog = Config.Bind("Hands", "Grip log", false, "Once a second, for the own player: how far her knuckles and finger joints are from the game's.");
            HandSizeCfg = Config.Bind("Hands", "Hand size to the game hands", 1f, new ConfigDescription(
                "0: her hand at its own size. 1: her fingers as long as the game's, knuckle to fingertip, so they reach the trigger and grip where the game's do. Between: part way. How, under Hand size by.",
                new AcceptableValueRange<float>(0f, 1f)));
            HandSizeBy = Config.Bind("Hands", "Hand size by", "Finger length", new ConfigDescription(
                "Whole hand: her hand scaled, palm and fingers alike. Finger length: her four fingers' joints spaced out to the length, the palm, the fingers' thickness and the thumb kept.",
                new AcceptableValueList<string>("Whole hand", "Finger length")));
            SpineSide = Config.Bind("Shared", "Spine leans sideways as the game does", true, "Her spine leans sideways as the game's does, so her chest stays on the game's centre line and gear on it stays centred. Bending forward and back she keeps her own posture. Takes effect the next time she is put on.");
            SharedMirror = Config.Bind("Shared", "Physics and faces from the game", true, "Her hair, cloth and face move as the outfit's own model does with CCC's physics and face animation.");
            SharedLook = Config.Bind("Shared", "Materials as the conversion", true, "Her materials take the shine, reflection and thermal-vision values of the outfit's own model, and her skin gets the same lighting layer, so she looks as that model does.");
            SharedMenus = Config.Bind("Shared", "In the menus", true, "The character previews in the menus (main menu, character screen, the raid's side choice) show her too, as the raid does.");
            SharedLook.SettingChanged += (s, e) => { foreach (var r in Rigs) if (r != null) r.Look(SharedLook.Value); };
            SharedOn.SettingChanged +=(s, e) => { foreach (var r in Rigs) if (r != null) ApplyShared(r); };
            SharedGearFit.SettingChanged += (s, e) => { foreach (var r in Rigs) if (r != null) ApplyShared(r); };
            SharedLegIk.SettingChanged += (s, e) => { foreach (var r in Rigs) if (r != null) ApplyShared(r); };
            GearGizmoOn = Config.Bind("Shared", "Gear gizmo on previews", false, "Off by default. While this page is open, click a worn item on the character at left to take it: the arrows move it and the boxes scale it (the middle box scales it all ways). The change is saved for that item when you let go. Hold Shift to move finely; click off the gear or press Escape to let it go.");
            gameObject.AddComponent<GearGizmo>();
            GearAdjust.Load(Dir);
            DiagTest = File.Exists(Path.Combine(Dir, "diag_test.txt"));
            // test only: each change of "Retarget on" logs where each worn item sits across the body, a moment later
            if (File.Exists(Path.Combine(Dir, "centre_test.txt")))
                SharedOn.SettingChanged += (s, e) => StartCoroutine(LogCentres());

            string cfg = Path.Combine(Dir, "retarget_test.cfg");
            if (File.Exists(cfg))
            {
                _testing = true;
                foreach (var line in File.ReadAllLines(cfg))
                {
                    if (line.StartsWith("bots=")) _botsWanted = int.Parse(line.Substring(5));
                    if (line.Trim() == "quick=1") TestQuick = true;
                    if (line.Trim() == "logonly=1") TestLogOnly = true;
                    if (line.Trim() == "clothes=1") _testByClothes = true;
                    if (line.Trim() == "export=1") _testExport = true;
                    if (line.Trim() == "hands=1") TestHands = true;
                    if (line.Trim() == "look=1") TestLook = true;
                    if (line.Trim() == "bob=1") TestBob = true;
                }
            }
            LoadCharacters();
            SceneManager.sceneLoaded += (s, m) => { _nextPreviewSearch = 0f; _previewSearchEvery = 10f; };
            PreviewShown.Apply();
            Log.LogInfo($"Retarget (in CCC {Version}): {_characters.Count} character(s), test {_testing}{(_testByClothes ? " by clothes" : "")}, bots {_botsWanted}, API {RetargetApi.ApiVersion}");
        }

        // characters.txt: one "<clothes name start> = <bundle file>" a line, the prefab named as the bundle file without its extension.
        // Several lines may name one bundle (outfits on one skeleton); each bundle is loaded once.
        void LoadCharacters()
        {
            string list = Path.Combine(Dir, "characters.txt");
            if (!File.Exists(list)) { Log.LogInfo("no retarget characters installed (no Retarget/characters.txt)"); return; }
            var loaded = new Dictionary<string, Character>(StringComparer.OrdinalIgnoreCase);
            var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in File.ReadAllLines(list))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq < 1) { Log.LogWarning($"characters.txt: no '=' in \"{line}\""); continue; }
                string clothes = line.Substring(0, eq).Trim().ToLowerInvariant(), file = line.Substring(eq + 1).Trim();
                if (missing.Contains(file)) { Log.LogInfo($"character {clothes}: {file} MISSING"); continue; }
                if (!loaded.TryGetValue(file, out var from))
                {
                    var bundle = AssetBundle.LoadFromFile(Path.Combine(Dir, file));
                    string name = Path.GetFileNameWithoutExtension(file);
                    var prefab = bundle != null ? bundle.LoadAsset<GameObject>(name) : null;
                    Log.LogInfo($"character {clothes}: {file} {(prefab != null ? "loaded" : "MISSING")}");
                    // CCC 1.0.8: a bundle with no prefab of its name is let go and not loaded again for the next line naming it (Unity
                    // refused that load: the same bundle was still loaded)
                    if (prefab == null) { missing.Add(file); if (bundle != null) bundle.Unload(true); continue; }
                    from = new Character { Prefab = prefab, Skeleton = name, Fp = bundle.LoadAsset<GameObject>(name + "_fp") };
                    if (from.Fp != null) Log.LogInfo($"character {clothes}: first-person arms {from.Fp.name}");
                    ReadPlace(from, bundle, name);
                    ReadRoles(from, bundle, name);
                    if (from.Fp != null)
                    {
                        var fpRoles = new Character();
                        if (ReadRoles(fpRoles, bundle, name + "_fp", "retarget_roles_fp")) from.FpRoles = fpRoles;
                    }
                    loaded[file] = from;
                    if (Prefab == null) Prefab = prefab;
                }
                _characters.Add(new Character { Clothes = clothes, Prefab = from.Prefab, Skeleton = from.Skeleton, Place = from.Place, PlaceBones = from.PlaceBones,
                                                Roles = from.Roles, Heel = from.Heel, Toe = from.Toe, Follows = from.Follows, Tips = from.Tips, Fp = from.Fp, FpRoles = from.FpRoles });
            }
        }

        // her bone names, for a skeleton not named as Bunny 2A's (Bip001): "<name>.roles.txt" beside the bundle wins over the bundle's own
        // "retarget_roles" text. One "<role> = <her bone>" a line, the role a Bip001 name ("Bip001-L-UpperArm = l_arm_upper"), and
        // "heel x y z" / "toe x y z" for her left foot on the ground (metres, her frame: x, y up, z forward), "follow <bone> = <driver> <share>"
        // and "tip <bone> <metres>" (see FollowLine and TipsOf). Without either file, the names are hers.
        // The first-person arms read "<name>_fp.roles.txt" or the bundle's "retarget_roles_fp" the same way, and the body's without them.
        static bool ReadRoles(Character c, AssetBundle bundle, string name, string asset = "retarget_roles")
        {
            string[] lines = null;
            string from = null;
            string file = Path.Combine(Dir, name + ".roles.txt");
            if (File.Exists(file)) { lines = File.ReadAllLines(file); from = Path.GetFileName(file); }
            else if (bundle.LoadAsset<TextAsset>(asset) is TextAsset t) { lines = t.text.Split('\n'); from = "the bundle"; }
            if (lines == null) return false;
            var roles = new Dictionary<string, string>();
            var follows = new List<FollowLine>();
            var tips = new Dictionary<string, float>();
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var raw in lines)
            {
                var s = raw.Trim();
                if (s.Length == 0 || s.StartsWith("#")) continue;
                int eq = s.IndexOf('=');
                if (s.StartsWith("follow ") && eq > 7)
                {
                    var drv = s.Substring(eq + 1).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    float share = 1f;
                    if (drv.Length == 0 || (drv.Length > 1 && !float.TryParse(drv[1], System.Globalization.NumberStyles.Float, ci, out share)))
                    { Log.LogWarning($"{name} roles: \"{s}\" wants \"follow <bone> = <driver> <share>\", skipped"); continue; }
                    follows.Add(new FollowLine { Bone = s.Substring(7, eq - 7).Trim(), Driver = drv[0], Share = Mathf.Clamp01(share) });
                    continue;
                }
                if (eq > 0) { roles[s.Substring(0, eq).Trim()] = s.Substring(eq + 1).Trim(); continue; }
                var f = s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (f[0] == "tip")
                {
                    if (f.Length == 3 && float.TryParse(f[2], System.Globalization.NumberStyles.Float, ci, out float len) && len > 0f) tips[f[1]] = len;
                    else Log.LogWarning($"{name} roles: \"{s}\" wants \"tip <bone> <metres>\", skipped");
                    continue;
                }
                if ((f[0] == "heel" || f[0] == "toe") && f.Length == 4)
                {
                    try
                    {
                        var v = new Vector3(float.Parse(f[1], ci), float.Parse(f[2], ci), float.Parse(f[3], ci));
                        if (f[0] == "heel") c.Heel = v; else c.Toe = v;
                    }
                    catch (FormatException) { Log.LogWarning($"{name} roles: \"{s}\" not numbers, skipped"); }
                    continue;
                }
                Log.LogWarning($"{name} roles: \"{s}\" is neither \"<role> = <bone>\" nor heel/toe, skipped");
            }
            c.Roles = roles.Count > 0 ? roles : null;
            c.Follows = follows.Count > 0 ? follows : null;
            c.Tips = tips.Count > 0 ? tips : null;
            Log.LogInfo($"{name}: {roles.Count} bone roles from {from}{(c.Heel.HasValue ? ", own heel" : "")}{(c.Toe.HasValue ? ", own toe" : "")}, {follows.Count} followers, {tips.Count} fingertips");
            return true;
        }

        // the placement made in Blender: "<name>.place.txt" beside the bundle wins over the bundle's own "retarget_place" text.
        // "skeleton <name>" and one "<slot> <offset x y z> <scale x y z>" a line, as gear_adjust.txt (metres, x to her right, y up, z forward).
        // "bone <slot> <x y z> <bone name>": where that bone's copy for the slot's gear is held off her joint, so skinned gear keeps its
        // own shape on a body whose joints are spaced unlike the game's (same axes, before the slot's push).
        static void ReadPlace(Character c, AssetBundle bundle, string name)
        {
            string[] lines = null, from = null;
            string file = Path.Combine(Dir, name + ".place.txt");
            if (File.Exists(file)) { lines = File.ReadAllLines(file); from = new[] { Path.GetFileName(file) }; }
            else if (bundle.LoadAsset<TextAsset>("retarget_place") is TextAsset t) { lines = t.text.Split('\n'); from = new[] { "the bundle" }; }
            if (lines == null) { Log.LogInfo($"{name}: no placement, gear is fitted live"); return; }
            var place = new Dictionary<string, GearAdjust.Adjust>();
            var bones = new Dictionary<string, Dictionary<string, Vector3>>();
            int boneLines = 0;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var raw in lines)
            {
                var s = raw.Trim();
                if (s.Length == 0 || s.StartsWith("#")) continue;
                var f = s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (f[0] == "skeleton" && f.Length == 2) { c.Skeleton = f[1]; continue; }
                if (f[0] == "bone")
                {
                    if (f.Length < 6) { Log.LogWarning($"{name} placement: \"{s}\" wants a slot, 3 numbers and a bone, skipped"); continue; }
                    try
                    {
                        var at = new Vector3(float.Parse(f[2], ci), float.Parse(f[3], ci), float.Parse(f[4], ci));
                        if (!bones.TryGetValue(f[1], out var map)) bones[f[1]] = map = new Dictionary<string, Vector3>();
                        map[string.Join(" ", f, 5, f.Length - 5)] = at;
                        boneLines++;
                    }
                    catch (FormatException) { Log.LogWarning($"{name} placement: \"{s}\" not numbers, skipped"); }
                    continue;
                }
                if (f.Length != 7) { Log.LogWarning($"{name} placement: \"{s}\" wants a slot and 6 numbers, skipped"); continue; }
                try
                {
                    float N(int i) => float.Parse(f[i], ci);
                    place[f[0]] = new GearAdjust.Adjust { Offset = new Vector3(N(1), N(2), N(3)), Scale = new Vector3(N(4), N(5), N(6)) };
                }
                catch (FormatException) { Log.LogWarning($"{name} placement: \"{s}\" not numbers, skipped"); }
            }
            c.Place = place.Count > 0 ? place : null;
            c.PlaceBones = c.Place != null && bones.Count > 0 ? bones : null;
            Log.LogInfo($"{name}: skeleton {c.Skeleton}, placement from {from[0]}: {string.Join(", ", place.Keys)}; {boneLines} bone lines for {string.Join(", ", bones.Keys)}");
        }

        System.Collections.IEnumerator LogCentres()
        {
            foreach (float wait in new[] { 1.5f, 3.5f })
            {
                yield return new WaitForSecondsRealtime(wait);
                foreach (var r in Rigs)
                    if (r != null && r.Ready)
                        try { Log.LogInfo(FitMeasure.Centres(r)); } catch (Exception e) { Log.LogWarning("centre: " + e.Message); }
            }
        }

        public static void ApplyShared(RetargetRig rig)
        {
            if (rig == null || !rig.Ready) return;
            rig.LegIk = SharedLegIk.Value;
            rig.GearDefault = SharedGearFit.Value;
            rig.SetShown(SharedOn.Value);
            if (rig.Shown && rig.Gear.Mode != SharedGearFit.Value) rig.Gear.SetMode(SharedGearFit.Value);
        }

        /// <summary>CCC 1.0.9: the master switch. Off: every character is taken off now (the game's body and gear as the game
        /// draws them) and none is put on while off (Dressed answers none). On again: every body is looked at afresh.</summary>
        internal static void MasterSwitch(bool off)
        {
            foreach (var r in Rigs.ToArray())
                if (r != null)
                    try { DestroyImmediate(r.gameObject); }
                    catch (Exception e) { Log.LogWarning($"master switch: {r.Name} not taken off: {e.Message}"); }
            Rigs.RemoveAll(r => r == null);
            Instance?._seen.Clear();
            _watchSeen.Clear();
            _failed.Clear();
            if (off) return;
            _watchNow = true;
            _nextPreviewSearch = 0f;
            _previewSearchEvery = 10f;
            if (Instance != null) Instance._nextLook = 0f;
        }

        void Update()
        {
            if (Prefab == null || ComplicatedCharactersCore.CccApi.MasterOff) return;
            Rigs.RemoveAll(r => r == null);
            // watched bodies first: the menus have no player, and the rest of Update needs one
            if (Time.realtimeSinceStartup >= _nextWatch || _watchNow)
            {
                _watchNow = false;
                _nextWatch = Time.realtimeSinceStartup + 1f;
                Watched.RemoveAll(b => b == null);
                if (SharedMenus.Value) WatchPreviews(Singleton<GameWorld>.Instantiated && Singleton<GameWorld>.Instance.MainPlayer != null);
                foreach (var b in Watched.ToArray()) LookBody(b);
            }
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            var me = world != null ? world.MainPlayer : null;
            if (me == null) me = HideoutMe();
            if (me == null) return;
            if (_testing && !_testByClothes) { TestForced(world, me); return; }
            // CCC 1.0.14: Bots switched: every player and watched body is looked at again
            bool botsOn = ComplicatedCharactersCore.Detail.Bots == null || ComplicatedCharactersCore.Detail.Bots.Value;
            if (botsOn != _botsWas) { _botsWas = botsOn; _seen.Clear(); _watchSeen.Clear(); _nextLook = 0f; _watchNow = true; }

            // by clothes, once a second: whoever wears a character's clothes gets that character, and loses it when they come off
            if (Time.realtimeSinceStartup < _nextLook) return;
            _nextLook = Time.realtimeSinceStartup + 1f;
            Look(me);
            if (_testExport && me.HandsController != null)
            {
                if (_exportAt < 0f) _exportAt = Time.realtimeSinceStartup + 15f;
                else if (_exportAt > 0f && Time.realtimeSinceStartup >= _exportAt)
                {
                    _exportAt = 0f;
                    if (Rigs.Exists(r => r != null && r.Player == me)) Log.LogWarning("gear export: the own player is retargeted, its gear is not the game's placement; not written");
                    else try { GearExport.Write(me, Path.Combine(Dir, "out", "eft_gear_export.json")); } catch (Exception e) { Log.LogError("gear export failed: " + e); }
                }
            }
            if (world != null && world.AllAlivePlayersList != null) foreach (var p in world.AllAlivePlayersList) if (p != null && p != me) Look(p);
        }

        static bool _botsWas = true;

        void Look(Player p)
        {
            // dressed and holding something (empty hands in the hideout count)
            if (p.PlayerBody == null || p.HandsController == null || p.PlayerBody.BodySkins == null || p.PlayerBody.BodySkins.Count == 0) return;
            if (!p.PlayerBody.BodySkins.TryGetValue(EBodyModelPart.Body, out var top) || top == null) return;
            p.PlayerBody.BodySkins.TryGetValue(EBodyModelPart.Feet, out var bottom);
            p.PlayerBody.BodySkins.TryGetValue(EBodyModelPart.Head, out var head);
            int id = p.GetInstanceID();
            long skins = ((long)top.GetInstanceID() << 32) ^ (uint)(bottom != null ? bottom.GetInstanceID() : 0) ^ ((long)(head != null ? head.GetInstanceID() : 0) * 7919L);
            if (_seen.TryGetValue(id, out long was) && was == skins) return;
            _seen[id] = skins;
            var prefab = Dressed(top, bottom, out string who, out string what);
            // CCC 1.0.14: a bot is drawn as the game draws it while Bots is off
            bool botOff = !ComplicatedCharactersCore.Detail.BotAllowed(p);
            if (botOff) { prefab = null; what = null; }
            if (what != null)
            {
                Log.LogInfo($"{p.name}: {what}, the game's body is drawn");
                if (p == MainOrHideout()) Toast($"CCC retarget: {what}. Wear a matching top and bottoms to see the character.");
            }
            var rig = Rigs.Find(r => r != null && r.Player == p);
            // CCC 1.0.8: a rig put on this player's body as a watched body (no player found for it then) is taken off for the player's
            // own: before, the body got a second rig, two characters drawn on one another and the body left hidden after
            var bodyOnly = rig == null && p.PlayerBody != null ? Rigs.Find(r => r != null && r.Player == null && r.Body == p.PlayerBody) : null;
            if (bodyOnly != null) { Log.LogInfo($"{p.name}: {bodyOnly.Name} was put on its body with no player, taken off for the player's own"); DestroyImmediate(bodyOnly.gameObject); }
            if (rig != null && (rig.Source != prefab || !Equals(rig.HeadPlan, HeadPlan(head, prefab))))
            {
                Log.LogInfo($"{p.name}: {(botOff ? "Bots is off" : rig.Source != prefab ? "clothes changed" : "head changed")}, {rig.Name} taken off");
                // now, not at the frame's end: the old rig's put-back must not undo the new one's LOD and hidden parts
                DestroyImmediate(rig.gameObject);
                rig = null;
            }
            if (rig != null || prefab == null) return;
            rig = RetargetRig.Attach(p, prefab);
            if (rig == null) { if (TryAgain(id, skins)) _seen.Remove(id); return; }
            _failed.Remove(id);
            Log.LogInfo($"{p.name}: wears {who}'s clothes ({top.name})");
            Rigs.Add(rig);
            if (_testing && !_testStarted && p == MainOrHideout()) { _testStarted = true; gameObject.AddComponent<RetargetTest>().Begin(p, rig); }
            else ApplyShared(rig);
        }

        // the clothes rule: the top and the bottoms must both be a character's, on one skeleton, and then the top's character is drawn.
        // what: why not, when only one of them is a character's or they are on two skeletons; null otherwise
        static GameObject Dressed(Component top, Component bottom, out string who, out string what)
        {
            who = what = null;
            if (ComplicatedCharactersCore.CccApi.MasterOff) return null;   // CCC 1.0.9: standing aside, no body is a character's
            var up = top != null ? Wears(top) : null;
            var down = bottom != null ? Wears(bottom) : null;
            if (up != null && down != null && up.Skeleton == down.Skeleton) { who = up.Clothes; return up.Prefab; }
            if (up != null || down != null)
                what = up != null && down != null
                    ? $"the top is on {up.Skeleton}'s skeleton and the bottoms on {down.Skeleton}'s"
                    : $"only the {(up != null ? "top" : "bottoms")} ({(up ?? down).Skeleton}) is a retarget outfit";
            return null;
        }

        // a watched body (the menus): on while it wears a character's clothes, off when they come off or change to another's
        internal static void LookBody(PlayerBody body, bool always = false)
        {
            if (body == null || body.BodySkins == null || body.BodySkins.Count == 0) return;
            body.BodySkins.TryGetValue(EBodyModelPart.Body, out var top);
            body.BodySkins.TryGetValue(EBodyModelPart.Feet, out var bottom);
            body.BodySkins.TryGetValue(EBodyModelPart.Head, out var head);
            int id = body.GetInstanceID();
            long skins = ((long)(top != null ? top.GetInstanceID() : 0) << 32) ^ (uint)(bottom != null ? bottom.GetInstanceID() : 0) ^ ((long)(head != null ? head.GetInstanceID() : 0) * 7919L);
            if (!always && _watchSeen.TryGetValue(id, out long was) && was == skins) return;
            _watchSeen[id] = skins;
            var prefab = Dressed(top, bottom, out string who, out _);
            // CCC 1.0.14: a bot's body gets no character while Bots is off
            var player = prefab != null ? PlayerOf(body) : null;
            if (!ComplicatedCharactersCore.Detail.BotAllowed(player)) prefab = null;
            var rig = Rigs.Find(r => r != null && r.Body == body);
            if (rig != null && (rig.Source != prefab || !Equals(rig.HeadPlan, HeadPlan(head, prefab))))
            {
                Log.LogInfo($"{body.name}: {(rig.Source != prefab ? "clothes" : "head")} changed, {rig.Name} taken off");
                // now, not at the frame's end: a character put on next must not have its parts put back by this one
                DestroyImmediate(rig.gameObject);
                rig = null;
            }
            if (rig != null || prefab == null) return;
            rig = RetargetRig.Attach(body, player, prefab);
            if (rig == null) { if (TryAgain(id, skins)) _watchSeen.Remove(id); return; }
            _failed.Remove(id);
            Log.LogInfo($"{body.name}: wears {who}'s clothes, put on");
            Rigs.Add(rig);
            ApplyShared(rig);
        }

        static bool _watchNow;
        static readonly Dictionary<int, KeyValuePair<float, string>> _busy = new Dictionary<int, KeyValuePair<float, string>>();

        // CCC 0.4.8 (CccApi.Busy): what the retarget still has to do on a body, null when nothing. A menu body whose clothes or head
        // changed since the last look is looked at on the next frame (watched first, as a menu preview is). Logged when it is done.
        internal static string Busy(PlayerBody body)
        {
            string why = BusyNow(body);
            int id = body.GetInstanceID();
            float now = Time.realtimeSinceStartup;
            if (why != null) { _busy[id] = new KeyValuePair<float, string>(_busy.TryGetValue(id, out var b) ? b.Key : now, why); return why; }
            if (_busy.TryGetValue(id, out var was))
            {
                _busy.Remove(id);
                Log.LogInfo($"{body.name}: done for the loading cover after {now - was.Key:0.00} s (last: {was.Value})");
            }
            return null;
        }

        static string BusyNow(PlayerBody body)
        {
            if (Prefab == null || body == null || body.BodySkins == null || body.BodySkins.Count == 0) return null;
            var rig = Rigs.Find(r => r != null && r.Body == body);
            if (rig != null && rig.Player != null && !Watched.Contains(body)) return rig.Pending();   // a player's: its own look follows the clothes
            body.BodySkins.TryGetValue(EBodyModelPart.Body, out var top);
            body.BodySkins.TryGetValue(EBodyModelPart.Feet, out var bottom);
            body.BodySkins.TryGetValue(EBodyModelPart.Head, out var head);
            int id = body.GetInstanceID();
            long skins = ((long)(top != null ? top.GetInstanceID() : 0) << 32) ^ (uint)(bottom != null ? bottom.GetInstanceID() : 0) ^ ((long)(head != null ? head.GetInstanceID() : 0) * 7919L);
            if (!(_watchSeen.TryGetValue(id, out long was) && was == skins))
            {
                if (!Watched.Contains(body))
                {
                    if (rig == null && Dressed(top, bottom, out _, out _) == null) return null;   // no character's clothes, nothing to take off
                    if (!SharedMenus.Value || LetGo.Contains(id)) return rig != null ? rig.Pending() : null;
                    Watched.Add(body);
                    Log.LogInfo($"{body.name}: asked about by a loading cover, watched");
                }
                // a failed build is tried again a second later, as the look does, not on every frame
                if (!(_failed.TryGetValue(id, out var f) && f.Key == skins)) _watchNow = true;
                return "the retarget has not yet looked at the clothes and head worn now";
            }
            return rig != null ? rig.Pending() : null;
        }

        // a failed build (a body half loaded) is tried again on the next look, three times for the same clothes
        static bool TryAgain(int id, long skins)
        {
            int n = _failed.TryGetValue(id, out var f) && f.Key == skins ? f.Value + 1 : 1;
            _failed[id] = new KeyValuePair<long, int>(skins, n);
            if (n <= 3) Log.LogWarning($"not built, try {n} of 3" + (n < 3 ? ", tried again in a second" : ", left as the game draws it"));
            return n < 3;
        }

        // the player a body belongs to, from the game's own lists: the raid's players and the hideout's; a menu body has none
        static Player PlayerOf(PlayerBody body)
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            if (world != null && world.AllAlivePlayersList != null)
                foreach (var p in world.AllAlivePlayersList) if (p != null && p.PlayerBody == body) return p;
            if (world != null && world.MainPlayer != null && world.MainPlayer.PlayerBody == body) return world.MainPlayer;
            var me = Instance != null ? Instance._hideoutMe : null;
            return me != null && me.PlayerBody == body ? me : null;
        }

        // the game's own character previews: each one's body is watched as RetargetApi.Attach would, unless a page let it go (Detach).
        // The previews come from PreviewShown (the game showing one); the scene is searched only after a scene loads and then every
        // 10 s or more in the menus, never in a raid, or once a second as before when the game's Show could not be patched
        internal static readonly HashSet<int> LetGo = new HashSet<int>();
        static void WatchPreviews(bool inRaid)
        {
            float now = Time.realtimeSinceStartup;
            bool search = !PreviewShown.On || (!inRaid && now >= _nextPreviewSearch);
            if (search)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int missed = 0;
                foreach (var v in FindObjectsOfType<EFT.UI.PlayerModelView>()) if (v != null && !PreviewShown.Views.Contains(v)) { PreviewShown.Add(v); missed++; }
                float took = (float)clock.Elapsed.TotalSeconds;
                // CCC 1.0.8: with Show hooked, the search (35 ms on the character screen) is the hook's safety net: every 10 s after a
                // scene loads, then twice as far apart each time it finds nothing the hook missed, up to 2 minutes
                if (PreviewShown.On)
                {
                    if (missed > 0) { _previewSearchEvery = 10f; Log.LogInfo($"previews: the scene search found {missed} the Show hook missed"); }
                    else _previewSearchEvery = Mathf.Min(_previewSearchEvery * 2f, 120f);
                }
                _nextPreviewSearch = now + Mathf.Max(_previewSearchEvery, took * 200f);
            }
            PreviewShown.Views.RemoveAll(v => v == null);
            foreach (var v in PreviewShown.Views)
            {
                if (!v.isActiveAndEnabled) continue;
                PlayerBody b;
                try { b = v.PlayerBody; } catch (NullReferenceException) { continue; }
                if (b == null || Watched.Contains(b) || LetGo.Contains(b.GetInstanceID())) continue;
                Watched.Add(b);
                Log.LogInfo($"{b.name}: a menu preview ({v.name}), watched");
            }
        }

        internal static void Unwatch(PlayerBody body)
        {
            Watched.Remove(body);
            if (body != null) _watchSeen.Remove(body.GetInstanceID());
        }

        // CccApi: whether an item name (lower case, no extension) starts with a retarget character's clothes name
        internal static bool WearsCharacter(string stem)
        {
            foreach (var c in _characters)
                if (stem.StartsWith(c.Clothes)) return true;
            return false;
        }

        // what the worn head asks of the rig drawing `drawn`: null for her own head (or none), another retarget character's prefab
        // (its head is put on her skeleton), or the head itself, drawn as worn on her skeleton (any other head)
        internal static object HeadPlan(Component head, GameObject drawn)
        {
            if (head == null || drawn == null) return null;
            var c = Wears(head);
            if (c == null) return head;
            if (c.Prefab == drawn && (OtherFaceMesh(head, drawn, c.Clothes) || PortHead(c.Clothes))) return head;
            return c.Prefab == null || c.Prefab == drawn ? null : (object)c.Prefab;
        }

        // CCC 0.4.10: her own head as her port converted it (named with her clothes, which come from a server mod) is drawn as built,
        // as her port's gear is: the converter fits the head's neck to the port's EFT neck and covers, so her port's gaiter was made
        // around that neck. Her bundle's head keeps the rip's neck, 10 to 20 mm forward of it at the bottom, and under the
        // Hourglass gaiter her skin came out through the cloth in patches.
        static readonly HashSet<string> _portHeadSaid = new HashSet<string>();
        static bool PortHead(string clothes)
        {
            string mod = OwnGear.ModOfClothes(clothes);
            if (mod == null) return false;
            if (_portHeadSaid.Add(clothes)) Log.LogInfo($"{clothes}: her own head from {mod} is drawn as her port built it, on her skeleton as her own gear is");
            return true;
        }

        // CCC 0.4.9: her own head whose face in her bundle is another mesh than the head she wears (an RE export's face, far
        // fewer vertices than her EFT head's): the face mirror moves the bundle's face as hers moves, but its lids and cheeks
        // are not the worn face's and she stares. Such a head is drawn as worn, with its own mesh and face clips.
        static readonly Dictionary<(int, int), bool> _otherFace = new Dictionary<(int, int), bool>();
        static bool OtherFaceMesh(Component head, GameObject drawn, string clothes)
        {
            var key = (head.GetInstanceID(), drawn.GetInstanceID());
            if (_otherFace.TryGetValue(key, out bool other)) return other;
            int Face(IEnumerable<SkinnedMeshRenderer> rs, bool herHead)
            {
                int best = 0;
                foreach (var s in rs)
                {
                    if (s == null || s.sharedMesh == null || s.sharedMesh.blendShapeCount == 0) continue;
                    if (herHead)
                    {
                        bool isHead = false;
                        foreach (var m in s.sharedMaterials)
                            if (m != null && LookMatch.Plain(m.name).StartsWith(clothes + "_head", StringComparison.OrdinalIgnoreCase)) isHead = true;
                        if (!isHead) continue;
                    }
                    best = Math.Max(best, s.sharedMesh.vertexCount);
                }
                return best;
            }
            int worn = Face(head.GetComponentsInChildren<SkinnedMeshRenderer>(true), false);
            int hers = Face(drawn.GetComponentsInChildren<SkinnedMeshRenderer>(true), true);
            other = worn > 0 && hers > 0 && (worn > hers * 1.5f || hers > worn * 1.5f);
            _otherFace[key] = other;
            if (other) Log.LogInfo($"{clothes}: her bundle's face ({hers} vertices) is not the worn head's ({worn} vertices): the worn head is drawn as worn");
            return other;
        }

        // the worn head is the character's own (the one her bundle draws)
        internal static bool IsHers(Component head, GameObject drawn) => head != null && drawn != null && Wears(head)?.Prefab == drawn;

        /// <summary>The clothes name (material prefix) of the character a prefab draws, or null.</summary>
        internal static string ClothesOf(GameObject prefab)
        {
            foreach (var c in _characters) if (c.Prefab == prefab) return c.Clothes;
            return null;
        }

        // the character whose clothes name starts the skin's own name or one of its renderers' or meshes' names
        static Character Wears(Component part)
        {
            var names = new List<string> { part.name };
            foreach (var r in part.GetComponentsInChildren<Renderer>(true))
            {
                names.Add(r.name);
                if (r is SkinnedMeshRenderer s && s.sharedMesh != null) names.Add(s.sharedMesh.name);
                else if (r.GetComponent<MeshFilter>() is MeshFilter f && f.sharedMesh != null) names.Add(f.sharedMesh.name);
            }
            foreach (var c in _characters)
                foreach (var n in names)
                    if (n != null && n.ToLowerInvariant().StartsWith(c.Clothes)) return c;
            return null;
        }

        // the game's own warning toast; its class has no fixed name, so the method is found once by its name and arguments
        static System.Reflection.MethodInfo _toast;
        static bool _toastLooked;
        static void Toast(string text)
        {
            try
            {
                if (!_toastLooked)
                {
                    _toastLooked = true;
                    Type[] types;
                    try { types = typeof(Player).Assembly.GetTypes(); }
                    catch (System.Reflection.ReflectionTypeLoadException e) { types = e.Types; }
                    foreach (var t in types)
                    {
                        if (t == null) continue;
                        var m = t.GetMethod("DisplayWarningNotification", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                        if (m != null && m.GetParameters().Length >= 1 && m.GetParameters()[0].ParameterType == typeof(string)) { _toast = m; break; }
                    }
                    if (_toast == null) Log.LogWarning("no DisplayWarningNotification found: the toast is only logged");
                }
                if (_toast == null) return;
                var ps = _toast.GetParameters();
                var args = new object[ps.Length];
                args[0] = text;
                for (int i = 1; i < ps.Length; i++) args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : (ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null);
                _toast.Invoke(null, args);
            }
            catch (Exception e) { Log.LogWarning("toast failed: " + e.GetBaseException().Message); }
        }

        Player MainOrHideout()
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            return world != null && world.MainPlayer != null ? world.MainPlayer : _hideoutMe;
        }

        // the test as it ran before the clothes rule: its own player and the first bots holding a gun get the first character, whatever they wear
        void TestForced(GameWorld world, Player me)
        {
            if (!_done.Contains(me.GetInstanceID()))
            {
                if (me.PlayerBody == null || me.HandsController == null || me.PlayerBody.BodySkins == null || me.PlayerBody.BodySkins.Count == 0) return;
                _done.Add(me.GetInstanceID());
                var rig = RetargetRig.Attach(me, Prefab);
                if (rig != null) { Rigs.Add(rig); gameObject.AddComponent<RetargetTest>().Begin(me, rig); }
            }
            if (world == null) return;
            int bots = 0;
            foreach (var r in Rigs) if (r != null && r.Player != null && r.Player != me) bots++;
            if (bots >= _botsWanted || world.AllAlivePlayersList == null) return;
            foreach (var p in world.AllAlivePlayersList)
            {
                if (bots >= _botsWanted) break;
                if (p == null || p == me || _done.Contains(p.GetInstanceID()) || p.PlayerBody == null || !(p.HandsController is Player.FirearmController)) continue;
                _done.Add(p.GetInstanceID());
                var rig = RetargetRig.Attach(p, Prefab);
                if (rig != null) { Rigs.Add(rig); bots++; }
            }
        }

        // the hideout has no GameWorld main player: its own player is the one its owner sets up (HideoutPlayerOwner.Init), or, when
        // that could not be patched, found by its owner once a second
        Player HideoutMe()
        {
            if (_hideoutMe != null) return _hideoutMe;
            if (PreviewShown.Hideout != null) { _hideoutMe = PreviewShown.Hideout; Log.LogInfo($"hideout player set up: {_hideoutMe.name}"); return _hideoutMe; }
            if (PreviewShown.HideoutOn || Time.realtimeSinceStartup < _nextHideoutLook) return null;
            _nextHideoutLook = Time.realtimeSinceStartup + 1f;
            var owner = FindObjectOfType<HideoutPlayerOwner>();
            _hideoutMe = owner != null ? owner.HideoutPlayer : null;
            if (_hideoutMe != null) Log.LogInfo($"hideout player found: {_hideoutMe.name}");
            return _hideoutMe;
        }
    }

    // the game showing a character preview (PlayerModelView.Show): the view is kept, so its body is found without searching the scene
    static class PreviewShown
    {
        internal static readonly List<EFT.UI.PlayerModelView> Views = new List<EFT.UI.PlayerModelView>();
        internal static bool On;

        internal static void Add(EFT.UI.PlayerModelView v)
        {
            if (v != null && !Views.Contains(v)) Views.Add(v);
        }

        // the hideout's own player, as its owner sets it up
        internal static HideoutPlayer Hideout;
        internal static bool HideoutOn;

        static void Prefix(EFT.UI.PlayerModelView __instance)
        {
            try { Add(__instance); } catch { }
        }

        static void InitPostfix(HideoutPlayerOwner __instance)
        {
            try { Hideout = __instance.HideoutPlayer; } catch { }
        }

        internal static void Apply()
        {
            var h = new HarmonyLib.Harmony("com.trappuss.retargetproto.previews");
            const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            try
            {
                var pre = new HarmonyLib.HarmonyMethod(typeof(PreviewShown).GetMethod(nameof(Prefix), F));
                int n = 0;
                foreach (var m in HarmonyLib.AccessTools.GetDeclaredMethods(typeof(EFT.UI.PlayerModelView)))
                    if (m.Name == "Show" && !m.IsAbstract && !m.ContainsGenericParameters) { h.Patch(m, prefix: pre); n++; }
                On = n > 0;
                RetargetPlugin.Log.LogInfo($"previews: {n} Show method(s) patched" + (On ? "" : ", the scene is searched once a second instead"));
            }
            catch (Exception e)
            {
                On = false;
                RetargetPlugin.Log.LogWarning("previews: Show not patched, the scene is searched once a second instead: " + e.Message);
            }
            try
            {
                var init = HarmonyLib.AccessTools.DeclaredMethod(typeof(HideoutPlayerOwner), "Init");
                if (init != null) { h.Patch(init, postfix: new HarmonyLib.HarmonyMethod(typeof(PreviewShown).GetMethod(nameof(InitPostfix), F))); HideoutOn = true; }
                RetargetPlugin.Log.LogInfo(HideoutOn ? "hideout: its owner's Init patched" : "hideout: no Init found, its player is searched for once a second instead");
            }
            catch (Exception e)
            {
                HideoutOn = false;
                RetargetPlugin.Log.LogWarning("hideout: Init not patched, its player is searched for once a second instead: " + e.Message);
            }
        }
    }
}
