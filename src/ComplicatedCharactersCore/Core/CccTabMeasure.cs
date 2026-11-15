// Test only (the test aid's "measure" ask): a worn item's cups and her hair beside them, the same way with the retarget on or off. The frame
// is her drawn head's own: origin her head joint, up from her neck joint, ahead toward her eye joints, in metres of the world; on and off
// draw the same head mesh, so its joints are the same marks on her.
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace ComplicatedCharactersCore
{
    internal static partial class CccTab
    {
        internal static string TestMeasure(string spec)
        {
            var parts = spec.Split('|');
            if (parts.Length != 2) return "ask is <item name part>|<head mesh name part>";
            var body = ActiveBody();
            if (body == null) return "no body";
            var at = body.transform.position;
            bool Shown(Renderer r) => r != null && r.enabled && r.gameObject.activeInHierarchy && !r.forceRenderingOff && (r.transform.position - at).sqrMagnitude < 9f;
            var sb = new StringBuilder();
            var heads = Object.FindObjectsOfType<SkinnedMeshRenderer>().Where(s => s.sharedMesh != null && s.sharedMesh.name.Contains(parts[1]) && (s.transform.position - at).sqrMagnitude < 9f).ToList();
            sb.Append("heads " + string.Join(", ", heads.Select(s => $"{s.name}/{s.sharedMesh.name}{(Shown(s) ? " shown" : " hidden")}")));
            var h = heads.FirstOrDefault(Shown);
            if (h == null) return sb + "; no head shown";
            var bones = h.bones;
            var sum = new float[bones.Length];
            foreach (var w in h.sharedMesh.boneWeights)
            {
                if (w.boneIndex0 >= 0 && w.boneIndex0 < sum.Length) sum[w.boneIndex0] += w.weight0;
                if (w.boneIndex1 >= 0 && w.boneIndex1 < sum.Length) sum[w.boneIndex1] += w.weight1;
            }
            int Best(System.Func<string, bool> name)
            {
                int best = -1;
                for (int i = 0; i < bones.Length; i++)
                    if (bones[i] != null && name(bones[i].name.ToLowerInvariant()) && (best < 0 || sum[i] > sum[best])) best = i;
                return best;
            }
            int hb = Best(n => n.Contains("head") && !n.Contains("top") && !n.Contains("end"));
            if (hb < 0) return sb + "; no head joint";
            var head = bones[hb];
            Transform neck = head.parent;
            int nb = Best(n => n.Contains("neck"));
            if (nb >= 0) neck = bones[nb];
            var eyes = bones.Where(b => b != null && b.name.ToLowerInvariant().Contains("eye") && !b.name.ToLowerInvariant().Contains("lid")
                                        && !b.name.ToLowerInvariant().Contains("brow") && !b.name.ToLowerInvariant().Contains("lash")).ToList();
            if (neck == null || eyes.Count == 0) return sb + $"; no neck ({neck?.name}) or eyes ({eyes.Count})";
            var o = head.position;
            var up = (o - neck.position).normalized;
            var e = eyes.Aggregate(Vector3.zero, (s, b) => s + b.position) / eyes.Count;
            var ahead = Vector3.ProjectOnPlane(e - o, up).normalized;
            var across = Vector3.Cross(up, ahead);
            Vector3 F(Vector3 w) { var q = w - o; return new Vector3(Vector3.Dot(q, across), Vector3.Dot(q, up), Vector3.Dot(q, ahead)); }
            sb.Append($"; frame: head {head.name}, neck {neck.name}, {eyes.Count} eye joints, eyes at {F(e).y * 1000f:0} up {F(e).z * 1000f:0} ahead mm");

            var item = new List<Vector3>();
            var names = new List<string>();
            foreach (var r in Object.FindObjectsOfType<MeshRenderer>())
            {
                if (!r.name.Contains(parts[0]) || !Shown(r)) continue;
                var f = r.GetComponent<MeshFilter>();
                var v = f != null ? RetargetProto.MeshRead.Positions(f.sharedMesh) : null;
                if (v == null) continue;
                names.Add(r.name);
                var m = r.localToWorldMatrix;
                var tris = RetargetProto.MeshRead.Triangles(f.sharedMesh) ?? new int[0];
                var w = v.Select(p => F(m.MultiplyPoint3x4(p))).ToArray();
                item.AddRange(w);
                for (int t = 0; t + 2 < tris.Length; t += 3) RetargetProto.GearFit.SampleForTest(item, w[tris[t]], w[tris[t + 1]], w[tris[t + 2]]);
            }
            sb.Append($"; item {string.Join(", ", names)}");
            var baked = new Mesh();
            try
            {
                h.BakeMesh(baked, true);
                var toWorld = Matrix4x4.TRS(h.transform.position, h.transform.rotation, Vector3.one);
                var pts = baked.vertices.Select(p => F(toWorld.MultiplyPoint3x4(p))).ToArray();
                var readable = RetargetProto.MeshRead.Readable(h.sharedMesh, "test measure");
                sb.Append($"; head mesh {h.sharedMesh.name}, {pts.Length} vertices; ");
                sb.Append(RetargetProto.GearFit.MeasureCups(item, pts, readable, h.sharedMaterials));
            }
            finally { Object.Destroy(baked); }
            return sb.ToString();
        }
    }
}
