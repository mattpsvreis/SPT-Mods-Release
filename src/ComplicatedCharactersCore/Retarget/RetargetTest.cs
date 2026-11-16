// The test walk: every state in first and third person, with measurements each frame, pictures from a fixed camera, a frame cost comparison, then the raid ends.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Comfort.Common;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace RetargetProto
{
    public class RetargetTest : MonoBehaviour
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        Player _me;
        RetargetRig _rig;
        string _out;
        StreamWriter _tsv;
        Vector2 _move;
        bool _sprint, _crouch;
        float _poseSeen;
        object _ikL, _ikR;
        readonly Dictionary<string, Transform> _s = new Dictionary<string, Transform>();
        readonly Dictionary<string, Transform> _e = new Dictionary<string, Transform>();

        static readonly string[] Columns =
        {
            "hand_L_mm", "hand_R_mm", "raw_L_mm", "raw_R_mm", "hand_L_vs_ik_mm", "hand_R_vs_ik_mm", "eft_L_vs_ik_mm", "eft_R_vs_ik_mm",
            "index_tip_R_mm", "sole_L_mm", "sole_R_mm", "sole_min_mm", "eft_sole_min_mm", "lift_mm",
            "head_mm", "neck_mm", "spine3_mm", "pelvis_mm", "shoulder_L_mm", "shoulder_R_mm", "solve_ms", "frame_ms",
        };

        class Stat
        {
            public readonly double[] Sum = new double[Columns.Length];
            public readonly double[] Max = new double[Columns.Length];
            public readonly double[] Min = Enumerable.Repeat(double.MaxValue, Columns.Length).ToArray();
            public int N;
            public void Add(double[] v)
            {
                N++;
                for (int i = 0; i < v.Length; i++) { Sum[i] += v[i]; Max[i] = Math.Max(Max[i], v[i]); Min[i] = Math.Min(Min[i], v[i]); }
            }
        }

        public void Begin(Player me, RetargetRig rig)
        {
            _me = me;
            _rig = rig;
            _out = Path.Combine(RetargetPlugin.Dir, "out");
            Directory.CreateDirectory(_out);
            StartCoroutine(Run());
        }

        void Update() => Drive();
        void LateUpdate() => Drive();

        void Drive()
        {
            if (_me == null) return;
            // the driver's raid leaves the local player held by the obstacle check and the pose reset; try to get past both for the walk
            if (_move != Vector2.zero) { _me.MovementContext.ObstacleCollisionFacade?.Reset(); _me.Move(_move); }
            if (_crouch) _me.MovementContext.SetPoseLevel(0f, true);
            if (_sprint) _me.EnableSprint(true);
        }

        static object Member(object o, string name)
        {
            for (var t = o.GetType(); t != null; t = t.BaseType)
            {
                var f = t.GetField(name, All | BindingFlags.DeclaredOnly);
                if (f != null) return f.GetValue(o);
                var p = t.GetProperty(name, All | BindingFlags.DeclaredOnly);
                if (p != null) return p.GetValue(o, null);
            }
            return null;
        }

        IEnumerator Run()
        {
            if (_me is HideoutPlayer)
            {
                if (RetargetPlugin.TestHands)
                {
                    yield return new WaitForSecondsRealtime(2f);
                    yield return HandsRun();
                    RetargetPlugin.Log.LogInfo("TEST DONE");
                    File.WriteAllText(Path.Combine(_out, "done.txt"), "done");
                }
                else if (RetargetPlugin.TestLook)
                {
                    yield return new WaitForSecondsRealtime(2f);
                    yield return HideoutFace();
                    RetargetPlugin.Log.LogInfo("TEST DONE");
                    File.WriteAllText(Path.Combine(_out, "done.txt"), "done");
                }
                else yield return Hideout();
                yield break;
            }
            // the raid's countdown holds the player: wait until it is over
            float limit = Time.realtimeSinceStartup + 120f;
            while (Time.realtimeSinceStartup < limit)
            {
                var g = Singleton<AbstractGame>.Instance;
                string status = g != null ? "" + g.Status : "none";
                RetargetPlugin.Log.LogInfo($"waiting: game {status}, state {_me.CurrentManagedState?.GetType().Name} {_me.MovementContext?.CurrentState?.Name}, pos {_me.Transform.position}, pose {_me.PoseLevel}");
                if (status == "Started") break;
                yield return new WaitForSecondsRealtime(3f);
            }
            yield return new WaitForSecondsRealtime(3f);
            if (RetargetPlugin.TestLook)
            {
                _me.ActiveHealthController?.SetDamageCoeff(0f);
                yield return LookRun();
                // with bob=1 or hands=1 too, those follow in the same raid
                if (RetargetPlugin.TestBob) yield return BobRun();
                if (RetargetPlugin.TestHands) yield return HandsRun();
                _botsDone = true;
                Finish();
                yield break;
            }
            if (RetargetPlugin.TestBob)
            {
                _me.ActiveHealthController?.SetDamageCoeff(0f);
                yield return BobRun();
                // with hands=1 too, the hands test follows in the same raid
                if (RetargetPlugin.TestHands) yield return HandsRun();
                _botsDone = true;
                Finish();
                yield break;
            }
            if (RetargetPlugin.TestHands)
            {
                _me.ActiveHealthController?.SetDamageCoeff(0f);
                yield return HandsRun();
                _botsDone = true;
                Finish();
                yield break;
            }
            _move = new Vector2(0, 1);
            var pos0 = _me.Transform.position;
            yield return new WaitForSecondsRealtime(2f);
            RetargetPlugin.Log.LogInfo($"move check: {(_me.Transform.position - pos0).magnitude:0.00} m in 2 s, state {_me.MovementContext?.CurrentState?.Name}, input {_me.InputDirection}, MovementContext pos {_me.MovementContext?.TransformPosition}, enabled {_me.enabled}, CC {_me.CharacterController != null}, speed {_me.MovementContext?.CharacterMovementSpeed}, encumbered {_me.Physical?.Overweight}");
            RetargetPlugin.Log.LogInfo($"walk gate: CanWalk {_me.MovementContext.CanWalk}, obstacle CanMove {_me.MovementContext.ObstacleCollisionFacade?.CanMove()}, grounded {_me.MovementContext.IsGrounded}, time scale {Time.timeScale}");
            _move = Vector2.zero;
            _me.ChangePose(-1f);
            yield return new WaitForSecondsRealtime(1f);
            RetargetPlugin.Log.LogInfo($"pose check: {_me.PoseLevel}");
            bool forced = _me.MovementContext.SetPoseLevel(0f, true);
            yield return new WaitForSecondsRealtime(1f);
            RetargetPlugin.Log.LogInfo($"forced pose: returned {forced}, now {_me.PoseLevel}");
            _me.MovementContext.SetPoseLevel(1f, true);
            StartCoroutine(BotWatch());
            bool ok = true;
            try { Setup(); }
            catch (Exception e) { RetargetPlugin.Log.LogError("setup: " + e); ok = false; }
            if (ok && (RetargetPlugin.TestLogOnly || RetargetPlugin.TestQuick))
            {
                // the conform, head fit and tuck all land within the first 20 s; the full run's other 3 modes and poses take 4 more minutes
                _me.PointOfView = EPointOfView.ThirdPerson;
                yield return new WaitForSecondsRealtime(RetargetPlugin.TestLogOnly ? 20f : 8f);
                yield return GearCompare(_rig, "idle");
                if (RetargetPlugin.TestQuick)
                {
                    yield return Bots("early_");
                    yield return GearWalk("walk", false);
                    _crouch = true;
                    yield return new WaitForSecondsRealtime(1f);
                    yield return Measure("tp", "crouch_idle", Vector2.zero, false, 3f);
                    yield return GearCompare(_rig, "crouch");
                    _crouch = false;
                    _me.MovementContext.SetPoseLevel(1f, true);
                    yield return new WaitForSecondsRealtime(10f);
                    yield return Bots("late_");
                }
                _botsDone = true;
                WriteBots();
            }
            else if (ok)
            {
                yield return Pictures("start_fp");
                _me.PointOfView = EPointOfView.ThirdPerson;
                yield return new WaitForSecondsRealtime(1.5f);
                yield return GearCompare(_rig, "idle");
                yield return Bots("early_");
                yield return GearWalk("walk", false);
                yield return GearWalk("sprint", true);
                yield return GearSlots();
                yield return States("tp");
                _rig.LegIk = false;
                yield return Measure("tp", "walk_no_leg_ik", new Vector2(0, 1), false, 4f);
                _move = Vector2.zero;
                _rig.LegIk = true;
                yield return Cost("tp");
                _me.PointOfView = EPointOfView.FirstPerson;
                yield return new WaitForSecondsRealtime(1.5f);
                yield return States("fp");
                yield return Cost("fp");
                yield return Bots("late_");
                yield return new WaitForSecondsRealtime(60f);
                _botsDone = true;
                WriteBots();
            }
            Finish();
        }

        // the raid's end: the numbers closed, done.txt for the driver, the raid left
        void Finish()
        {
            _tsv?.Close();
            RetargetPlugin.Log.LogInfo("TEST DONE");
            File.WriteAllText(Path.Combine(_out, "done.txt"), "done");
            try
            {
                var game = Singleton<AbstractGame>.Instance;
                var stop = game.GetType().GetMethods(All).First(m => m.Name == "Stop" && m.GetParameters().Length == 4);
                stop.Invoke(game, new object[] { _me.ProfileId, ExitStatus.Left, null, 0f });
            }
            catch (Exception e) { RetargetPlugin.Log.LogError("stop: " + e); }
        }

        // the hideout: her on the hideout player, in the overview and in first person, taken off and put back through RetargetApi,
        // an item's own push and scale, then the range's gun. The driver quits the game by itself, so this keeps to about 40 s.
        IEnumerator Hideout()
        {
            var body = _me.PlayerBody;
            var sb = new StringBuilder();
            void Note(string s) { RetargetPlugin.Log.LogInfo("hideout: " + s); sb.AppendLine(s); File.WriteAllText(Path.Combine(_out, "hideout.txt"), sb.ToString()); }
            string State()
            {
                int on = 0, all = 0;
                foreach (var r in body.GetComponentsInChildren<Renderer>(true))
                {
                    if (!r.gameObject.activeInHierarchy) continue;
                    all++;
                    if (r.enabled && r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly) on++;
                }
                return $"retargeted {RetargetApi.IsRetargeted(body)}, generation {RetargetApi.Generation(body)}, her renderers {RetargetApi.BodyRenderers(body).Length}, "
                     + $"body renderers drawn {on} of {all}, worn {string.Join(" ", RetargetApi.WornGear(body))}, pov {_me.PointOfView}, hands {_me.HandsController?.GetType().Name}";
            }
            yield return new WaitForSecondsRealtime(2f);
            Note("start: " + State() + ", camera " + (Camera.main != null ? Camera.main.name : "none"));
            yield return Pictures("hideout_start");
            yield return new WaitForEndOfFrame();
            try { ScreenCapture.CaptureScreenshot(Path.Combine(_out, "hideout_start_screen.png")); } catch (Exception e) { Note("screen: " + e.Message); }

            float limit = Time.realtimeSinceStartup + 25f;
            while (!_me.FirstPersonPointOfView && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(0.5f);
            yield return new WaitForSecondsRealtime(1f);
            Note("first person " + _me.FirstPersonPointOfView + ": " + State());
            yield return Pictures("hideout_fp", true);

            Note("detach: " + RetargetApi.Detach(body));
            yield return new WaitForSecondsRealtime(1f);
            Note("after detach: " + State());
            _rig = null;
            yield return new WaitForEndOfFrame();
            try { ScreenCapture.CaptureScreenshot(Path.Combine(_out, "hideout_detached_screen.png")); } catch (Exception e) { Note("screen: " + e.Message); }
            yield return new WaitForSecondsRealtime(0.5f);

            Note("attach: " + RetargetApi.AttachForced(body));
            limit = Time.realtimeSinceStartup + 10f;
            while (!RetargetApi.IsRetargeted(body) && Time.realtimeSinceStartup < limit) yield return null;
            _rig = RetargetPlugin.Rigs.FirstOrDefault(r => r != null && r.Body == body);
            yield return new WaitForSecondsRealtime(1f);
            Note("after attach: " + State());
            if (_rig != null) yield return Pictures("hideout_reattached", true);

            // first person leaves worn gear as shadows only: third person (as a photo mode makes it) draws it, on her and on the game's fit
            _me.PointOfView = EPointOfView.ThirdPerson;
            // the switch dresses the body again, without its gear for a while
            limit = Time.realtimeSinceStartup + 20f;
            yield return new WaitForSecondsRealtime(1.5f);
            while (RetargetApi.WornGear(body).Length == 0 && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(0.5f);
            yield return new WaitForSecondsRealtime(2f);
            Note("third person: " + State());
            if (_rig != null) yield return Pictures("hideout_tp");

            // auto fit, item by item, then a rigid item's scale
            if (_rig != null)
            {
                var fitted = new List<string>();
                foreach (var slot in new[] { "ArmorVest", "TacticalVest", "Headwear", "Backpack" })
                {
                    string w = RetargetApi.WornGear(body).FirstOrDefault(x => x.StartsWith(slot + ":"));
                    if (w == null) { Note($"auto fit {slot}: not worn"); continue; }
                    string tpl = w.Substring(w.IndexOf(':') + 1);
                    var t0 = Time.realtimeSinceStartup;
                    bool ok = RetargetApi.AutoFit(body, tpl);
                    RetargetApi.GetAdjust(tpl, out var off, out var sc);
                    Note($"auto fit {slot} {tpl}: {ok} in {(Time.realtimeSinceStartup - t0) * 1000f:0} ms, takes scale {RetargetApi.TakesScale(body, tpl)}, offset {off:F3} scale {sc:F3}");
                    if (ok) fitted.Add(tpl);
                }
                yield return new WaitForSecondsRealtime(1.5f);
                Note("after auto fit: " + State());
                yield return Pictures("hideout_autofit");
                try { File.Copy(Path.Combine(RetargetPlugin.Dir, "gear_adjust.txt"), Path.Combine(_out, "gear_adjust_autofit.txt"), true); } catch (Exception e) { Note("adjust file: " + e.Message); }
                foreach (var tpl in fitted) RetargetApi.ClearAdjust(tpl);

                string hat = RetargetApi.WornGear(body).FirstOrDefault(x => x.StartsWith("Headwear:"));
                if (hat != null)
                {
                    string tpl = hat.Substring(hat.IndexOf(':') + 1);
                    RetargetApi.SetAdjust(tpl, Vector3.zero, Vector3.one * 1.4f);
                    yield return new WaitForSecondsRealtime(1.5f);
                    Note($"headwear {tpl} scaled 1.4: takes scale {RetargetApi.TakesScale(body, tpl)}");
                    yield return Pictures("hideout_hat_scale");
                    RetargetApi.ClearAdjust(tpl);
                    yield return new WaitForSecondsRealtime(1f);
                }
            }

            string pack = RetargetApi.WornGear(body).FirstOrDefault(w => w.StartsWith("Backpack:"));
            if (_rig != null && pack != null)
            {
                string tpl = pack.Substring(pack.IndexOf(':') + 1);
                int g = RetargetApi.Generation(body);
                RetargetApi.SetAdjust(tpl, new Vector3(0f, 0.05f, -0.08f), new Vector3(1.25f, 1.25f, 1.25f));
                yield return new WaitForSecondsRealtime(1f);
                Note($"adjust {tpl}: generation {g} -> {RetargetApi.Generation(body)}; " + State());
                yield return Pictures("hideout_adjust", true);
                RetargetApi.ClearAdjust(tpl);
                yield return new WaitForSecondsRealtime(1f);
                Note($"cleared: generation {RetargetApi.Generation(body)}");
            }
            else Note("no backpack worn: adjust skipped");
            _me.PointOfView = EPointOfView.FirstPerson;

            limit = Time.realtimeSinceStartup + 40f;
            while (!(_me.HandsController is Player.FirearmController) && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(0.5f);
            yield return new WaitForSecondsRealtime(2f);
            Note("range: " + State());
            if (_rig != null) yield return Pictures("hideout_gun", true);
            Note("TEST DONE");
            File.WriteAllText(Path.Combine(_out, "done.txt"), "done");
        }

        void Setup()
        {
            _me.ActiveHealthController?.SetDamageCoeff(0f);
            foreach (var n in new[] { "Bip001-Head", "Bip001-Neck", "Bip001-Spine3", "Bip001-Pelvis", "Bip001-L-UpperArm", "Bip001-R-UpperArm", "Bip001-R-Finger12" })
                _s[n] = _rig.SourceBone(n);
            var map = RetargetRig.EftBones(_me.PlayerBody);
            RetargetPlugin.Log.LogInfo("skeleton keys e.g. " + string.Join(", ", _me.PlayerBody.SkeletonRootJoint.Bones.Keys.Take(4)) + "; hands skeleton same tree: " + (_me.PlayerBody.SkeletonHands != null && _me.PlayerBody.SkeletonHands.transform.IsChildOf(_me.PlayerBody.SkeletonRootJoint.transform)));
            foreach (var n in new[] { "Head", "Neck", "Spine3", "Pelvis", "LUpperarm", "RUpperarm", "RDigit23" })
                _e[n] = map["Base Human" + n];

            try
            {
                var limbs = Member(_me, "_limbs") as Array;
                _ikL = Member(limbs.GetValue(0), "solver");
                _ikR = Member(limbs.GetValue(1), "solver");
                RetargetPlugin.Log.LogInfo($"limb IK: {_ikL?.GetType().Name}, weight {Member(_ikL, "IKPositionWeight")}");
            }
            catch (Exception e) { RetargetPlugin.Log.LogWarning("limb IK not read: " + e.Message); }

            _tsv = new StreamWriter(Path.Combine(_out, "states.tsv"));
            _tsv.WriteLine("pov\tstate\tframes\tmoved_m\tpose\t" + string.Join("\t", Columns.SelectMany(c => new[] { c + "_mean", c + "_max" })) + "\tsole_min_low");
            _tsv.Flush();

            // hit zones: what each collider hangs from
            var sb = new StringBuilder("collider\tparent\tunder_eft_skeleton\tunder_retarget\n");
            foreach (var c in _me.GetComponentsInChildren<BodyPartCollider>(true))
                sb.Append(c.name).Append('\t').Append(c.transform.parent != null ? c.transform.parent.name : "").Append('\t')
                  .Append(c.transform.IsChildOf(_e["Pelvis"]) || c.transform.parent.name.StartsWith("Base Human")).Append('\t')
                  .Append(c.transform.IsChildOf(_rig.ArmHandL.root) && c.transform.parent.name.StartsWith("Bip001")).Append('\n');
            File.WriteAllText(Path.Combine(_out, "colliders.tsv"), sb.ToString());
        }

        IEnumerator States(string pov)
        {
            var hands = (Func<Player.FirearmController>)(() => _me.HandsController as Player.FirearmController);
            yield return Measure(pov, "idle_hip", Vector2.zero, false, 4f);
            yield return Pictures(pov + "_idle_hip");
            yield return Measure(pov, "walk", new Vector2(0, 1), false, 4f, true);
            yield return Measure(pov, "sprint", new Vector2(0, 1), true, 4f, true);
            _crouch = true;
            yield return new WaitForSecondsRealtime(1f);
            yield return Measure(pov, "crouch_idle", Vector2.zero, false, 3f);
            yield return Pictures(pov + "_crouch_idle");
            if (pov == "tp") yield return GearCompare(_rig, "crouch");
            yield return Measure(pov, "crouch_walk", new Vector2(0, 1), false, 4f, true);
            _crouch = false;
            _me.MovementContext.SetPoseLevel(1f, true);
            yield return new WaitForSecondsRealtime(1f);
            try { hands()?.SetAim(true); } catch (Exception e) { RetargetPlugin.Log.LogWarning("aim: " + e.Message); }
            yield return new WaitForSecondsRealtime(1f);
            yield return Measure(pov, "aim", Vector2.zero, false, 3f);
            yield return Pictures(pov + "_aim");
            if (pov == "tp") yield return GearCompare(_rig, "aim");
            yield return Measure(pov, "aim_walk", new Vector2(0, 1), false, 3f, true);
            try { hands()?.SetAim(false); } catch { }
            yield return new WaitForSecondsRealtime(1f);
            try { Reload(); } catch (Exception e) { RetargetPlugin.Log.LogWarning("reload: " + e.InnerException?.Message ?? e.Message); }
            yield return new WaitForSecondsRealtime(0.6f);
            StartCoroutine(PicturesLater(pov + "_reload", 1.0f));
            yield return Measure(pov, "reload", Vector2.zero, false, 3.5f);
            yield return Measure(pov, "stand", Vector2.zero, false, 2f);
        }

        void Reload()
        {
            var hands = _me.HandsController;
            var tt = AccessTools.TypeByName("EFT.FirearmHandsInputTranslator");
            var tr = Activator.CreateInstance(tt, new object[] { _me, hands });
            var m = tt.GetMethods(All).First(x => x.Name == "TranslateCommand" && x.GetParameters().Length == 1);
            m.Invoke(tr, new object[] { Enum.Parse(m.GetParameters()[0].ParameterType, "ReloadWeapon") });
        }

        IEnumerator Measure(string pov, string state, Vector2 move, bool sprint, float seconds, bool picture = false)
        {
            _move = move;
            _sprint = sprint;
            var wait = new WaitForEndOfFrame();
            float settle = Time.realtimeSinceStartup + 0.8f;
            while (Time.realtimeSinceStartup < settle) yield return null;
            var st = new Stat();
            Vector3 from = _me.Transform.position;
            Vector3 last = from;
            float travelled = 0f;
            float end = Time.realtimeSinceStartup + seconds;
            float next = move != Vector2.zero ? Time.realtimeSinceStartup + 1f : float.MaxValue;
            Vector3 checkFrom = from;
            float shotAt = picture ? Time.realtimeSinceStartup + seconds * 0.5f : float.MaxValue;
            while (Time.realtimeSinceStartup < end)
            {
                yield return wait;
                _poseSeen = _me.PoseLevel;
                try { st.Add(Sample()); } catch (Exception e) { RetargetPlugin.Log.LogError(e.ToString()); }
                var p = _me.Transform.position;
                travelled += (p - last).magnitude;
                last = p;
                if (Time.realtimeSinceStartup > next)
                {
                    // into a wall: turn round
                    if ((p - checkFrom).magnitude < 0.3f) Turn();
                    checkFrom = p;
                    next = Time.realtimeSinceStartup + 1f;
                }
                if (Time.realtimeSinceStartup > shotAt)
                {
                    shotAt = float.MaxValue;
                    yield return Pictures(pov + "_" + state, true);
                }
            }
            _move = Vector2.zero;
            _sprint = false;
            if (sprint) _me.EnableSprint(false);
            Write(pov, state, st, travelled);
        }

        void Turn()
        {
            try
            {
                var r = (Vector2)Member(_me, "Rotation");
                var prop = typeof(Player).GetProperty("Rotation", All);
                prop.SetValue(_me, new Vector2(r.x + 140f, r.y), null);
            }
            catch (Exception e) { RetargetPlugin.Log.LogWarning("turn: " + e.Message); }
        }

        double[] Sample()
        {
            double Mm(Vector3 a, Vector3 b) => (a - b).magnitude * 1000.0;
            Vector3 ikL = _ikL != null ? (Vector3)Member(_ikL, "IKPosition") : Vector3.zero;
            Vector3 ikR = _ikR != null ? (Vector3)Member(_ikR, "IKPosition") : Vector3.zero;
            float g = _me.Transform.position.y;
            return new[]
            {
                Mm(_rig.ArmHandL.position, _rig.EPalmL.position), Mm(_rig.ArmHandR.position, _rig.EPalmR.position),
                _rig.HandRawL * 1000.0, _rig.HandRawR * 1000.0,
                Mm(_rig.ArmHandL.position, ikL), Mm(_rig.ArmHandR.position, ikR), Mm(_rig.EPalmL.position, ikL), Mm(_rig.EPalmR.position, ikR),
                Mm(_s["Bip001-R-Finger12"].position, _e["RDigit23"].position),
                _rig.SoleOf(true) * 1000.0, _rig.SoleOf(false) * 1000.0, Math.Min(_rig.SoleOf(true), _rig.SoleOf(false)) * 1000.0,
                Math.Min(_rig.EftSoleOf(true), _rig.EftSoleOf(false)) * 1000.0, _rig.Lift * 1000.0,
                Mm(_s["Bip001-Head"].position, _e["Head"].position), Mm(_s["Bip001-Neck"].position, _e["Neck"].position),
                Mm(_s["Bip001-Spine3"].position, _e["Spine3"].position), Mm(_s["Bip001-Pelvis"].position, _e["Pelvis"].position),
                Mm(_s["Bip001-L-UpperArm"].position, _e["LUpperarm"].position), Mm(_s["Bip001-R-UpperArm"].position, _e["RUpperarm"].position),
                _rig.SolveMs, Time.unscaledDeltaTime * 1000.0,
            };
        }

        void Write(string pov, string state, Stat s, float moved)
        {
            if (_tsv == null || s.N == 0) return;
            var sb = new StringBuilder($"{pov}\t{state}\t{s.N}\t{moved:0.00}\t{Member(Member(_me, "MovementContext"), "PoseLevel"):0.00}");
            for (int i = 0; i < Columns.Length; i++) sb.Append($"\t{s.Sum[i] / s.N:0.00}\t{s.Max[i]:0.00}");
            sb.Append($"\t{s.Min[Array.IndexOf(Columns, "sole_min_mm")]:0.00}");
            _tsv.WriteLine(sb.ToString());
            _tsv.Flush();
            RetargetPlugin.Log.LogInfo(sb.ToString());
        }

        // overlay on and off in turn, same place, no movement
        IEnumerator Cost(string pov)
        {
            var on = new List<float>();
            var off = new List<float>();
            for (int round = 0; round < 3; round++)
            {
                foreach (bool show in new[] { false, true })
                {
                    foreach (var r in RetargetPlugin.Rigs) if (r != null) r.SetShown(show);
                    float settle = Time.realtimeSinceStartup + 1f;
                    while (Time.realtimeSinceStartup < settle) yield return null;
                    float end = Time.realtimeSinceStartup + 6f;
                    while (Time.realtimeSinceStartup < end) { (show ? on : off).Add(Time.unscaledDeltaTime * 1000f); yield return null; }
                }
            }
            string line = $"cost {pov}: rigs {RetargetPlugin.Rigs.Count}, frame ms overlay off mean {off.Average():0.00} median {Median(off):0.00} ({off.Count} frames), on mean {on.Average():0.00} median {Median(on):0.00} ({on.Count} frames), last solve {_rig.SolveMs:0.000} ms, last gear {_rig.GearMs:0.000} ms, gear spikes so far " +
                string.Join(", ", RetargetPlugin.Rigs.Where(r => r != null).Select(r => $"{r.Name} {r.Spikes} (worst {r.SpikeMax:0.0} ms)"));
            RetargetPlugin.Log.LogInfo(line);
            File.AppendAllText(Path.Combine(_out, "cost.txt"), line + "\n");
        }

        static float Median(List<float> l) { var s = l.OrderBy(x => x).ToList(); return s[s.Count / 2]; }

        // the gear comparison while the walk animation runs
        IEnumerator GearWalk(string tag, bool sprint)
        {
            _move = new Vector2(0, 1);
            _sprint = sprint;
            yield return new WaitForSecondsRealtime(1.5f);
            yield return GearCompare(_rig, tag);
            _move = Vector2.zero;
            _sprint = false;
            if (sprint) _me.EnableSprint(false);
            yield return new WaitForSecondsRealtime(1f);
        }

        // the rifle in hands leaves the pistol in its holster; the pistol in hands puts the rifle on her back; then a backpack comes off mid-raid
        IEnumerator GearSlots()
        {
            var eq = _me.Profile.Inventory.Equipment;
            var pistol = eq.GetSlot(EFT.InventoryLogic.EquipmentSlot.Holster).ContainedItem;
            var rifle = eq.GetSlot(EFT.InventoryLogic.EquipmentSlot.FirstPrimaryWeapon).ContainedItem;
            RetargetPlugin.Log.LogInfo($"slots: rifle {rifle?.Template._id}, pistol {pistol?.Template._id}, in hands {_me.HandsController?.Item?.Template._id}");
            if (rifle == null || pistol == null) yield break;
            SlotDump("holster");
            var shown = ShowSlotWeapons();
            yield return GearCompare(_rig, "holster");
            shown.ForEach(r => { if (r != null) r.enabled = false; });
            yield return Hands(pistol);
            // the rifle reaches the back slot some time after the pistol is in hands
            float until = Time.realtimeSinceStartup + 8f;
            while (Time.realtimeSinceStartup < until && SlotModel(EFT.InventoryLogic.EquipmentSlot.FirstPrimaryWeapon) == null) yield return null;
            yield return new WaitForSecondsRealtime(0.5f);
            SlotDump("back");
            shown = ShowSlotWeapons();
            yield return GearCompare(_rig, "back");
            shown.ForEach(r => { if (r != null) r.enabled = false; });
            yield return Hands(rifle);
            var pack = eq.GetSlot(EFT.InventoryLogic.EquipmentSlot.Backpack).ContainedItem;
            if (pack == null) yield break;
            string dropped = "";
            try { _me.InventoryController.ThrowItem(pack, false, null); } catch (Exception e) { dropped = e.Message; }
            yield return new WaitForSecondsRealtime(2f);
            var left = eq.GetSlot(EFT.InventoryLogic.EquipmentSlot.Backpack).ContainedItem;
            RetargetPlugin.Log.LogInfo($"backpack dropped mid-raid: slot now {(left != null ? left.Template._id.ToString() : "empty")} {dropped}");
            yield return GearCompare(_rig, "nopack");
        }

        GameObject SlotModel(EFT.InventoryLogic.EquipmentSlot slot)
        {
            foreach (var view in _me.PlayerBody.SlotViews.GetValuesEnumerator())
                if (view.EquipmentSlot == slot && view.Model != null) return view.Model;
            return null;
        }

        // the game draws no slot weapon of its own player; for the pictures only, their renderers are switched on, and off again after
        List<Renderer> ShowSlotWeapons()
        {
            var on = new List<Renderer>();
            foreach (var slot in new[] { EFT.InventoryLogic.EquipmentSlot.Holster, EFT.InventoryLogic.EquipmentSlot.FirstPrimaryWeapon, EFT.InventoryLogic.EquipmentSlot.SecondPrimaryWeapon })
            {
                var model = SlotModel(slot);
                if (model == null) continue;
                int was = on.Count, inactive = 0;
                foreach (var r in model.GetComponentsInChildren<Renderer>(true))
                {
                    if (!r.gameObject.activeInHierarchy) { inactive++; continue; }
                    if (!r.enabled) { r.enabled = true; on.Add(r); }
                }
                RetargetPlugin.Log.LogInfo($"slot weapon {slot}: {on.Count - was} renderers switched on for the pictures, {inactive} on inactive objects");
            }
            return on;
        }

        // where the game keeps each slot's model, and what is drawn near the player outside its hierarchy
        void SlotDump(string tag)
        {
            try
            {
                foreach (var view in _me.PlayerBody.SlotViews.GetValuesEnumerator())
                {
                    var m = view.Model != null ? view.Model.transform : null;
                    int drawn = 0;
                    if (m != null) foreach (var r in m.GetComponentsInChildren<Renderer>(false)) if (r.enabled && !r.forceRenderingOff) drawn++;
                    RetargetPlugin.Log.LogInfo($"slot {tag} {view.EquipmentSlot}: model {(m != null ? m.name : "none")}, " +
                        (m != null ? $"{(m.position - _me.Transform.position).magnitude:0.00} m away, parent {(m.parent != null ? m.parent.name : "none")}, active {m.gameObject.activeInHierarchy}, {drawn} drawn, " : "") +
                        $"dresses {view.Dresses?.Length ?? 0}, bone {(view._bone != null ? view._bone.name : "none")}");
                }
                var near = new Dictionary<string, int>();
                foreach (var r in FindObjectsOfType<Renderer>())
                {
                    if (!r.enabled || (r.transform.position - _me.Transform.position).sqrMagnitude > 4f || r.transform.IsChildOf(_me.PlayerBody.transform.root)) continue;
                    var root = r.transform;
                    while (root.parent != null) root = root.parent;
                    string key = root.name + " / " + r.transform.parent?.name;
                    near[key] = near.TryGetValue(key, out var n) ? n + 1 : 1;
                }
                foreach (var kv in near) RetargetPlugin.Log.LogInfo($"slot {tag} near, outside the player: {kv.Key} x{kv.Value}");
            }
            catch (Exception e) { RetargetPlugin.Log.LogError("slot dump: " + e); }
        }

        IEnumerator Hands(EFT.InventoryLogic.Item item)
        {
            string failed = "";
            try { _me.TryProceed(item, r => { if (r.Failed) RetargetPlugin.Log.LogWarning("hands: " + r.Error); }, true); } catch (Exception e) { failed = e.Message; }
            float until = Time.realtimeSinceStartup + 8f;
            while (Time.realtimeSinceStartup < until && _me.HandsController?.Item != item) yield return null;
            yield return new WaitForSecondsRealtime(1.5f);
            RetargetPlugin.Log.LogInfo($"hands now {_me.HandsController?.Item?.Template._id}, wanted {item.Template._id} {failed}");
        }

        IEnumerator Bots(string prefix)
        {
            int i = 0;
            foreach (var r in RetargetPlugin.Rigs.ToArray())
            {
                if (r == null || r == _rig || r.Player == null || !r.Player.HealthController.IsAlive) continue;
                yield return new WaitForEndOfFrame();
                string tag = prefix + "bot" + (++i);
                var eq = "";
                try { eq = string.Join(", ", r.Player.Profile.Inventory.Equipment.Slots.Where(s => s.ContainedItem != null).Select(s => s.Name + "=" + s.ContainedItem.Template.ShortNameLocalizationKey)); } catch { }
                File.AppendAllText(Path.Combine(_out, "bots.txt"), $"{tag}: {r.Player.name} {eq}\n");
                ShotSet(r, tag);
                yield return GearCompare(r, tag);
            }
        }

        // the same frame's pose under each gear mode: pictures and the distance from gear to her skin
        IEnumerator GearCompare(RetargetRig rig, string tag)
        {
            if (rig == null || rig.Player == null) yield break;
            int was = rig.Gear.Mode;
            var hit = new Dictionary<Collider, Vector3>();
            // the shorter runs take the mode in use only: each switch also builds the conform and tuck again
            foreach (int mode in RetargetPlugin.TestQuick || RetargetPlugin.TestLogOnly ? new[] { 3 } : new[] { 0, 1, 2, 3 })
            {
                rig.Gear.SetMode(mode);
                yield return null;
                yield return new WaitForEndOfFrame();
                try
                {
                    // gear's colliders against the bone they hang from: no mode may move them
                    float worst = 0f;
                    foreach (var c in rig.Gear.WornColliders())
                    {
                        var b = c.transform;
                        while (b != null && !b.name.StartsWith("Base Human")) b = b.parent;
                        if (b == null) continue;
                        var at = b.InverseTransformPoint(c.transform.position);
                        if (mode == 0) hit[c] = at;
                        else if (hit.TryGetValue(c, out var was0)) worst = Mathf.Max(worst, (at - was0).magnitude);
                    }
                    RetargetPlugin.Log.LogInfo($"colliders {tag} mode {mode}: {hit.Count} checked, worst move from mode 0 {worst * 1000f:0.00} mm");
                    ShotSet(rig, $"gear_{tag}_m{mode}", false, false);
                    FitMeasure.Write(rig, Path.Combine(_out, "gear_fit.tsv"), tag);
                }
                catch (Exception e) { RetargetPlugin.Log.LogError("gear compare: " + e); }
            }
            rig.Gear.SetMode(was);
        }

        // what the bots do by themselves: each frame in the bin of what they are doing, a picture the first time
        static readonly string[] BotColumns = { "hand_L_mm", "hand_R_mm", "raw_L_mm", "raw_R_mm", "hand_R_vs_ik_mm", "eft_R_vs_ik_mm", "sole_min_mm", "eft_sole_min_mm", "head_mm", "solve_ms" };
        readonly Dictionary<string, double[]> _botSum = new Dictionary<string, double[]>();
        readonly Dictionary<string, double[]> _botMax = new Dictionary<string, double[]>();
        readonly Dictionary<string, double> _botLow = new Dictionary<string, double>();
        readonly Dictionary<string, int> _botN = new Dictionary<string, int>();
        readonly HashSet<string> _botShot = new HashSet<string>();
        readonly Dictionary<RetargetRig, object[]> _botIk = new Dictionary<RetargetRig, object[]>();
        bool _botsDone;

        IEnumerator BotWatch()
        {
            var wait = new WaitForEndOfFrame();
            var last = new Dictionary<RetargetRig, Vector3>();
            while (!_botsDone)
            {
                yield return wait;
                foreach (var r in RetargetPlugin.Rigs.ToArray())
                {
                    if (r == null || r == _rig || r.Player == null || !r.Ready || !r.Shown) continue;
                    try
                    {
                        var pos = r.Player.Transform.position;
                        float speed = last.TryGetValue(r, out var was) ? (pos - was).magnitude / Mathf.Max(Time.unscaledDeltaTime, 0.001f) : 0f;
                        last[r] = pos;
                        var fc = r.Player.HandsController as Player.FirearmController;
                        string bin = (r.Player.PoseLevel < 0.6f ? "crouch_" : "") + (r.Player.MovementContext.IsSprintEnabled && speed > 2f ? "sprint" : speed > 0.4f ? "walk" : "idle");
                        if (fc != null && fc.IsAiming) bin += "_aim";
                        if (fc != null && fc.IsInReloadOperation()) bin += "_reload";
                        BotAdd(r, bin);
                        string key = r.Player.name + bin;
                        if (_botShot.Add(key) && _botShot.Count < 24) ShotSet(r, "watch_" + r.Player.name + "_" + bin, true);
                    }
                    catch (Exception e) { RetargetPlugin.Log.LogWarning("bot watch: " + e.Message); }
                }
            }
        }

        void BotAdd(RetargetRig r, string bin)
        {
            if (!_botIk.TryGetValue(r, out var ik))
            {
                var limbs = Member(r.Player, "_limbs") as Array;
                ik = new[] { Member(limbs.GetValue(1), "solver"), r.SourceBone("Bip001-Head"), RetargetRig.EftBones(r.Player.PlayerBody)["Base HumanHead"] };
                _botIk[r] = ik;
            }
            Vector3 ikR = (Vector3)Member(ik[0], "IKPosition");
            var v = new double[]
            {
                (r.ArmHandL.position - r.EPalmL.position).magnitude * 1000.0, (r.ArmHandR.position - r.EPalmR.position).magnitude * 1000.0,
                r.HandRawL * 1000.0, r.HandRawR * 1000.0, (r.ArmHandR.position - ikR).magnitude * 1000.0, (r.EPalmR.position - ikR).magnitude * 1000.0,
                Math.Min(r.SoleOf(true), r.SoleOf(false)) * 1000.0, Math.Min(r.EftSoleOf(true), r.EftSoleOf(false)) * 1000.0,
                (((Transform)ik[1]).position - ((Transform)ik[2]).position).magnitude * 1000.0, r.SolveMs,
            };
            if (!_botN.ContainsKey(bin)) { _botN[bin] = 0; _botSum[bin] = new double[v.Length]; _botMax[bin] = new double[v.Length]; _botLow[bin] = double.MaxValue; }
            _botN[bin]++;
            for (int i = 0; i < v.Length; i++) { _botSum[bin][i] += v[i]; _botMax[bin][i] = Math.Max(_botMax[bin][i], v[i]); }
            _botLow[bin] = Math.Min(_botLow[bin], v[6]);
        }

        void WriteBots()
        {
            var sb = new StringBuilder("bin	frames	" + string.Join("	", BotColumns.SelectMany(c => new[] { c + "_mean", c + "_max" })) + "	sole_min_low\n");
            foreach (var kv in _botN.OrderBy(k => k.Key))
            {
                sb.Append(kv.Key).Append('	').Append(kv.Value);
                for (int i = 0; i < BotColumns.Length; i++) sb.Append($"	{_botSum[kv.Key][i] / kv.Value:0.00}	{_botMax[kv.Key][i]:0.00}");
                sb.Append($"	{_botLow[kv.Key]:0.00}\n");
            }
            File.WriteAllText(Path.Combine(_out, "bot_states.tsv"), sb.ToString());
        }

        IEnumerator PicturesLater(string tag, float seconds)
        {
            yield return new WaitForSecondsRealtime(seconds);
            yield return Pictures(tag, true);
        }

        IEnumerator Pictures(string tag, bool quick = false)
        {
            yield return new WaitForEndOfFrame();
            try
            {
                ShotSet(_rig, tag, quick);
                if (_me.FirstPersonPointOfView) ScreenCapture.CaptureScreenshot(Path.Combine(_out, tag + "_screen.png"));
            }
            catch (Exception e) { RetargetPlugin.Log.LogError("pictures: " + e); }
        }

        void ShotSet(RetargetRig rig, string tag, bool quick = false, bool fit = true)
        {
            var p = rig.Player;
            WithCamera(rig, (cam, fwd, right) =>
            {
                var center = p.Transform.position + Vector3.up * 0.92f;
                void Full(string view, Vector3 dir)
                {
                    cam.transform.SetPositionAndRotation(center + dir * 4.6f, Quaternion.LookRotation(-dir, Vector3.up));
                    Save(cam, 720, 1000, $"{tag}_{view}.png");
                }
                void Near(string view, Vector3 dir)
                {
                    var c = p.Transform.position + Vector3.up * 1.25f;
                    cam.transform.SetPositionAndRotation(c + dir * 1.9f, Quaternion.LookRotation(-dir, Vector3.up));
                    Save(cam, 800, 800, $"{tag}_{view}.png");
                }
                if (quick)
                {
                    Full("q34", (fwd + right).normalized);
                    Near("near", (fwd + 0.7f * right + 0.15f * Vector3.up).normalized);
                }
                else
                {
                    Full("front", fwd);
                    Full("side", right);
                    Full("back", -fwd);
                    Near("near", (fwd + 0.7f * right + 0.15f * Vector3.up).normalized);
                    Near("near_left", (fwd - 0.7f * right + 0.15f * Vector3.up).normalized);
                    // the same camera on the game's own fit
                    if (fit && p.PointOfView == EPointOfView.ThirdPerson)
                    {
                        bool wasShown = rig.Shown;
                        rig.SetShown(false);
                        Full("front_fit", fwd);
                        Full("side_fit", right);
                        Full("back_fit", -fwd);
                        rig.SetShown(wasShown);
                    }
                }
            });
        }

        // close pictures of her: face, torso, whole and back, framed on her chest and head
        void Close(string tag)
        {
            var p = _rig.Player;
            WithCamera(_rig, (cam, fwd, right) =>
            {
                // framed on her chest and head, not the player's aim: holding a gun turns the body off the aim, and the face with it
                var eb = RetargetRig.EftBones(p.PlayerBody);
                var chest = fwd;
                if (eb.TryGetValue("Base HumanLUpperarm", out var lu) && eb.TryGetValue("Base HumanRUpperarm", out var ru) && lu != null && ru != null)
                {
                    var c = Vector3.Cross(ru.position - lu.position, Vector3.up);
                    c.y = 0f;
                    if (c.sqrMagnitude > 1e-4f) chest = c.normalized;
                }
                var side = Vector3.Cross(Vector3.up, chest);
                var head = eb.TryGetValue("Base HumanHead", out var hd) && hd != null ? hd.position + Vector3.up * 0.08f : p.Transform.position + Vector3.up * 1.62f;
                void At(string view, Vector3 dir, Vector3 c, float d, int w, int ht)
                {
                    dir = dir.normalized;
                    cam.transform.SetPositionAndRotation(c + dir * d, Quaternion.LookRotation(-dir, Vector3.up));
                    // anything between the camera and her (a wall, a shelf) is cut away by the near plane
                    cam.nearClipPlane = Mathf.Max(0.05f, d - 0.9f);
                    Save(cam, w, ht, $"look_{tag}_{view}.png");
                }
                var at = p.Transform.position;
                At("face", chest + 0.35f * side, head, 0.9f, 800, 800);
                At("torso", chest + 0.5f * side, at + Vector3.up * 1.2f, 1.9f, 800, 800);
                At("full", chest + side, at + Vector3.up * 0.92f, 4.6f, 720, 1000);
                At("back", -chest + 0.4f * side, at + Vector3.up * 1.3f, 1.9f, 800, 800);
                cam.nearClipPlane = 0.05f;
            });
        }

        // shots the own gun fires (the firing face plays on a shot, not on the trigger)
        int _shots;
        Player.FirearmController _shotsFrom;
        float _pressAt;
        void OnShot() => _shots++;
        void HookShots()
        {
            var fc = _me.HandsController as Player.FirearmController;
            if (fc == _shotsFrom) return;
            if (_shotsFrom != null) _shotsFrom.OnShot -= OnShot;
            _shotsFrom = fc;
            if (fc != null) fc.OnShot += OnShot;
        }

        // pressed and let go in turn, 0.12 s each, as the rig driver's one shot does (a gun that fires one shot a pull fires again on each
        // press). Through 0.10.8 it let go and pressed in the same frame every 0.15 s, and no shot was fired in the raid or the hideout.
        bool _pressed;
        void KeepFiring()
        {
            if (Time.realtimeSinceStartup < _pressAt) return;
            _pressAt = Time.realtimeSinceStartup + 0.12f;
            _pressed = !_pressed;
            try { (_me.HandsController as Player.FirearmController)?.SetTriggerPressed(_pressed); } catch { }
        }

        // with no shot, the same trigger with retarget off for 1.5 s: whether her rig is what keeps the gun from firing
        IEnumerator OffShot(string tag)
        {
            int s0 = _shots;
            _rig.SetShown(false);
            for (float t = Time.realtimeSinceStartup + 1.5f; Time.realtimeSinceStartup < t;) { yield return null; KeepFiring(); }
            int off = _shots - s0;
            try { (_me.HandsController as Player.FirearmController)?.SetTriggerPressed(false); } catch { }
            string after = FireBlock();
            _rig.SetShown(true);
            yield return new WaitForSecondsRealtime(0.3f);
            RetargetPlugin.Log.LogInfo($"{tag}: with retarget off the trigger fired {off} shot(s) in 1.5 s; then: {after}");
        }

        // what can keep the gun from firing: the hands' operation, the player's hand-input gates, and each animator with its culling
        string FireBlock()
        {
            var sb = new StringBuilder();
            try
            {
                var fc = _me.HandsController as Player.FirearmController;
                if (fc == null) return "hands " + (_me.HandsController?.GetType().Name ?? "none");
                foreach (var n in new[] { "CurrentOperation", "IsTriggerPressed", "IsAiming" }) sb.Append($"{n} {Peek(fc, n)}, ");
                foreach (var n in new[] { "StateIsSuitableForHandInput", "IsInventoryOpened", "IsWeaponOrKnifeInHandsBlocked", "HandsIsEmpty" }) sb.Append($"{n} {Peek(_me, n)}, ");
                sb.Append($"sprint {_me.MovementContext?.IsSprintEnabled}, state {_me.MovementContext?.CurrentState?.Name}, pov {_me.PointOfView}");
                // every yes/no the gun, its operation and the player answer with no argument (Can.../Is...): the one that keeps the trigger
                // from firing is among the false ones
                sb.Append("; gun false: ").Append(Gates(fc, true));
                var op = AccessTools.Property(fc.GetType(), "CurrentOperation")?.GetValue(fc);
                if (op != null) sb.Append("; operation false: ").Append(Gates(op, true));
                sb.Append("; player false: ").Append(Gates(_me, false));
                var seen = new HashSet<Animator>();
                foreach (var a in _me.GetComponentsInChildren<Animator>(true).Concat(fc.GetComponentsInChildren<Animator>(true)))
                {
                    if (a == null || !seen.Add(a) || seen.Count > 8) continue;
                    int vis = 0, all = 0;
                    foreach (var r in a.GetComponentsInChildren<Renderer>(true)) { all++; if (r.isVisible) vis++; }
                    sb.Append($"; animator {a.name} on {a.isActiveAndEnabled}, culling {a.cullingMode}, renderers seen {vis} of {all}");
                }
            }
            catch (Exception e) { sb.Append(" (not read: " + e.Message + ")"); }
            return sb.ToString();
        }

        // who stands between a press and the gun: each plugin's prefix on SetTriggerPressed and what it answers to a press now (false skips
        // the game's own), then whether the trigger reads pressed straight after the call and a frame later
        string TriggerWho(bool afterCall, bool nextFrame)
        {
            var sb = new StringBuilder();
            try
            {
                var fc = _me.HandsController as Player.FirearmController;
                var mi = AccessTools.Method(typeof(Player.FirearmController), nameof(Player.FirearmController.SetTriggerPressed));
                var info = mi != null ? Harmony.GetPatchInfo(mi) : null;
                sb.Append($"pressed straight after the call {afterCall}, a frame later {nextFrame}; prefixes:");
                if (info == null || info.Prefixes.Count == 0) sb.Append(" none");
                else foreach (var p in info.Prefixes)
                {
                    string said = "not asked";
                    try
                    {
                        var m = p.PatchMethod;
                        if (m.IsStatic && m.ReturnType == typeof(bool))
                        {
                            var ps = m.GetParameters();
                            var args = new object[ps.Length];
                            bool ok = true;
                            for (int i = 0; i < ps.Length; i++)
                            {
                                if (ps[i].Name == "__instance") args[i] = fc;
                                else if (ps[i].Name == "pressed" || ps[i].ParameterType == typeof(bool)) args[i] = true;
                                else if (ps[i].ParameterType.IsByRef || ps[i].Name.StartsWith("__")) { ok = false; break; }
                                else args[i] = ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null;
                            }
                            if (ok) said = ((bool)m.Invoke(null, args)) ? "lets it through" : "SKIPS the game's";
                        }
                    }
                    catch (Exception e) { said = "threw " + (e.InnerException ?? e).GetType().Name; }
                    sb.Append($" {p.owner} {p.PatchMethod.DeclaringType?.FullName}.{p.PatchMethod.Name} (priority {p.priority}): {said};");
                }
                if (info != null) sb.Append($" postfixes {info.Postfixes.Count}, transpilers {info.Transpilers.Count}");
            }
            catch (Exception e) { sb.Append(" (not read: " + e.Message + ")"); }
            return sb.ToString();
        }

        // the names of the Can.../Is... yes/no properties (and, with methods, argument-free methods) of the game's own types that answer false
        static string Gates(object o, bool methods)
        {
            var off = new List<string>();
            for (var t = o.GetType(); t != null && t != typeof(MonoBehaviour) && t != typeof(object); t = t.BaseType)
            {
                foreach (var p in t.GetProperties(All | BindingFlags.DeclaredOnly))
                {
                    if (p.PropertyType != typeof(bool) || p.GetIndexParameters().Length > 0 || !(p.Name.StartsWith("Can") || p.Name.StartsWith("Is"))) continue;
                    try { if (!(bool)p.GetValue(o)) off.Add(p.Name); } catch { }
                }
                if (!methods) continue;
                foreach (var m in t.GetMethods(All | BindingFlags.DeclaredOnly))
                {
                    if (m.ReturnType != typeof(bool) || m.GetParameters().Length > 0 || m.IsSpecialName || m.ContainsGenericParameters || !m.Name.StartsWith("Can")) continue;
                    try { if (!(bool)m.Invoke(o, null)) off.Add(m.Name + "()"); } catch { }
                }
            }
            return off.Count > 0 ? string.Join(" ", off.Distinct()) : "none";
        }

        // a property or field by name, anywhere in the type's bases: "?" when there is none
        static string Peek(object o, string name)
        {
            if (o == null) return "-";
            try
            {
                var t = o.GetType();
                object v;
                var p = AccessTools.Property(t, name);
                if (p != null && p.GetIndexParameters().Length == 0) v = p.GetValue(o);
                else
                {
                    var f = AccessTools.Field(t, name);
                    if (f == null) return "?";
                    v = f.GetValue(o);
                }
                if (v == null) return "null";
                return v is bool || v is int || v is float || v is Enum || v is string ? v.ToString() : v.GetType().Name;
            }
            catch (Exception e) { return "(" + (e.InnerException ?? e).GetType().Name + ")"; }
        }

        // the gun's rounds and fire mode, for the log when it fires no shot
        string GunState()
        {
            try
            {
                var fc = _me.HandsController as Player.FirearmController;
                if (fc == null) return "hands " + (_me.HandsController?.GetType().Name ?? "none");
                var w = fc.Item;
                return $"{w.ShortName.Localized()}: chamber {w.ChamberAmmoCount}, magazine {w.GetCurrentMagazineCount()}, mode {w.SelectedFireMode}, malfunction {w.MalfState.State}";
            }
            catch (Exception e) { return "gun not read (" + e.Message + ")"; }
        }

        // with the trigger held, in first person (in the third person the trigger fired no shot in the raid, and in the hideout's range
        // the gun was put away): up to 2 s for the face to turn (10 degrees or more), then close pictures of her, and of the conversion,
        // back in the view the test had (or, with stayFirst, still in first person)
        IEnumerator FirePictures(string tag, bool stayFirst = false)
        {
            var pov = _me.PointOfView;
            if (pov != EPointOfView.FirstPerson)
            {
                _me.PointOfView = EPointOfView.FirstPerson;
                yield return new WaitForSecondsRealtime(0.8f);
            }
            HookShots();
            try { (_me.HandsController as Player.FirearmController)?.SetTriggerPressed(true); } catch (Exception e) { RetargetPlugin.Log.LogWarning("fire: " + e.Message); }
            bool held0 = Peek(_me.HandsController, "IsTriggerPressed") == "True";
            string gun0 = GunState();
            yield return null;
            bool held1 = Peek(_me.HandsController, "IsTriggerPressed") == "True";
            _pressed = true;
            _pressAt = Time.realtimeSinceStartup + 0.12f;
            float until = Time.realtimeSinceStartup + 2f;
            float turned = 0f;
            while (Time.realtimeSinceStartup < until)
            {
                yield return new WaitForEndOfFrame();
                KeepFiring();
                _rig.FaceError(out _, out _, out turned);
                if (turned >= 10f) break;
            }
            _rig.FaceError(out float now, out float before, out turned);
            if (_shots == 0)
            {
                RetargetPlugin.Log.LogWarning($"{tag}: no shot; before {gun0}; now {GunState()}");
                RetargetPlugin.Log.LogInfo($"{tag}: the gun and hands with no shot: {FireBlock()}");
                RetargetPlugin.Log.LogInfo($"{tag}: the trigger with no shot: {TriggerWho(held0, held1)}");
                yield return OffShot(tag);
            }
            RetargetPlugin.Log.LogInfo($"{tag} face (first person): shots {_shots}, the outfit's face bones turned {turned:0} deg, her face off the outfit's {now:0.0} mm (by the head joint {before:0.0} mm), worst {_rig.FaceErrWorst}; {_rig.FaceRefitNote}");
            if (!stayFirst && pov != EPointOfView.FirstPerson)
            {
                _me.PointOfView = pov;
                for (float t = Time.realtimeSinceStartup + 0.6f; Time.realtimeSinceStartup < t;) { yield return null; KeepFiring(); }
            }
            yield return new WaitForEndOfFrame();
            try { Close(tag); } catch (Exception e) { RetargetPlugin.Log.LogError("fire pictures: " + e); }
            KeepFiring();
            _rig.SetShown(false);
            yield return null;
            yield return new WaitForEndOfFrame();
            try { Close(tag + "_conversion"); } catch (Exception e) { RetargetPlugin.Log.LogError("fire pictures: " + e); }
            _rig.SetShown(true);
            yield return null;
        }

        // the hideout's range gun fired in third person: her firing face against the outfit's, in pictures and in hideout_face.tsv (the
        // driver quits the game about 47 s in, so this is short)
        IEnumerator HideoutFace()
        {
            float limit = Time.realtimeSinceStartup + 25f;
            while (!(_me.HandsController is Player.FirearmController) && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(0.5f);
            yield return new WaitForSecondsRealtime(1f);
            RetargetPlugin.Log.LogInfo($"hideout face: hands {_me.HandsController?.GetType().Name}, pov {_me.PointOfView}, " + (_rig != null ? _rig.FaceFitNote : "no rig"));
            if (_rig == null) yield break;
            // the range puts the gun away in the third person: fired and pictured in first person
            yield return FirePictures("hideout_fire", true);
            var tsv = new StreamWriter(Path.Combine(_out, "hideout_face.tsv"));
            tsv.WriteLine("frame	shots	face_turned_deg	face_err_mm	face_err_head_joint_mm	worst");
            float until = Time.realtimeSinceStartup + 2.5f;
            while (Time.realtimeSinceStartup < until)
            {
                yield return new WaitForEndOfFrame();
                KeepFiring();
                _rig.FaceError(out float n, out float b, out float t);
                tsv.WriteLine($"{Time.frameCount}	{_shots}	{t:0.0}	{n:0.0}	{b:0.0}	{_rig.FaceErrWorst}");
            }
            tsv.Close();
            try { (_me.HandsController as Player.FirearmController)?.SetTriggerPressed(false); } catch { }
        }

        // ---------------------------------------------------------------- look=1: her against the conversion she stands in for

        // close pictures of her with the outfit's material values, with her bundle's own, and of the conversion itself (retarget off), in the
        // picture rig's fixed light; then her physics and face bones against the outfit's, standing, walking and turning, in mirror.tsv
        IEnumerator LookRun()
        {
            _me.PointOfView = EPointOfView.ThirdPerson;
            yield return new WaitForSecondsRealtime(8f);
            RetargetPlugin.Log.LogInfo($"look test: materials matched {_rig.LookBuilt}, her bones follow {_rig.MirrorCount(false)} physics and {_rig.MirrorCount(true)} face bones");
            yield return new WaitForEndOfFrame();
            try { Close("matched"); } catch (Exception e) { RetargetPlugin.Log.LogError("look pictures: " + e); }
            _rig.Look(false);
            yield return null;
            yield return new WaitForEndOfFrame();
            try { Close("bundle"); } catch (Exception e) { RetargetPlugin.Log.LogError("look pictures: " + e); }
            _rig.Look(RetargetPlugin.SharedLook.Value);
            _rig.SetShown(false);
            yield return null;
            yield return new WaitForEndOfFrame();
            try { Close("conversion"); } catch (Exception e) { RetargetPlugin.Log.LogError("look pictures: " + e); }
            _rig.SetShown(true);
            yield return null;

            var tsv = new StreamWriter(Path.Combine(_out, "mirror.tsv"));
            tsv.WriteLine("phase	frames	physics_bones	physics_outfit_deg	physics_her_deg	physics_apart_deg	face_bones	face_outfit_deg	face_her_deg	face_apart_deg	face_moved_mm	face_moved_old_rule_mm	face_worst	physics_worst	face_err_mm	face_err_head_joint_mm	face_turned_deg	face_err_worst	shots");
            RetargetPlugin.Log.LogInfo("look test: " + (_rig.FaceFitNote != "" ? _rig.FaceFitNote : "no face fit"));
            // fire: the face the character makes while firing (RE4 Ada's turns her eyes most)
            foreach (var phase in new[] { "stand", "walk", "turn", "stop", "fire", "sprint" })
            {
                _move = phase == "walk" || phase == "turn" || phase == "sprint" ? new Vector2(0, 1) : Vector2.zero;
                _sprint = phase == "sprint";
                int shots0 = _shots;
                var pov = _me.PointOfView;
                if (phase == "fire")
                {
                    // the firing face, in pictures: hers and the conversion's, once it has turned
                    yield return FirePictures("fire");
                    // measured in first person, where the trigger fires
                    _me.PointOfView = EPointOfView.FirstPerson;
                    yield return new WaitForSecondsRealtime(0.8f);
                    HookShots();
                    shots0 = _shots;
                    _pressed = false;
                }
                float until = Time.realtimeSinceStartup + 3f;
                float pc = 0, ph = 0, pa = 0, fc = 0, fh = 0, fa = 0, fm = 0, fo = 0, en = 0, eb = 0, et = 0;
                string pw = "", fw = "", ew = "";
                int frames = 0;
                while (Time.realtimeSinceStartup < until)
                {
                    if (phase == "turn") _me.Rotation = new Vector2(_me.Rotation.x + 4f, _me.Rotation.y);
                    yield return new WaitForEndOfFrame();
                    _rig.MirrorSample(false, out float c, out float h, out float a, out _);
                    pc = Mathf.Max(pc, c); ph = Mathf.Max(ph, h);
                    if (a > pa) { pa = a; pw = _rig.MirrorWorst; }
                    _rig.MirrorSample(true, out c, out h, out a, out float m, out float o);
                    fc = Mathf.Max(fc, c); fh = Mathf.Max(fh, h); fa = Mathf.Max(fa, a); fo = Mathf.Max(fo, o);
                    if (m > fm) { fm = m; fw = _rig.FaceWorst; }
                    _rig.FaceError(out float n0, out float b0, out float t0);
                    en = Mathf.Max(en, n0); et = Mathf.Max(et, t0);
                    if (b0 > eb) { eb = b0; ew = _rig.FaceErrWorst; }
                    if (phase == "fire") KeepFiring();
                    frames++;
                }
                tsv.WriteLine($"{phase}	{frames}	{_rig.MirrorCount(false)}	{pc:0.0}	{ph:0.0}	{pa:0.0}	{_rig.MirrorCount(true)}	{fc:0.0}	{fh:0.0}	{fa:0.0}	{fm:0.0}	{fo:0.0}	{fw}	{pw}	{en:0.0}	{eb:0.0}	{et:0.0}	{ew}	{_shots - shots0}");
                if (phase == "fire")
                {
                    try { (_me.HandsController as Player.FirearmController)?.SetTriggerPressed(false); } catch { }
                    _me.PointOfView = pov;
                    yield return new WaitForSecondsRealtime(0.8f);
                }
                if (phase == "sprint") { _sprint = false; _me.EnableSprint(false); }
                if (phase == "walk") { yield return new WaitForEndOfFrame(); try { Close("walk"); } catch (Exception e) { RetargetPlugin.Log.LogError("look pictures: " + e); } }
            }
            _move = Vector2.zero;
            tsv.Close();
        }

        // ---------------------------------------------------------------- bob=1: how her height moves while running

        // walking and sprinting in third and first person, each frame as drawn: her pelvis and head over the ground against the game's, her
        // root lift, and the right hand in the view camera's frame (hers: the first-person arms where she has them). bob.tsv has every frame;
        // the log has each phase's swing (5th to 95th percentile) and its worst frame-to-frame step.
        IEnumerator BobRun()
        {
            var eb = RetargetRig.EftBones(_me.PlayerBody);
            Transform eP = eb["Base HumanPelvis"], eH = eb["Base HumanHead"], eR = eb.TryGetValue("Base HumanRPalm", out var rp) ? rp : eb["Base HumanRForearm3"];
            Transform sP = _rig.HerOf("Base HumanPelvis"), sH = _rig.HerOf("Base HumanHead");
            RetargetPlugin.Log.LogInfo($"bob test: first-person arms {_rig.HasFirstPersonArms}, leg IK {_rig.LegIk}, her pelvis {sP?.name}, head {sH?.name}");
            if (sP == null || sH == null || eR == null) { RetargetPlugin.Log.LogWarning("bob test: her pelvis or head not found, skipped"); yield break; }
            var tsv = new StreamWriter(Path.Combine(_out, "bob.tsv"));
            string[] cols = { "her_pelvis_mm", "game_pelvis_mm", "her_head_mm", "game_head_mm", "lift_mm", "cam_mm", "game_hand_cam_y_mm", "her_hand_cam_y_mm", "hand_apart_mm" };
            tsv.WriteLine("phase\tframe\tt\t" + string.Join("\t", cols));
            var phases = new (string tag, bool fp, bool sprint, bool legIk, float secs)[]
            {
                ("tp_idle", false, false, true, 2f), ("tp_walk", false, false, true, 4f), ("tp_sprint", false, true, true, 5f), ("tp_sprint_no_leg_ik", false, true, false, 4f),
                ("fp_idle", true, false, true, 2f), ("fp_walk", true, false, true, 4f), ("fp_sprint", true, true, true, 5f),
            };
            foreach (var ph in phases)
            {
                _me.PointOfView = ph.fp ? EPointOfView.FirstPerson : EPointOfView.ThirdPerson;
                _rig.LegIk = ph.legIk;
                _move = ph.tag.EndsWith("idle") ? Vector2.zero : new Vector2(0, 1);
                _sprint = ph.sprint;
                float settle = Time.realtimeSinceStartup + 1.2f;
                while (Time.realtimeSinceStartup < settle) yield return null;
                var rows = new List<double[]>();
                float end = Time.realtimeSinceStartup + ph.secs, t0 = Time.realtimeSinceStartup, next = t0 + 1f;
                Vector3 checkFrom = _me.Transform.position;
                while (Time.realtimeSinceStartup < end)
                {
                    yield return new WaitForEndOfFrame();
                    var cam = Camera.main;
                    float g = _me.Transform.position.y;
                    var her = _rig.HandOf(false, ph.fp);
                    double camY = cam != null ? (cam.transform.position.y - g) * 1000.0 : 0.0;
                    double gy = cam != null ? cam.transform.InverseTransformPoint(eR.position).y * 1000.0 : 0.0;
                    double hy = cam != null && her != null ? cam.transform.InverseTransformPoint(her.position).y * 1000.0 : 0.0;
                    var r = new[] { (sP.position.y - g) * 1000.0, (eP.position.y - g) * 1000.0, (sH.position.y - g) * 1000.0, (eH.position.y - g) * 1000.0,
                                    _rig.Lift * 1000.0, camY, gy, hy, her != null ? (her.position - eR.position).magnitude * 1000.0 : 0.0 };
                    rows.Add(r);
                    tsv.WriteLine($"{ph.tag}\t{Time.frameCount}\t{Time.realtimeSinceStartup - t0:0.000}\t" + string.Join("\t", r.Select(v => v.ToString("0.0"))));
                    if (_move != Vector2.zero && Time.realtimeSinceStartup > next)
                    {
                        if ((_me.Transform.position - checkFrom).magnitude < 0.3f) Turn();
                        checkFrom = _me.Transform.position;
                        next = Time.realtimeSinceStartup + 1f;
                    }
                }
                _move = Vector2.zero;
                _sprint = false;
                if (ph.sprint) _me.EnableSprint(false);
                var sb = new StringBuilder($"bob {ph.tag}: {rows.Count} frames;");
                for (int i = 0; i < cols.Length; i++)
                {
                    var v = rows.Select(x => x[i]).OrderBy(x => x).ToList();
                    if (v.Count == 0) continue;
                    double swing = v[(int)(v.Count * 0.95) < v.Count ? (int)(v.Count * 0.95) : v.Count - 1] - v[(int)(v.Count * 0.05)];
                    double step = 0;
                    for (int k = 1; k < rows.Count; k++) step = Math.Max(step, Math.Abs(rows[k][i] - rows[k - 1][i]));
                    sb.Append($" {cols[i]} swing {swing:0} step {step:0};");
                }
                // her height off the game's, frame by frame: what she adds to the game's bob
                var d = rows.Select(x => x[0] - x[1]).OrderBy(x => x).ToList();
                if (d.Count > 0) sb.Append($" her_minus_game_pelvis swing {d[Math.Min(d.Count - 1, (int)(d.Count * 0.95))] - d[(int)(d.Count * 0.05)]:0}");
                RetargetPlugin.Log.LogInfo(sb.ToString());
            }
            _rig.LegIk = RetargetPlugin.SharedLegIk.Value;
            _me.PointOfView = EPointOfView.ThirdPerson;
            tsv.Close();
        }

        // ---------------------------------------------------------------- hands=1: her grip on the gun

        // each gun the player carries, today's grip (wrist on the game's palm) against the contact grip (knuckles on the game's, fingers along
        // its) and the contact grip with her hand at the game's size, third and first person, through idle, aim, fire, reload and sprint: close pictures of both hands, the first-person view, and
        // the grip numbers of each take in hands.tsv
        IEnumerator HandsRun()
        {
            RetargetPlugin.TestGripLog = true;
            var tsv = Path.Combine(_out, "hands.tsv");
            File.WriteAllText(tsv, "take\tskeleton\tside\tknuckles_mm\tfinger_worst_mm\tno_point\twrist_before_mm\tindex_tip_mm\thand_scale\tfinger_scale\tgame_index_mm\tindex_along_mm\tknuckle_along_mm\tpalm_skin_mm\tfinger_skin_worst_mm\tgun\n");
            float limit = Time.realtimeSinceStartup + 40f;
            while (!(_me.HandsController is Player.FirearmController) && Time.realtimeSinceStartup < limit) yield return new WaitForSecondsRealtime(0.5f);
            var eq = _me.Profile.Inventory.Equipment;
            var guns = new List<KeyValuePair<string, EFT.InventoryLogic.Item>>();
            foreach (var kv in new[] { new KeyValuePair<string, EFT.InventoryLogic.EquipmentSlot>("rifle", EFT.InventoryLogic.EquipmentSlot.FirstPrimaryWeapon),
                                       new KeyValuePair<string, EFT.InventoryLogic.EquipmentSlot>("pistol", EFT.InventoryLogic.EquipmentSlot.Holster) })
            {
                var it = eq.GetSlot(kv.Value).ContainedItem;
                if (it != null) guns.Add(new KeyValuePair<string, EFT.InventoryLogic.Item>(kv.Key, it));
            }
            RetargetPlugin.Log.LogInfo($"hands test: holding {_me.HandsController?.Item?.Template._id}, carried {string.Join(", ", guns.Select(g => g.Key + " " + g.Value.Template._id))}, own first-person arms {_rig.HasFirstPersonArms}");
            if (guns.Count == 0 && _me.HandsController is Player.FirearmController held) guns.Add(new KeyValuePair<string, EFT.InventoryLogic.Item>("held", held.Item));
            foreach (var g in guns)
            {
                if (_me.HandsController?.Item != g.Value) yield return Hands(g.Value);
                if (!(_me.HandsController is Player.FirearmController)) { RetargetPlugin.Log.LogWarning($"hands test: the {g.Key} did not come to hand, skipped"); continue; }
                // vanilla: the game's own body and hands, to compare against; sized: the contact grip with her hand scaled to the game's
                // reach; long: with her fingers spaced out to it instead
                foreach (var rule in new[] { "vanilla", "before", "contact", "sized", "long" })
                {
                    _rig.SetShown(rule != "vanilla" && RetargetPlugin.SharedOn.Value);
                    RetargetPlugin.TestGrip = rule == "before" ? 0f : 1f;
                    RetargetPlugin.TestFingers = rule != "before";
                    RetargetPlugin.TestHandSize = rule == "sized" || rule == "long" ? 1f : 0f;
                    RetargetPlugin.TestHandByFingers = rule == "long";
                    foreach (var pov in new[] { EPointOfView.ThirdPerson, EPointOfView.FirstPerson })
                    {
                        _me.PointOfView = pov;
                        yield return new WaitForSecondsRealtime(1.5f);
                        yield return HandStates($"hands_{g.Key}_{rule}_{(pov == EPointOfView.FirstPerson ? "fp" : "tp")}", g.Value.Template._id, tsv);
                    }
                }
            }
            _rig.SetShown(RetargetPlugin.SharedOn.Value);
            RetargetPlugin.TestGrip = null;
            RetargetPlugin.TestFingers = null;
            RetargetPlugin.TestHandSize = null;
            RetargetPlugin.TestHandByFingers = null;
            RetargetPlugin.TestGripLog = false;
            _me.PointOfView = EPointOfView.FirstPerson;
        }

        IEnumerator HandStates(string tag, string gun, string tsv)
        {
            var fc = (Func<Player.FirearmController>)(() => _me.HandsController as Player.FirearmController);
            yield return new WaitForSecondsRealtime(1f);
            yield return HandShots(tag + "_idle", gun, tsv);
            try { fc()?.SetAim(true); } catch (Exception e) { RetargetPlugin.Log.LogWarning("aim: " + e.Message); }
            yield return new WaitForSecondsRealtime(1.2f);
            yield return HandShots(tag + "_aim", gun, tsv);
            try { fc()?.SetTriggerPressed(true); } catch (Exception e) { RetargetPlugin.Log.LogWarning("fire: " + e.Message); }
            yield return new WaitForSecondsRealtime(0.12f);
            yield return HandShots(tag + "_fire", gun, tsv);
            try { fc()?.SetTriggerPressed(false); fc()?.SetAim(false); } catch { }
            yield return new WaitForSecondsRealtime(1f);
            try { Reload(); } catch (Exception e) { RetargetPlugin.Log.LogWarning("reload: " + (e.InnerException?.Message ?? e.Message)); }
            yield return new WaitForSecondsRealtime(1.2f);
            yield return HandShots(tag + "_reload", gun, tsv);
            yield return new WaitForSecondsRealtime(3f);
            _move = new Vector2(0, 1);
            _sprint = true;
            yield return new WaitForSecondsRealtime(1.5f);
            yield return HandShots(tag + "_sprint", gun, tsv);
            _move = Vector2.zero;
            _sprint = false;
            _me.EnableSprint(false);
            yield return new WaitForSecondsRealtime(1f);
        }

        // third person: each hand close from outside and both from in front of the gun; first person: the view's own camera with the
        // picture light (her own arms where she has them), and the screen
        IEnumerator HandShots(string take, string gun, string tsv)
        {
            yield return new WaitForEndOfFrame();
            try
            {
                var sb = new StringBuilder();
                foreach (var row in _rig.GripRows()) sb.Append(take).Append('\t').Append(string.Join("\t", row)).Append('\t').Append(gun).Append('\n');
                File.AppendAllText(tsv, sb.ToString());
                bool fp = _me.FirstPersonPointOfView;
                WithCamera(_rig, (cam, fwd, right) =>
                {
                    if (!fp)
                    {
                        foreach (bool left in new[] { true, false })
                        {
                            var h = _rig.HandOf(left, false).position;
                            var dir = ((left ? -right : right) + 0.45f * Vector3.up + 0.35f * fwd).normalized;
                            cam.transform.SetPositionAndRotation(h + dir * 0.6f, Quaternion.LookRotation(-dir, Vector3.up));
                            Save(cam, 700, 700, $"{take}_{(left ? "left" : "right")}.png");
                        }
                        var both = (_rig.HandOf(true, false).position + _rig.HandOf(false, false).position) / 2f;
                        var front = (fwd + 0.3f * Vector3.up - 0.25f * right).normalized;
                        cam.transform.SetPositionAndRotation(both + front * 1.0f, Quaternion.LookRotation(-front, Vector3.up));
                        Save(cam, 800, 700, $"{take}_front.png");
                        return;
                    }
                    var view = Camera.main;
                    if (view == null) { RetargetPlugin.Log.LogWarning("hands test: no main camera for the first-person picture"); return; }
                    RetargetPlugin.PictureFp = true;
                    try
                    {
                        cam.transform.SetPositionAndRotation(view.transform.position, view.transform.rotation);
                        cam.fieldOfView = view.fieldOfView;
                        cam.nearClipPlane = Mathf.Min(view.nearClipPlane, 0.01f);
                        Save(cam, 1000, 700, $"{take}_view.png");
                    }
                    finally { RetargetPlugin.PictureFp = false; }
                });
                if (fp) ScreenCapture.CaptureScreenshot(Path.Combine(_out, take + "_screen.png"));
            }
            catch (Exception e) { RetargetPlugin.Log.LogError("hand pictures: " + e); }
        }

        // the picture rig: the scene's lights and fog off, three fixed lights from the player's front, a camera that sees only the player
        // and what it holds; shots gets the camera, the player's forward and right. All put back after.
        void WithCamera(RetargetRig rig, Action<Camera, Vector3, Vector3> shots)
        {
            var p = rig.Player;
            var lit = FindObjectsOfType<Light>().Where(l => l.enabled).ToList();
            lit.ForEach(l => l.enabled = false);
            var mode = RenderSettings.ambientMode;
            var amb = RenderSettings.ambientLight;
            var fog = RenderSettings.fog;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.25f, 0.25f, 0.27f);
            RenderSettings.fog = false;
            var host = new GameObject("retarget_pictures");
            try
            {
                var fwd = p.Transform.rotation * Vector3.forward;
                var right = p.Transform.rotation * Vector3.right;
                var look = Quaternion.LookRotation(-fwd, Vector3.up);
                AddLight(host, look * Quaternion.LookRotation(new Vector3(-0.6f, 0.6f, -1f)), 1.0f);
                AddLight(host, look * Quaternion.LookRotation(new Vector3(0.8f, 0.1f, -1f)), 0.4f);
                AddLight(host, look * Quaternion.LookRotation(new Vector3(0f, 0.5f, 1f)), 0.5f);

                var cam = host.AddComponent<Camera>();
                cam.enabled = false;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.32f, 0.33f, 0.35f);
                cam.renderingPath = RenderingPath.DeferredShading;
                cam.allowHDR = false;
                cam.allowMSAA = false;
                cam.fieldOfView = 25f;
                cam.nearClipPlane = 0.05f;
                cam.farClipPlane = 12f;
                int mask = 0;
                foreach (var r in p.GetComponentsInChildren<Renderer>(true)) mask |= 1 << r.gameObject.layer;
                if (p.HandsController != null) foreach (var r in p.HandsController.ControllerGameObject.GetComponentsInChildren<Renderer>(true)) mask |= 1 << r.gameObject.layer;
                cam.cullingMask = mask;
                RetargetPlugin.PictureCam = cam;

                shots(cam, fwd, right);
            }
            catch (Exception e) { RetargetPlugin.Log.LogError("shots: " + e); }
            RetargetPlugin.PictureCam = null;
            Destroy(host);
            lit.ForEach(l => { if (l != null) l.enabled = true; });
            RenderSettings.ambientMode = mode;
            RenderSettings.ambientLight = amb;
            RenderSettings.fog = fog;
        }

        static void AddLight(GameObject host, Quaternion rot, float intensity)
        {
            var go = new GameObject("l");
            go.transform.SetParent(host.transform, false);
            go.transform.rotation = rot * Quaternion.Euler(0, 180, 0);
            var l = go.AddComponent<Light>();
            l.type = LightType.Directional;
            l.intensity = intensity;
            l.shadows = LightShadows.None;
        }

        void Save(Camera cam, int w, int h, string file)
        {
            var rt = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var old = RenderTexture.active;
            cam.targetTexture = rt;
            cam.Render();
            RenderTexture.active = rt;
            var t = new Texture2D(w, h, TextureFormat.RGB24, false);
            t.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            t.Apply();
            RenderTexture.active = old;
            cam.targetTexture = null;
            RenderTexture.ReleaseTemporary(rt);
            File.WriteAllBytes(Path.Combine(_out, file), t.EncodeToPNG());
            Destroy(t);
        }
    }
}
