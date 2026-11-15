// What there is to look at in the world, gathered four times a second for every tracked character: the living players
// and bots, and short-lived events (a gunshot, a grenade in the air, a voice starting). Each character's HeadLook scores
// these from where it stands.
using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace ComplicatedCharactersCore.HeadTracking
{
    internal enum EvKind { Shot, Grenade, Voice }

    internal sealed class Ev
    {
        public EvKind Kind;
        public Vector3 Pos;          // where it happened (a shot: the shooter's head at the time)
        public Transform Follow;     // a grenade: followed while it flies
        public Player Who;
        public float Time;
        public int Id;
        public Vector3 Where => Follow != null ? Follow.position : Pos;
    }

    internal static class Interest
    {
        public static readonly List<Player> Players = new List<Player>();
        public static readonly List<Ev> Events = new List<Ev>();
        public static GameWorld World;
        static float _next;
        static int _evId;
        static readonly Dictionary<Player, Player.FirearmController> Guns = new Dictionary<Player, Player.FirearmController>();
        static readonly Dictionary<Player, Action> ShotHandlers = new Dictionary<Player, Action>();
        static readonly HashSet<int> SeenGrenades = new HashSet<int>();
        static readonly HashSet<int> GrenadesNow = new HashSet<int>();   // CCC 1.0.8: the world's grenades at this look
        static readonly HashSet<Player> Talking = new HashSet<Player>();
        static readonly Dictionary<Player, Transform> Heads = new Dictionary<Player, Transform>();

        public static float Now => UnityEngine.Time.time;

        public static void Tick()
        {
            if (UnityEngine.Time.unscaledTime < _next) return;
            _next = UnityEngine.Time.unscaledTime + 0.25f;
            var gw = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            if (gw != World) { Clear(); World = gw; }
            Players.Clear();
            Events.RemoveAll(e => Now - e.Time > 4f || (e.Kind == EvKind.Grenade && e.Follow == null && Now - e.Time > 1f));
            if (gw == null) return;
            if (UnityEngine.Time.unscaledTime >= _nextPrune) Prune(gw);
            foreach (var p in gw.AllAlivePlayersList)
            {
                if (p == null || p.HealthController == null || !p.HealthController.IsAlive) continue;
                Players.Add(p);
                var fc = p.HandsController as Player.FirearmController;
                Guns.TryGetValue(p, out var had);
                if (fc != had)
                {
                    if (had != null && ShotHandlers.TryGetValue(p, out var old)) had.OnShot -= old;
                    if (fc != null)
                    {
                        var who = p;
                        Action h = () => OnShot(who);
                        ShotHandlers[p] = h;
                        fc.OnShot += h;
                    }
                    Guns[p] = fc;
                }
                bool talk = p.Speaker != null && p.Speaker.Speaking;
                if (talk && Talking.Add(p)) Events.Add(new Ev { Kind = EvKind.Voice, Who = p, Pos = HeadOf(p), Time = Now, Id = ++_evId });
                else if (!talk) Talking.Remove(p);
            }
            try
            {
                var g = gw.Grenades;
                GrenadesNow.Clear();
                for (int i = 0; i < g.Count; i++)
                {
                    var t = g.GetByIndex(i);
                    if (t == null) continue;
                    int id = t.GetInstanceID();
                    GrenadesNow.Add(id);
                    if (!SeenGrenades.Add(id)) continue;
                    Events.Add(new Ev { Kind = EvKind.Grenade, Follow = t.transform, Pos = t.transform.position, Time = Now, Id = ++_evId });
                }
                // CCC 1.0.8: a grenade the world no longer lists leaves the seen list too (it only emptied on a new world)
                if (SeenGrenades.Count > GrenadesNow.Count) SeenGrenades.IntersectWith(GrenadesNow);
            }
            catch (Exception) { }
        }

        static readonly Dictionary<Player, float> LastShot = new Dictionary<Player, float>();

        static void OnShot(Player who)
        {
            if (who == null) return;
            LastShot[who] = Now;
            // one event per shooter at a time: a burst refreshes it
            foreach (var e in Events)
                if (e.Kind == EvKind.Shot && e.Who == who) { e.Time = Now; e.Pos = HeadOf(who); return; }
            Events.Add(new Ev { Kind = EvKind.Shot, Who = who, Pos = HeadOf(who), Time = Now, Id = ++_evId });
        }

        public static float LastShotBy(Player p)
        {
            return p != null && LastShot.TryGetValue(p, out var t) ? t : -999f;
        }

        public static Vector3 HeadOf(Player p)
        {
            if (!Heads.TryGetValue(p, out var h) || h == null)
            {
                try { h = p.PlayerBones != null && p.PlayerBones.Head != null ? p.PlayerBones.Head.Original : null; } catch (Exception) { h = null; }
                if (h != null) Heads[p] = h;
            }
            return h != null ? h.position : ((Component)p).transform.position + Vector3.up * 1.6f;
        }

        /// <summary>The nearest loot item within range of a point (1 m per check is enough for a glance).</summary>
        public static bool NearestLoot(Vector3 at, float range, out Vector3 where, out int id)
        {
            where = default; id = 0;
            if (World == null) return false;
            float best = range * range;
            bool found = false;
            try
            {
                var items = World.LootItems;
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items.GetByIndex(i);
                    if (it == null) continue;
                    var p = it.transform.position;
                    float d = (p - at).sqrMagnitude;
                    if (d < best) { best = d; where = p; id = it.GetInstanceID(); found = true; }
                }
            }
            catch (Exception) { }
            return found;
        }

        static float _nextPrune;
        static readonly HashSet<Player> _alive = new HashSet<Player>();
        static readonly List<Player> _gone = new List<Player>();

        // dead or removed players' entries go, with their shot handlers, so a long raid does not pile them up
        static void Prune(GameWorld gw)
        {
            _nextPrune = UnityEngine.Time.unscaledTime + 5f;
            _alive.Clear();
            foreach (var p in gw.AllAlivePlayersList) if (p != null) _alive.Add(p);
            _gone.Clear();
            foreach (var p in Guns.Keys) if (p == null || !_alive.Contains(p)) _gone.Add(p);
            foreach (var p in LastShot.Keys) if ((p == null || !_alive.Contains(p)) && !_gone.Contains(p)) _gone.Add(p);
            foreach (var p in Heads.Keys) if ((p == null || !_alive.Contains(p)) && !_gone.Contains(p)) _gone.Add(p);
            foreach (var p in _gone)
            {
                if (Guns.TryGetValue(p, out var fc) && fc != null && ShotHandlers.TryGetValue(p, out var h)) { try { fc.OnShot -= h; } catch (Exception) { } }
                Guns.Remove(p); ShotHandlers.Remove(p); LastShot.Remove(p); Heads.Remove(p); Talking.Remove(p);
            }
        }

        /// <summary>CCC 1.0.8: head tracking switched off: every shot handler off its gun and the lists emptied; the next Tick
        /// after it is switched on again starts afresh.</summary>
        internal static void Off()
        {
            Clear();
            World = null;
        }

        static void Clear()
        {
            foreach (var kv in Guns)
                if (kv.Value != null && ShotHandlers.TryGetValue(kv.Key, out var h)) { try { kv.Value.OnShot -= h; } catch (Exception) { } }
            Guns.Clear(); ShotHandlers.Clear(); SeenGrenades.Clear(); Talking.Clear(); Heads.Clear(); LastShot.Clear(); Events.Clear(); Players.Clear();
        }
    }
}
