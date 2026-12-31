// CCC 1.0.8: Fem Reshape's gear fit puts its own copy of a worn item's mesh on the item's skin, made from whatever mesh it found
// there, which can be one of CCC's gear copies (the conformed vest, the head-fitted face cover), and frees its older copies itself.
// CCC used to take the mesh on the skin as the item's own and put its own mesh back only when the skin still showed it, then free
// its copy anyway: with Fem's copy standing on CCC's, the item was left drawing a freed mesh and vanished when either let go.
using System;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace RetargetProto
{
    internal static class FemMeshes
    {
        static bool _looked;
        static Func<Mesh, Mesh> _baseOf;

        static void Look()
        {
            if (_looked) return;
            _looked = true;
            try
            {
                if (!IL2CPPChainloader.Instance.Plugins.TryGetValue("com.trappuss.femreshapeeverything", out var info) || info.Instance == null) return;
                var t = info.Instance.GetType().Assembly.GetType("FemReshapeEverything.GearFit", false);
                var m = t?.GetMethod("BaseOf", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(Mesh) }, null);
                if (m != null && m.ReturnType == typeof(Mesh)) _baseOf = (Func<Mesh, Mesh>)Delegate.CreateDelegate(typeof(Func<Mesh, Mesh>), m);
            }
            catch (Exception e) { RetargetPlugin.Log.LogInfo("Fem Reshape's gear fit copies can't be told apart: " + e.Message); }
        }

        /// <summary>The mesh Fem Reshape's gear fit made this copy from, or the mesh itself when it is not one of its copies.</summary>
        public static Mesh BaseOf(Mesh mesh)
        {
            Look();
            if (mesh == null || _baseOf == null) return mesh;
            try { var b = _baseOf(mesh); return b != null ? b : mesh; }
            catch { return mesh; }
        }

        /// <summary>
        /// The item's own mesh back on its skin when the skin shows CCC's copy, a Fem copy made from it, or a freed mesh, and the
        /// copy freed once no skin of these shows it. A skin showing a mesh of another kind is left as it is.
        /// </summary>
        public static void PutBack(SkinnedMeshRenderer skin, Mesh own, Mesh copy)
        {
            if (skin != null && own != null)
            {
                var now = skin.sharedMesh;
                if (now == null || (copy != null && (now == copy || BaseOf(now) == copy))) skin.sharedMesh = own;
            }
            if (copy != null && (skin == null || skin.sharedMesh != copy)) UnityEngine.Object.Destroy(copy);
        }
    }
}
