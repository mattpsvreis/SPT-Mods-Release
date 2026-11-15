using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// Body models added by dropping a .fembody file into the BodyModels folder next to the plugin, at any depth. Each
    /// file holds how far the body template's points move, made with the template .blend in that folder; it is read at
    /// game start and joins the Body model list. A file that cannot be used is left out and the log says why.
    /// </summary>
    internal static class BodyModels
    {
        public const string FolderName = "BodyModels";
        private const string Pattern = "*.fembody";
        private const int FileVersion = 1;
        // A point further from the game's body than this is a broken file, not a shape.
        private const float MostMove = 0.5f;

        // What each added model's file holds, so results cached on disk are not used for a changed file of the same name.
        private static readonly Dictionary<string, ulong> Hashes = new Dictionary<string, ulong>();

        /// <summary>The name a body model's cached results go under.</summary>
        public static string CacheName(string name)
        {
            return Hashes.TryGetValue(name, out ulong hash) ? $"{name}#{hash:x16}" : name;
        }

        public static void AddFrom(string folder, FemTemplate body, string firstModel)
        {
            try
            {
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Body models: could not make {folder}: {ex.Message}");
                return;
            }
            var files = Directory.GetFiles(folder, Pattern, SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            if (files.Length == 0)
            {
                return;
            }
            ulong id = TemplateId(body);
            var added = new List<Model>();
            foreach (string file in files)
            {
                try
                {
                    added.Add(Read(file, body, id));
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"Body model {Path.GetFileName(file)} left out: {ex.Message}");
                }
            }
            if (added.Count > 0)
            {
                Join(body, added, firstModel);
            }
        }

        private sealed class Model
        {
            public string Name, Author;
            public ulong Hash;
            public Vector3[] Delta, Bust, BustMid;
        }

        private static Model Read(string path, FemTemplate body, ulong id)
        {
            var bytes = File.ReadAllBytes(path);
            int n = body.Pos.Length;
            using (var r = new BinaryReader(new MemoryStream(bytes)))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "FEMB")
                {
                    throw new InvalidDataException("not a body model file");
                }
                int version = r.ReadInt32();
                if (version < 1 || version > FileVersion)
                {
                    throw new InvalidDataException($"made for a newer version of the mod (file version {version})");
                }
                var model = new Model { Name = Clean(ReadString(r)), Author = Clean(ReadString(r)), Hash = FemCache.Hash(bytes) };
                if (r.ReadUInt64() != id)
                {
                    throw new InvalidDataException("made on another body template than the one this game uses");
                }
                if (model.Name.Length == 0)
                {
                    model.Name = Clean(Path.GetFileNameWithoutExtension(path));
                }
                model.Delta = ReadShape(r, n, "shape");
                if (model.Delta == null)
                {
                    throw new InvalidDataException("it has no shape");
                }
                model.Bust = ReadShape(r, n, "bust");
                model.BustMid = ReadShape(r, n, "halfway bust");
                return model;
            }
        }

        private static Vector3[] ReadShape(BinaryReader r, int n, string what)
        {
            int count = r.ReadInt32();
            if (count == 0)
            {
                return null;
            }
            if (count != n)
            {
                throw new InvalidDataException($"its {what} has {count} points, the template {n}");
            }
            var v = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                if (!(v[i].sqrMagnitude <= MostMove * MostMove)) // also false for NaN
                {
                    throw new InvalidDataException($"its {what} moves point {i} too far");
                }
            }
            return v;
        }

        /// <summary>Puts the models after the template's own, whose order and shape 0 stay as they are.</summary>
        private static void Join(FemTemplate t, List<Model> added, string firstModel)
        {
            if (t.ShapeNames == null)
            {
                t.ShapeNames = new[] { firstModel };
                t.ShapeDeltas = new[] { t.Delta };
                t.ShapeNormalDeltas = new[] { t.NormalDelta };
                t.ShapeBustDeltas = new[] { t.BustDelta };
                t.ShapeBustNormalDeltas = new[] { t.BustNormalDelta };
                t.ShapeBustMidDeltas = new[] { t.BustMidDelta };
                t.ShapeBustMidNormalDeltas = new[] { t.BustMidNormalDelta };
            }
            // A model without its own bust takes the bust of the model the template .blend starts from.
            int home = Math.Max(0, Array.IndexOf(t.ShapeNames, firstModel));
            var names = t.ShapeNames.ToList();
            var deltas = t.ShapeDeltas.ToList();
            var normals = t.ShapeNormalDeltas.ToList();
            var busts = t.ShapeBustDeltas.ToList();
            var bustNormals = t.ShapeBustNormalDeltas.ToList();
            var mids = t.ShapeBustMidDeltas.ToList();
            var midNormals = t.ShapeBustMidNormalDeltas.ToList();
            var group = SeamGroups(t.Pos, out int groups);
            var made = NormalsOf(t.Pos, null, null, t.Tris, group, groups);
            foreach (var model in added)
            {
                string name = model.Name.Length > 0 ? model.Name : "Body model";
                for (int copy = 2; names.Contains(name); copy++)
                {
                    name = $"{model.Name} ({copy})";
                }
                var shaped = NormalsOf(t.Pos, model.Delta, null, t.Tris, group, groups);
                names.Add(name);
                deltas.Add(model.Delta);
                normals.Add(Minus(shaped, made, group));
                if (model.Bust != null)
                {
                    busts.Add(model.Bust);
                    bustNormals.Add(Minus(NormalsOf(t.Pos, model.Delta, model.Bust, t.Tris, group, groups), shaped, group));
                    mids.Add(model.BustMid);
                    midNormals.Add(model.BustMid != null ? Minus(NormalsOf(t.Pos, model.Delta, model.BustMid, t.Tris, group, groups), shaped, group) : null);
                }
                else
                {
                    busts.Add(t.ShapeBustDeltas[home]);
                    bustNormals.Add(t.ShapeBustNormalDeltas[home]);
                    mids.Add(t.ShapeBustMidDeltas[home]);
                    midNormals.Add(t.ShapeBustMidNormalDeltas[home]);
                }
                Hashes[name] = model.Hash;
                Plugin.Log.LogInfo($"Body model added: {name}" + (model.Author.Length > 0 ? $" by {model.Author}" : ""));
            }
            t.ShapeNames = names.ToArray();
            t.ShapeDeltas = deltas.ToArray();
            t.ShapeNormalDeltas = normals.ToArray();
            t.ShapeBustDeltas = busts.ToArray();
            t.ShapeBustNormalDeltas = bustNormals.ToArray();
            t.ShapeBustMidDeltas = mids.ToArray();
            t.ShapeBustMidNormalDeltas = midNormals.ToArray();
        }

        /// <summary>Points split at one spot (UV seams) count as one, so a seam does not show in the normals.</summary>
        private static int[] SeamGroups(Vector3[] pos, out int groups)
        {
            var group = new int[pos.Length];
            var seen = new Dictionary<Vector3Int, int>();
            foreach (var i in Enumerable.Range(0, pos.Length))
            {
                var key = new Vector3Int(Mathf.RoundToInt(pos[i].x * 10000f), Mathf.RoundToInt(pos[i].y * 10000f), Mathf.RoundToInt(pos[i].z * 10000f));
                if (!seen.TryGetValue(key, out int g))
                {
                    seen[key] = g = seen.Count;
                }
                group[i] = g;
            }
            groups = seen.Count;
            return group;
        }

        private static Vector3[] NormalsOf(Vector3[] pos, Vector3[] a, Vector3[] b, int[] tris, int[] group, int groups)
        {
            var p = new Vector3[pos.Length];
            for (int i = 0; i < p.Length; i++)
            {
                p[i] = pos[i] + (a != null ? a[i] : Vector3.zero) + (b != null ? b[i] : Vector3.zero);
            }
            var normal = new Vector3[groups];
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                Vector3 n = Vector3.Cross(p[i1] - p[i0], p[i2] - p[i0]); // area weighted
                normal[group[i0]] += n;
                normal[group[i1]] += n;
                normal[group[i2]] += n;
            }
            for (int g = 0; g < groups; g++)
            {
                normal[g] = normal[g].normalized;
            }
            return normal;
        }

        private static Vector3[] Minus(Vector3[] a, Vector3[] b, int[] group)
        {
            var d = new Vector3[group.Length];
            for (int i = 0; i < d.Length; i++)
            {
                d[i] = a[group[i]] - b[group[i]];
            }
            return d;
        }

        /// <summary>The template's points and triangles, so a file is only used on the template it was made on.</summary>
        private static ulong TemplateId(FemTemplate t)
        {
            var bytes = new byte[t.Pos.Length * 12 + t.Tris.Length * 4];
            using (var w = new BinaryWriter(new MemoryStream(bytes)))
            {
                foreach (var p in t.Pos)
                {
                    w.Write(p.x);
                    w.Write(p.y);
                    w.Write(p.z);
                }
                foreach (int index in t.Tris)
                {
                    w.Write(index);
                }
            }
            using (var sha = SHA256.Create())
            {
                return BitConverter.ToUInt64(sha.ComputeHash(bytes), 0);
            }
        }

        private static string ReadString(BinaryReader r)
        {
            int length = r.ReadInt32();
            if (length < 0 || length > 256)
            {
                throw new InvalidDataException("a name in it is not readable");
            }
            return Encoding.UTF8.GetString(r.ReadBytes(length));
        }

        private static string Clean(string text)
        {
            var kept = text.Where(c => !char.IsControl(c) && c != ',' && c != '=' && c != '[' && c != ']' && c != '#').ToArray();
            string clean = new string(kept).Trim();
            return clean.Length > 40 ? clean.Substring(0, 40).Trim() : clean;
        }
    }
}
