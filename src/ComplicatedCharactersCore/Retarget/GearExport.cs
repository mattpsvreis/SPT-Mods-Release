// Writes the gear a player wears as the game holds it, for the Blender add-on's example gear: each skinned piece with its vertices, triangles,
// bone weights and the bind of each bone (all in the mesh's own space, Unity axes, with that space's place under the player's root), and each rigid piece with its vertices and where it sits
// on the game bone above it. Read only the game's own placement: run it on a body that is not retargeted. Test only (export=1 in the test cfg).
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using EFT;
using UnityEngine;

namespace RetargetProto
{
    public static class GearExport
    {
        const string E = "Base Human";
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        public static void Write(Player p, string path)
        {
            var sb = new StringBuilder();
            var root = p.PlayerBody.transform;
            int pieces = 0;
            sb.Append("{\"player\":\"").Append(p.name).Append("\",\"pieces\":[");
            var done = new HashSet<Renderer>();
            foreach (var view in p.PlayerBody.SlotViews.GetValuesEnumerator())
            {
                if (view == null) continue;
                string slot = view.EquipmentSlot.ToString();
                string tpl = view.ContainedItem?.Value?.TemplateId.ToString();
                var parts = new List<GameObject>();
                if (view.Dresses != null) foreach (var d in view.Dresses) if (d != null) parts.Add(d.gameObject);
                if (view.Model != null) parts.Add(view.Model);
                foreach (var go in parts)
                    foreach (var r in go.GetComponentsInChildren<Renderer>(false))
                    {
                        if (!done.Add(r) || !r.enabled || r.name.Contains("SHADOW")) continue;
                        // the drop and shadow meshes wait far away; only what is near the player is worn
                        var at = r is SkinnedMeshRenderer s0 ? s0.rootBone : r.transform;
                        if (at == null || (at.position - root.position).sqrMagnitude > 25f) continue;
                        string piece = r is SkinnedMeshRenderer s ? Skinned(s, root) : Rigid(r);
                        if (piece == null) continue;
                        if (pieces++ > 0) sb.Append(',');
                        sb.Append("{\"slot\":\"").Append(slot).Append("\",\"template\":\"").Append(tpl).Append("\",\"name\":\"").Append(r.name).Append("\",").Append(piece).Append('}');
                    }
            }
            // the body under the gear, for the add-on's reference (vanilla clothes give the game's own body and head)
            foreach (var kv in p.PlayerBody.BodySkins)
            {
                if (kv.Value == null) continue;
                foreach (var r in kv.Value.GetRenderers())
                {
                    if (!(r is SkinnedMeshRenderer s) || !done.Add(r) || !r.enabled || r.name.Contains("SHADOW")) continue;
                    string piece = Skinned(s, root);
                    if (piece == null) continue;
                    if (pieces++ > 0) sb.Append(',');
                    sb.Append("{\"slot\":\"Body").Append(kv.Key).Append("\",\"template\":\"\",\"name\":\"").Append(r.name).Append("\",").Append(piece).Append('}');
                }
            }
            sb.Append("]}");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, sb.ToString());
            RetargetPlugin.Log.LogInfo($"gear export: {pieces} pieces of {p.name} to {Path.GetFileName(path)}");
        }

        static string Skinned(SkinnedMeshRenderer s, Transform root)
        {
            var mesh = MeshRead.Readable(s.sharedMesh, $"gear export {s.name}");
            if (mesh == null) return null;
            // the mesh's own space is not the player's (EFT meshes stand Z up in it): where it sits under the player's root
            var toRoot = root.worldToLocalMatrix * s.transform.localToWorldMatrix;
            var sb = new StringBuilder("\"kind\":\"skinned\",\"to_root\":[");
            for (int i = 0; i < 16; i++) { if (i > 0) sb.Append(','); sb.Append(F(toRoot[i % 4, i / 4])); }
            sb.Append("],\"bones\":[");
            var bones = s.bones;
            var binds = mesh.bindposes;
            for (int i = 0; i < bones.Length; i++)
            {
                if (i > 0) sb.Append(',');
                // the bone's bind, in the mesh's space: where the bone stood when the item was skinned
                var m = i < binds.Length ? binds[i].inverse : Matrix4x4.identity;
                sb.Append("{\"name\":\"").Append(bones[i] != null ? bones[i].name : "")
                  .Append("\",\"parent\":\"").Append(bones[i] != null && bones[i].parent != null ? bones[i].parent.name : "").Append("\",\"at\":");
                V(sb, m.GetColumn(3)); sb.Append(",\"rot\":"); Q(sb, m.rotation); sb.Append('}');
            }
            sb.Append("],");
            Mesh(sb, mesh);
            sb.Append(",\"weights\":[");
            var w = mesh.boneWeights;
            for (int i = 0; i < w.Length; i++)
            {
                if (i > 0) sb.Append(',');
                var b = w[i];
                sb.Append(b.boneIndex0).Append(',').Append(F(b.weight0)).Append(',').Append(b.boneIndex1).Append(',').Append(F(b.weight1)).Append(',')
                  .Append(b.boneIndex2).Append(',').Append(F(b.weight2)).Append(',').Append(b.boneIndex3).Append(',').Append(F(b.weight3));
            }
            sb.Append(']');
            return sb.ToString();
        }

        static string Rigid(Renderer r)
        {
            var f = r.GetComponent<MeshFilter>();
            var mesh = MeshRead.Readable(f != null ? f.sharedMesh : null, $"gear export {r.name}");
            if (mesh == null) return null;
            Transform bone = r.transform.parent;
            while (bone != null && !bone.name.StartsWith(E)) bone = bone.parent;
            if (bone == null) { RetargetPlugin.Log.LogInfo($"gear export: {r.name} hangs under no game bone, left out"); return null; }
            // where it sits on that bone, whatever the pose
            var m = bone.worldToLocalMatrix * r.transform.localToWorldMatrix;
            var sb = new StringBuilder("\"kind\":\"rigid\",\"bone\":\"").Append(bone.name).Append("\",\"on_bone\":[");
            for (int i = 0; i < 16; i++) { if (i > 0) sb.Append(','); sb.Append(F(m[i % 4, i / 4])); }
            sb.Append("],");
            Mesh(sb, mesh);
            return sb.ToString();
        }

        static void Mesh(StringBuilder sb, Mesh mesh)
        {
            sb.Append("\"verts\":[");
            var v = mesh.vertices;
            for (int i = 0; i < v.Length; i++) { if (i > 0) sb.Append(','); sb.Append(F(v[i].x)).Append(',').Append(F(v[i].y)).Append(',').Append(F(v[i].z)); }
            sb.Append("],\"tris\":[");
            var t = mesh.triangles;
            for (int i = 0; i < t.Length; i++) { if (i > 0) sb.Append(','); sb.Append(t[i]); }
            sb.Append(']');
        }

        static void V(StringBuilder sb, Vector4 v) => sb.Append('[').Append(F(v.x)).Append(',').Append(F(v.y)).Append(',').Append(F(v.z)).Append(']');
        static void Q(StringBuilder sb, Quaternion q) => sb.Append('[').Append(F(q.x)).Append(',').Append(F(q.y)).Append(',').Append(F(q.z)).Append(',').Append(F(q.w)).Append(']');
        static string F(float x) => x.ToString("0.#####", C);
    }
}
