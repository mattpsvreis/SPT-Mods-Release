// Physics module of Complicated Characters Core (moved from the Character Physics plugin 0.2.11 in CCC 0.2.0).
// 0.2.0: physics for anything that is not skinned to a character's skeleton: a weapon, a weapon part, rigid gear.
// The game takes these from its pools (EFT.AssetsManager.AssetPoolObject), so the plugin looks at each object it hands out.
// The in-place form: the prefab's own DB_ / DBC_ / DBS_ objects stay where they are and are what swings; meshes parented to
// them, or skinned to them, follow. A physics object with the settings ({json}, no "@" markers) sits directly under the
// pool object, or under one of its children (a weapon's model sits under its container). A prefab without one costs a look
// at its children and nothing more.
//
// Without the plugin, or with it switched off, the bones stay at rest and the object looks as authored.
using Exception = System.Exception;
using System.Collections.Generic;
using UnityEngine;
using CharacterPhysics;

namespace ComplicatedCharactersCore.Physics
{
    [DefaultExecutionOrder(32000)]
    public class PhysicsHost : MonoBehaviour
    {
        PhysicsSim _sim;
        Renderer[] _renderers;
        Vector3 _lastRoot;
        bool _haveRoot, _wasOn = true;
        float _accum, _nextLook, _begun;
        bool _parked;   // 0.2.11: snapped to rest while unseen or far, not stepped until seen and near again
        int _errors;    // 0.2.11: at 10 the host turns itself off
        // 0.2.11: pool objects found without the in-place form, by instance: asked again, they are not searched again
        static readonly HashSet<int> _without = new HashSet<int>();
        static bool _sceneHooked;   // CCC 1.0.8
        float _lastError;           // CCC 1.0.8: when the last throw was
        bool _wasPaused;            // CCC 1.0.8
        EFT.Player _owner;          // CCC 1.0.14: who holds or wears it, looked up again every 2 s (pool objects change hands)
        float _ownerLook;

        bool BotOff()
        {
            if (Time.unscaledTime >= _ownerLook) { _ownerLook = Time.unscaledTime + 2f; _owner = GetComponentInParent<EFT.Player>(); }
            return _owner != null && !Detail.BotAllowed(_owner);
        }

        /// <summary>The pool object was handed out: start its host, when it has the in-place form.</summary>
        public static void Got(Component pool)
        {
            // CCC 1.0.8: the list of objects without the form is checked first (no component look for them), and emptied
            // when the scene changes
            if (!_sceneHooked)
            {
                _sceneHooked = true;
                UnityEngine.SceneManagement.SceneManager.activeSceneChanged += (a, b) => _without.Clear();
            }
            int id = pool.GetInstanceID();
            if (_without.Contains(id)) return;
            var host = pool.GetComponent<PhysicsHost>();
            if (host != null) { host.Begin(); return; }
            var tree = FindInPlaceTree(pool.transform);
            if (tree == null) { _without.Add(id); return; }
            var data = PhysicsData.Read(tree);
            if (data == null) { PhysicsPlugin.Log.LogWarning($"{pool.name}: {tree.name} without settings - left at rest"); return; }
            host = pool.gameObject.AddComponent<PhysicsHost>();
            host.Build(data);
            host.Begin();
        }

        /// <summary>The pool object goes back: its bones at rest, nothing simulated while it waits.</summary>
        public static void Returned(Component pool)
        {
            var host = pool.GetComponent<PhysicsHost>();
            if (host == null) return;
            host._sim?.Rest();
            host.enabled = false;
        }

        static Transform FindInPlaceTree(Transform root)
        {
            var tree = PhysicsData.FindTree(root);
            if (tree != null) return IsInPlace(tree) ? tree : null;
            for (int i = 0; i < root.childCount; i++)
            {
                tree = PhysicsData.FindTree(root.GetChild(i));
                if (tree != null && IsInPlace(tree)) return tree;
            }
            return null;
        }

        static bool IsInPlace(Transform tree)
        {
            for (int i = 0; i < tree.childCount; i++)
                if (tree.GetChild(i).name.StartsWith("@")) return false;     // the skinned form: PhysicsRig takes it
            return true;
        }

        void Build(PhysicsData data)
        {
            _sim = new PhysicsSim(data, PhysicsPlugin.DefaultCone.Value);
            Walk(transform, true);
            _sim.Finish(data);
            _sim.MeasureBind(t => t.localToWorldMatrix, 1f);   // 0.2.3: the prefab's pose when first seen is its rest pose
            _renderers = GetComponentsInChildren<Renderer>(true);
            if (PhysicsPlugin.LogBuild.Value)
                PhysicsPlugin.Log.LogInfo($"{name}: in place, {_sim.Parts.Count} particle(s), {_sim.Caps.Count} collider(s), {_sim.Ropes.Count} link(s)");
        }

        void Walk(Transform t, bool top)
        {
            for (int i = 0; i < t.childCount; i++)
            {
                var c = t.GetChild(i);
                if (PhysicsData.IsTreeName(c.name)) continue;
                if (PhysicsSim.IsDb(c.name)) { _sim.AddChain(c, t); continue; }   // its own chain: AddChain walks below it
                if (PhysicsSim.IsCollider(c.name) && !c.name.EndsWith("_end", System.StringComparison.OrdinalIgnoreCase)) { _sim.AddColliderEnd(c); continue; }
                if (!top && PhysicsData.FindTree(c) != null) continue;           // a part with a host of its own
                Walk(c, false);
            }
        }

        void Begin()
        {
            _haveRoot = false;
            _wasOn = true;
            _accum = 0f;
            _parked = false;
            _begun = Time.unscaledTime;
            _sim?.Rest();
            _errors = 0;   // CCC 1.0.8: handed out again, it gets another go
            _wasPaused = false;
            _ownerLook = 0f;   // CCC 1.0.14: handed out again, its owner is looked up afresh
            enabled = true;
        }

        void LateUpdate()
        {
            try { Tick(); }
            catch (Exception e)
            {
                // CCC 1.0.8: the count starts again after 30 s without a throw, so a few throws over a long session don't add up
                if (_errors > 0 && Time.unscaledTime - _lastError > 30f) _errors = 0;
                _lastError = Time.unscaledTime;
                if (++_errors == 1) PhysicsPlugin.Log.LogWarning($"{name}: physics failed: {e.GetType().Name}: {e.Message}");
                if (_errors >= 10)
                {
                    PhysicsPlugin.Log.LogWarning($"{name}: physics failed 10 times, this object's physics is off");
                    try { _sim?.Rest(); } catch (Exception) { }   // CCC 1.0.8: its bones left at rest, not bent
                    enabled = false;
                }
            }
        }

        void Tick()
        {
            if (_sim == null) return;
            if (!PhysicsPlugin.On.Value || CccApi.MasterOff || BotOff())   // CCC 1.0.9: the master switch as well   // CCC 1.0.14: bots while Bots is off
            {
                if (_wasOn) { _sim.Rest(); _parked = false; }
                _wasOn = false;
                return;
            }
            _wasOn = true;

            Vector3 root = transform.position;
            // CCC 1.0.8: paused, no move is handed on (it piled up and whipped the chains on going on); the first frame after
            // a pause starts the sim again from where its bones are shown, standing still
            bool paused = CccApi.Paused;
            Vector3 move = _haveRoot && !paused ? root - _lastRoot : Vector3.zero;
            bool jump = move.sqrMagnitude > 4f;
            _lastRoot = root;
            _haveRoot = true;
            if (_wasPaused && !paused) _sim.Reseat();
            _wasPaused = paused;

            float dt = paused ? 0f : Mathf.Min(Time.deltaTime, 0.1f);   // paused: the chains hold where they are
            _accum += dt * PhysicsSim.Rate;
            int steps = Mathf.Clamp((int)_accum, 0, 3);
            _accum = Mathf.Min(_accum - steps, 1f);

            bool seen = false;
            foreach (var r in _renderers) if (r != null && r.isVisible) { seen = true; break; }
            // a weapon's parts are put on after the pool hands it out; 0.2.11: looked for every second for the first 10 s
            // after that, then every 10 s
            if (!seen && Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + (Time.unscaledTime - _begun < 10f ? 1f : 10f);
                _renderers = GetComponentsInChildren<Renderer>(true);
            }
            var cam = Camera.main;
            float maxD = PhysicsPlugin.MaxDistance.Value;
            bool near = cam == null || (cam.transform.position - root).sqrMagnitude < maxD * maxD;
            bool away = !seen || !near;
            if (away && _parked) { HostTest.Measure(this, _sim, seen, near, _renderers.Length); return; }
            _sim.Step(steps, move, jump || away || _parked || !_sim.Settled, PhysicsPlugin.CurrentSettings(), _accum);
            _parked = away;
            HostTest.Measure(this, _sim, seen, near, _renderers.Length);
        }
    }

    /// <summary>
    /// A test of the in-place form on a game weapon, off by default ("Debug" in the config): each weapon handed out gets a short
    /// chain with a small cube on its end, and the log says what the pools hand out and how far the chain swings.
    /// </summary>
    static class HostTest
    {
        const string Json = "{\"format\":1,\"record\":\"test\",\"model\":\"test\",\"bones\":[" +
                            "{\"name\":\"DB_test_0\",\"mode\":\"swing\",\"sim\":[0.1,0.05,0.1,-1,-1]}," +
                            "{\"name\":\"DB_test_1\",\"mode\":\"swing\",\"sim\":[0.1,0.05,0.1,-1,-1]}]}";
        static readonly HashSet<string> Seen = new HashSet<string>();
        static float _next, _worst;

        public static void Pool(Component pool)
        {
            if (!PhysicsPlugin.TestHost.Value) return;
            string type = pool.GetType().Name;
            bool dress = pool.GetComponent("Dress") != null, skin = pool.GetComponentInChildren(PhysicsPlugin.SkinType, true) != null;
            if (Seen.Add(type + dress + skin))
                PhysicsPlugin.Log.LogInfo($"[test] pool hands out {type} (Dress: {dress}, Skin: {skin}), e.g. {pool.name}");
            if (type != "WeaponPrefab" || PhysicsData.FindTree(pool.transform) != null) return;

            var tree = new GameObject(PhysicsData.TreeName).transform;
            tree.SetParent(pool.transform, false);
            new GameObject(Json).transform.SetParent(tree, false);
            var a = new GameObject("DB_test_0").transform;
            a.SetParent(pool.transform, false);
            a.localPosition = new Vector3(0f, 0f, 0f);
            var b = new GameObject("DB_test_1").transform;
            b.SetParent(a, false);
            b.localPosition = new Vector3(0f, -0.12f, 0f);
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var col = cube.GetComponent("BoxCollider");
            if (col != null) Object.Destroy(col);
            cube.transform.SetParent(b, false);
            cube.transform.localScale = Vector3.one * 0.03f;
            var gunRenderer = pool.GetComponentInChildren<MeshRenderer>(true);
            if (gunRenderer != null) cube.GetComponent<MeshRenderer>().sharedMaterial = gunRenderer.sharedMaterial;
        }

        public static void Measure(PhysicsHost host, PhysicsSim sim, bool seen, bool near, int renderers)
        {
            if (!PhysicsPlugin.TestHost.Value) return;
            foreach (var p in sim.Parts) if (p.Sim) _worst = Mathf.Max(_worst, (p.P - p.Target).magnitude);
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1f;
            PhysicsPlugin.Log.LogInfo($"[test] {host.name}: largest offset from rest in the last second {_worst * 1000f:F1} mm, {sim.Parts.Count} particle(s), seen {seen}, near {near}, {renderers} renderer(s)");
            _worst = 0f;
        }
    }
}
