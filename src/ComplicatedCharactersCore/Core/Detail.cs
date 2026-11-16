// How much work each character gets, worked out five times a second for all of CCC's modules: full detail for your own
// character, menu characters and the nearest few on screen; reduced detail (fewer updates, no fine work such as the
// eyes) further out or past the full-detail count; none past the reduced distance or off screen. The "CCC - Performance"
// settings also hold the master switches for bots and for Fika players, on top of each system's own switches.
// CCC 1.0.14: the bots switch covers every system (faces, physics, the retarget, head tracking) and is off by default.
using System.Collections.Generic;
using BepInEx.Configuration;
using EFT;
using UnityEngine;

namespace ComplicatedCharactersCore
{
    internal enum Tier { Off = 0, Reduced = 1, Full = 2 }

    internal static class Detail
    {
        const string S = "CCC - Performance";
        internal static ConfigEntry<bool> Bots, Fika, OffScreen, BotsMoved;
        internal static ConfigEntry<float> FullDistance, ReducedDistance;
        internal static ConfigEntry<int> MaxFull, ReducedEvery;

        internal static void Bind(ConfigFile c)
        {
            Bots = c.Bind(S, "Bots", false, "Lets CCC work on AI bots at all: faces, physics, the retarget and head tracking, the host's bots in Fika too. Off by default, which saves the most frame time in raids with many bots. Off: bots look as the game draws them. Head tracking on bots also needs Bots on the TRACKING page.");
            Fika = c.Bind(S, "Fika players", true, "Lets head tracking work on the characters Fika shows for others: other people's players and the bots the host runs. Other players or Bots on the TRACKING page must be on too. Faces, physics and the retarget work on other people's players either way; on the host's bots they follow Bots.");
            OffScreen = c.Bind(S, "Skip characters off screen", true, "Head tracking skips characters outside the camera's view. Your own character and menu characters always count as shown.");
            FullDistance = c.Bind(S, "Full detail distance", 25f, new ConfigDescription("Within this many metres of the camera, head tracking gives characters every update, eyes included.", new AcceptableValueRange<float>(5f, 100f)));
            ReducedDistance = c.Bind(S, "Reduced detail distance", 60f, new ConfigDescription("Beyond this many metres from the camera, head tracking stops for a character. Between the two distances it updates less often and the eyes stay still.", new AcceptableValueRange<float>(10f, 300f)));
            MaxFull = c.Bind(S, "Most characters at full detail", 8, new ConfigDescription("Head tracking gives at most this many other characters, nearest first, full detail at once; the rest get reduced detail. Your own character and menu characters are not counted.", new AcceptableValueRange<int>(1, 64)));
            ReducedEvery = c.Bind(S, "Reduced detail update rate", 3, new ConfigDescription("At reduced detail, a character picks what to look at only every this many frames. Its head still moves smoothly.", new AcceptableValueRange<int>(2, 8)));
            BotsMoved = c.Bind("Debug", "Bots default off", false, "Set once a Bots switch still on from before CCC 1.0.14 (when on was the default) has been turned off. Set it to false to turn Bots off again at the next start.");
            MoveBotsDefault();
        }

        /// <summary>CCC 1.0.14: Bots' default went from on to off, and it now covers faces, physics and the retarget too. BepInEx
        /// writes every value into the cfg, so a Bots left at the old default reads as on: once, an on Bots is turned off.
        /// The cfg can't tell an on left at the old default from one set by hand, so both are turned off; it can be turned on again.</summary>
        static void MoveBotsDefault()
        {
            if (BotsMoved.Value) return;
            if (Bots.Value)
            {
                Bots.Value = false;
                CccPlugin.Log?.LogAlways("Bots was on, the old default: now off, the new default (CCC no longer works on bots unless it is turned on again)");
            }
            BotsMoved.Value = true;
        }

        /// <summary>CCC 1.0.14: may faces, physics and the retarget work on this player. False only for a bot while Bots is off.</summary>
        internal static bool BotAllowed(Player p) => p == null || Bots == null || Bots.Value || p.IsYourPlayer || !Bodies.IsBot(p);

        sealed class Rec { public Tier Tier; public float Dist; public bool Seen; public float Stamp, NextP; public Player P; }

        static readonly Dictionary<int, Rec> Recs = new Dictionary<int, Rec>();
        static readonly List<KeyValuePair<float, Rec>> _rank = new List<KeyValuePair<float, Rec>>();
        static float _next;
        internal static int CountFull, CountReduced, CountOff;

        /// <summary>The body's detail level. Bodies not yet ranked (new this fifth of a second) get full detail.</summary>
        internal static Tier Of(PlayerBody body) => body != null && Recs.TryGetValue(body.GetInstanceID(), out var r) ? r.Tier : Tier.Full;

        internal static float DistanceOf(PlayerBody body) => body != null && Recs.TryGetValue(body.GetInstanceID(), out var r) ? r.Dist : 0f;

        /// <summary>True on the frames a body at this level should work out its choices (spread across bodies).</summary>
        internal static bool Due(Tier t, int id)
        {
            if (t == Tier.Full) return true;
            if (t == Tier.Off) return false;
            int n = Mathf.Max(2, ReducedEvery.Value);
            return ((Time.frameCount + (id & 0x7fff)) % n) == 0;
        }

        /// <summary>The master switches: may CCC work on this player at all.</summary>
        internal static bool Allowed(Player p)
        {
            if (p == null || p.IsYourPlayer) return true;
            if (!Bots.Value && Bodies.IsBot(p)) return false;
            if (!Fika.Value && Bodies.IsFika(p)) return false;
            return true;
        }

        internal static void Tick()
        {
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + 0.2f;
            var cam = Camera.main;
            Vector3 cp = cam != null ? cam.transform.position : Vector3.zero;
            float full = FullDistance.Value, red = Mathf.Max(full, ReducedDistance.Value);
            _rank.Clear();
            CountFull = CountReduced = CountOff = 0;
            foreach (var b in Bodies.All)
            {
                if (b == null) continue;
                int id = b.GetInstanceID();
                if (!Recs.TryGetValue(id, out var r)) Recs[id] = r = new Rec();
                r.Stamp = now;
                // the player a body belongs to, looked up once (a body may be put under its player after it is set up)
                if ((object)r.P != null && r.P == null) r.P = null;
                if (r.P == null && now >= r.NextP) { r.NextP = now + 1f; try { r.P = b.GetComponentInParent<Player>(); } catch { } }
                var p = r.P;
                var at = b.transform.position + Vector3.up * 1.5f;
                r.Dist = cam != null ? Vector3.Distance(cp, at) : 0f;
                if (p == null || p.IsYourPlayer || cam == null) { r.Tier = Tier.Full; r.Seen = true; continue; }
                if (!Allowed(p) || r.Dist > red) { r.Tier = Tier.Off; continue; }
                r.Seen = !OffScreen.Value || InView(cam, at);
                if (!r.Seen) { r.Tier = Tier.Off; continue; }
                if (r.Dist > full) { r.Tier = Tier.Reduced; continue; }
                _rank.Add(new KeyValuePair<float, Rec>(r.Dist, r));
            }
            _rank.Sort((x, y) => x.Key.CompareTo(y.Key));
            for (int i = 0; i < _rank.Count; i++) _rank[i].Value.Tier = i < MaxFull.Value ? Tier.Full : Tier.Reduced;
            foreach (var kv in Recs)
            {
                if (kv.Value.Stamp != now) continue;
                if (kv.Value.Tier == Tier.Full) CountFull++; else if (kv.Value.Tier == Tier.Reduced) CountReduced++; else CountOff++;
            }
            if (Recs.Count > Bodies.All.Count + 32)
            {
                var gone = new List<int>();
                foreach (var kv in Recs) if (kv.Value.Stamp != now) gone.Add(kv.Key);
                foreach (var k in gone) Recs.Remove(k);
            }
        }

        // the chest-height point within the camera's view, with a margin so a character at the edge still counts
        static bool InView(Camera cam, Vector3 at)
        {
            var v = cam.WorldToViewportPoint(at);
            return v.z > -1f && v.x > -0.25f && v.x < 1.25f && v.y > -0.4f && v.y < 1.4f;
        }
    }
}
