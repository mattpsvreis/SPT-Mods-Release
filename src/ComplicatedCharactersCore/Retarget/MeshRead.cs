// A mesh's positions and triangles: the CPU copy when the mesh is readable, otherwise read back from its GPU buffers. EFT's newer helmets
// ship without a CPU copy (the 0.3.9 random-loadout bench: all three helmets "no readable mesh"), so the hair tuck and auto fit skipped them
// and her hair came through the back of the helmet.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RetargetProto
{
    static class MeshRead
    {
        // A readable version of a mesh: itself, or a copy read back from the GPU (kept while the mesh lives). Null when neither works, with
        // a warning once per mesh naming who wanted it. RE4 Ada's and Ashley's heads ship without a CPU copy, and the hair tuck skipped them
        // without a word: her hair came through the bandana and headset under retarget.
        static readonly Dictionary<Mesh, Mesh> _copies = new Dictionary<Mesh, Mesh>();
        static readonly HashSet<string> _warned = new HashSet<string>();
        public static Mesh Readable(Mesh m, string who)
        {
            if (m == null) return null;
            if (m.isReadable) return m;
            if (_copies.TryGetValue(m, out var copy)) return copy;
            // CCC 1.0.8: copies of meshes since unloaded are freed on every new read, not only once 32 were kept (up to 31 stayed for good)
            if (_copies.Count > 0)
                foreach (var k in new List<Mesh>(_copies.Keys))
                    if (k == null) { if (_copies[k] != null) UnityEngine.Object.Destroy(_copies[k]); _copies.Remove(k); }
            copy = ReadableCopy(m, out string why);
            _copies[m] = copy;
            if (copy == null) { if (_warned.Add(who + "|" + m.name)) RetargetPlugin.Log.LogWarning($"{who}: {m.name} {why}, left as it is"); }
            else RetargetPlugin.Log.LogInfo($"{who}: {m.name} is not readable, read back from the GPU ({copy.vertexCount} vertices, {copy.blendShapeCount} shapes)");
            return copy;
        }

        // a mesh that could not be read: a warning once per mesh and asker, never a silent skip
        public static void Unread(Mesh m, string who, string what)
        {
            if (m != null && _warned.Add(who + "|" + m.name)) RetargetPlugin.Log.LogWarning($"{who}: {m.name} could not be read, {what}");
        }

        const MeshUpdateFlags Quiet = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds |
                                      MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds;

        // the mesh rebuilt from its GPU vertex and index buffers (the bone weights are in the vertex buffers), with its bind poses and its
        // blend shapes in the same order under the same names, so whatever plays them still finds them
        static Mesh ReadableCopy(Mesh src, out string why)
        {
            why = null;
            Mesh copy = null;
            try
            {
                copy = new Mesh { name = src.name, indexFormat = src.indexFormat };
                copy.SetVertexBufferParams(src.vertexCount, src.GetVertexAttributes());
                for (int s = 0; s < src.vertexBufferCount; s++)
                {
                    int stream = s;
                    byte[] data = Read(() => src.GetVertexBuffer(stream), () => src.vertexBufferTarget |= GraphicsBuffer.Target.Raw);
                    copy.SetVertexBufferData(data, 0, 0, data.Length, stream, Quiet);
                }
                byte[] ib = Read(src.GetIndexBuffer, () => src.indexBufferTarget |= GraphicsBuffer.Target.Raw);
                if (src.indexFormat == IndexFormat.UInt16)
                {
                    var idx = new ushort[ib.Length / 2];
                    Buffer.BlockCopy(ib, 0, idx, 0, idx.Length * 2);
                    copy.SetIndexBufferParams(idx.Length, IndexFormat.UInt16);
                    copy.SetIndexBufferData(idx, 0, 0, idx.Length, Quiet);
                }
                else
                {
                    var idx = new uint[ib.Length / 4];
                    Buffer.BlockCopy(ib, 0, idx, 0, idx.Length * 4);
                    copy.SetIndexBufferParams(idx.Length, IndexFormat.UInt32);
                    copy.SetIndexBufferData(idx, 0, 0, idx.Length, Quiet);
                }
                copy.subMeshCount = src.subMeshCount;
                for (int i = 0; i < src.subMeshCount; i++) copy.SetSubMesh(i, src.GetSubMesh(i), Quiet);
                var binds = src.bindposes;
                if (binds != null && binds.Length > 0) copy.bindposes = binds;
                copy.bounds = src.bounds;
                if (src.blendShapeCount > 0 && !CopyShapes(src, copy, out why)) { UnityEngine.Object.Destroy(copy); return null; }
                // a driver that hands back an empty buffer gives a mesh folded to its origin
                var check = copy.vertices;
                bool any = false;
                for (int i = 0; i < check.Length && !any; i += 17) any = check[i] != Vector3.zero;
                if (!any) { why = "is not readable, and its GPU copy came back empty"; UnityEngine.Object.Destroy(copy); return null; }
                return copy;
            }
            catch (Exception e)
            {
                why = $"is not readable, and its GPU copy failed: {e.Message}";
                if (copy != null) UnityEngine.Object.Destroy(copy);
                return null;
            }
        }

        // one vertex of a shape in the blend shape buffer: its index, then position, normal and tangent deltas
        const int ShapeBytes = 40;

        static bool CopyShapes(Mesh src, Mesh copy, out string why)
        {
            why = null;
            int count = src.blendShapeCount;
            for (int s = 0; s < count; s++)
                if (src.GetBlendShapeFrameCount(s) != 1) { why = "is not readable and has blend shapes with in-between frames"; return false; }
            byte[] data;
            try { data = Read(() => src.GetBlendShapeBuffer(BlendShapeBufferLayout.PerShape), () => { }); }
            catch (Exception e) { why = $"is not readable, and its blend shapes could not be read back: {e.Message}"; return false; }
            int total = data.Length / ShapeBytes;
            if (data.Length % ShapeBytes != 0 || total == 0) { why = $"is not readable, and its blend shape buffer has an unknown layout ({data.Length} bytes)"; return false; }
            var starts = new int[count];
            var ends = new int[count];
            for (int s = 0; s < count; s++)
            {
                var range = src.GetBlendShapeBufferRange(s);
                starts[s] = (int)range.startIndex;
                ends[s] = (int)range.endIndex;
            }
            // each range's end is its last vertex or one past it, told by how the ranges meet each other and the buffer's end
            int past = ends[count - 1] == total ? 0 : ends[count - 1] == total - 1 ? 1 : -1;
            for (int s = 0; s + 1 < count && past >= 0; s++) if (starts[s + 1] != ends[s] + past) past = -1;
            if (past < 0) { why = "is not readable, and its blend shape ranges do not line up with the buffer"; return false; }
            int n = src.vertexCount;
            var dv = new Vector3[n];
            var dn = new Vector3[n];
            var dt = new Vector3[n];
            for (int s = 0; s < count; s++)
            {
                int from = starts[s], to = ends[s] + past;
                for (int k = from; k < to; k++)
                {
                    int o = k * ShapeBytes;
                    int v = BitConverter.ToInt32(data, o);
                    if (v < 0 || v >= n) { why = "is not readable, and its blend shape buffer names vertices it does not have"; return false; }
                    dv[v] = V3(data, o + 4);
                    dn[v] = V3(data, o + 16);
                    dt[v] = V3(data, o + 28);
                }
                copy.AddBlendShapeFrame(src.GetBlendShapeName(s), src.GetBlendShapeFrameWeight(s, 0), dv, dn, dt);
                for (int k = from; k < to; k++)
                {
                    int v = BitConverter.ToInt32(data, k * ShapeBytes);
                    dv[v] = dn[v] = dt[v] = Vector3.zero;
                }
            }
            return true;
        }

        static Vector3 V3(byte[] d, int o) => new Vector3(BitConverter.ToSingle(d, o), BitConverter.ToSingle(d, o + 4), BitConverter.ToSingle(d, o + 8));

        // a GPU buffer's bytes; when the plain read fails, the mesh's buffers are marked raw-readable and it is read again
        static byte[] Read(Func<GraphicsBuffer> get, Action makeRaw)
        {
            try { return ReadOnce(get); }
            catch (Exception) { makeRaw(); return ReadOnce(get); }
        }

        static byte[] ReadOnce(Func<GraphicsBuffer> get)
        {
            using (var b = get())
            {
                var data = new byte[b.count * b.stride];
                b.GetData(data);
                return data;
            }
        }

        public static Vector3[] Positions(Mesh m)
        {
            if (m == null) return null;
            if (m.isReadable) return m.vertices;
            if (!m.HasVertexAttribute(VertexAttribute.Position)) return null;
            int stream = m.GetVertexAttributeStream(VertexAttribute.Position);
            int offset = m.GetVertexAttributeOffset(VertexAttribute.Position);
            var format = m.GetVertexAttributeFormat(VertexAttribute.Position);
            if (format != VertexAttributeFormat.Float32 && format != VertexAttributeFormat.Float16) return null;
            int n = m.vertexCount;
            byte[] raw;
            int stride;
            using (var buf = m.GetVertexBuffer(stream))
            {
                if (buf == null) return null;
                stride = buf.stride;
                raw = new byte[buf.count * stride];
                buf.GetData(raw);
            }
            var v = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                int o = i * stride + offset;
                if (o + (format == VertexAttributeFormat.Float32 ? 12 : 6) > raw.Length) return null;
                v[i] = format == VertexAttributeFormat.Float32
                    ? new Vector3(BitConverter.ToSingle(raw, o), BitConverter.ToSingle(raw, o + 4), BitConverter.ToSingle(raw, o + 8))
                    : new Vector3(Mathf.HalfToFloat(BitConverter.ToUInt16(raw, o)), Mathf.HalfToFloat(BitConverter.ToUInt16(raw, o + 2)), Mathf.HalfToFloat(BitConverter.ToUInt16(raw, o + 4)));
            }
            return v;
        }

        // one section's triangle indices, with its base vertex added: the CPU copy when it has them, otherwise the GPU index buffer
        public static int[] Section(Mesh m, int s)
        {
            if (m == null || s < 0 || s >= m.subMeshCount) return Array.Empty<int>();
            var d = m.GetSubMesh(s);
            if (d.topology != MeshTopology.Triangles || d.indexCount == 0) return Array.Empty<int>();
            if (m.isReadable)
            {
                var t = m.GetTriangles(s);
                if (t.Length > 0) return t;
            }
            byte[] raw;
            using (var buf = m.GetIndexBuffer())
            {
                if (buf == null) return Array.Empty<int>();
                raw = new byte[buf.count * buf.stride];
                buf.GetData(raw);
            }
            bool wide = m.indexFormat == IndexFormat.UInt32;
            var o = new int[d.indexCount];
            for (int k = 0; k < d.indexCount; k++)
            {
                int at = (d.indexStart + k) * (wide ? 4 : 2);
                if (at + (wide ? 4 : 2) > raw.Length) return Array.Empty<int>();
                o[k] = (wide ? (int)BitConverter.ToUInt32(raw, at) : BitConverter.ToUInt16(raw, at)) + d.baseVertex;
            }
            return o;
        }

        // every triangle list submesh's indices, with its base vertex added
        public static int[] Triangles(Mesh m)
        {
            if (m == null) return null;
            if (m.isReadable) return m.triangles;
            var tris = new List<int>();
            byte[] raw;
            using (var buf = m.GetIndexBuffer())
            {
                if (buf == null) return null;
                raw = new byte[buf.count * buf.stride];
                buf.GetData(raw);
            }
            bool wide = m.indexFormat == IndexFormat.UInt32;
            for (int s = 0; s < m.subMeshCount; s++)
            {
                var d = m.GetSubMesh(s);
                if (d.topology != MeshTopology.Triangles) continue;
                for (int k = 0; k < d.indexCount; k++)
                {
                    int at = (d.indexStart + k) * (wide ? 4 : 2);
                    if (at + (wide ? 4 : 2) > raw.Length) return tris.ToArray();
                    tris.Add((wide ? (int)BitConverter.ToUInt32(raw, at) : BitConverter.ToUInt16(raw, at)) + d.baseVertex);
                }
            }
            return tris.ToArray();
        }
    }
}
