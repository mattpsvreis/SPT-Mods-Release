using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace FemReshapeEverything
{
    /// <summary>
    /// Makes a CPU-readable copy of a mesh whose bundle was built without Read/Write, by reading its vertex and
    /// index buffers back from the GPU. Bone weights live in the vertex buffers, so they come along.
    /// </summary>
    internal static class GpuMeshCopy
    {
        private const MeshUpdateFlags Flags = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds |
                                              MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds;

        /// <summary>rigid: a mesh placed by its transform alone (a helmet, glasses), which has no bind poses.</summary>
        public static Mesh ReadableCopy(Mesh src, out string reason, bool rigid = false)
        {
            reason = null;
            Mesh copy = null;
            try
            {
                var bindposes = src.bindposes;
                if (!rigid && (bindposes == null || bindposes.Length == 0))
                {
                    reason = "not readable and has no bind poses";
                    return null;
                }

                copy = new Mesh { name = src.name, indexFormat = src.indexFormat };
                copy.SetVertexBufferParams(src.vertexCount, src.GetVertexAttributes());
                for (int s = 0; s < src.vertexBufferCount; s++)
                {
                    int stream = s;
                    byte[] data = Read(() => src.GetVertexBuffer(stream), () => src.vertexBufferTarget |= GraphicsBuffer.Target.Raw);
                    copy.SetVertexBufferData(Il2CppCompat.ToIl2Cpp(data), 0, 0, data.Length, stream, Flags);
                }

                byte[] indexBytes = Read(src.GetIndexBuffer, () => src.indexBufferTarget |= GraphicsBuffer.Target.Raw);
                if (src.indexFormat == IndexFormat.UInt16)
                {
                    var indices = new ushort[indexBytes.Length / 2];
                    Buffer.BlockCopy(indexBytes, 0, indices, 0, indices.Length * 2);
                    copy.SetIndexBufferParams(indices.Length, IndexFormat.UInt16);
                    copy.SetIndexBufferData(Il2CppCompat.ToIl2Cpp(indices), 0, 0, indices.Length, Flags);
                }
                else
                {
                    var indices = new uint[indexBytes.Length / 4];
                    Buffer.BlockCopy(indexBytes, 0, indices, 0, indices.Length * 4);
                    copy.SetIndexBufferParams(indices.Length, IndexFormat.UInt32);
                    copy.SetIndexBufferData(Il2CppCompat.ToIl2Cpp(indices), 0, 0, indices.Length, Flags);
                }

                copy.subMeshCount = src.subMeshCount;
                for (int i = 0; i < src.subMeshCount; i++)
                {
                    copy.SetSubMesh(i, src.GetSubMesh(i), Flags);
                }
                if (bindposes != null && bindposes.Length > 0)
                {
                    copy.bindposes = bindposes;
                }
                copy.bounds = src.bounds;
                if (src.blendShapeCount > 0 && !CopyShapes(src, copy, out reason))
                {
                    Object.Destroy(copy);
                    return null;
                }

                // A driver that hands back an empty buffer would give a mesh collapsed to the origin.
                var check = copy.vertices;
                bool any = false;
                for (int i = 0; i < check.Length && !any; i += 17)
                {
                    any = check[i] != Vector3.zero;
                }
                if (!any)
                {
                    reason = "not readable, and the GPU copy came back empty";
                    Object.Destroy(copy);
                    return null;
                }
                return copy;
            }
            catch (Exception ex)
            {
                reason = $"not readable, GPU copy failed: {ex.Message}";
                if (copy != null)
                {
                    Object.Destroy(copy);
                }
                return null;
            }
        }

        // One vertex of a shape in the mesh's blend shape buffer: its index, then position, normal and tangent deltas.
        private const int ShapeVertexBytes = 40;

        /// <summary>
        /// The mesh's own blend shapes (a head's face expressions), read back from its GPU blend shape buffer, added to the copy
        /// in the same order under the same names, so whatever plays them still finds them. Only one frame per shape.
        /// </summary>
        private static bool CopyShapes(Mesh src, Mesh copy, out string reason)
        {
            reason = null;
            int count = src.blendShapeCount;
            for (int s = 0; s < count; s++)
            {
                if (src.GetBlendShapeFrameCount(s) != 1)
                {
                    reason = "not readable and has blend shapes with in-between frames";
                    return false;
                }
            }
            byte[] data;
            try
            {
                data = Read(() => src.GetBlendShapeBuffer(BlendShapeBufferLayout.PerShape), () => { });
            }
            catch (Exception ex)
            {
                reason = $"not readable, its blend shapes could not be read back: {ex.Message}";
                return false;
            }
            int total = data.Length / ShapeVertexBytes;
            if (data.Length % ShapeVertexBytes != 0 || total == 0)
            {
                reason = $"not readable, its blend shape buffer has an unknown layout ({data.Length} bytes)";
                return false;
            }
            var starts = new int[count];
            var ends = new int[count];
            for (int s = 0; s < count; s++)
            {
                var range = src.GetBlendShapeBufferRange(s);
                starts[s] = (int)range.startIndex;
                ends[s] = (int)range.endIndex;
            }
            // The last vertex of each shape's range: given as the last one (inclusive) or one past it, told by how the
            // ranges meet each other and the end of the buffer.
            int past = -1;
            if (ends[count - 1] == total)
            {
                past = 0;
            }
            else if (ends[count - 1] == total - 1)
            {
                past = 1;
            }
            for (int s = 0; s + 1 < count && past >= 0; s++)
            {
                if (starts[s + 1] != ends[s] + past)
                {
                    past = -1;
                }
            }
            if (past < 0)
            {
                reason = "not readable, its blend shape ranges do not line up with the buffer";
                return false;
            }

            int n = src.vertexCount;
            var dv = new Vector3[n];
            var dn = new Vector3[n];
            var dt = new Vector3[n];
            for (int s = 0; s < count; s++)
            {
                int from = starts[s], to = ends[s] + past;
                for (int k = from; k < to; k++)
                {
                    int o = k * ShapeVertexBytes;
                    int v = BitConverter.ToInt32(data, o);
                    if (v < 0 || v >= n)
                    {
                        reason = "not readable, its blend shape buffer names vertices it does not have";
                        return false;
                    }
                    dv[v] = V3(data, o + 4);
                    dn[v] = V3(data, o + 16);
                    dt[v] = V3(data, o + 28);
                }
                copy.AddBlendShapeFrame(src.GetBlendShapeName(s), src.GetBlendShapeFrameWeight(s, 0), dv, dn, dt);
                for (int k = from; k < to; k++)
                {
                    int v = BitConverter.ToInt32(data, k * ShapeVertexBytes);
                    dv[v] = dn[v] = dt[v] = Vector3.zero;
                }
            }
            return true;
        }

        private static Vector3 V3(byte[] data, int o) =>
            new Vector3(BitConverter.ToSingle(data, o), BitConverter.ToSingle(data, o + 4), BitConverter.ToSingle(data, o + 8));

        /// <summary>Reads a GPU buffer; if the plain read fails, marks the mesh's buffers raw-readable and retries.</summary>
        private static byte[] Read(Func<GraphicsBuffer> get, Action makeRaw)
        {
            try
            {
                return ReadOnce(get);
            }
            catch (Exception)
            {
                makeRaw();
                return ReadOnce(get);
            }
        }

        private static byte[] ReadOnce(Func<GraphicsBuffer> get)
        {
            // ReadBytes copies the mesh data and then releases the view. The mesh keeps its own buffers.
            return Il2CppCompat.ReadBytes(get());
        }
    }
}
