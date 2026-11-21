// EFT Character Toolkit - materials: one .mat per model material, on the game's own shaders (through the SDK's shader
// stubs), with textures found by file-name suffix next to the model:
//   <material>_d  albedo (for a cut-out material its alpha is the opacity)
//   <material>_n  normal map
//   <material>_g  gloss (white = shiny); or <material>_r roughness (inverted into a gloss map)
// in the model's folder or a "Textures" folder beside it (png, jpg, tga).
//
// Game facts (SPT 4.1 game files):
//  * Vanilla clothing / heads use p0/Reflective/Bumped Specular SMap_Decal, hands p0/Reflective/Bumped Specular SMap
//    (stencil 2), hair p0/Cutout/Bumped Diffuse. The game renders in gamma colour space, deferred.
//  * SMap shaders: _MainTex.a = specular mask, _SpecMap.r = gloss, _Cube = reflection cubemap.
//  * The SDK has no stub for p0/Cutout/Bumped Diffuse; one is written here (the build swaps every stub for the
//    game's shader by its canonical path id).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace EFTCharacterToolkit
{
    public sealed class EftPreset
    {
        public string Label, ShaderName;
        public long ShaderPathId;
        public float StencilType;
        public float Glossness = 1f, Specularness = 1f, BumpTiling = 1f, DecalPower = 0f;
        public Color Color = Color.white, SpecColor = Color.white;
        public Color? ReflectColor;
        public Vector4 SpecVals, DefVals, Temperature;
        public bool Cutout;
    }

    public static class ECTMaterials
    {
        public const string ShadersCab = "CAB-56d919bd5479d38f741da52a6beef92f";
        public const long SMapDecalPathId = 5560642222599436764;   // p0/Reflective/Bumped Specular SMap_Decal
        public const long SMapPathId = 6014991791773097075;        // p0/Reflective/Bumped Specular SMap
        public const long CutoutPathId = -5942632167267530218;     // p0/Cutout/Bumped Diffuse
        public const long CubeMattePathId = 972550011776207695;    // patron_cubemap_metall_matte
        public const string CubeMatteGuid = "757b7b0306d602641ae068706a1a2d26";
        public const float NoGlossSpecularness = 0.2f;
        public const float MaskSlope = 0.4f, MaskOffset = 0.03f, MaskConstant = 0.1f;   // specular mask = 0.4 * gloss + 0.03
        public const string PackedSuffix = "_eft";
        public const float DefaultCutoff = 0.3f;

        // medians over the vanilla materials of each part
        public static readonly EftPreset Upper = new EftPreset
        {
            Label = "top", ShaderName = "p0/Reflective/Bumped Specular SMap_Decal", ShaderPathId = SMapDecalPathId, StencilType = 1,
            SpecVals = new Vector4(1.1f, 2, 0, 0), DefVals = new Vector4(0.85f, 0.7f, 0, 0),
            ReflectColor = new Color(0.358f, 0.358f, 0.358f, 0.5f), Temperature = new Vector4(0.1f, 1, 1, 0),
        };
        public static readonly EftPreset Lower = new EftPreset
        {
            Label = "pants", ShaderName = Upper.ShaderName, ShaderPathId = SMapDecalPathId, StencilType = 1,
            SpecVals = new Vector4(1.1f, 2, 0, 0), DefVals = new Vector4(0.85f, 0.7f, 0, 0),
            ReflectColor = new Color(0.255f, 0.255f, 0.255f, 0.5f), Temperature = new Vector4(0.1f, 1, 1, 0),
        };
        public static readonly EftPreset Head = new EftPreset
        {
            Label = "head", ShaderName = Upper.ShaderName, ShaderPathId = SMapDecalPathId, StencilType = 1,
            SpecVals = new Vector4(1.0f, 3, 0, 0), DefVals = new Vector4(0.8f, 1.0f, 0, 0),
            ReflectColor = new Color(0.302f, 0.302f, 0.302f, 0.5f), Temperature = new Vector4(0f, 1, 2, 0),
        };
        public static readonly EftPreset Hands = new EftPreset
        {
            Label = "hands", ShaderName = "p0/Reflective/Bumped Specular SMap", ShaderPathId = SMapPathId, StencilType = 2,
            SpecVals = new Vector4(1.1f, 2, 0, 0), DefVals = new Vector4(0.8f, 0.7f, 0, 0),
            ReflectColor = new Color(0.198f, 0.198f, 0.198f, 0.5f), Temperature = new Vector4(0.1f, 1, 2, 0),
        };
        public static readonly EftPreset Hair = new EftPreset
        {
            Label = "cut-out", ShaderName = "p0/Cutout/Bumped Diffuse", ShaderPathId = CutoutPathId, StencilType = 0, Cutout = true,
            SpecVals = new Vector4(0.35f, 2, 0, 0), DefVals = new Vector4(0.8f, 1.0f, 0, 0),
            Temperature = new Vector4(0.1f, 0.3f, 0.5f, 0),
        };

        public static EftPreset PresetFor(BodyPart part, bool cutout)
        {
            if (cutout) return Hair;
            switch (part)
            {
                case BodyPart.Head: return Head;
                case BodyPart.Lower: return Lower;
                case BodyPart.Hands: return Hands;
                default: return Upper;
            }
        }

        /// <summary>File-name form of a material name, the same rule the Blender add-on writes textures with.</summary>
        public static string SafeFile(string s) => Regex.Replace(s ?? "material", @"[^A-Za-z0-9_.\-]", "_");

        public static string MaterialsFolder(string modelFolder) => modelFolder.TrimEnd(new[] { '/' }) + "/Materials";
        public static string HandsVariantPath(string matPath) =>
            Path.GetDirectoryName(matPath).Replace('\\', '/') + "/" + Path.GetFileNameWithoutExtension(matPath) + "_hands.mat";

        // ---------------------------------------------------------------- per model

        /// <summary>
        /// Gives every material of the model its own .mat in "Materials" (remapped in the model importer), sets it up for
        /// the part(s) that use it and makes a hands copy of a material that hands share with other parts.
        /// usage: material name -> parts using it (Ignore = gear). cutouts: material names the Blender export marked.
        /// </summary>
        public static bool Setup(ECTSource src, bool resetValues, List<string> log)
        {
            var mi = AssetImporter.GetAtPath(src.ModelPath) as ModelImporter;
            if (mi == null) { log.Add($"{src.Model}: not a model file"); return false; }
            string folder = MaterialsFolder(src.Folder);
            ECTUtil.EnsureFolder(folder);

            // 1. one external material per model material
            var usage = src.MaterialUsage();
            bool remapped = false;
            var mats = new Dictionary<string, Material>();
            foreach (var name in usage.Keys)
            {
                string path = folder + "/" + SafeFile(name) + ".mat";
                var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (mat == null)
                {
                    mat = new Material(FindImposterShader(SMapDecalPathId) ?? Shader.Find("Standard")) { name = Path.GetFileNameWithoutExtension(path) };
                    AssetDatabase.CreateAsset(mat, path);
                    log.Add($"  material {path} created");
                }
                mats[name] = mat;
                var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), name);
                if (!mi.GetExternalObjectMap().TryGetValue(id, out var cur) || cur != mat) { mi.AddRemap(id, mat); remapped = true; }
            }
            if (remapped)
            {
                AssetDatabase.WriteImportSettingsIfDirty(src.ModelPath);
                AssetDatabase.ImportAsset(src.ModelPath, ImportAssetOptions.ForceUpdate);
                src.Reload();
            }

            // 2. set each one up
            var cutouts = src.CutoutMaterials();
            bool ok = true;
            foreach (var kv in usage)
            {
                var parts = kv.Value;
                bool cutout = cutouts.Contains(kv.Key) || Regex.IsMatch(kv.Key, @"(^|[_\-. ])(cutout|hair|alpha)([_\-. ]|$)", RegexOptions.IgnoreCase);
                // a material only hands use is a hands material; one hands share with other parts gets a hands copy
                bool handsOnly = parts.Count == 1 && parts.Contains(BodyPart.Hands);
                var main = parts.Where(p => p != BodyPart.Hands).DefaultIfEmpty(BodyPart.Hands)
                                .OrderBy(p => p == BodyPart.Ignore ? 9 : (int)p).First();
                var notes = new List<string>();
                ok &= SetupOne(mats[kv.Key], src, kv.Key, handsOnly ? BodyPart.Hands : (main == BodyPart.Ignore ? BodyPart.Upper : main), cutout, resetValues, notes);
                log.Add($"  {kv.Key}: " + string.Join("; ", notes));
                if (parts.Contains(BodyPart.Hands) && !handsOnly)
                {
                    string hp = HandsVariantPath(AssetDatabase.GetAssetPath(mats[kv.Key]));
                    var hm = AssetDatabase.LoadAssetAtPath<Material>(hp);
                    bool fresh = hm == null;
                    if (fresh) { hm = new Material(mats[kv.Key]); AssetDatabase.CreateAsset(hm, hp); }
                    var hn = new List<string>();
                    SetupOne(hm, src, kv.Key, BodyPart.Hands, cutout, resetValues || fresh, hn);
                    log.Add($"  {kv.Key} (hands copy {Path.GetFileName(hp)}): " + string.Join("; ", hn));
                }
            }
            AssetDatabase.SaveAssets();
            return ok;
        }

        static bool SetupOne(Material mat, ECTSource src, string matName, BodyPart part, bool cutout, bool reset, List<string> notes)
        {
            var preset = PresetFor(part, cutout);
            var shader = cutout ? EnsureCutoutStub(notes) : FindImposterShader(preset.ShaderPathId);
            if (shader == null)
            {
                notes.Add($"no shader stub for '{preset.ShaderName}' in the project - is this the WTT-SDK project?");
                return false;
            }
            bool converting = mat.shader != shader;
            if (converting) mat.shader = shader;
            if (converting || reset) ApplyPreset(mat, preset);
            notes.Add(preset.ShaderName + $" ({preset.Label}{(converting || reset ? " values" : ", values kept")})");

            string alb = FindTexture(src, matName, "d"), nrm = FindTexture(src, matName, "n");
            string gloss = FindTexture(src, matName, "g"), rough = gloss == null ? FindTexture(src, matName, "r") : null;
            if (alb == null) notes.Add($"no albedo ({SafeFile(matName)}_d.png)");

            if (nrm != null)
            {
                SetImport(nrm, ti => { ti.textureType = TextureImporterType.NormalMap; });
                mat.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(nrm));
                notes.Add("normal " + Path.GetFileName(nrm));
            }

            if (cutout)
            {
                if (alb != null)
                {
                    float cutoff = mat.HasProperty("_Cutoff") ? mat.GetFloat("_Cutoff") : DefaultCutoff;
                    SetImport(alb, ti =>
                    {
                        ti.textureType = TextureImporterType.Default; ti.sRGBTexture = true;
                        ti.alphaSource = TextureImporterAlphaSource.FromInput; ti.alphaIsTransparency = true;
                        ti.mipMapsPreserveCoverage = true; ti.alphaTestReferenceValue = cutoff;
                    });
                    mat.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(alb));
                }
                notes.Add($"cut-out {mat.GetFloat("_Cutoff"):0.##} (albedo alpha = opacity)");
                return true;
            }

            if (mat.HasProperty("_Cube"))
            {
                var cube = FindCubemap();
                if (cube != null) mat.SetTexture("_Cube", cube); else notes.Add("cubemap stub not found (no reflections)");
            }

            string specPath = gloss ?? (rough != null ? InvertToGloss(rough, notes) : null);
            if (specPath != null)
            {
                SetImport(specPath, ti => { ti.textureType = TextureImporterType.Default; ti.sRGBTexture = true; });
                mat.SetTexture("_SpecMap", AssetDatabase.LoadAssetAtPath<Texture2D>(specPath));
                if (converting || reset) mat.SetFloat("_Specularness", preset.Specularness);
                notes.Add("gloss " + Path.GetFileName(specPath));
            }
            else
            {
                if (mat.HasProperty("_SpecMap")) mat.SetTexture("_SpecMap", null);
                if (converting || reset) mat.SetFloat("_Specularness", NoGlossSpecularness);
                notes.Add("no gloss map");
            }

            if (alb != null)
            {
                var packed = PackAlbedo(alb, specPath, notes);
                if (packed != null) { mat.SetTexture("_MainTex", packed); if (converting || reset) mat.SetFloat("_Glossness", preset.Glossness); }
                else
                {
                    mat.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(alb));
                    if (converting || reset) mat.SetFloat("_Glossness", MaskConstant);
                    notes.Add("albedo used as it is (its alpha is the specular mask)");
                }
            }
            EditorUtility.SetDirty(mat);
            return true;
        }

        static void ApplyPreset(Material m, EftPreset p)
        {
            void F(string n, float v) { if (m.HasProperty(n)) m.SetFloat(n, v); }
            void C(string n, Color? v) { if (v.HasValue && m.HasProperty(n)) m.SetColor(n, v.Value); }
            void V(string n, Vector4 v) { if (m.HasProperty(n)) m.SetVector(n, v); }
            F("_StencilType", p.StencilType);
            F("_Glossness", p.Glossness);
            F("_Specularness", p.Specularness);
            F("_BumpTiling", p.BumpTiling);
            F("_DecalPower", p.DecalPower);
            F("_Cutoff", p.Cutout ? DefaultCutoff : 0.5f);
            C("_Color", p.Color);
            C("_SpecColor", p.SpecColor);
            C("_ReflectColor", p.ReflectColor);
            V("_SpecVals", p.SpecVals);
            V("_DefVals", p.DefVals);
            V("_Temperature", p.Temperature);
            F("_SkinnedMeshMaterial", 0f);
            m.shaderKeywords = new string[0];   // vanilla character materials carry no keywords
            m.renderQueue = -1;
        }

        // ---------------------------------------------------------------- textures

        static readonly string[] TexExt = { ".png", ".jpg", ".jpeg", ".tga" };

        static string FindTexture(ECTSource src, string matName, string suffix)
        {
            string stem = SafeFile(matName) + "_" + suffix;
            foreach (var dir in new[] { src.Folder, src.Folder + "/Textures", src.Folder + "/textures" })
                foreach (var ext in TexExt)
                {
                    string p = dir + "/" + stem + ext;
                    if (File.Exists(p) && AssetDatabase.LoadAssetAtPath<Texture2D>(p) != null) return p;
                }
            return null;
        }

        static void SetImport(string path, Action<TextureImporter> set)
        {
            if (!(AssetImporter.GetAtPath(path) is TextureImporter ti)) return;
            var before = EditorJsonUtility.ToJson(ti);
            set(ti);
            if (EditorJsonUtility.ToJson(ti) != before) ti.SaveAndReimport();
        }

        static bool CanRead(string p) { string e = Path.GetExtension(p ?? "").ToLowerInvariant(); return e == ".png" || e == ".jpg" || e == ".jpeg"; }

        static Texture2D LoadFile(string path)
        {
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            if (!ImageConversion.LoadImage(t, File.ReadAllBytes(path), false)) { UnityEngine.Object.DestroyImmediate(t); return null; }
            if (t.format == TextureFormat.RGBA32 || t.format == TextureFormat.RGB24 || t.format == TextureFormat.ARGB32) return t;
            var px = t.GetPixels32();
            if (t.format == TextureFormat.R8 || t.format == TextureFormat.R16 || t.format == TextureFormat.Alpha8)
                for (int i = 0; i < px.Length; i++) { byte v = t.format == TextureFormat.Alpha8 ? px[i].a : px[i].r; px[i] = new Color32(v, v, v, 255); }
            var o = new Texture2D(t.width, t.height, TextureFormat.RGBA32, false, true);
            o.SetPixels32(px); o.Apply(false);
            UnityEngine.Object.DestroyImmediate(t);
            return o;
        }

        static string Stamp(params string[] paths) => "ect1|" + string.Join("|", paths.Select(p =>
            p == null || !File.Exists(p) ? "-" : AssetDatabase.AssetPathToGUID(p) + ":" + new FileInfo(p).Length + ":" + new FileInfo(p).LastWriteTimeUtc.Ticks));

        static bool Fresh(string outPath, string stamp) =>
            File.Exists(outPath) && AssetImporter.GetAtPath(outPath) is AssetImporter imp && imp.userData == stamp;

        /// <summary>Writes &lt;albedo&gt;_eft.png: RGB = albedo, A = specular mask from the gloss map (a constant without one).</summary>
        static Texture2D PackAlbedo(string albPath, string glossPath, List<string> notes)
        {
            if (!CanRead(albPath)) { notes.Add("albedo is not png/jpg, cannot pack the specular mask"); return null; }
            if (glossPath != null && !CanRead(glossPath)) glossPath = null;
            string outPath = Path.GetDirectoryName(albPath).Replace('\\', '/') + "/" + Path.GetFileNameWithoutExtension(albPath) + PackedSuffix + ".png";
            string stamp = Stamp(albPath, glossPath);
            if (!Fresh(outPath, stamp))
            {
                var alb = LoadFile(albPath);
                if (alb == null) { notes.Add("could not read the albedo"); return null; }
                var gl = glossPath != null ? LoadFile(glossPath) : null;
                try
                {
                    var px = alb.GetPixels32();
                    int w = alb.width, h = alb.height;
                    bool same = gl != null && gl.width == w && gl.height == h;
                    var g = same ? gl.GetPixels32() : null;
                    byte constant = (byte)Mathf.RoundToInt(MaskConstant * 255f);
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            int i = y * w + x;
                            if (gl == null) { px[i].a = constant; continue; }
                            float gv = same ? g[i].r / 255f : gl.GetPixelBilinear((x + 0.5f) / w, (y + 0.5f) / h).r;
                            px[i].a = (byte)Mathf.RoundToInt(Mathf.Clamp01(MaskSlope * gv + MaskOffset) * 255f);
                        }
                    var o = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
                    o.SetPixels32(px);
                    File.WriteAllBytes(outPath, ImageConversion.EncodeToPNG(o));
                    UnityEngine.Object.DestroyImmediate(o);
                }
                finally { UnityEngine.Object.DestroyImmediate(alb); if (gl != null) UnityEngine.Object.DestroyImmediate(gl); }
                AssetDatabase.ImportAsset(outPath, ImportAssetOptions.ForceSynchronousImport);
                notes.Add("wrote " + Path.GetFileName(outPath) + (glossPath != null ? " (alpha = specular mask from gloss)" : " (constant specular mask)"));
            }
            var src = AssetImporter.GetAtPath(albPath) as TextureImporter;
            SetImport(outPath, ti =>
            {
                ti.textureType = TextureImporterType.Default; ti.sRGBTexture = true;
                ti.alphaSource = TextureImporterAlphaSource.FromInput; ti.alphaIsTransparency = false;
                if (src != null) { ti.maxTextureSize = src.maxTextureSize; ti.textureCompression = src.textureCompression; }
                ti.userData = stamp;
            });
            return AssetDatabase.LoadAssetAtPath<Texture2D>(outPath);
        }

        /// <summary>Roughness-only textures: writes &lt;roughness&gt;_eft.png = 1 - roughness.</summary>
        static string InvertToGloss(string roughPath, List<string> notes)
        {
            if (!CanRead(roughPath)) { notes.Add("roughness map is not png/jpg"); return null; }
            string outPath = Path.GetDirectoryName(roughPath).Replace('\\', '/') + "/" + Path.GetFileNameWithoutExtension(roughPath) + PackedSuffix + ".png";
            string stamp = Stamp(roughPath);
            if (!Fresh(outPath, stamp))
            {
                var t = LoadFile(roughPath);
                if (t == null) return null;
                var px = t.GetPixels32();
                for (int i = 0; i < px.Length; i++) { byte v = (byte)(255 - px[i].r); px[i] = new Color32(v, v, v, 255); }
                t.SetPixels32(px);
                File.WriteAllBytes(outPath, ImageConversion.EncodeToPNG(t));
                UnityEngine.Object.DestroyImmediate(t);
                AssetDatabase.ImportAsset(outPath, ImportAssetOptions.ForceSynchronousImport);
                notes.Add("wrote " + Path.GetFileName(outPath) + " (1 - roughness)");
            }
            SetImport(outPath, ti => ti.userData = stamp);
            return outPath;
        }

        // ---------------------------------------------------------------- SDK stubs

        static readonly Dictionary<long, Shader> _shaders = new Dictionary<long, Shader>();
        static readonly Regex PathIdRx = new Regex("\"imposter\\.canonicalPathID\"\\s*:\\s*(-?\\d+)");

        static long PathIdOf(string userData)
        {
            var m = PathIdRx.Match(userData ?? "");
            return m.Success && long.TryParse(m.Groups[1].Value, out long v) ? v : 0;
        }

        /// <summary>The SDK's stub (imposter) for a game shader, by its canonical path id.</summary>
        public static Shader FindImposterShader(long pathId)
        {
            if (_shaders.TryGetValue(pathId, out var c) && c != null) return c;
            foreach (var guid in AssetDatabase.FindAssets("t:Shader", new[] { "Assets" }))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                var imp = AssetImporter.GetAtPath(p);
                if (imp == null || PathIdOf(imp.userData) != pathId) continue;
                var sh = AssetDatabase.LoadAssetAtPath<Shader>(p);
                if (sh != null) { _shaders[pathId] = sh; return sh; }
            }
            return null;
        }

        static Texture FindCubemap()
        {
            string p = AssetDatabase.GUIDToAssetPath(CubeMatteGuid);
            if (!string.IsNullOrEmpty(p) && AssetImporter.GetAtPath(p) is AssetImporter imp && PathIdOf(imp.userData) == CubeMattePathId)
                return AssetDatabase.LoadAssetAtPath<Texture>(p);
            foreach (var guid in AssetDatabase.FindAssets("t:Cubemap", new[] { "Assets" }))
            {
                string q = AssetDatabase.GUIDToAssetPath(guid);
                if (AssetImporter.GetAtPath(q) is AssetImporter i2 && PathIdOf(i2.userData) == CubeMattePathId)
                    return AssetDatabase.LoadAssetAtPath<Texture>(q);
            }
            return null;
        }

        public static Shader EnsureCutoutStub(List<string> log)
        {
            var sh = FindImposterShader(CutoutPathId);
            if (sh != null) return sh;
            string folder = AssetDatabase.IsValidFolder("Assets/Shader Assets") ? "Assets/Shader Assets" : "Assets/EFT Shader Stubs";
            ECTUtil.EnsureFolder(folder);
            string path = folder + "/Cutout_Bumped Diffuse.shader";
            if (!(File.Exists(path) && File.ReadAllText(path).Contains("Shader \"p0/Cutout/Bumped Diffuse\"")))
            {
                if (File.Exists(path)) path = AssetDatabase.GenerateUniqueAssetPath(path);
                File.WriteAllText(path, CutoutStubSource, new System.Text.UTF8Encoding(false));
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var imp = AssetImporter.GetAtPath(path);
            if (imp == null) { log?.Add("could not import the cut-out shader stub " + path); return null; }
            imp.userData = "{\r\n  \"imposter.canonicalCabID\": \"" + ShadersCab + "\",\r\n  \"imposter.canonicalPathID\": " + CutoutPathId + "\r\n}";
            imp.SetAssetBundleNameAndVariant("shaders", "");
            imp.SaveAndReimport();
            _shaders.Remove(CutoutPathId);
            log?.Add("created shader stub " + path + " (stands in for the game's p0/Cutout/Bumped Diffuse)");
            return FindImposterShader(CutoutPathId);
        }

        // Editor preview only: the build swaps this for the game's own shader. Property names / defaults are the game's.
        const string CutoutStubSource =
@"Shader ""p0/Cutout/Bumped Diffuse"" {
	Properties {
		[MaterialEnum(Static, 0, Characters, 1, Hands, 2)] _StencilType (""_StencilType"", Float) = 0
		_Color (""Main Color"", Color) = (1,1,1,1)
		_MainTex (""Base (RGB) Trans (A)"", 2D) = ""white"" {}
		_BumpMap (""Normalmap"", 2D) = ""bump"" {}
		_Cutoff (""Alpha cutoff"", Range(0,1)) = 0.5
		_SpecVals (""Specular Vals"", Vector) = (0.35,2,0,0)
		_DefVals (""Defuse Vals"", Vector) = (0.1,2.5,0,0)
		_Temperature (""_Temperature(min, max, factor)"", Vector) = (0.1,0.38,0.3,0)
		_Factor (""Z Offset Angle"", Float) = 0
		_Units (""Z Offset Forward"", Float) = 0
	}
	SubShader {
		Tags { ""Queue"" = ""AlphaTest"" ""IgnoreProjector"" = ""True"" ""RenderType"" = ""TransparentCutout"" }
		LOD 300
		CGPROGRAM
		#pragma surface surf Lambert alphatest:_Cutoff
		sampler2D _MainTex;
		sampler2D _BumpMap;
		fixed4 _Color;
		struct Input { float2 uv_MainTex; };
		void surf (Input IN, inout SurfaceOutput o) {
			fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
			o.Albedo = c.rgb;
			o.Alpha = c.a;
			o.Normal = UnpackNormal(tex2D(_BumpMap, IN.uv_MainTex));
		}
		ENDCG
	}
	FallBack ""Legacy Shaders/Transparent/Cutout/Diffuse""
}
";
    }
}
