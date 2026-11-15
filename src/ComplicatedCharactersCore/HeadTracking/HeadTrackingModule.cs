// Head Tracking: a character looks around on its own. It drifts and glances when idle; looks at people, loot, gunshots,
// grenades, footsteps and voices when not busy, with a light turn of the upper body; follows the mouse in menus that show
// it; and its eyes lead the head.
// It turns the chest, neck and head bones after the game's own animation and head turn (order 30800), before COD Faces,
// Retarged System (31000) and Character Physics (32000), so faces play, a retarget copies the turned head and hair swings
// with it. The eyes are turned after COD Faces has played its clip (order 31100), on top of the clip's own eye movement.
using System.Collections.Generic;
using BepInEx.Configuration;
using EFT;
using UnityEngine;

namespace ComplicatedCharactersCore.HeadTracking
{
    internal static class HT
    {
        public static ConfigEntry<bool> On, Own, Menu, Others, Bots, Drift, People, Loot, Sounds, Mouse, Eyes;
        public static ConfigEntry<float> Strength, BodyTilt, MaxTurn, Speed, EyeSpeed, Distance, Calm, MouseDepth, MouseHold;
        public static ConfigEntry<bool> TestFile;   // CCC 1.0.9: "Log head tracking set-up" is now the one Debug logging setting
    }

    public sealed class HeadTrackingModule : CccModule
    {
        public override string Id => "headtracking";
        public override string Title => "Head Tracking";

        public override void Bind(ConfigFile c)
        {
            const string s = "Head Tracking";
            const string w = "Head Tracking - who";
            const string l = "Head Tracking - what they look at";
            HT.On = c.Bind(s, "Enabled", true, "Characters look around on their own: the head, neck and eyes turn towards people, sounds and loot nearby. Off: heads and eyes move only as the game and the face animation move them.");
            HT.Strength = c.Bind(s, "Strength", 1f, new ConfigDescription("How much of each look is shown, head and eyes alike. 1: the full turn. 0: none.", new AcceptableValueRange<float>(0f, 1f)));
            HT.MaxTurn = c.Bind(s, "Largest head turn", 70f, new ConfigDescription("How far, in degrees, the head and neck may turn left or right from the chest.", new AcceptableValueRange<float>(30f, 90f)));
            HT.BodyTilt = c.Bind(s, "Body turn", 0.35f, new ConfigDescription("How much the upper body turns with the head. 0: the head and neck turn alone.", new AcceptableValueRange<float>(0f, 1f)));
            HT.Speed = c.Bind(s, "Head speed", 1f, new ConfigDescription("How quickly the head follows its target. 1: natural. 2: twice as quick.", new AcceptableValueRange<float>(0.3f, 3f)));
            HT.Eyes = c.Bind(s, "Eyes lead the head", true, "The eyes turn to a new target first and the head follows. Only heads with face animation have eyes that turn.");
            HT.EyeSpeed = c.Bind(s, "Eye speed", 1f, new ConfigDescription("How quickly the eyes jump to a new target. 1: natural. 2: twice as quick.", new AcceptableValueRange<float>(0.3f, 3f)));
            HT.Distance = c.Bind(s, "Distance", 30f, new ConfigDescription("Beyond this many metres from the camera, other players and bots stop looking around.", new AcceptableValueRange<float>(5f, 200f)));

            HT.Own = c.Bind(w, "Your character", true, "Your own character looks around whenever a camera shows it from outside (third person, photo mode). In first person it is left alone. In the menus, Menu characters applies.");
            HT.Menu = c.Bind(w, "Menu characters", true, "Characters shown in the menus look around: the character screen, this page's character and the other previews.");
            HT.Others = c.Bind(w, "Other players", true, "Other people's characters in Fika look around. Fika players on the PERFORMANCE page must be on too.");
            HT.Bots = c.Bind(w, "Bots", false, "AI bots look around, the host's bots in Fika too. Off by default, so their heads show where the AI is looking. Bots on the PERFORMANCE page must be on too.");

            HT.Drift = c.Bind(l, "Look around when idle", true, "With nothing to look at, characters glance around and let their gaze drift slowly.");
            HT.People = c.Bind(l, "People nearby", true, "Characters look at players and bots within 10 m, more at those in front of them and those moving.");
            HT.Loot = c.Bind(l, "Loot nearby", true, "Characters look at items within 2.5 m while they stand still.");
            HT.Sounds = c.Bind(l, "Sounds", true, "Gunshots, grenades, voices and nearby footsteps make characters turn towards them.");
            HT.Mouse = c.Bind(l, "Mouse in menus", false, "Menu characters follow the mouse pointer with the head and eyes. Off by default.");
            HT.MouseDepth = c.Bind(l, "Mouse point distance", 2f, new ConfigDescription("How far in front of the face, in metres, the point the mouse aims at sits: about where a viewer would be. Less: bigger turns for the same mouse move.", new AcceptableValueRange<float>(0.5f, 5f)));
            HT.MouseHold = c.Bind(l, "Mouse hold", 4f, new ConfigDescription("How many seconds a menu character keeps following the mouse after it stops moving, before looking around again.", new AcceptableValueRange<float>(0.5f, 30f)));
            HT.Calm = c.Bind(l, "Calm after combat", 10f, new ConfigDescription("How many seconds after a character last fired or was hit before it looks around again. While aiming, reloading or sprinting it never looks around.", new AcceptableValueRange<float>(0f, 60f)));

            HT.TestFile = c.Bind("Debug", "Test file control", false, "Test aid: read BepInEx/CCC_test/ask.json and write answer.json (fake mouse, pictures, measurements). Leave off.");
        }

        MonoBehaviour _host;
        float _nextScan;
        bool _wasOn;   // CCC 1.0.8

        public override void Start(MonoBehaviour host)
        {
            _host = host;
            if (HT.TestFile.Value) TestControl.Start(host);
        }

        public override void Update()
        {
            if (HT.TestFile.Value) TestControl.Tick();
            if (!HT.On.Value || CccApi.MasterOff)   // CCC 1.0.9: the master switch as well
            {
                // CCC 1.0.8: switched off, the shot handlers come off every gun once (put on again when switched on)
                if (_wasOn) { _wasOn = false; Interest.Off(); }
                return;
            }
            _wasOn = true;
            Interest.Tick();
            if (Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + 1f;
            // new bodies from CCC's body list (no scene search); a bot gets nothing while bots are off
            if (Bodies.Version != _seenVersion || Time.unscaledTime >= _nextRecheck)
            {
                _seenVersion = Bodies.Version;
                _nextRecheck = Time.unscaledTime + 3f;
                foreach (var body in Bodies.All)
                {
                    if (body == null || _added.Contains(body.GetInstanceID())) continue;
                    var p = body.GetComponentInParent<Player>();
                    if (p != null && !Allowed(p)) continue;
                    _added.Add(body.GetInstanceID());
                    // CCC 1.0.8: a body that already has them (one not yet shown is missing from HeadLook.All, so it is not in
                    // the rebuilt list below) gets no second pair
                    if (body.GetComponent<HeadLook>() == null) body.gameObject.AddComponent<HeadLook>();
                    if (body.GetComponent<EyeLook>() == null) body.gameObject.AddComponent<EyeLook>();
                }
                if (_added.Count > Bodies.All.Count * 2 + 64) { _added.Clear(); foreach (var h in HeadLook.All) if (h != null && h.Body != null) _added.Add(h.Body.GetInstanceID()); }
            }
            // a switch turned off later: those characters' head tracking sleeps (its turn put back), and wakes when on again
            for (int i = HeadLook.All.Count - 1; i >= 0; i--)
            {
                var h = HeadLook.All[i];
                if (h == null) continue;
                bool on = (h.Player == null || Allowed(h.Player)) && (h.Body == null || !OffHere.Contains(h.Body.GetInstanceID()));
                if (h.enabled != on) h.enabled = on;
                var e = h.Eyes;
                if (e != null && e.enabled != on) e.enabled = on;
            }
        }

        /// <summary>Bodies the CCC tab switched off one by one (not saved: a body shown again looks around).</summary>
        internal static readonly HashSet<int> OffHere = new HashSet<int>();

        internal static bool LooksHere(PlayerBody body) => body != null && !OffHere.Contains(body.GetInstanceID());

        internal static void SetHere(PlayerBody body, bool on)
        {
            if (body == null) return;
            if (on) OffHere.Remove(body.GetInstanceID()); else OffHere.Add(body.GetInstanceID());
            var h = body.GetComponent<HeadLook>();
            if (h == null) return;
            bool live = on && (h.Player == null || Allowed(h.Player));
            h.enabled = live;
            if (h.Eyes != null) h.Eyes.enabled = live;
        }

        int _seenVersion = -1;
        float _nextRecheck;
        readonly HashSet<int> _added = new HashSet<int>();

        /// <summary>This system's own switches and CCC's master switches together.</summary>
        internal static bool Allowed(Player p)
        {
            if (p == null || p.IsYourPlayer) return true;
            if (!Detail.Allowed(p)) return false;
            return Bodies.IsBot(p) ? HT.Bots.Value : HT.Others.Value;
        }
    }
}
