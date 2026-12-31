// The eyes, after COD Faces has played its clip this frame (order 31100; COD Faces runs at 31000). COD Faces gives each
// face bone a child of the head bone that rests at the head bone itself, so a clip's eye turn is a turn about the head
// bone plus a move. Where each eyeball's centre sits is not stored, so it is found from the clips: an eye turns about a
// fixed centre c, so every frame's move p and turn R obey p = (I - R) c, solved by least squares over every frame.
// The look is then a turn about that centre, added on top of the clip's own eye movement. A head without face bones or
// without eye turns in its clips keeps its eyes as they are.
using System;
using System.Collections.Generic;
using ComplicatedCharactersCore.Faces;
using UnityEngine;
using Random = UnityEngine.Random;

namespace ComplicatedCharactersCore.HeadTracking
{
    [DefaultExecutionOrder(31100)]
    public sealed class EyeLook : MonoBehaviour
    {
        public EyeLook(System.IntPtr pointer) : base(pointer) { }

        sealed class Eye
        {
            public string Name;
            public Transform T;
            public Vector3 Centre;          // head-bone local, at rest
            public float Residual;
            public Quaternion BaseR, WroteR;
            public Vector3 BaseP, WroteP;
            public bool Has;
            public float Yaw, Pitch, YawVel, PitchVel;
            public float ErrorDeg;
        }

        HeadLook _h;
        readonly List<Eye> _eyes = new List<Eye>();
        bool _searched;
        float _nextFind, _firstLook = -1f;
        Transform _tree;    // the face data the eyes were found from: a new one means a new head
        internal string Status = "not looked for yet";
        float _sacYaw, _sacPitch, _nextSac;

        internal int EyeCount => _eyes.Count;
        internal int EyesAlive { get { int n = 0; foreach (var e in _eyes) if (e.T != null) n++; return n; } }
        internal string EyeParent => _eyes.Count > 0 && _eyes[0].T != null ? _eyes[0].T.parent.name + "#" + _eyes[0].T.parent.GetInstanceID() : "-";
        internal float WorstError { get { float w = 0f; foreach (var e in _eyes) w = Mathf.Max(w, e.ErrorDeg); return w; } }
        internal float EyeYaw => _eyes.Count > 0 ? _eyes[0].Yaw : 0f;
        internal float EyePitch => _eyes.Count > 0 ? _eyes[0].Pitch : 0f;
        internal bool Applied;
        int _aliveWas = -1;

        void Awake() => _h = GetComponent<HeadLook>();

        // CCC 1.0.8: switched off (with the head's look), the eyes get the clip's pose back as on destroy, and start clean
        // when switched on again
        void OnDisable()
        {
            Undo();
            foreach (var e in _eyes) e.Has = false;
            Applied = false;
        }

        void OnDestroy() => Undo();

        void LateUpdate()
        {
            Applied = false;
            if (_h == null || _h.Head == null) return;
            int alive = EyesAlive;
            if (alive != _aliveWas)
            {
                if (_aliveWas >= 0 && CccLog.On)
                    CccPlugin.Log.LogInfo($"Head Tracking eyes on '{name}': {alive} of {_eyes.Count} eye object(s) now (were {_aliveWas}), frame {Time.frameCount}, time {Time.unscaledTime:0.00}");
                _aliveWas = alive;
            }
            if (Time.unscaledTime >= _nextFind) Search();
            Restore();
            if (!HeadLook.Calibrated || !_h.HasEyeTarget || _h.EyeWeight <= 0.001f || _eyes.Count == 0) return;

            var head = _h.Head;
            var F = HeadLook.HeadFwdL;
            var U = HeadLook.HeadUpL;
            var R = Vector3.Cross(U, F);
            var tl = head.InverseTransformPoint(_h.EyeTarget);
            bool paused = CccApi.Paused;
            if (!paused && Time.time >= _nextSac)
            {
                _nextSac = Time.time + Random.Range(0.4f, 1.6f);
                _sacYaw = Random.Range(-0.8f, 0.8f);
                _sacPitch = Random.Range(-0.5f, 0.5f);
            }
            float st = 0.05f / HT.EyeSpeed.Value;
            bool any = false;
            foreach (var e in _eyes)
            {
                if (e.T == null) continue;
                any = true;
                var q = e.T.localRotation;
                var cNow = e.T.localPosition + q * e.Centre;
                var d = tl - cNow;
                float wy = Mathf.Atan2(Vector3.Dot(d, R), Vector3.Dot(d, F)) * Mathf.Rad2Deg + _sacYaw;
                float wp = Mathf.Atan2(Vector3.Dot(d, U), new Vector2(Vector3.Dot(d, R), Vector3.Dot(d, F)).magnitude) * Mathf.Rad2Deg + _sacPitch;
                wy = Mathf.Clamp(wy, -30f, 30f) * _h.EyeWeight;
                wp = Mathf.Clamp(wp, -22f, 18f) * _h.EyeWeight;
                if (!paused)
                {
                    e.Yaw = Mathf.SmoothDamp(e.Yaw, wy, ref e.YawVel, st, 900f, Time.deltaTime);
                    e.Pitch = Mathf.SmoothDamp(e.Pitch, wp, ref e.PitchVel, st, 900f, Time.deltaTime);
                }
                var g = Quaternion.AngleAxis(e.Yaw, U) * Quaternion.AngleAxis(-e.Pitch, R);
                var nr = g * q;
                e.T.SetLocalPositionAndRotation(cNow - nr * e.Centre, nr);
                e.WroteR = e.T.localRotation;
                e.WroteP = e.T.localPosition;
                e.Has = true;
                // how far the eye's line of sight is from the target, in degrees (test measure)
                var sight = head.TransformDirection(nr * F);
                var want = _h.EyeTarget - head.TransformPoint(cNow);
                e.ErrorDeg = Vector3.Angle(sight, want);
            }
            Applied = any;
        }

        void Restore()
        {
            foreach (var e in _eyes)
            {
                if (e.T == null) { e.Has = false; continue; }
                if (e.Has && HeadLook.Same(e.T.localRotation, e.WroteR) && (e.T.localPosition - e.WroteP).sqrMagnitude < 1e-12f)
                    e.T.SetLocalPositionAndRotation(e.BaseP, e.BaseR);
                e.BaseR = e.T.localRotation;
                e.BaseP = e.T.localPosition;
                e.Has = false;
            }
        }

        void Undo()
        {
            foreach (var e in _eyes)
                if (e.T != null && e.Has && HeadLook.Same(e.T.localRotation, e.WroteR)) e.T.SetLocalPositionAndRotation(e.BaseP, e.BaseR);
        }

        internal bool Kept()
        {
            foreach (var e in _eyes) if (e.T != null && e.Has && !HeadLook.Same(e.T.localRotation, e.WroteR)) return false;
            return true;
        }

        // ------------------------------------------------------------------ finding the eyes and their centres

        float _nextFull;

        void Search()
        {
            float now = Time.unscaledTime;
            _nextFind = now + (_searched ? 3f : 1f);
            var head = _h.Head;
            // the face tree found last time, while it is still on this body, is checked without a search; the whole body is
            // searched again only until the face is found, when it went away, and as a slow safety net (a new head)
            bool treeOk = _tree != null && _tree.gameObject.activeInHierarchy && _tree.IsChildOf(transform);
            Transform tree = _tree;
            bool wentAway = (object)_tree != null && !treeOk;
            if (!_searched || wentAway || now >= _nextFull)
            {
                _nextFull = now + (treeOk ? 15f : 10f);
                tree = null;
                foreach (var t in GetComponentsInChildren<Transform>(true))
                    if (t.childCount > 1 && t.name == "Face_Bones") { tree = t; break; }
            }
            if (!ReferenceEquals(tree, _tree) && (_searched || _eyes.Count > 0))
            {
                // a head swap on this body: other eye bones and centres, so start again
                Undo();
                _eyes.Clear();
                _searched = false;
                _firstLook = -1f;
                if (CccLog.On) CccPlugin.Log.LogInfo($"Head Tracking eyes on '{name}': the face changed, eyes looked for again");
            }
            _tree = tree;
            if (_eyes.Count > 0)
            {
                // COD Faces made the eye objects again (the same head skinned again): pick them up by name
                foreach (var e in _eyes) if (e.T == null) e.T = Child(head, e.Name);
                return;
            }
            if (_searched) return;   // same face as last time, already looked at
            if (tree == null)
            {
                // the head may load after the skeleton: look again for 20 s
                if (_firstLook < 0f) _firstLook = Time.unscaledTime;
                Status = "no face bones on this head (eyes left as they are)";
                _searched = Time.unscaledTime - _firstLook > 20f;
                _nextFind = Time.unscaledTime + 2f;
                return;
            }
            FaceHeader h;
            try { h = Il2CppCompat.JsonRead<FaceHeader>(tree.GetChild(0).name); }
            catch (Exception ex) { Status = "face data not readable: " + ex.Message; _searched = true; return; }
            var bones = h?.bones;
            var clips = h?.clips;
            if (bones == null || clips == null) { Status = "face data has no bones or clips"; _searched = true; return; }
            var picks = new List<int>();
            for (int i = 0; i < bones.Length; i++) if (IsEyeball(bones[i])) picks.Add(i);
            if (picks.Count == 0) { Status = "no eyeball bone among " + bones.Length + " face bones"; _searched = true; return; }
            var sb = new System.Text.StringBuilder();
            foreach (int b in picks)
            {
                if (!Solve(tree, clips, b, out var c, out float res, out int frames)) { sb.Append($"{bones[b]}: no turn in the clips; "); continue; }
                if (res > 0.004f || c.magnitude > 0.3f) { sb.Append($"{bones[b]}: centre not found (fit {res * 1000f:0.0} mm); "); continue; }
                var eye = new Eye { Name = bones[b], T = Child(head, bones[b]), Centre = c, Residual = res };
                _eyes.Add(eye);
                sb.Append($"{bones[b]}: centre {c * 100f:F2} cm over {frames} frames, fit {res * 1000f:0.00} mm{(eye.T == null ? " (object not made yet)" : "")}; ");
                // CCC 0.4.4: every eye object turns, not the first two (RE heads have an eye and its iris on one centre: the left
                // eye and its iris were taken as the two eyes, so the right eye never followed)
                if (_eyes.Count == 6) break;
            }
            _searched = true;
            Status = _eyes.Count + " eye(s): " + sb;
            if (CccLog.On) CccPlugin.Log.LogInfo($"Head Tracking eyes on '{tree.parent.name}': {Status}");
            if (_eyes.Count > 0) CccApi.Learn(tree.parent, 'H');
        }

        static Transform Child(Transform head, string name)
        {
            int childCount = head.childCount;
            for (int i = 0; i < childCount; i++)
            {
                var child = head.GetChild(i);
                if (child.name == name) return child;
            }
            return null;
        }

        internal static bool IsEyeball(string n)
        {
            var s = n.ToLowerInvariant();
            if (s.Contains("eyeball")) return true;
            if (!s.Contains("eye")) return false;
            foreach (var no in new[] { "lid", "lash", "brow", "bulge", "socket", "blink", "squint", "orbit", "corner", "bag", "eyes" })
                if (s.Contains(no)) return false;
            return true;
        }

        // least squares over every frame of every clip that moves this bone: (I - R) c = p
        static bool Solve(Transform tree, FaceClipInfo[] clips, int bone, out Vector3 centre, out float residual, out int used)
        {
            centre = default; residual = 0f; used = 0;
            double[,] m = new double[3, 3];
            double[] b = new double[3];
            var rows = new List<(Matrix4x4 A, Vector3 p)>();
            int childCount = tree.childCount;
            for (int c = 0; c < clips.Length && c + 1 < childCount; c++)
            {
                var info = clips[c];
                if (info == null) continue;
                var cb = info.bones;
                int frames = info.frames;
                float tscale = info.tscale;
                if (cb == null || frames <= 0) continue;
                int col = Array.IndexOf(cb, bone);
                if (col < 0) continue;
                byte[] raw;
                try { raw = Convert.FromBase64String(tree.GetChild(c + 1).name); } catch (Exception) { continue; }
                int nb = cb.Length;
                if (raw.Length != frames * nb * 12) continue;
                const float k = 1f / 32767f;
                for (int f = 0; f < frames; f++)
                {
                    int o = (f * nb + col) * 12;
                    float x = BitConverter.ToInt16(raw, o) * k, y = BitConverter.ToInt16(raw, o + 2) * k, z = BitConverter.ToInt16(raw, o + 4) * k;
                    float w = Mathf.Sqrt(Mathf.Max(0f, 1f - x * x - y * y - z * z));
                    var p = new Vector3(BitConverter.ToInt16(raw, o + 6), BitConverter.ToInt16(raw, o + 8), BitConverter.ToInt16(raw, o + 10)) * tscale;
                    var r = Matrix4x4.Rotate(new Quaternion(x, y, z, w));
                    var a = Matrix4x4.identity;
                    for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) a[i, j] = (i == j ? 1f : 0f) - r[i, j];
                    for (int i = 0; i < 3; i++)
                    {
                        for (int j = 0; j < 3; j++) { double s = 0; for (int l = 0; l < 3; l++) s += a[l, i] * a[l, j]; m[i, j] += s; }
                        double t = 0; for (int l = 0; l < 3; l++) t += a[l, i] * p[l]; b[i] += t;
                    }
                    rows.Add((a, p));
                }
            }
            used = rows.Count;
            if (rows.Count < 3) return false;
            if (!Solve3(m, b, out var sol)) return false;
            centre = new Vector3((float)sol[0], (float)sol[1], (float)sol[2]);
            double sum = 0;
            foreach (var (a, p) in rows)
            {
                var e = a.MultiplyVector(centre) - p;
                sum += e.sqrMagnitude;
            }
            residual = (float)Math.Sqrt(sum / rows.Count);
            return true;
        }

        static bool Solve3(double[,] m, double[] b, out double[] x)
        {
            x = new double[3];
            double det = m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]) + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
            double scale = Math.Abs(m[0, 0]) + Math.Abs(m[1, 1]) + Math.Abs(m[2, 2]);
            if (scale <= 0 || Math.Abs(det) < 1e-9 * scale * scale * scale) return false;
            for (int c = 0; c < 3; c++)
            {
                var n = (double[,])m.Clone();
                for (int r = 0; r < 3; r++) n[r, c] = b[r];
                x[c] = (n[0, 0] * (n[1, 1] * n[2, 2] - n[1, 2] * n[2, 1]) - n[0, 1] * (n[1, 0] * n[2, 2] - n[1, 2] * n[2, 0]) + n[0, 2] * (n[1, 0] * n[2, 1] - n[1, 1] * n[2, 0])) / det;
            }
            return true;
        }

        internal string Describe()
        {
            var sb = new System.Text.StringBuilder(Status);
            foreach (var e in _eyes) sb.Append($" | {e.Name}: {e.Yaw:0.0}/{e.Pitch:0.0} deg, off target {e.ErrorDeg:0.0} deg");
            return sb.ToString();
        }
    }
}
