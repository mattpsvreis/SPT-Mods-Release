using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// Reshape results on disk, so a mesh is only ever computed once per field file and settings. One file per mesh,
    /// named after the mesh, its vertex and bone counts and the settings; a hash of the mesh's contents inside makes
    /// sure a different mesh with the same name is never given the wrong result.
    /// Displacements are stored as 16-bit integers scaled to the largest one (a few micrometres of precision), region
    /// weights as bytes.
    /// </summary>
    internal static class FemCache
    {
        private const int Version = 10;
        public static string Directory;

        /// <summary>Main thread (reads the settings).</summary>
        public static string PathFor(string meshName, int vertexCount, int boneCount, bool gear)
        {
            if (string.IsNullOrEmpty(Directory))
            {
                return null;
            }
            return Path.Combine(Directory, $"{Sanitize(meshName)}_{vertexCount}_{boneCount}{(gear ? "_gear" : "")}{Suffix()}");
        }

        /// <summary>Ends every file name: the field file and the settings the results were made with.</summary>
        private static string Suffix()
        {
            float fadeStart = Plugin.FalloffStart.Value;
            float fadeEnd = Mathf.Max(Plugin.FalloffEnd.Value, fadeStart + 0.001f);
            ulong h = FemField.FileHash;
            h = Mix(h, (ulong)Version);
            h = Mix(h, Bits(fadeStart));
            h = Mix(h, Bits(fadeEnd));
            h = Mix(h, Bits(Plugin.RigidPartSize.Value));
            h = Mix(h, Bits(MeshBuilder.MaxScale));
            h = Mix(h, Plugin.BustDetail.Value ? 1UL : 0UL);
            string model = Plugin.BodyModelKey;
            if (model != null)
            {
                h = Mix(h, Hash(Encoding.UTF8.GetBytes(model)));
            }
            return $"_{h:x16}.femc";
        }

        public static bool Exists(string path)
        {
            if (path == null || !File.Exists(path))
            {
                return false;
            }
            Touch(path);
            return true;
        }

        /// <summary>Any thread. Marks a result as used (its write time), at most once a day, for DeleteUnused.</summary>
        private static void Touch(string path)
        {
            try
            {
                var now = DateTime.UtcNow;
                if (File.GetLastWriteTimeUtc(path) < now.AddDays(-1))
                {
                    File.SetLastWriteTimeUtc(path, now);
                }
            }
            catch (Exception)
            {
            }
        }

        public static ulong ContentHash(Vector3[] vertices, int indexCount, string[] boneNames)
        {
            ulong h = 14695981039346656037UL;
            foreach (var v in vertices)
            {
                h = Mix(h, Bits(v.x));
                h = Mix(h, Bits(v.y));
                h = Mix(h, Bits(v.z));
            }
            h = Mix(h, (ulong)indexCount);
            foreach (var name in boneNames)
            {
                foreach (char c in name ?? "")
                {
                    h = Mix(h, c);
                }
                h = Mix(h, 0xFF);
            }
            return h;
        }

        public static ulong Hash(byte[] data)
        {
            ulong h = 14695981039346656037UL;
            foreach (byte b in data)
            {
                h = Mix(h, b);
            }
            return h;
        }

        /// <summary>Any thread. Fills the job's results.</summary>
        public static bool TryLoad(string path, ulong contentHash, int vertexCount, Matrix4x4[] bindInverses, BuildJob job)
        {
            if (!File.Exists(path))
            {
                return false;
            }
            try
            {
                using (var r = new BinaryReader(new BufferedStream(File.OpenRead(path), 1 << 16)))
                {
                    if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "FEMC" || r.ReadInt32() != Version
                        || r.ReadUInt64() != contentHash || r.ReadInt32() != vertexCount)
                    {
                        return false;
                    }
                    var deltas = ReadVectors(r, vertexCount);
                    var normalDeltas = ReadVectors(r, vertexCount);
                    var bustDeltas = ReadVectors(r, vertexCount);
                    var bustNormals = ReadVectors(r, vertexCount);
                    bool hasTangents = r.ReadBoolean();
                    var tangentDeltas = hasTangents ? ReadVectors(r, vertexCount) : null;
                    var bustTangents = hasTangents ? ReadVectors(r, vertexCount) : null;
                    var regions = r.ReadBytes(vertexCount * Regions.Count);
                    if (regions.Length != vertexCount * Regions.Count)
                    {
                        return false;
                    }
                    int count = r.ReadInt32();
                    var parts = new List<RigidPart>(count);
                    for (int i = 0; i < count; i++)
                    {
                        var part = new RigidPart { Bone = r.ReadInt32() };
                        var bind = new Matrix4x4();
                        for (int k = 0; k < 16; k++)
                        {
                            bind[k] = r.ReadSingle();
                        }
                        part.Bind = bind;
                        part.BindInverse = part.Bone >= 0 && part.Bone < bindInverses.Length ? bindInverses[part.Bone] : Matrix4x4.identity;
                        part.Center = ReadVector(r);
                        part.TargetCenter = ReadVector(r);
                        part.Scale = r.ReadSingle();
                        part.Bounds = new Bounds(ReadVector(r), ReadVector(r));
                        part.Region = r.ReadInt32();
                        parts.Add(part);
                    }
                    // The halfway bust sculpt, at the end so files for fields without one are as before.
                    Vector3[] midDeltas = null, midNormals = null, midTangents = null;
                    if (job.Template.BustDelta != null && job.Template.BustMidDelta != null)
                    {
                        midDeltas = ReadVectors(r, vertexCount);
                        midNormals = ReadVectors(r, vertexCount);
                        midTangents = hasTangents ? ReadVectors(r, vertexCount) : null;
                    }
                    var sampleTri = new int[vertexCount];
                    var sampleBary = new Vector3[vertexCount];
                    var sampleFade = new float[vertexCount];
                    for (int i = 0; i < vertexCount; i++)
                    {
                        sampleTri[i] = r.ReadInt32();
                        sampleBary[i] = ReadVector(r);
                        sampleFade[i] = r.ReadSingle();
                    }
                    // The detail that stops at the made shape, last.
                    Vector3[] detailDeltas = null, detailNormals = null, detailTangents = null;
                    if (r.ReadBoolean())
                    {
                        detailDeltas = ReadVectors(r, vertexCount);
                        detailNormals = ReadVectors(r, vertexCount);
                        detailTangents = hasTangents ? ReadVectors(r, vertexCount) : null;
                    }
                    job.DetailDeltas = detailDeltas;
                    job.DetailNormals = detailNormals;
                    job.DetailTangents = detailTangents;
                    job.SampleTri = sampleTri;
                    job.SampleBary = sampleBary;
                    job.SampleFade = sampleFade;
                    job.Deltas = deltas;
                    job.NormalDeltas = normalDeltas;
                    job.BustDeltas = bustDeltas;
                    job.BustNormals = bustNormals;
                    job.TangentDeltas = tangentDeltas;
                    job.BustTangents = bustTangents;
                    job.BustMidDeltas = midDeltas;
                    job.BustMidNormals = midNormals;
                    job.BustMidTangents = midTangents;
                    job.Regions = regions;
                    job.Parts = parts;
                }
                Touch(path);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Any thread. Written to a temporary file first so a half-written file is never read.</summary>
        public static void Save(string path, ulong contentHash, BuildJob job)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var w = new BinaryWriter(new BufferedStream(File.Create(temp), 1 << 16)))
                {
                    w.Write(Encoding.ASCII.GetBytes("FEMC"));
                    w.Write(Version);
                    w.Write(contentHash);
                    w.Write(job.Deltas.Length);
                    WriteVectors(w, job.Deltas);
                    WriteVectors(w, job.NormalDeltas);
                    WriteVectors(w, job.BustDeltas);
                    WriteVectors(w, job.BustNormals);
                    w.Write(job.TangentDeltas != null);
                    if (job.TangentDeltas != null)
                    {
                        WriteVectors(w, job.TangentDeltas);
                        WriteVectors(w, job.BustTangents);
                    }
                    w.Write(job.Regions);
                    w.Write(job.Parts.Count);
                    foreach (var part in job.Parts)
                    {
                        w.Write(part.Bone);
                        for (int k = 0; k < 16; k++)
                        {
                            w.Write(part.Bind[k]);
                        }
                        WriteVector(w, part.Center);
                        WriteVector(w, part.TargetCenter);
                        w.Write(part.Scale);
                        WriteVector(w, part.Bounds.center);
                        WriteVector(w, part.Bounds.size);
                        w.Write(part.Region);
                    }
                    if (job.BustMidDeltas != null)
                    {
                        WriteVectors(w, job.BustMidDeltas);
                        WriteVectors(w, job.BustMidNormals);
                        if (job.TangentDeltas != null)
                        {
                            WriteVectors(w, job.BustMidTangents);
                        }
                    }
                    for (int i = 0; i < job.SampleTri.Length; i++)
                    {
                        w.Write(job.SampleTri[i]);
                        WriteVector(w, job.SampleBary[i]);
                        w.Write(job.SampleFade[i]);
                    }
                    w.Write(job.DetailDeltas != null);
                    if (job.DetailDeltas != null)
                    {
                        WriteVectors(w, job.DetailDeltas);
                        WriteVectors(w, job.DetailNormals);
                        if (job.TangentDeltas != null)
                        {
                            WriteVectors(w, job.DetailTangents);
                        }
                    }
                }
                // Replace swaps the files in one step, so a load at the same moment never finds the file missing.
                if (File.Exists(path))
                {
                    File.Replace(temp, path, null, true);
                }
                else
                {
                    File.Move(temp, path);
                }
            }
            catch (Exception)
            {
                // Another job wrote the same file at the same moment, or the disk is read-only: the result is still used.
                try
                {
                    File.Delete(temp);
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>Main thread. Deletes results made with another field file or other settings, and stray temp files.</summary>
        public static int DeleteStale()
        {
            if (string.IsNullOrEmpty(Directory) || !System.IO.Directory.Exists(Directory))
            {
                return 0;
            }
            string suffix = Suffix();
            int deleted = 0;
            foreach (var file in new DirectoryInfo(Directory).GetFiles())
            {
                if (file.Name.EndsWith(suffix, StringComparison.Ordinal))
                {
                    continue;
                }
                try
                {
                    file.Delete();
                    deleted++;
                }
                catch (Exception)
                {
                }
            }
            return deleted;
        }

        /// <summary>Main thread. Deletes every cached result.</summary>
        public static int DeleteAll(out long freed)
        {
            freed = 0;
            if (string.IsNullOrEmpty(Directory) || !System.IO.Directory.Exists(Directory))
            {
                return 0;
            }
            int deleted = 0;
            foreach (var file in new DirectoryInfo(Directory).GetFiles())
            {
                try
                {
                    long size = file.Length;
                    file.Delete();
                    deleted++;
                    freed += size;
                }
                catch (Exception)
                {
                }
            }
            return deleted;
        }

        /// <summary>
        /// Main thread. Deletes results not used for the given days (0: none), then the longest-unused ones until the
        /// cache is under maxMb (0: no limit).
        /// </summary>
        public static int DeleteUnused(int days, int maxMb, out long freed, out long kept)
        {
            freed = kept = 0;
            if (string.IsNullOrEmpty(Directory) || !System.IO.Directory.Exists(Directory))
            {
                return 0;
            }
            var files = new List<FileInfo>(new DirectoryInfo(Directory).GetFiles("*.femc"));
            files.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
            foreach (var file in files)
            {
                kept += file.Length;
            }
            var cutoff = days > 0 ? DateTime.UtcNow.AddDays(-days) : DateTime.MinValue;
            long limit = maxMb > 0 ? maxMb * 1024L * 1024L : long.MaxValue;
            int deleted = 0;
            foreach (var file in files)
            {
                if (file.LastWriteTimeUtc >= cutoff && kept <= limit)
                {
                    break;
                }
                try
                {
                    long size = file.Length;
                    file.Delete();
                    deleted++;
                    freed += size;
                    kept -= size;
                }
                catch (Exception)
                {
                }
            }
            return deleted;
        }

        private static float ScaleOf(Vector3[] values)
        {
            float max = 0f;
            foreach (var v in values)
            {
                max = Math.Max(max, Math.Max(Math.Abs(v.x), Math.Max(Math.Abs(v.y), Math.Abs(v.z))));
            }
            return max > 0f ? max / 32767f : 1f;
        }

        private static void WriteVectors(BinaryWriter w, Vector3[] values)
        {
            float scale = ScaleOf(values);
            w.Write(scale);
            foreach (var v in values)
            {
                w.Write((short)Math.Round(v.x / scale));
                w.Write((short)Math.Round(v.y / scale));
                w.Write((short)Math.Round(v.z / scale));
            }
        }

        private static Vector3[] ReadVectors(BinaryReader r, int n)
        {
            float scale = r.ReadSingle();
            var values = new Vector3[n];
            // One read for the whole block, then the numbers from it: much quicker than a read per number.
            var bytes = r.ReadBytes(n * 6);
            if (bytes.Length != n * 6)
            {
                throw new EndOfStreamException();
            }
            var shorts = new short[n * 3];
            Buffer.BlockCopy(bytes, 0, shorts, 0, bytes.Length);
            for (int i = 0, j = 0; i < n; i++, j += 3)
            {
                values[i] = new Vector3(shorts[j] * scale, shorts[j + 1] * scale, shorts[j + 2] * scale);
            }
            return values;
        }

        private static void WriteVector(BinaryWriter w, Vector3 v)
        {
            w.Write(v.x);
            w.Write(v.y);
            w.Write(v.z);
        }

        private static Vector3 ReadVector(BinaryReader r)
        {
            return new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        }

        private static string Sanitize(string name)
        {
            var sb = new StringBuilder(Math.Min(name.Length, 80));
            foreach (char c in name)
            {
                if (sb.Length >= 80)
                {
                    break;
                }
                sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 || c == ' ' ? '_' : c);
            }
            return sb.ToString();
        }

        // FNV-1a over 64-bit words.
        private static ulong Mix(ulong h, ulong value)
        {
            return (h ^ value) * 1099511628211UL;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] public float F;
            [FieldOffset(0)] public uint U;
        }

        private static ulong Bits(float f)
        {
            return new FloatBits { F = f }.U;
        }
    }
}
