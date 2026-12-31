// CccApi's letters for items never loaded yet: every mod bundle on disk is read once, on a background thread, for the data CCC
// works from: "Physics_Bones" (or the older "COD_Physics") gives P, "Face_Bones" gives F, and a face whose bones include an
// eyeball gives H. Only the bundle's object data is unpacked (UnityFS, LZ4 blocks), never its texture, mesh or sound data.
// The answers are kept per file (path, size, write time) in the config folder, so a later launch reads only new or changed files.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ComplicatedCharactersCore
{
    internal static class BundleScan
    {
        static readonly object Gate = new object();
        static readonly Dictionary<string, string> ByStem = new Dictionary<string, string>(StringComparer.Ordinal);
        static volatile bool _done, _announced;
        internal static int Files, Read, Found;
        internal static double Seconds;

        static string CachePath => Path.Combine(BepInEx.Paths.ConfigPath, "com.trappuss.complicatedcharacterscore.scan.txt");

        internal static void Start()
        {
            var t = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "CCC bundle scan" };
            t.Start();
        }

        /// <summary>The scanned letters for a bundle stem, "" when none or not scanned yet.</summary>
        internal static string Letters(string stem)
        {
            lock (Gate) return ByStem.TryGetValue(stem, out var l) ? l : "";
        }

        /// <summary>Main thread, each frame: once the scan is done, tells listeners once.</summary>
        internal static void Tick()
        {
            if (!_done || _announced) return;
            _announced = true;
            CccPlugin.Log.LogInfo($"CCC bundle scan: {Files} mod bundle(s), {Read} read now ({Seconds:0.0} s), {Found} with CCC data");
            CccApi.Changed();
        }

        static IEnumerable<string> Roots()
        {
            string game = BepInEx.Paths.GameRootPath;
            foreach (var r in new[] { Path.Combine(game, "SPT", "user", "mods"), Path.Combine(game, "SPT_Runtime", "user", "mods"), Path.Combine(game, "user", "mods"), BepInEx.Paths.PluginPath })
                if (Directory.Exists(r)) yield return r;
        }

        static void Run()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var cache = new Dictionary<string, (long size, long time, string letters)>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (File.Exists(CachePath))
                        foreach (var line in File.ReadAllLines(CachePath))
                        {
                            if (line.StartsWith("#")) continue;
                            var p = line.Split('|');
                            if (p.Length == 4 && long.TryParse(p[1], out long sz) && long.TryParse(p[2], out long tm)) cache[p[0]] = (sz, tm, p[3]);
                        }
                }
                catch (Exception) { cache.Clear(); }

                var now = new Dictionary<string, (long size, long time, string letters)>(StringComparer.OrdinalIgnoreCase);
                foreach (var root in Roots())
                {
                    string[] files;
                    try { files = Directory.GetFiles(root, "*.bundle", SearchOption.AllDirectories); }
                    catch (Exception) { continue; }
                    foreach (var f in files)
                    {
                        if (now.ContainsKey(f)) continue;
                        Files++;
                        string letters;
                        long size, time;
                        try { var fi = new FileInfo(f); size = fi.Length; time = fi.LastWriteTimeUtc.Ticks; }
                        catch (Exception) { continue; }
                        if (cache.TryGetValue(f, out var c) && c.size == size && c.time == time) letters = c.letters;
                        else
                        {
                            try { letters = Scan(f); } catch (Exception) { letters = ""; }
                            Read++;
                        }
                        now[f] = (size, time, letters);
                        if (letters.Length > 0)
                        {
                            Found++;
                            string stem = CccApi.Stem(f);
                            lock (Gate)
                            {
                                ByStem.TryGetValue(stem, out var had);
                                ByStem[stem] = new string(CccApi.AllLetters.Where(x => (had ?? "").IndexOf(x) >= 0 || letters.IndexOf(x) >= 0).ToArray());
                            }
                        }
                    }
                }
                if (Read > 0 || now.Count != cache.Count)
                {
                    var lines = new List<string> { "# CCC's read of the mod bundles: <file>|<size>|<write time>|<letters>. Safe to delete; it is made again." };
                    lines.AddRange(now.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase).Select(k => $"{k.Key}|{k.Value.size}|{k.Value.time}|{k.Value.letters}"));
                    File.WriteAllLines(CachePath, lines);
                }
            }
            catch (Exception e) { CccPlugin.Log?.LogWarning("CCC bundle scan stopped: " + e.Message); }
            Seconds = clock.Elapsed.TotalSeconds;
            _done = true;
        }

        // ------------------------------------------------------------------------------------------ one bundle

        static readonly byte[] Phys = Encoding.ASCII.GetBytes("Physics_Bones"), OldPhys = Encoding.ASCII.GetBytes("COD_Physics"),
                               Face = Encoding.ASCII.GetBytes("Face_Bones"), Slot = Encoding.ASCII.GetBytes("\"slotIndex\"");

        /// <summary>The letters a bundle's object data gives, "" for none (or not a UnityFS bundle this reads).</summary>
        internal static string Scan(string path)
        {
            byte[] data = ObjectData(path);
            if (data == null) return "";
            bool p = Named(data, Phys) || Named(data, OldPhys), f = Named(data, Face), h = f && FaceHasEyes(data);
            return (p ? "P" : "") + (f ? "F" : "") + (h ? "H" : "");
        }

        /// <summary>An object's name equal to s: the bytes, after their int32 length.</summary>
        static bool Named(byte[] d, byte[] s)
        {
            for (int i = IndexOf(d, s, 4); i >= 0; i = IndexOf(d, s, i + 1))
                if (BitConverter.ToInt32(d, i - 4) == s.Length) return true;
            return false;
        }

        sealed class FaceBonesPeek { public string[] bones { get; set; } }

        // the Face_Bones header is a JSON object name holding "slotIndex": found back from it by its length prefix
        static bool FaceHasEyes(byte[] d)
        {
            for (int i = IndexOf(d, Slot, 0); i >= 0; i = IndexOf(d, Slot, i + 1))
            {
                for (int s = i - 1; s >= 4 && s > i - (1 << 20); s--)
                {
                    if (d[s] != (byte)'{') continue;
                    int len = BitConverter.ToInt32(d, s - 4);
                    if (len <= i - s || len > d.Length - s || d[s + len - 1] != (byte)'}') continue;
                    try
                    {
                        var h = Il2CppCompat.JsonRead<FaceBonesPeek>(Encoding.UTF8.GetString(d, s, len));
                        var bones = h?.bones;
                        if (bones != null && bones.Any(b => b != null && HeadTracking.EyeLook.IsEyeball(b))) return true;
                    }
                    catch (Exception) { }
                    break;
                }
            }
            return false;
        }

        static int IndexOf(byte[] d, byte[] s, int from)
        {
            if (s.Length == 0) return -1;
            from = Math.Max(0, from);
            if (from > d.Length - s.Length) return -1;
            int index = d.AsSpan(from).IndexOf(s);
            return index < 0 ? -1 : from + index;
        }

        // ------------------------------------------------------------------------------------------ UnityFS

        /// <summary>The unpacked bytes of the bundle's serialized files (nodes other than .resS / .resource), or null.</summary>
        static byte[] ObjectData(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
            using (var r = new BinaryReader(fs))
            {
                if (CString(r) != "UnityFS") return null;
                uint version = BE32(r);
                CString(r); CString(r);
                BE64(r);
                uint infoPacked = BE32(r), infoSize = BE32(r), flags = BE32(r);
                if (version >= 7) Align(fs, 16);
                long afterHeader = fs.Position;
                byte[] packed;
                if ((flags & 0x80) != 0) { fs.Position = fs.Length - infoPacked; packed = r.ReadBytes((int)infoPacked); fs.Position = afterHeader; }
                else packed = r.ReadBytes((int)infoPacked);
                byte[] info = Unpack(packed, (int)infoSize, (int)(flags & 0x3F));
                if (info == null) return null;
                if ((flags & 0x200) != 0) Align(fs, 16);
                long blocksAt = fs.Position;

                var ir = new BinaryReader(new MemoryStream(info));
                ir.ReadBytes(16);
                int nBlocks = (int)BE32(ir);
                var blocks = new (uint size, uint packed, ushort flags)[nBlocks];
                for (int b = 0; b < nBlocks; b++) blocks[b] = (BE32(ir), BE32(ir), BE16(ir));
                int nNodes = (int)BE32(ir);
                var want = new List<(long off, long size)>();
                for (int n = 0; n < nNodes; n++)
                {
                    long off = (long)BE64(ir), size = (long)BE64(ir);
                    BE32(ir);
                    string name = CString(ir);
                    if (name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase)) continue;
                    want.Add((off, size));
                }
                if (want.Count == 0) return null;

                // Keep whole blocks in file order, including the boundaries of serialized nodes.
                // Size the destination once instead of growing and then copying a MemoryStream.
                var selected = new List<(long offset, int size, int packed, int kind)>();
                long at = 0, filePos = blocksAt;
                int total = 0;
                foreach (var block in blocks)
                {
                    long end = at + block.size;
                    foreach (var node in want)
                    {
                        if (node.off >= end || node.off + node.size <= at) continue;
                        int kind = block.flags & 0x3F;
                        if (kind != 0 && kind != 2 && kind != 3) return null;
                        if (block.packed > int.MaxValue || filePos > fs.Length - block.packed) return null;
                        int size = checked((int)(kind == 0 ? block.packed : block.size));
                        total = checked(total + size);
                        selected.Add((filePos, size, (int)block.packed, kind));
                        break;
                    }
                    filePos += block.packed;
                    at = end;
                }

                var data = new byte[total];
                int offset = 0;
                foreach (var block in selected)
                {
                    fs.Position = block.offset;
                    if (block.kind == 0)
                        fs.ReadExactly(data, offset, block.size);
                    else if (!Lz4(r.ReadBytes(block.packed), data.AsSpan(offset, block.size)))
                        return null;
                    offset += block.size;
                }
                return data;
            }
        }

        static byte[] Unpack(byte[] src, int size, int kind)
        {
            if (kind == 0) return src;
            if (kind != 2 && kind != 3) return null;
            var data = new byte[size];
            return Lz4(src, data) ? data : null;
        }

        static bool Lz4(byte[] s, Span<byte> d)
        {
            int si = 0, di = 0;
            while (si < s.Length)
            {
                int token = s[si++];
                int lit = token >> 4;
                if (lit == 15) { int b; do { b = s[si++]; lit += b; } while (b == 255); }
                s.AsSpan(si, lit).CopyTo(d.Slice(di));
                si += lit; di += lit;
                if (si >= s.Length) break;
                int off = s[si] | (s[si + 1] << 8);
                si += 2;
                int len = token & 15;
                if (len == 15) { int b; do { b = s[si++]; len += b; } while (b == 255); }
                len += 4;
                int from = di - off;
                if (off == 0 || from < 0 || len > d.Length - di) return false;
                // An overlapping match repeats its prefix. Copy only already decoded bytes.
                while (len > 0)
                {
                    int chunk = Math.Min(len, di - from);
                    d.Slice(from, chunk).CopyTo(d.Slice(di));
                    di += chunk;
                    len -= chunk;
                }
            }
            return di == d.Length;
        }

        static string CString(BinaryReader r)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < 1024; i++) { byte b = r.ReadByte(); if (b == 0) break; sb.Append((char)b); }
            return sb.ToString();
        }

        static uint BE32(BinaryReader r) { var b = r.ReadBytes(4); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
        static ushort BE16(BinaryReader r) { var b = r.ReadBytes(2); return (ushort)(b[0] << 8 | b[1]); }
        static ulong BE64(BinaryReader r) => ((ulong)BE32(r) << 32) | BE32(r);
        static void Align(Stream s, int n) { long p = s.Position; long m = p % n; if (m != 0) s.Position = p + (n - m); }
    }
}
