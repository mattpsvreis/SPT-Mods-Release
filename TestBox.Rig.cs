// Test Box: see TestBox.cs. One class in several files.
using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using UnityEngine;

namespace TestBox
{
    public partial class TestBox
    {
        // Test hooks: a marker file that tells a test install from a player's game, a building that throws on request,
        // and the texture swap. In the DLL for players (dotnet build -p:Public=true) none of it is there.
#if !PUBLIC
        private const string SandboxMarker = "THIS IS THE AGENTS' TEST SANDBOX - not the game you play.txt";
        private bool _throwNext;
        private bool IsSandbox() { return File.Exists(Path.Combine(Paths.GameRootPath, SandboxMarker)); }

        // test install only: the next building of the room throws once (to try the recovery in Update)
        public void ThrowNext() { if (_sandbox) { _throwNext = true; Logger.LogInfo("TestBox: the next building of the room will throw once (asked by the rig)"); } }
        private void RigThrow() { if (_throwNext) { _throwNext = false; throw new InvalidOperationException("thrown on purpose by the rig's rehearsal, after the sweep and the move"); } }
        private void RigTick(Component player) { if (_sandbox) Swap(player); }

        // A look at a proposed texture set without a build: the file swap.txt beside this DLL names a folder of PNGs; a gun
        // material whose _MainTex has a PNG's name gets that picture instead, in this process only. Test install only.
        private Dictionary<string, string> _swapFiles;
        private readonly Dictionary<string, Texture2D> _swapTex = new Dictionary<string, Texture2D>();
        private readonly HashSet<string> _swapSeen = new HashSet<string>();
        private void Swap(Component player)
        {
            if (_swapFiles == null)
            {
                _swapFiles = new Dictionary<string, string>();
                string list = Path.Combine(Path.GetDirectoryName(Info.Location), "swap.txt");
                if (File.Exists(list))
                {
                    string[] lines = File.ReadAllLines(list);
                    string dir = lines.Length > 0 ? lines[0].Trim() : "";
                    if (dir.Length > 0 && Directory.Exists(dir)) foreach (string f in Directory.GetFiles(dir, "*.png")) _swapFiles[Path.GetFileNameWithoutExtension(f)] = f;
                    Logger.LogInfo("TestBox: swap: " + _swapFiles.Count + " PNG(s) in '" + dir + "'");
                }
            }
            if (_swapFiles.Count == 0) return;
            foreach (Transform w in Weapons(player))
                foreach (Renderer r in w.GetComponentsInChildren<Renderer>(true))
                    foreach (Material m in r.sharedMaterials)
                    {
                        if (m == null || !m.HasProperty("_MainTex")) continue;
                        Texture t = m.GetTexture("_MainTex");
                        if (t == null || t.name.EndsWith(" (swap)")) continue;
                        string file;
                        if (!_swapFiles.TryGetValue(t.name, out file)) { if (_swapSeen.Add(t.name)) Logger.LogInfo("TestBox: swap: no PNG for _MainTex '" + t.name + "' (material '" + m.name + "'), left as built"); continue; }
                        Texture2D n;
                        if (!_swapTex.TryGetValue(t.name, out n))
                        {
                            n = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                            n.LoadImage(File.ReadAllBytes(file));
                            n.name = t.name + " (swap)"; n.wrapMode = t.wrapMode; n.anisoLevel = t.anisoLevel; n.filterMode = t.filterMode;
                            _swapTex[t.name] = n;
                            Logger.LogInfo("TestBox: swap: '" + t.name + "' " + t.width + "x" + t.height + " (built) -> PNG " + n.width + "x" + n.height);
                        }
                        m.SetTexture("_MainTex", n);
                        Logger.LogInfo("TestBox: swap: material '" + m.name + "' now shows the PNG");
                    }
        }
#else
        private bool IsSandbox() { return false; }
        private void RigThrow() { }
        private void RigTick(Component player) { }
#endif
    }
}
