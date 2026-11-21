// EFT Character Toolkit - builds the game's prefab layout for clothing, heads, hands and gear items.
//
// Clothing (vanilla layout, SPT 4.1 bundles): root LoddedSkin {_lods} (+ LODGroup, size 2, not on hands) and, for
// pants, LegsView {_isRightLeg, _holster} with a "pistol_holster" child; one child per mesh with
// SkinnedMeshRenderer (bones / rootBone empty: the game fills them) + Diz.Skinning.Skin {_skinnedMeshRenderer,
// _bonePaths, _rootBonePath} + HotObject (+ RainCondensator on hands). A top with armour / vest meshes gets a
// TorsoSkin {_skin, _base, _armor, _vest}, a head with a face-cover mesh a HeadSkin {Skin, Data.Base, Data.FaceCover}.
// Gear: see ECTGearCore.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Diz.Skinning;
using EFT.Visual;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace EFTCharacterToolkit
{
    public static class ECTUtil
    {
        public static void EnsureFolder(string folder)
        {
            folder = folder.Replace('\\', '/').TrimEnd(new[] { '/' });
            if (AssetDatabase.IsValidFolder(folder)) return;
            string[] parts = folder.Split('/');
            string cur = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = cur + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(cur, parts[i]);
                cur = next;
            }
        }

        public static string SafeName(string s)
        {
            var bad = Path.GetInvalidFileNameChars();
            return new string((s ?? "mesh").Select(c => bad.Contains(c) ? '_' : c).ToArray());
        }

        public static float[] ToArray(Matrix4x4 m)
        {
            var a = new float[16];
            for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) a[i * 4 + j] = m[i, j];
            return a;
        }

        public static Matrix4x4 ToMatrix(float[] a)
        {
            var m = new Matrix4x4();
            for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) m[i, j] = a[i * 4 + j];
            return m;
        }

        public static Dictionary<string, float[]> BindByBone(ECTRow r)
        {
            var d = new Dictionary<string, float[]>();
            var bones = r.Smr.bones;
            var bp = r.Smr.sharedMesh.bindposes;
            for (int i = 0; i < bones.Length && i < bp.Length; i++)
                if (bones[i] != null) d[bones[i].name.Trim()] = ToArray(bp[i]);
            return d;
        }

        /// <summary>Saves a mesh at assetPath, updating an existing asset in place (keeps its GUID).</summary>
        public static Mesh SaveMesh(Mesh mesh, string assetPath)
        {
            mesh.name = Path.GetFileNameWithoutExtension(assetPath);
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            if (existing != null)
            {
                EditorUtility.CopySerialized(mesh, existing);
                UnityEngine.Object.DestroyImmediate(mesh);
                EditorUtility.SetDirty(existing);
                return existing;
            }
            AssetDatabase.CreateAsset(mesh, assetPath);
            return mesh;
        }

        public static void SetArray(SerializedProperty p, IList<UnityEngine.Object> values)
        {
            p.arraySize = values.Count;
            for (int i = 0; i < values.Count; i++) p.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
        }

        public static Quaternion Quat(float[] q) => new Quaternion(q[0], q[1], q[2], q[3]);
    }

    public static class ECTBuilder
    {
        static readonly Vector3 HolsterRightPos = new Vector3(0.42520f, 0.05940f, 0.14110f);
        static readonly Quaternion HolsterRightRot = new Quaternion(-0.52819f, -0.57112f, -0.42935f, 0.45881f);
        static readonly Vector3 HolsterLeftPos = new Vector3(0.31098f, 0.05372f, -0.11084f);
        static readonly Quaternion HolsterLeftRot = new Quaternion(-0.46416f, -0.50264f, -0.49787f, 0.53295f);

        /// <summary>Builds every prefab of the source and gives each its bundle name. Returns false if any failed.</summary>
        public static bool BuildAll(ECTSource src, List<string> log)
        {
            if (!src.Ok) { foreach (var e in src.AllErrors()) log.Add("  ERROR " + e); return false; }
            ECTUtil.EnsureFolder(src.PrefabFolder);
            var preview = EditorSceneManager.NewPreviewScene();
            bool ok = true;
            try
            {
                foreach (var g in src.Groups) ok &= Try(() => BuildClothing(src, g, preview, log), g.PrefabName, log);
                foreach (var it in src.Gear) ok &= Try(() => BuildGear(it, preview, log), it.PrefabName, log);
            }
            finally { EditorSceneManager.ClosePreviewScene(preview); }
            AssetDatabase.SaveAssets();
            return ok;
        }

        static bool Try(Func<bool> f, string what, List<string> log)
        {
            try { return f(); }
            catch (Exception e) { log.Add($"  ERROR building {what}: {e.Message}"); Debug.LogException(e); return false; }
        }

        static void SetBundle(string assetPath, string bundle, List<string> log)
        {
            var imp = AssetImporter.GetAtPath(assetPath);
            if (imp != null) imp.SetAssetBundleNameAndVariant(bundle, "bundle");
            else log.Add("  could not set the bundle name of " + assetPath);
        }

        // ---------------------------------------------------------------- clothing

        static bool BuildClothing(ECTSource src, ECTGroup g, Scene preview, List<string> log)
        {
            bool hands = g.Part == BodyPart.Hands;
            string prefix = ECTNames.SkeletonPrefix(g.Part);
            float[] temp = ECTNames.DefaultTemperature(g.Part);
            string meshFolder = src.PrefabFolder + "/" + g.PrefabName + "_meshes";
            var usedMeshPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int torso = 0, headSkins = 0, remapped = 0;

            var root = new GameObject(g.PrefabName);
            SceneManager.MoveGameObjectToScene(root, preview);
            try
            {
                var skins = new List<AbstractSkin>();
                var byLod = new SortedDictionary<int, List<Renderer>>();
                foreach (var slot in g.Slots)
                {
                    var r = slot.Base;
                    var go = new GameObject(r.MeshName);
                    go.transform.SetParent(root.transform, false);

                    // one bone list for the base mesh and its alternatives: the game swaps only the mesh
                    var members = new List<ECTRow> { r };
                    members.AddRange(slot.States.Values);
                    string[] bones = r.RelPaths;
                    if (slot.States.Count > 0)
                    {
                        var union = new List<string>(r.RelPaths);
                        foreach (var m in slot.States.Values) foreach (var b in m.RelPaths) if (!union.Contains(b)) union.Add(b);
                        bones = union.ToArray();
                    }
                    var meshFor = new Dictionary<ECTRow, Mesh>();
                    foreach (var m in members)
                    {
                        if (m.RelPaths.SequenceEqual(bones)) { meshFor[m] = m.Smr.sharedMesh; continue; }
                        ECTUtil.EnsureFolder(meshFolder);
                        string mp = meshFolder + "/" + ECTUtil.SafeName(m.MeshName) + ".asset";
                        for (int k = 2; !usedMeshPaths.Add(mp); k++) mp = meshFolder + "/" + ECTUtil.SafeName(m.MeshName) + "_" + k + ".asset";
                        meshFor[m] = RemapMesh(m, bones, members, mp);
                        remapped++;
                    }

                    var smr = go.AddComponent<SkinnedMeshRenderer>();
                    smr.sharedMesh = meshFor[r];
                    smr.sharedMaterials = hands ? r.Smr.sharedMaterials.Select(HandsMaterial).ToArray() : r.Smr.sharedMaterials;
                    smr.localBounds = r.Smr.localBounds;
                    smr.quality = r.Smr.quality;
                    smr.updateWhenOffscreen = false;
                    smr.skinnedMotionVectors = r.Smr.skinnedMotionVectors;
                    smr.shadowCastingMode = r.Smr.shadowCastingMode;
                    smr.receiveShadows = r.Smr.receiveShadows;
                    smr.bones = new Transform[bones.Length];   // vanilla ships empty slots; the game fills them
                    smr.rootBone = null;

                    var skin = go.AddComponent<Skin>();
                    var so = new SerializedObject(skin);
                    so.FindProperty("_skinnedMeshRenderer").objectReferenceValue = smr;
                    var bp = so.FindProperty("_bonePaths");
                    bp.arraySize = bones.Length;
                    for (int i = 0; i < bones.Length; i++) bp.GetArrayElementAtIndex(i).stringValue = prefix + bones[i];
                    so.FindProperty("_rootBonePath").stringValue = prefix + r.RootRel;
                    so.ApplyModifiedPropertiesWithoutUndo();

                    AbstractSkin lodEntry = skin;
                    if (g.Part == BodyPart.Upper && (slot.States.ContainsKey(MeshState.Armor) || slot.States.ContainsKey(MeshState.Vest)))
                    {
                        // TorsoSkin: _armor while body armour is worn, _vest with a vest-like armour / rig, else _base;
                        // a missing one falls back to the other alternative, then to the base mesh
                        Mesh baseM = meshFor[r];
                        Mesh armor = slot.States.TryGetValue(MeshState.Armor, out var ar) ? meshFor[ar] : null;
                        Mesh vest = slot.States.TryGetValue(MeshState.Vest, out var vr) ? meshFor[vr] : null;
                        var ts = go.AddComponent<TorsoSkin>();
                        var tso = new SerializedObject(ts);
                        tso.FindProperty("_skin").objectReferenceValue = skin;
                        tso.FindProperty("_base").objectReferenceValue = baseM;
                        tso.FindProperty("_armor").objectReferenceValue = armor ?? vest ?? baseM;
                        tso.FindProperty("_vest").objectReferenceValue = vest ?? armor ?? baseM;
                        tso.ApplyModifiedPropertiesWithoutUndo();
                        lodEntry = ts;
                        torso++;
                    }
                    else if (g.Part == BodyPart.Head && slot.States.TryGetValue(MeshState.FaceCover, out var fc))
                    {
                        // HeadSkin: Data.FaceCover while a full face cover is worn, else Data.Base
                        var hs = go.AddComponent<HeadSkin>();
                        var hso = new SerializedObject(hs);
                        hso.FindProperty("Skin").objectReferenceValue = skin;
                        hso.FindProperty("Data.Base").objectReferenceValue = meshFor[r];
                        hso.FindProperty("Data.FaceCover").objectReferenceValue = meshFor[fc];
                        hso.ApplyModifiedPropertiesWithoutUndo();
                        lodEntry = hs;
                        headSkins++;
                    }

                    var hot = go.AddComponent<HotObject>();
                    hot.Temperature = new Vector3(temp[0], temp[1], temp[2]);
                    hot.TemperatureCelsio = 29f;
                    hot.IsApplyAllMaterials = false;
                    var hoto = new SerializedObject(hot);
                    var mid = hoto.FindProperty("materialsId");
                    if (mid != null) { mid.arraySize = 1; mid.GetArrayElementAtIndex(0).intValue = 0; hoto.ApplyModifiedPropertiesWithoutUndo(); }
                    if (hands) go.AddComponent<RainCondensator>();

                    skins.Add(lodEntry);
                    if (!byLod.TryGetValue(slot.Lod, out var list)) byLod[slot.Lod] = list = new List<Renderer>();
                    list.Add(smr);
                }

                var lodded = root.AddComponent<LoddedSkin>();
                var lso = new SerializedObject(lodded);
                ECTUtil.SetArray(lso.FindProperty("_lods"), skins.Cast<UnityEngine.Object>().ToList());
                lso.ApplyModifiedPropertiesWithoutUndo();

                if (!hands)
                {
                    var lg = root.AddComponent<LODGroup>();
                    float[] h = ECTNames.LodHeights(byLod.Count, g.Part == BodyPart.Head);
                    lg.SetLODs(byLod.Values.Select((rs, i) => new LOD(h[i], rs.ToArray())).ToArray());
                    lg.localReferencePoint = Vector3.zero;
                    lg.size = 2f;
                }

                if (g.Part == BodyPart.Lower)
                {
                    // pants without LegsView get no pistol on the leg
                    var holster = new GameObject("pistol_holster").transform;
                    holster.SetParent(root.transform, false);
                    holster.localPosition = g.HolsterLeft ? HolsterLeftPos : HolsterRightPos;
                    holster.localRotation = g.HolsterLeft ? HolsterLeftRot : HolsterRightRot;
                    var legs = root.AddComponent<LegsView>();
                    var lvo = new SerializedObject(legs);
                    lvo.FindProperty("_isRightLeg").boolValue = !g.HolsterLeft;
                    lvo.FindProperty("_holster").objectReferenceValue = holster;
                    lvo.ApplyModifiedPropertiesWithoutUndo();
                }

                PrefabUtility.SaveAsPrefabAsset(root, g.PrefabPath, out bool saved);
                if (!saved) { log.Add("  ERROR could not save " + g.PrefabPath); return false; }
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }

            SetBundle(g.PrefabPath, g.BundleName, log);
            var extra = new List<string>();
            if (torso > 0) extra.Add($"{torso} with armour/vest meshes");
            if (headSkins > 0) extra.Add($"{headSkins} with a face-cover mesh");
            if (remapped > 0) extra.Add($"{remapped} mesh(es) re-indexed to a shared bone list");
            if (g.Part == BodyPart.Lower) extra.Add("holster " + (g.HolsterLeft ? "left" : "right"));
            log.Add($"  {g.PrefabPath} [{g.Slots.Count} mesh(es), {g.Slots.Select(s => s.Lod).Distinct().Count()} LOD(s)" +
                    (extra.Count > 0 ? "; " + string.Join("; ", extra) : "") + $"] -> {g.BundleName}.bundle");
            return true;
        }

        static Material HandsMaterial(Material m)
        {
            if (m == null) return null;
            string p = AssetDatabase.GetAssetPath(m);
            if (string.IsNullOrEmpty(p) || !p.EndsWith(".mat")) return m;
            return AssetDatabase.LoadAssetAtPath<Material>(ECTMaterials.HandsVariantPath(p)) ?? m;
        }

        /// <summary>A copy of the row's mesh whose bone indices and bind poses follow 'bones'.</summary>
        static Mesh RemapMesh(ECTRow row, string[] bones, List<ECTRow> members, string assetPath)
        {
            var src = row.Smr.sharedMesh;
            var bindFor = new Dictionary<string, Matrix4x4>();
            foreach (var m in members)
            {
                var bp = m.Smr.sharedMesh.bindposes;
                for (int i = 0; i < m.RelPaths.Length && i < bp.Length; i++)
                {
                    if (m != row && bindFor.ContainsKey(m.RelPaths[i])) continue;
                    bindFor[m.RelPaths[i]] = bp[i];
                }
            }
            var map = row.RelPaths.Select(p => Array.IndexOf(bones, p)).ToArray();
            var copy = UnityEngine.Object.Instantiate(src);
            copy.bindposes = bones.Select(b => bindFor.TryGetValue(b, out var mtx) ? mtx : Matrix4x4.identity).ToArray();
            var perVertex = src.GetBonesPerVertex();
            var weights = src.GetAllBoneWeights();
            var nw = new Unity.Collections.NativeArray<BoneWeight1>(weights.Length, Unity.Collections.Allocator.Temp);
            try
            {
                for (int i = 0; i < weights.Length; i++) { var w = weights[i]; w.boneIndex = map[w.boneIndex]; nw[i] = w; }
                copy.SetBoneWeights(perVertex, nw);
            }
            finally { nw.Dispose(); }
            return ECTUtil.SaveMesh(copy, assetPath);
        }

        // ---------------------------------------------------------------- gear

        static bool BuildGear(ECTGearItem it, Scene preview, List<string> log)
        {
            var d = ECTGearCore.Defaults(it.Type, it.Rigid);
            string meshFolder = Path.GetDirectoryName(it.PrefabPath).Replace('\\', '/') + "/" + it.PrefabName + "_meshes";
            ECTUtil.EnsureFolder(meshFolder);
            var notes = new List<string>();
            var root = new GameObject(it.PrefabName);
            SceneManager.MoveGameObjectToScene(root, preview);
            try
            {
                Bounds bounds = it.Rigid ? BuildRigid(it, d, root, meshFolder, notes) : BuildSkinned(it, d, root, meshFolder, notes);
                // PreviewPivot.OnValidate reads Icon before it can be set and logs a NullReferenceException: harmless, hidden
                PreviewPivot pp;
                bool logOn = Debug.unityLogger.logEnabled;
                Debug.unityLogger.logEnabled = false;
                try { pp = root.AddComponent<PreviewPivot>(); }
                finally { Debug.unityLogger.logEnabled = logOn; }
                pp.pivotPosition = bounds.center;
                pp.pivotRotation = ECTUtil.Quat(d.PivotRotation);
                pp.scale = Vector3.one * d.Scale;
                pp.SpawnPosition = Vector3.zero;
                pp.Icon = new PreviewPivot.IconSettings { rotation = ECTUtil.Quat(d.IconRotation), boundsScale = d.BoundsScale };
                pp.Icon.rotationEuler = pp.Icon.rotation.eulerAngles;
                PrefabUtility.SaveAsPrefabAsset(root, it.PrefabPath, out bool saved);
                if (!saved) { log.Add("  ERROR could not save " + it.PrefabPath); return false; }
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
            SetBundle(it.PrefabPath, it.BundleName, log);
            log.Add($"  {it.PrefabPath} [{(it.Rigid ? "rigid" : "skinned")} {d.Label.ToLowerInvariant()}, {it.Rows.Count} LOD(s)" +
                    (notes.Count > 0 ? "; " + string.Join("; ", notes) : "") + $"] -> {it.BundleName}.bundle");
            return true;
        }

        /// <summary>Skinned item: root DressItem; "Loot" (static meshes in vanilla mesh space); inactive "Skin".</summary>
        static Bounds BuildSkinned(ECTGearItem it, GearDefaults d, GameObject root, string meshFolder, List<string> notes)
        {
            var loot = new GameObject("Loot");
            loot.transform.SetParent(root.transform, false);
            var skinGo = new GameObject("Skin");
            skinGo.transform.SetParent(root.transform, false);
            var t = ECTGearCore.LootTransform(ECTUtil.BindByBone(it.Rows[0]), out string bone);
            notes.Add($"ground model placed by {bone}");
            var lootLods = new List<LOD>();
            var skinLods = new List<LOD>();
            var skins = new List<UnityEngine.Object>();
            var smrs = new List<UnityEngine.Object>();
            Bounds? b = null;
            float[] h = ECTNames.LodHeights(it.Rows.Count, false);
            for (int i = 0; i < it.Rows.Count; i++)
            {
                var r = it.Rows[i];
                var own = ECTUtil.BindByBone(r);
                var ti = own.TryGetValue(bone, out var ob) ? ECTGearCore.Mul(ECTGearCore.InverseRigid(ECTGearCore.VanillaBind[bone]), ob) : t;
                var lm = StaticCopy(r.Smr.sharedMesh, ECTUtil.ToMatrix(ti), meshFolder + "/" + ECTUtil.SafeName(r.MeshName) + "_loot.asset");
                var lg = new GameObject(r.MeshName);
                lg.transform.SetParent(loot.transform, false);
                lg.AddComponent<MeshFilter>().sharedMesh = lm;
                var mr = lg.AddComponent<MeshRenderer>();
                mr.sharedMaterials = r.Smr.sharedMaterials;
                mr.shadowCastingMode = r.Smr.shadowCastingMode;
                lootLods.Add(new LOD(h[i], new Renderer[] { mr }));
                if (i == 0) b = lm.bounds;

                var sg = new GameObject(r.MeshName);
                sg.transform.SetParent(skinGo.transform, false);
                var smr = sg.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = r.Smr.sharedMesh;
                smr.sharedMaterials = r.Smr.sharedMaterials;
                smr.localBounds = r.Smr.localBounds;
                smr.quality = r.Smr.quality;
                smr.updateWhenOffscreen = false;
                smr.shadowCastingMode = r.Smr.shadowCastingMode;
                smr.bones = new Transform[r.RelPaths.Length];
                smr.rootBone = null;
                var skin = sg.AddComponent<Skin>();
                var so = new SerializedObject(skin);
                so.FindProperty("_skinnedMeshRenderer").objectReferenceValue = smr;
                var bp = so.FindProperty("_bonePaths");
                bp.arraySize = r.RelPaths.Length;
                for (int k = 0; k < r.RelPaths.Length; k++) bp.GetArrayElementAtIndex(k).stringValue = "Root_Joint/" + r.RelPaths[k];
                so.FindProperty("_rootBonePath").stringValue = "Root_Joint/" + r.RootRel;
                so.ApplyModifiedPropertiesWithoutUndo();
                skins.Add(skin);
                smrs.Add(smr);
                skinLods.Add(new LOD(h[i], new Renderer[] { smr }));
            }
            var lootGroup = loot.AddComponent<LODGroup>();
            lootGroup.SetLODs(lootLods.ToArray());
            lootGroup.RecalculateBounds();
            var box = loot.AddComponent<BoxCollider>();
            box.center = b.Value.center;
            box.size = b.Value.size;

            var skinGroup = skinGo.AddComponent<LODGroup>();
            skinGroup.SetLODs(skinLods.ToArray());
            skinGroup.localReferencePoint = Vector3.zero;
            skinGroup.size = 2f;
            var sd = skinGo.AddComponent<SkinDress>();
            var sdo = new SerializedObject(sd);
            sdo.FindProperty("DecalTextureType").intValue = d.DecalTextureType;
            ECTUtil.SetArray(sdo.FindProperty("Renderers"), smrs);
            ECTUtil.SetArray(sdo.FindProperty("_lods"), skins);
            sdo.ApplyModifiedPropertiesWithoutUndo();
            skinGo.SetActive(false);   // vanilla: the worn model is off; DressItem switches it on when worn

            var di = root.AddComponent<DressItem>();
            di.LootPrefab = loot;
            di.DressPrefab = skinGo;
            return b.Value;
        }

        /// <summary>Rigid head item: root Dress + LODGroup, static meshes in the frame the game hangs it from the head in.</summary>
        static Bounds BuildRigid(ECTGearItem it, GearDefaults d, GameObject root, string meshFolder, List<string> notes)
        {
            var lods = new List<LOD>();
            var renderers = new List<UnityEngine.Object>();
            Bounds? b = null;
            float[] h = ECTNames.LodHeights(it.Rows.Count, true);
            for (int i = 0; i < it.Rows.Count; i++)
            {
                var r = it.Rows[i];
                var m = ECTUtil.ToMatrix(ECTGearCore.RigidTransform(ECTUtil.BindByBone(r)[ECTGearCore.HeadBone]));
                var mesh = StaticCopy(r.Smr.sharedMesh, m, meshFolder + "/" + ECTUtil.SafeName(r.MeshName) + "_rigid.asset");
                var go = new GameObject(r.MeshName);
                go.transform.SetParent(root.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterials = r.Smr.sharedMaterials;
                mr.shadowCastingMode = r.Smr.shadowCastingMode;
                renderers.Add(mr);
                lods.Add(new LOD(h[i], new Renderer[] { mr }));
                if (i == 0)
                {
                    b = mesh.bounds;
                    var box = go.AddComponent<BoxCollider>();
                    box.center = mesh.bounds.center;
                    box.size = mesh.bounds.size;
                }
            }
            var lg = root.AddComponent<LODGroup>();
            lg.SetLODs(lods.ToArray());
            lg.RecalculateBounds();
            var dress = root.AddComponent<Dress>();
            var so = new SerializedObject(dress);
            so.FindProperty("DecalTextureType").intValue = d.DecalTextureType;
            ECTUtil.SetArray(so.FindProperty("Renderers"), renderers);
            so.ApplyModifiedPropertiesWithoutUndo();
            if (it.Type == GearType.Headwear)
            {
                foreach (var mount in ECTGearCore.HelmetMounts)
                {
                    var mt = new GameObject(mount.Name).transform;
                    mt.SetParent(root.transform, false);
                    mt.localPosition = new Vector3(mount.Pos[0], mount.Pos[1], mount.Pos[2]);
                    mt.localRotation = ECTUtil.Quat(mount.Rot);
                }
                notes.Add("helmet mount points");
            }
            return b.Value;
        }

        /// <summary>A static (unskinned) copy of the mesh with every vertex moved by m.</summary>
        static Mesh StaticCopy(Mesh src, Matrix4x4 m, string assetPath)
        {
            var mesh = new Mesh { indexFormat = src.indexFormat };
            mesh.vertices = src.vertices.Select(v => m.MultiplyPoint3x4(v)).ToArray();
            var n = src.normals;
            if (n.Length > 0) mesh.normals = n.Select(v => m.MultiplyVector(v).normalized).ToArray();
            var t = src.tangents;
            if (t.Length > 0)
                mesh.tangents = t.Select(v => { var r = m.MultiplyVector(new Vector3(v.x, v.y, v.z)).normalized; return new Vector4(r.x, r.y, r.z, v.w); }).ToArray();
            var c = src.colors32;
            if (c.Length > 0) mesh.colors32 = c;
            var uv = new List<Vector4>();
            for (int ch = 0; ch < 8; ch++)
            {
                if (!src.HasVertexAttribute(VertexAttribute.TexCoord0 + ch)) continue;
                src.GetUVs(ch, uv);
                mesh.SetUVs(ch, uv);
            }
            mesh.subMeshCount = src.subMeshCount;
            for (int s = 0; s < src.subMeshCount; s++) mesh.SetTriangles(src.GetTriangles(s), s, false);
            mesh.RecalculateBounds();
            return ECTUtil.SaveMesh(mesh, assetPath);
        }
    }
}
