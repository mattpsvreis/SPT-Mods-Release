// 0.1.7 fx attach: effects a part carries (EFT Tools 1.78.0 AddPrefabFx: point lights "fx_light_N", heat haze spheres
// "fx_haze_N", children of the part's prefab root) follow the wearer's bones. Each such effect holds a child named
// "fx_bone=<bone name>" whose localPosition is the effect's point in that bone's bind frame (bind pose x point, so it
// moves exactly like a vertex skinned 100 % to the bone). Generic: any part, any character; a part without such effects
// is left alone.
// At Skin.ApplySkin (the game has bound the part to its wearer's skeleton) each effect is re-parented to the wearer's bone
// of that name at that point. Skin.Unskin puts them back on the part's root; when the part is turned off its effects go
// off with it, and when the part is destroyed its effects are destroyed too (they no longer sit under it).
using System.Collections.Generic;
using UnityEngine;

namespace ComplicatedCharactersCore.Faces
{
    public sealed class FxAttach : MonoBehaviour
    {
        public FxAttach(System.IntPtr pointer) : base(pointer) { }

        public const string Prefix = "fx_";
        public const string BoneTag = "fx_bone=";

        sealed class Item
        {
            public Transform Fx;
            public Transform Home;
            public string Bone;
            public Vector3 InBone, HomePos, HomeScale;
            public Quaternion HomeRot;
            public bool Attached;
        }

        readonly List<Item> _items = new List<Item>();
        bool _scanned;

        /// <summary>The fx effects under a part root, if any (one scan per root).</summary>
        static bool HasFx(Transform root)
        {
            for (int i = 0; i < root.childCount; i++)
                if (Tag(root.GetChild(i)) != null) return true;
            return false;
        }

        static Transform Tag(Transform fx)
        {
            if (fx == null || !fx.name.StartsWith(Prefix)) return null;
            for (int i = 0; i < fx.childCount; i++)
                if (fx.GetChild(i).name.StartsWith(BoneTag)) return fx.GetChild(i);
            return null;
        }

        /// <summary>Called from the ApplySkin postfix: the part's renderer (skinned to the wearer) under its root.</summary>
        public static void OnApplySkin(Component skin, SkinnedMeshRenderer smr)
        {
            var root = skin.transform.parent;
            if (root == null) return;
            var fa = root.GetComponent<FxAttach>();
            if (fa == null)
            {
                if (!HasFx(root)) return;
                fa = root.gameObject.AddComponent<FxAttach>();
            }
            fa.Attach(smr);
        }

        public static void OnUnskin(Component skin)
        {
            var root = skin != null ? skin.transform.parent : null;
            var fa = root != null ? root.GetComponent<FxAttach>() : null;
            if (fa != null) fa.Release();
        }

        void Scan()
        {
            if (_scanned) return;
            _scanned = true;
            for (int i = 0; i < transform.childCount; i++)
            {
                var fx = transform.GetChild(i);
                var tag = Tag(fx);
                if (tag == null) continue;
                _items.Add(new Item
                {
                    Fx = fx, Home = transform, Bone = tag.name.Substring(BoneTag.Length), InBone = tag.localPosition,
                    HomePos = fx.localPosition, HomeRot = fx.localRotation, HomeScale = fx.localScale
                });
            }
        }

        SkinnedMeshRenderer _smr;   // CCC 1.0.9: the renderer last attached to, for Reattach

        /// <summary>CCC 1.0.9: on the bones of the renderer they were last attached to again, after a Release.</summary>
        internal void Reattach() { if (_smr != null) Attach(_smr); }

        void Attach(SkinnedMeshRenderer smr)
        {
            _smr = smr;
            Scan();
            int done = 0, missing = 0;
            foreach (var it in _items)
            {
                if (it.Fx == null || it.Attached) continue;
                var bone = FindBone(smr, it.Bone);
                if (bone == null) { missing++; continue; }
                it.Fx.SetParent(bone, true);                       // keeps the effect's world scale
                it.Fx.position = bone.TransformPoint(it.InBone);
                it.Fx.gameObject.SetActive(isActiveAndEnabled);
                it.Attached = true;
                done++;
            }
            if (done > 0 && FacesPlugin.LogBuild.Value)
                FacesPlugin.Log.LogInfo($"{name}: {done} effect(s) attached to bones" + (missing > 0 ? $", {missing} waiting for a renderer with their bone" : ""));
        }

        /// <summary>The wearer's bone of that name: the renderer's own bones first, else under the skeleton's Root_Joint.</summary>
        static Transform FindBone(SkinnedMeshRenderer smr, string name)
        {
            var bones = smr != null ? smr.bones : null;
            if (bones == null) return null;
            Transform any = null;
            foreach (var b in bones)
            {
                if (b == null) continue;
                if (b.name == name) return b;
                any = any ?? b;
            }
            var top = any;
            while (top != null && top.name != "Root_Joint") top = top.parent;
            return top != null ? Find(top, name) : null;
        }

        static Transform Find(Transform t, string name)
        {
            if (t.name == name) return t;
            for (int i = 0; i < t.childCount; i++)
            {
                var r = Find(t.GetChild(i), name);
                if (r != null) return r;
            }
            return null;
        }

        /// <summary>Back on the part's root as built (the part is unbound from its wearer).</summary>
        public void Release()
        {
            foreach (var it in _items)
            {
                if (it.Fx == null || !it.Attached) continue;
                it.Fx.SetParent(it.Home, false);
                it.Fx.localPosition = it.HomePos; it.Fx.localRotation = it.HomeRot; it.Fx.localScale = it.HomeScale;
                it.Fx.gameObject.SetActive(true);
                it.Attached = false;
            }
        }

        void OnEnable()
        {
            foreach (var it in _items) if (it.Fx != null && it.Attached) it.Fx.gameObject.SetActive(true);
        }

        void OnDisable()
        {
            foreach (var it in _items) if (it.Fx != null && it.Attached) it.Fx.gameObject.SetActive(false);
        }

        void OnDestroy()
        {
            foreach (var it in _items) if (it.Fx != null && it.Attached) Destroy(it.Fx.gameObject);
        }
    }
}
