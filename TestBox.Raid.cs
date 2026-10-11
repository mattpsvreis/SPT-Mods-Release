// Test Box: see TestBox.cs. One class in several files.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace TestBox
{
    public partial class TestBox
    {
        // the map's own player, the bots that were switched off, the clocks that are held
        private bool _raid, _candidateRaid; private Component _world, _game;
        private readonly List<GameObject> _frozen = new List<GameObject>();
        private bool _timeHeld; private DateTime _heldAt; private double _heldTotal;
        private object _clock; private float _clockFactor; private DateTime _clockAt;

        // A raid, once a second while the box is on: the bots and the clocks, as the entries of 'Raid' say.
        private void Raid(Component player)
        {
            if (_freezeAI.Value) FreezeBots(player); else ThawBots("the entry 'Freeze AI' is off");
            if (_freezeTime.Value) HoldTime(); else ReleaseTime("the entry 'Freeze time' is off");
        }

        // A bot is a player of GameWorld.AllAlivePlayersList whose IsAI is true. Its object is switched off (SetActive):
        // it is not moved, drawn, heard or hit, and its own scripts do not run. A bot that spawns later is caught within a second.
        private void FreezeBots(Component player)
        {
            if (_world == null) return;
            IEnumerable list = null;
            try { list = Get(_world, "AllAlivePlayersList") as IEnumerable; } catch (Exception) { }
            if (list == null) return;
            int n = 0;
            foreach (object o in list.Cast<object>().ToArray())
            {
                Component c = o as Component;
                if (c == null || c == player || !c.gameObject.activeSelf) continue;
                object ai = null;
                try { ai = Get(c, "IsAI"); } catch (Exception) { }
                if (!(ai is bool) || !(bool)ai) continue;
                c.gameObject.SetActive(false); _frozen.Add(c.gameObject); n++;
            }
            if (n > 0) Logger.LogInfo("TestBox: raid: " + n + " bot(s) switched off, " + _frozen.Count + " in all");
        }

        private void ThawBots(string why)
        {
            if (_frozen.Count == 0) return;
            int n = 0;
            foreach (GameObject g in _frozen) if (g != null) { g.SetActive(true); n++; }
            Logger.LogInfo("TestBox: raid: " + n + " of " + _frozen.Count + " bot(s) switched on again (" + why + ")");
            _frozen.Clear();
        }

        // The raid's timer counts from GameTimer._startDateTime to _escapeDateTime: both are moved on by the time that
        // has passed, once a second, so the time left stands still. The map's clock (GameWorld.GameDateTime) is set again
        // at the moment it shows with a time factor of 0, and gets its factor back afterwards. Fields and methods of the
        // game's objects by reflection; no method patched.
        private void HoldTime()
        {
            DateTime now = DateTime.UtcNow;
            if (!_timeHeld)
            {
                _timeHeld = true; _heldAt = now; _heldTotal = 0; _clock = null;
                try
                {
                    object clock = _world != null ? Get(_world, "GameDateTime") : null;
                    if (clock != null)
                    {
                        MethodInfo calc = Method(clock, "Calculate", 0), real = Method(clock, "RealDateTime", 0), reset = Method(clock, "Reset", typeof(DateTime), typeof(DateTime), typeof(float), typeof(bool));
                        object factor = Get(clock, "TimeFactor");
                        if (calc != null && real != null && reset != null && factor is float)
                        {
                            DateTime shows = (DateTime)calc.Invoke(clock, null);
                            reset.Invoke(clock, new object[] { real.Invoke(clock, null), shows, 0f, true });
                            _clock = clock; _clockFactor = (float)factor; _clockAt = shows;
                            Logger.LogInfo("TestBox: raid: the map's clock held at " + shows.ToString("HH:mm:ss") + " (its time factor was " + _clockFactor + "; it now shows " + ((DateTime)calc.Invoke(clock, null)).ToString("HH:mm:ss") + ")");
                        }
                        else Logger.LogInfo("TestBox: raid: the map's clock was NOT held (Calculate " + (calc != null) + ", RealDateTime " + (real != null) + ", Reset " + (reset != null) + ", TimeFactor " + (factor ?? "none") + ")");
                    }
                    else Logger.LogInfo("TestBox: raid: the map's clock was NOT held (no GameDateTime)");
                }
                catch (Exception e) { Logger.LogInfo("TestBox: raid: the map's clock was NOT held: " + (e.InnerException ?? e).Message); }
            }
            double dt = (now - _heldAt).TotalSeconds; _heldAt = now;
            if (dt <= 0 || _game == null) return;
            try
            {
                object timer = Get(_game, "GameTimer");
                if (timer == null) return;
                bool first = _heldTotal == 0; int moved = 0;
                foreach (string name in new[] { "_startDateTime", "_escapeDateTime" })
                {
                    FieldInfo f = Field(timer, name);
                    if (f == null || f.FieldType != typeof(DateTime?)) continue;
                    object v = f.GetValue(timer);
                    if (v is DateTime) { f.SetValue(timer, ((DateTime)v).AddSeconds(dt)); moved++; }
                }
                _heldTotal += dt;
                if (first) Logger.LogInfo("TestBox: raid: the raid's timer is held (" + moved + " of its 2 times are moved on every second; time passed in the raid: " + (Get(timer, "PastTime") ?? "not read") + ")");
            }
            catch (Exception e) { if (_heldTotal == 0) { _heldTotal = 1e-6; Logger.LogInfo("TestBox: raid: the raid's timer was NOT held: " + (e.InnerException ?? e).Message); } }
        }

        private void ReleaseTime(string why)
        {
            if (!_timeHeld) return;
            _timeHeld = false;
            string clock = "the map's clock was not held";
            if (_clock != null)
            {
                try
                {
                    MethodInfo real = Method(_clock, "RealDateTime", 0), reset = Method(_clock, "Reset", typeof(DateTime), typeof(DateTime), typeof(float), typeof(bool));
                    reset.Invoke(_clock, new object[] { real.Invoke(_clock, null), _clockAt, _clockFactor, true });
                    clock = "the map's clock runs again from " + _clockAt.ToString("HH:mm:ss") + " with its time factor " + _clockFactor;
                }
                catch (Exception e) { clock = "the map's clock was NOT set running again: " + (e.InnerException ?? e).Message; }
            }
            _clock = null;
            Logger.LogInfo("TestBox: raid: time released (" + why + "): the raid's timer was held for " + _heldTotal.ToString("0") + " s; " + clock);
        }
    }
}

