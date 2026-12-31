using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EFT;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace FemReshapeEverything
{
    /// <summary>
    /// The other way round from fitting gear to the body: the head (hair included) and the torso give way to what is worn
    /// over them. The inside of each piece of gear is mapped as seen from within (from the middle of the head, or out
    /// from the spine), and every point of the body that pokes through it, or comes close, is eased in under it, with the
    /// dent fading out past the gear's edges. What the gear covers all round cannot be seen, so it may go as deep as it
    /// has to; what shows past an edge or round a thin strap is held to the most set. The pull goes into the points of a copy
    /// of the renderer's mesh, so the body's own shapes and weights work as before, and a new fit only rewrites those points.
    /// Head gear can also give way itself: it grows out from the middle of the head, smoothly and so keeping its shape,
    /// over what would show through, before the head gives way for what is left. It is worked out again when the gear or
    /// the shape changes.
    /// </summary>
    internal static partial class GearFit
    {
        private const float CheckInterval = 0.25f;
        private const float SettleTime = 0.4f;
        // Under the loading cover nothing of a fit that starts early is seen: a piece still loading only means one more fit,
        // and the cover stays up until it is on. So a covered character waits only for its gear to stop changing.
        private const float SettleCovered = 0.12f;
        // A renderer pulled in less than this keeps its own mesh.
        private const float LeastPull = 0.0003f;
        // The head's map: one square per side of a cube around the middle of the head, and a coarse one of the head itself.
        private const int Cube = 128, CoarseCube = 24;
        // The torso's map: around the spine and along it.
        private const int Around = 256, CoarseAround = 64;
        private const float Row = 0.005f, CoarseRow = 0.02f;
        private const float BelowPelvis = 0.15f, AboveNeck = 0.05f;
        // Only head points this close to the head bone set the middle of the head (long hair would pull it down).
        private const float HeadReach = 0.2f;
        // Gear met almost side-on (the edge of a strap, a rim) is not a surface the body can lie under.
        private const float SideOn = 0.3f;
        // How far past a gear edge the dent spreads, in steps of the give, looked at in this many directions.
        private static readonly float[] Spread = { 0.15f, 0.3f, 0.5f, 0.75f, 1f, 1.4f, 1.9f, 2.5f, 3.2f };
        // On the head the dent has further to fade, from what is deep under a cover.
        private static readonly float[] HeadSpread = { 0.15f, 0.3f, 0.5f, 0.75f, 1f, 1.4f, 1.9f, 2.5f, 3.2f, 4.2f, 5.5f, 7f };
        // How much of the gear lies around a point, looked at this far off to the sides (radians): all round is a cover, a
        // few directions are a strap or an edge.
        private static readonly float[] CoverAngles = { 0.3f, 0.6f };
        private static float CoverFrom = 0.55f, CoverFull = 0.9f;
        // An opening (an eye or mouth hole, not an outer edge): gear all round, none close by, looked at this far off (radians).
        // What is in it, or at its rim, is seen, so it moves only this far (m).
        private static readonly float[] OpenAngles = { 0.05f, 0.1f, 0.16f };
        private static float OpenShare = 0.3f, OpenMost = 0.003f;
        // A backing set into a mask's eye holes (or a pad inside a helmet) lies this far nearer than the gear on two opposite
        // sides of it, looked at this far off (radians): the face belongs in front of it, so it is not a surface to go under.
        private static readonly float[] RecessAngles = { 0.35f, 0.6f };
        private static float RecessDepth = 0.02f;
        // How deep a cover may take a point.
        private static float CoveredMost = 0.25f;
        // What sticks out past a strap or edge by more than this stays on top of it, rather than crumple to go under.
        private static float StrapFade = 0.015f;
        // Unless the gear wraps much of the head (this share of all directions, from none to fully): a hood or a helmet takes
        // what sticks out past its edges under it, up to the larger fade.
        private static float WrapFrom = 0.2f, WrapFull = 0.35f, WrapFade = 0.04f;
        // Gear grows out over what shows through across this much of the head (cosine of the angle), so it keeps its shape.
        private const int GrowCube = 16;
        private static float GrowReach = 0.64f;
        // Gear the head also goes under grows only for what is left after this much, past an edge or through an opening;
        // what it covers gets the room set in the settings.
        private static float SeenRoom = 0.004f;

        // How steeply a dent under head gear rises off to the side of it: 1 is 45 degrees (tests tune it).
        private static float ConeSlope = 1f;
        // Tests only: above 0 the head pass logs, per mesh, why its points were or were not pulled in.
        private static float HeadProbe = 0f;
        // The most points a piece of the head may have to be moved whole (a hair card or a lock, not the skin of the head).
        private const int PieceMost = 3000;
        private const int Spokes = 8;
        private static readonly float[] SpokeCos = new float[Spokes], SpokeSin = new float[Spokes];
        // How much of the way to the middle of the head gear modeled into the head goes when put away.
        private const float PutAwayShare = 0.9f;
        private static readonly HashSet<string> TorsoBones = new HashSet<string>
        {
            "Base HumanPelvis", "Base HumanSpine1", "Base HumanSpine2", "Base HumanSpine3", "Base HumanRibcage"
        };

        static GearFit()
        {
            for (int j = 0; j < Spokes; j++)
            {
                float phi = j * (2f * Mathf.PI / Spokes);
                SpokeCos[j] = (float)Math.Cos(phi);
                SpokeSin[j] = (float)Math.Sin(phi);
            }
        }

        private sealed class Clone
        {
            public SkinnedMeshRenderer Renderer;
            // Rigid gear has its mesh on one of these instead, moved outright.
            public MeshFilter Filter;
            public PlayerBody Body;
            public Mesh Base;
            public Mesh Mesh;
            // Its points without a fit, and with the fit it has now.
            public Vector3[] Rest, Now;
            public bool Gear;
            // What it was made with: the same again needs no new mesh.
            public long Hash;
        }

        /// <summary>
        /// A mesh's points and blend shapes, read once, with the weights to use: shapes are added off the main thread, so a
        /// weight changing on the page's character needs no new reading.
        /// </summary>
        /// <summary>
        /// A mesh's rest points and the blend shape frames read so far, shared by every body that wears the mesh (30 bots
        /// in one outfit read it once, not 30 times). Filled on the main thread only; workers only read what was filled
        /// before their fit started. Dropped with the mesh (PruneCaches).
        /// </summary>
        private sealed class MeshShapes
        {
            public Vector3[] Rest;
            public float[][] FrameWeights;
            public Vector3[][][] Frames;
        }

        private static readonly Dictionary<Mesh, MeshShapes> SharedShapes = new Dictionary<Mesh, MeshShapes>();

        private static MeshShapes ShapesOf(Mesh src)
        {
            if (!SharedShapes.TryGetValue(src, out var shared) || shared.Rest.Length != src.vertexCount)
            {
                int count = src.blendShapeCount;
                SharedShapes[src] = shared = new MeshShapes
                {
                    Rest = Il2CppCompat.Vertices(src), FrameWeights = new float[count][], Frames = new Vector3[count][][]
                };
            }
            return shared;
        }

        private sealed class ShapeSet
        {
            private readonly Mesh _src;
            private readonly Vector3[] _rest;
            private readonly float[] _weights;
            private readonly float[][] _frameWeights;
            private readonly Vector3[][][] _frames;

            public ShapeSet(Mesh src)
            {
                _src = src;
                var shared = ShapesOf(src);
                _rest = shared.Rest;
                _weights = new float[shared.Frames.Length];
                _frameWeights = shared.FrameWeights;
                _frames = shared.Frames;
            }

            /// <summary>The mesh read from is gone (a copy unused for a while is freed): shapes not read yet cannot be.</summary>
            public bool Gone => _src == null;

            /// <summary>Takes the renderer's weights now (main thread); true if any changed.</summary>
            public bool Weigh(SkinnedMeshRenderer smr)
            {
                bool changed = false;
                for (int s = 0; s < _weights.Length; s++)
                {
                    float w = smr.GetBlendShapeWeight(s);
                    if (w != _weights[s])
                    {
                        _weights[s] = w;
                        changed = true;
                    }
                    if (w < 0.01f || _frames[s] != null)
                    {
                        continue;
                    }
                    // Filled completely before it is published, so a worker never sees a part-read shape.
                    int frames = _src.GetBlendShapeFrameCount(s);
                    var read = new Vector3[frames][];
                    var readWeights = new float[frames];
                    for (int k = 0; k < frames; k++)
                    {
                        readWeights[k] = _src.GetBlendShapeFrameWeight(s, k);
                        read[k] = Il2CppCompat.FrameDeltas(_src, s, k, _rest.Length);
                    }
                    _frameWeights[s] = readWeights;
                    _frames[s] = read;
                }
                return changed;
            }

            /// <summary>The points with the shapes at their weights (in-between frames too), written over the array given if any.</summary>
            public Vector3[] Apply(Vector3[] points)
            {
                int n = _rest.Length;
                points = points ?? new Vector3[n];
                Array.Copy(_rest, points, n);
                for (int s = 0; s < _weights.Length; s++)
                {
                    float w = _weights[s];
                    if (w < 0.01f || _frames[s] == null || _frames[s].Length == 0)
                    {
                        continue;
                    }
                    var weights = _frameWeights[s];
                    int k = 0;
                    while (k < weights.Length - 1 && weights[k] < w)
                    {
                        k++;
                    }
                    float wk = weights[k];
                    var frame = _frames[s][k];
                    if (k == 0 || w >= wk)
                    {
                        float f = wk > 0f ? w / wk : 1f;
                        for (int i = 0; i < n; i++)
                        {
                            points[i] += frame[i] * f;
                        }
                    }
                    else
                    {
                        float wp = weights[k - 1];
                        var before = _frames[s][k - 1];
                        float f = (w - wp) / (wk - wp);
                        for (int i = 0; i < n; i++)
                        {
                            points[i] += before[i] + (frame[i] - before[i]) * f;
                        }
                    }
                }
                return points;
            }
        }

        /// <summary>A finished fit, kept by what it depends on: the same things shown again get it at once.</summary>
        private sealed class Fit
        {
            public readonly List<Target> Targets = new List<Target>();
            public readonly List<Shell> Shells = new List<Shell>();
        }

        /// <summary>A renderer of the body to fit: its points as posed now, and what it gets.</summary>
        private sealed class Target
        {
            public SkinnedMeshRenderer Renderer;
            public Mesh Base;
            public bool HeadPart;
            public Vector3[] Points;
            public BoneWeight[] Weights;
            public Matrix4x4[] Mats;
            public bool[] HeadBone, TorsoBone;
            // On her: bones on or under her thighs (her hips, where they sit above her hip joints).
            public bool[] HipBone;
            // Its name for the logs, read on the main thread.
            public string Name;
            // Points of gear modeled into the head (BuiltInGear); null on most heads.
            public bool[] BuiltIn;
            // On the head: which separate piece of the mesh each point is on (a hair card, a lash strip), and how many
            // points each piece has. Null where not read.
            public int[] Island, IslandSize;
            public int[] Tris; // only while the head probe is on
            // Worked out off the main thread
            public Vector3[] World;
            public Matrix4x4[] Skin;
            public ShapeSet Shapes;
            public bool Changed;
            public Vector3[] HeadPull, TorsoPull;
            public Vector3[] Deltas;
            public float Most;
            public long Hash;
        }

        /// <summary>A piece of gear to fit under: its points, placed by its bones or (rigid) by Mats[0].</summary>
        private sealed class Shell
        {
            public Vector3[] Points;
            public BoneWeight[] Weights;
            public Matrix4x4[] Mats;
            public int[] Triangles;
            public bool Head;
            // Head gear that may grow out; Mapped when its surface counts (the nearest level of detail).
            public bool Moves, Mapped = true;
            public Renderer Renderer;
            public Mesh Base;
            public Vector3[] Grown;
            // Worn in layers (armor 0, rig 1, backpack 2), each giving way to those over it; -1 stays as it is.
            public int Layer = -1;
            // A further level of detail of layered gear: moved like the rest, but it holds nothing in.
            public bool Far;
            public ShapeSet Shapes;
            public bool Changed;
            // Its points around the head and the spine, before it moves.
            public Vector3[] HeadRead, TorsoRead;
            // On a retargeted body (GearFitHer): the piece it belongs to and its name for the log, a pack (moved as one
            // piece), its bones' way into the body template's space, and which of its bones are the torso's.
            public GameObject Piece;
            public string Name;
            public bool Pack;
            // From the same mod as the worn outfit, made to fit it: nothing gives way to it and it gives way to nothing,
            // it only follows the body's reshaping.
            public bool Same;
            public Matrix4x4[] ToTemplate;
            public bool[] FollowBone;
            public Vector3[] Deltas;
            public float Most;
            public long Hash;
        }

        private sealed class Work
        {
            public PlayerBody Body;
            // What the fit depends on, and the same without the numbers: changing only those needs no new reading.
            public long Key, Shape, Pieces;
            // Kept for the page's character, so a slider there is answered from what was already read.
            public bool Keep;
            // When the fit was wanted (the change seen), read on the main thread, and handed to the background.
            public float WantedAt, ReadMs, StartedAt;
            public System.Diagnostics.Stopwatch Clock;
            public float HeadGap, HeadGive, HeadMost, BodyGap, BodyGive, BodyMost, LayerGap, LayerGive, LayerMost;
            public bool BodyGives;
            public int SameCount;
            // A retargeted body: her meshes are the body, and (Fit gear to body) the vests and packs follow her shape.
            public bool Her, Follow;
            // What following her did, for the log.
            public string FollowNote;
            // Which of the two passes this run does; the other keeps what it worked out last time.
            public bool RedoHead = true, RedoTorso = true;
            public readonly List<Target> Targets = new List<Target>();
            public readonly List<Shell> Shells = new List<Shell>();
            public bool Head, Torso, PutAway;
            public Vector3 HeadOrigin;
            public Matrix4x4 HeadFrame, HeadBack, TorsoFrame, TorsoBack;
            public float Length;
            // On her: her hip joints' height in the torso frame; her points on her thighs above it are her hips.
            public float HipY = float.NaN;
            // Her hip points count only below this (her torso's own lowest row, less a band): where her torso is read, unchanged.
            public float HipBelow = float.NaN;
            public float Gap, Give, Most, GearMost, HeadFirst, Slope;
            public Task Task;
            public string Error;
        }

        private sealed class BodyState
        {
            public long Key, Wanted;
            // The pieces of gear the fit went on: two items can share a model, which the key cannot tell.
            public long Pieces;
            public float SettleAt, NextCheck, WantedAt;
            // Fits that failed in a row: each waits twice as long before it is tried again (10 s up to about 5 min).
            public int Failures;
            // Looked at every frame until then: just shown, it should not be seen without its fit.
            public float QuickUntil;
            public Work Running, Kept;
            // Retargeted when last looked at: her meshes or the game's are the body. Own: shown as made, its gear followed.
            public bool Her, Own;
            // Finished, and remembered once nothing has changed since (a slider being dragged leaves nothing behind).
            public Work Done;
        }

        private static readonly Dictionary<Component, Clone> Clones = new Dictionary<Component, Clone>();
        private static readonly Dictionary<Mesh, Clone> CloneByMesh = new Dictionary<Mesh, Clone>();
        private static readonly Dictionary<PlayerBody, BodyState> States = new Dictionary<PlayerBody, BodyState>();
        private static readonly Dictionary<Mesh, Mesh> Copies = new Dictionary<Mesh, Mesh>();
        // When each copy was last read: copies of gear no longer worn are let go after a while.
        private static readonly Dictionary<Mesh, float> CopyUsedAt = new Dictionary<Mesh, float>();
        private const float CopyKeep = 120f;
        private static readonly Dictionary<Component, SkinnedMeshRenderer[]> SkinRenderers = new Dictionary<Component, SkinnedMeshRenderer[]>();
        private static readonly Dictionary<GameObject, List<Renderer>> GearRenderers = new Dictionary<GameObject, List<Renderer>>();
        // When each gear piece's parts were last listed: the game reuses pieces, and parts (a visor, a headset) come and go.
        private static readonly Dictionary<GameObject, float> GearListedAt = new Dictionary<GameObject, float>();
        private const float GearRelist = 2f;
        private static readonly HashSet<string> Warned = new HashSet<string>();
        private static readonly List<Clone> CloneList = new List<Clone>();
        private static readonly List<PlayerBody> Gone = new List<PlayerBody>();
        private static readonly List<GameObject> HeadGearNow = new List<GameObject>();
        private static readonly List<GameObject> GrowGearNow = new List<GameObject>();
        private static readonly List<GameObject> TorsoGearNow = new List<GameObject>();
        // Worn pieces from the same mod as the worn outfit (a matched set): never eased under, only followed.
        private static readonly HashSet<GameObject> SameModNow = new HashSet<GameObject>();
        private static string _lastSame;
        private static string _gatherWhy;
        private static int _sameLogs;
        private static readonly Dictionary<GameObject, int> TorsoLayers = new Dictionary<GameObject, int>();
        // The slot of each piece of torso gear, as GearNow found it.
        private static readonly Dictionary<GameObject, EFT.InventoryLogic.EquipmentSlot> TorsoSlots = new Dictionary<GameObject, EFT.InventoryLogic.EquipmentSlot>();
        // How far each body's torso was last eased in under its gear (m): what the RESHAPE page's outfit fix goes by.
        private static readonly Dictionary<PlayerBody, float> TorsoDepth = new Dictionary<PlayerBody, float>();
        private static readonly Dictionary<long, Fit> Fits = new Dictionary<long, Fit>();
        private static readonly Queue<long> FitOrder = new Queue<long>();
        private const int FitsKept = 24;
        private const float QuickTime = 3f;
        private static float _nextPrune;
        private static int _logged;
        private static readonly HashSet<string> LoggedErrors = new HashSet<string>();

        internal static bool Enabled => Plugin.ReshapeGear.Value
                                        && (Plugin.FitHeadToHeadgear.Value || Plugin.FitHeadToFaceGear.Value || Plugin.FitBodyToGear.Value
                                            || Plugin.FitHeadgearToHead.Value || Plugin.FitFaceGearToHead.Value || Plugin.FitGearToGear.Value
                                            || Plugin.FitGear.Value && (RetargetCompat.Installed && RetargetCompat.IsOn || !Plugin.ReshapeBody.Value));

        private static int _stateLogged;
        private static string _lastState;

        /// <summary>The fit's switches, logged each time they change: what to read first when the gear stops fitting.</summary>
        private static void LogState()
        {
            string state = $"on {Enabled} (Reshape gear {Plugin.ReshapeGear.Value}, Reshape body {Plugin.ReshapeBody.Value}, Fit gear to body {Plugin.FitGear.Value}, "
                           + $"body gives way {Plugin.FitBodyToGear.Value}, retarget installed {RetargetCompat.Installed}, retarget on {RetargetCompat.IsOn})";
            if (state == _lastState || _stateLogged >= 200)
            {
                return;
            }
            _lastState = state;
            _stateLogged++;
            Plugin.Log.LogInfo($"Gear fit switches: {state}");
        }

        // Each body's last fit, or why it was not fitted, for the SUMMARY page and the log.
        private static readonly Dictionary<PlayerBody, string> Status = new Dictionary<PlayerBody, string>();
        private static readonly Dictionary<PlayerBody, string> StatusLogged = new Dictionary<PlayerBody, string>();
        private static int _statusLogs;

        /// <summary>Notes a body's fit or why it was skipped; a change is logged (skips with their reason), not every frame.</summary>
        private static void SetStatus(PlayerBody body, string status, bool log = true)
        {
            if (body == null)
            {
                return;
            }
            Status[body] = status;
            if (!log || (StatusLogged.TryGetValue(body, out var last) && last == status) || _statusLogs >= 400)
            {
                return;
            }
            StatusLogged[body] = status;
            _statusLogs++;
            Plugin.Log.LogInfo($"Gear fit status: {body.name}: {status}");
        }

        /// <summary>The SUMMARY page's line: whether gear reshape is on and what it did with this body, or why not.</summary>
        internal static string StatusLine(PlayerBody body)
        {
            string head = !Plugin.ReshapeGear.Value ? "Gear reshape: off" : !Enabled ? "Gear reshape: on, but every fit switch is off" : "Gear reshape: on";
            if (!Enabled)
            {
                return "<alpha=#99>" + head;
            }
            if (body == null)
            {
                return "<alpha=#99>" + head + ", no character on the page yet";
            }
            return "<alpha=#99>" + head + ", " + (Status.TryGetValue(body, out var st) ? st : "not looked at yet");
        }

        /// <summary>Why a body is not fitted at all.</summary>
        private static string NotFittedWhy(BodyInfo info)
        {
            if (info == null)
            {
                return "not known";
            }
            if (!Plugin.Reshape.Value)
            {
                return "Reshape is off";
            }
            if (!info.Known)
            {
                return "whose body it is is not known yet";
            }
            return "not reshaped, not retargeted and not shown as made (its group is off, or it is not hers)";
        }

        /// <summary>A fitted body's line: what it was fitted to, how much eased in, and what only follows.</summary>
        private static string StatusOf(BodyInfo info, int eased, float most, int same)
        {
            int gear = info.Gear.Count + info.HeadGear.Count + info.FaceGear.Count;
            string to = info.Retargeted ? "to her (retargeted)" : info.OwnBody ? "to the body shown" : "to the reshaped body";
            string what = eased > 0 ? $"{eased} mesh(es) eased in under gear by up to {most * 1000f:0} mm" : "nothing needed easing in";
            return $"{gear} gear piece(s) fitted {to}: {what}" + (same > 0 ? $"; {same} from the outfit's own mod only follow the body" : "")
                   + (Follows(info) ? "; gear follows the body" : "");
        }

        private static bool Fitted(BodyInfo info) => info.Reshaped || info.Retargeted || info.OwnBody;

        /// <summary>The mesh a fitted copy was made from; any other mesh is its own.</summary>
        internal static Mesh BaseOf(Mesh mesh)
        {
            return mesh != null && CloneByMesh.TryGetValue(mesh, out var clone) ? clone.Base : mesh;
        }

        internal static bool IsClone(Mesh mesh) => mesh != null && CloneByMesh.ContainsKey(mesh);

        /// <summary>How far the body's torso was last eased in under its gear, in mm; false if it has not been fitted.</summary>
        internal static bool TorsoDepthOf(PlayerBody body, out float mm)
        {
            bool known = body != null && TorsoDepth.TryGetValue(body, out mm);
            mm = known ? TorsoDepth[body] * 1000f : 0f;
            return known;
        }

        /// <summary>A fit setting changed: its value is part of what each fit depends on, so every body looks again now.</summary>
        internal static void SettingsChanged()
        {
            foreach (var st in States.Values)
            {
                st.NextCheck = 0f;
            }
        }

        // ---- per frame ----

        public static void Update(Dictionary<PlayerBody, BodyInfo> infos, float now)
        {
            CheckClones();
            if (now >= _nextPrune)
            {
                _nextPrune = now + 10f;
                PruneCaches();
            }
            LogState();
            if (!Enabled)
            {
                foreach (var b in Status.Keys.ToList())
                {
                    SetStatus(b, "skipped: " + (!Plugin.ReshapeGear.Value ? "Reshape gear is off" : "every gear fit switch is off"));
                }
                if (Clones.Count > 0 || States.Count > 0)
                {
                    ReleaseAll();
                }
                return;
            }

            Gone.Clear();
            foreach (var body in States.Keys)
            {
                if (body == null || !infos.TryGetValue(body, out var info) || !Fitted(info))
                {
                    Gone.Add(body);
                }
            }
            foreach (var body in Gone)
            {
                States.Remove(body);
                ReleaseBody(body);
                if (body != null && infos.TryGetValue(body, out var goneInfo))
                {
                    SetStatus(body, "fit taken off: " + NotFittedWhy(goneInfo));
                }
                else
                {
                    Status.Remove(body);
                    StatusLogged.Remove(body);
                }
            }

            bool started = false;
            foreach (var kv in infos)
            {
                var body = kv.Key;
                var info = kv.Value;
                if (body == null)
                {
                    continue;
                }
                if (!Fitted(info) || body.BodySkins == null)
                {
                    // Logged for the player's own and the page's character: bots nobody reshapes would fill the log.
                    SetStatus(body, "skipped: " + (body.BodySkins == null ? "the body has no skins yet" : NotFittedWhy(info)),
                        info.Group == Group.Me || body == ReshapePreview.ActiveBody);
                    continue;
                }
                var st = StateOf(body, now);
                if ((st.Her != info.Retargeted || st.Own != info.OwnBody) && st.Running == null)
                {
                    if (_stateLogged < 200)
                    {
                        _stateLogged++;
                        Plugin.Log.LogInfo($"Gear fit: {body.name} now fitted {(info.Retargeted ? "to her (retargeted)" : info.OwnBody ? "to the body shown, left as made" : "to the reshaped body")}"
                                           + $" (was {(st.Her ? "her" : st.Own ? "the body shown" : "the reshaped body")}); gear follows the body: {Follows(info)}");
                    }
                    // She came or went: what was fitted belongs to the other body. A menu character is covered until it is fitted.
                    LoadingCover.Raise(body, st.Her != info.Retargeted ? (info.Retargeted ? "the retarget turned on" : "the retarget turned off")
                        : info.OwnBody ? "Reshape body turned off" : "Reshape body turned on");
                    States.Remove(body);
                    ReleaseBody(body);
                    st = StateOf(body, now);
                    st.Her = info.Retargeted;
                    st.Own = info.OwnBody;
                }
                if (st.Running != null)
                {
                    if (!st.Running.Task.IsCompleted)
                    {
                        continue;
                    }
                    var done = st.Running;
                    st.Running = null; // first, so a failure here is not met again every frame
                    float computeMs = done.Clock != null ? (float)done.Clock.Elapsed.TotalMilliseconds : 0f;
                    var finishClock = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        Finish(done);
                    }
                    catch (Exception ex)
                    {
                        done.Error = done.Error ?? ex.ToString();
                    }
                    if (_timesLogged < 60 && LoadingCover.ViewOf(body) != null)
                    {
                        _timesLogged++;
                        Plugin.Log.LogInfo($"Gear fit times: {body.name}: wanted {(done.WantedAt > 0f ? (done.StartedAt - done.WantedAt).ToString("0.00") + " s" : "-")} before it started "
                                           + $"(settle), read {done.ReadMs:0} ms, worked out in {computeMs:0} ms, put on in {finishClock.Elapsed.TotalMilliseconds:0} ms, "
                                           + $"{now - done.StartedAt:0.00} s from start to on");
                    }
                    if (done.Error != null)
                    {
                        // Tried again later, not left on the old fit until something else changes.
                        st.Key = 0;
                        st.Kept = null;
                        st.NextCheck = now + 10f * (1 << Math.Min(st.Failures, 5));
                        st.Failures++;
                        // Each different failure once, not only the first one ever.
                        string first = done.Error.Split('\n')[0];
                        if (LoggedErrors.Count < 32 && LoggedErrors.Add(first))
                        {
                            Plugin.Log.LogWarning($"Gear fit failed: {done.Error}");
                        }
                        SetStatus(body, "failed (" + first.Trim() + "), tried again in a few seconds");
                    }
                    else if (done.Keep)
                    {
                        // The page's character: kept once nothing has changed since, so a slider being dragged leaves nothing behind.
                        st.Failures = 0;
                        st.Done = done;
                    }
                    else
                    {
                        // At once: it may be off the screen by now, and the next body shown in these things wants it.
                        st.Failures = 0;
                        Remember(done);
                    }
                }
                if (now < st.NextCheck)
                {
                    continue;
                }
                if (!Showing(body))
                {
                    // Off the screen it keeps its fit, as it keeps its shape, and has it still when it comes back
                    // (PutKnown puts a known fit on the frame it is shown). Looked at again a moment later, not every frame.
                    st.QuickUntil = float.MaxValue;
                    st.NextCheck = now + CheckInterval;
                    continue;
                }
                if (st.QuickUntil == float.MaxValue)
                {
                    Returned(st, body, info, now);
                }
                bool live = body == ReshapePreview.ActiveBody;
                if (!live)
                {
                    st.Kept = null;
                }
                // A menu character is looked at every frame: a gear change is covered on the frame it is seen.
                st.NextCheck = live || now < st.QuickUntil || LoadingCover.ViewOf(body) != null ? 0f : now + CheckInterval;
                long key = KeyOf(body, info, out long shape);
                long pieces = PiecesNow();
                if (key == st.Key)
                {
                    if (st.Done != null)
                    {
                        Remember(st.Done);
                        st.Done = null;
                    }
                    if (pieces == st.Pieces)
                    {
                        continue;
                    }
                    // The same meshes on other pieces: the fit is still right, but they do not have it yet.
                    st.Key = 0;
                }
                st.Done = null;
                if (Fits.TryGetValue(key, out var known))
                {
                    // Worked out before (the screen left and came back, or the slider back where it was): on at once.
                    st.Key = st.Wanted = key;
                    PutBack(body, info, known);
                    SetStatus(body, StatusOf(info, known.Targets.Count(t => t.Most >= LeastPull), known.Targets.Count == 0 ? 0f : known.Targets.Max(t => t.Most), SameModNow.Count) + " (a fit worked out before)");
                    continue;
                }
                // The same meshes, only a number or a weight changed: no reading to do, so nothing to wait for.
                bool numbers = live && st.Kept != null && st.Kept.Shape == shape && st.Kept.Pieces == pieces;
                if (key != st.Wanted)
                {
                    if (st.Wanted != 0 && !numbers)
                    {
                        // Gear put on or taken off a shown menu character: hidden until the new fit is on.
                        LoadingCover.Raise(body, "a gear change");
                    }
                    st.Wanted = key;
                    st.WantedAt = now;
                    st.SettleAt = numbers ? now : now + (LoadingCover.Covering(body) ? SettleCovered : SettleTime);
                    if (!numbers)
                    {
                        // Changed: wait for it to settle (gear still loading).
                        continue;
                    }
                }
                if (now < st.SettleAt || started)
                {
                    continue;
                }
                // At most "Background threads" fits at once (the page's own character always goes), so a raid start with
                // thirty bots does not take every core from the game.
                if (!live && _fitsRunning >= Threads())
                {
                    continue;
                }
                started = true; // one body's meshes are read per frame
                st.Key = key;
                st.Pieces = pieces;
                var readClock = System.Diagnostics.Stopwatch.StartNew();
                Work work;
                try
                {
                    work = (numbers ? Again(st.Kept) : null) ?? Gather(body, info);
                }
                catch (Exception ex)
                {
                    // Not left as if fitted (its key is already noted): tried again a little later, as a failed fit is.
                    st.Key = 0;
                    st.Wanted = 0;
                    st.Kept = null;
                    st.NextCheck = now + 10f * (1 << Math.Min(++st.Failures, 5));
                    var reason = st.Failures == 1 ? ex.ToString() : ex.Message;
                    Plugin.Log.LogWarning($"Gear fit: reading {body.name} failed, retrying in {st.NextCheck - now:0} s: {reason}");
                    continue;
                }
                if (work == null)
                {
                    st.Kept = null;
                    ReleaseBody(body);
                    // Its meshes may be hidden or still loading (an outfit change, the retarget building her): looked at
                    // again soon, not left unfitted until something else changes.
                    st.Key = 0;
                    st.Wanted = 0;
                    st.NextCheck = now + 2f;
                    SetStatus(body, "skipped: " + (_gatherWhy ?? "no body meshes to fit") + ", tried again in 2 s");
                    continue;
                }
                work.WantedAt = st.WantedAt;
                work.ReadMs = (float)readClock.Elapsed.TotalMilliseconds;
                work.StartedAt = now;
                work.Clock = System.Diagnostics.Stopwatch.StartNew();
                work.Key = key;
                work.Shape = shape;
                work.Pieces = pieces;
                work.Keep = live;
                st.Kept = live ? work : null;
                st.Running = work;
                System.Threading.Interlocked.Increment(ref _fitsRunning);
                work.Task = Task.Run(() =>
                {
                    try
                    {
                        Compute(work);
                    }
                    finally
                    {
                        System.Threading.Interlocked.Decrement(ref _fitsRunning);
                    }
                });
            }
        }

        private static int _fitsRunning;
        private static int _timesLogged;

        /// <summary>
        /// For the loading cover: this body's gear fit is settling or being worked out (not one that failed, or one left
        /// unfitted because its meshes are not there yet).
        /// </summary>
        internal static bool Pending(PlayerBody body, float now)
        {
            return body != null && States.TryGetValue(body, out var st)
                && (st.Running != null || st.Wanted != 0 && st.Wanted != st.Key && st.Failures == 0);
        }

        private static int Threads() => Mathf.Clamp(Plugin.BackgroundThreads.Value, 1, 8);

        /// <summary>The fit's parallel loops use at most "Background threads" cores.</summary>
        private static ParallelOptions Cores() => new ParallelOptions { MaxDegreeOfParallelism = Threads() };

        private static BodyState StateOf(PlayerBody body, float now)
        {
            if (!States.TryGetValue(body, out var st))
            {
                States[body] = st = new BodyState { QuickUntil = now + QuickTime };
            }
            return st;
        }

        private static bool Showing(PlayerBody body)
        {
            foreach (var part in BodyParts(body))
            {
                if (part.Key != null && part.Key.gameObject.activeInHierarchy)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Shown again. The game may have dressed it in other pieces with the same meshes meanwhile, which the key cannot tell,
        /// so the fit goes on again: what already has it stays as it is.
        /// </summary>
        private static void Returned(BodyState st, PlayerBody body, BodyInfo info, float now)
        {
            st.QuickUntil = now + QuickTime;
            st.Done = null;
            long key = KeyOf(body, info, out _);
            if (Fits.TryGetValue(key, out var known))
            {
                st.Key = st.Wanted = key;
                PutBack(body, info, known);
            }
            else
            {
                st.Key = 0;
            }
        }

        /// <summary>
        /// Late in the frame, for bodies just shown: a fit already worked out goes on before the frame is drawn, so what has been
        /// seen before is never seen without it.
        /// </summary>
        public static void PutKnown(Dictionary<PlayerBody, BodyInfo> infos, float now)
        {
            if (!Enabled || Fits.Count == 0)
            {
                return;
            }
            foreach (var kv in infos)
            {
                var body = kv.Key;
                if (body == null || !Fitted(kv.Value) || body.BodySkins == null)
                {
                    continue;
                }
                var st = StateOf(body, now);
                if (st.Running != null || now >= st.QuickUntil || !Showing(body))
                {
                    continue;
                }
                if (st.QuickUntil == float.MaxValue)
                {
                    Returned(st, body, kv.Value, now);
                    continue;
                }
                long key = KeyOf(body, kv.Value, out _);
                if (key != st.Key && Fits.TryGetValue(key, out var known))
                {
                    st.Key = st.Wanted = key;
                    st.Done = null;
                    PutBack(body, kv.Value, known);
                }
            }
        }

        private static void SetNumbers(Work work)
        {
            work.BodyGap = Plugin.FitGap.Value * 0.001f;
            work.BodyGive = Mathf.Max(0.001f, Plugin.FitGive.Value * 0.001f);
            work.BodyMost = Plugin.FitMost.Value * 0.001f;
            work.HeadGap = Plugin.FitHeadGap.Value * 0.001f;
            work.HeadGive = Mathf.Max(0.001f, Plugin.FitHeadGive.Value * 0.001f);
            work.HeadMost = Plugin.FitHeadMost.Value * 0.001f;
            work.GearMost = Plugin.FitGearMost.Value * 0.001f;
            work.HeadFirst = Plugin.FitHeadFirst.Value * 0.001f;
            work.Slope = ConeSlope;
            work.LayerGap = Plugin.FitLayerGap.Value * 0.001f;
            work.LayerGive = Mathf.Max(0.001f, Plugin.FitLayerGive.Value * 0.001f);
            work.LayerMost = Plugin.FitLayerMost.Value * 0.001f;
        }

        /// <summary>
        /// The same meshes as last time, as they were read, to work out with the numbers and weights as they are now: only the
        /// pass they change is done again. Null if something read has gone.
        /// </summary>
        private static Work Again(Work last)
        {
            if (last.Her || last.Follow)
            {
                return null; // what follows her is worked out whole
            }
            var work = new Work
            {
                Body = last.Body, Head = last.Head, Torso = last.Torso, PutAway = last.PutAway, HeadOrigin = last.HeadOrigin,
                HeadFrame = last.HeadFrame, HeadBack = last.HeadBack, TorsoFrame = last.TorsoFrame, TorsoBack = last.TorsoBack, HipY = last.HipY,
                Length = last.Length, BodyGives = last.BodyGives, SameCount = last.SameCount
            };
            SetNumbers(work);
            work.RedoHead = work.HeadGap != last.HeadGap || work.HeadGive != last.HeadGive || work.HeadMost != last.HeadMost || work.GearMost != last.GearMost || work.HeadFirst != last.HeadFirst || work.Slope != last.Slope;
            work.RedoTorso = work.BodyGap != last.BodyGap || work.BodyGive != last.BodyGive || work.BodyMost != last.BodyMost
                             || work.LayerGap != last.LayerGap || work.LayerGive != last.LayerGive || work.LayerMost != last.LayerMost;
            foreach (var t in last.Targets)
            {
                if (t.Renderer == null || t.Shapes == null || t.Shapes.Gone)
                {
                    return null;
                }
                bool changed = t.Shapes.Weigh(t.Renderer);
                work.RedoHead |= changed && t.HeadPart;
                work.RedoTorso |= changed && !t.HeadPart;
                work.Targets.Add(new Target
                {
                    Renderer = t.Renderer, Base = t.Base, HeadPart = t.HeadPart, Points = t.Points, Weights = t.Weights, Mats = t.Mats,
                    HeadBone = t.HeadBone, TorsoBone = t.TorsoBone, HipBone = t.HipBone, Name = t.Name, BuiltIn = t.BuiltIn, World = t.World, Skin = t.Skin,
                    Island = t.Island, IslandSize = t.IslandSize, Tris = t.Tris, Shapes = t.Shapes, Changed = changed, HeadPull = t.HeadPull, TorsoPull = t.TorsoPull
                });
            }
            var changes = new bool[last.Shells.Count];
            for (int i = 0; i < changes.Length; i++)
            {
                var s = last.Shells[i];
                if (s.Renderer == null || (s.Shapes != null && s.Shapes.Gone))
                {
                    return null;
                }
                if (s.Shapes != null)
                {
                    changes[i] = s.Shapes.Weigh((SkinnedMeshRenderer)s.Renderer);
                    bool onHead = s.Head || s.Moves;
                    work.RedoHead |= changes[i] && onHead;
                    work.RedoTorso |= changes[i] && !onHead;
                }
            }
            for (int i = 0; i < changes.Length; i++)
            {
                var s = last.Shells[i];
                bool keep = s.Head || s.Moves ? !work.RedoHead : s.Layer >= 0 && !work.RedoTorso;
                work.Shells.Add(new Shell
                {
                    Points = s.Points, Weights = s.Weights, Mats = s.Mats, Triangles = s.Triangles, Head = s.Head, Moves = s.Moves,
                    Mapped = s.Mapped, Renderer = s.Renderer, Base = s.Base, Layer = s.Layer, Far = s.Far, Shapes = s.Shapes, Changed = changes[i], Same = s.Same,
                    HeadRead = changes[i] ? null : s.HeadRead, TorsoRead = changes[i] ? null : s.TorsoRead,
                    Deltas = keep ? s.Deltas : null, Most = keep ? s.Most : 0f, Hash = keep ? s.Hash : 0L
                });
            }
            return work;
        }

        /// <summary>Keeps what a finished fit gave each mesh.</summary>
        private static void Remember(Work work)
        {
            if (Fits.ContainsKey(work.Key))
            {
                return;
            }
            var fit = new Fit();
            foreach (var t in work.Targets)
            {
                fit.Targets.Add(new Target { Base = t.Base, HeadPart = t.HeadPart, Deltas = t.Deltas, Most = t.Most, Hash = t.Hash });
            }
            foreach (var s in work.Shells)
            {
                if (s.Deltas != null)
                {
                    fit.Shells.Add(new Shell { Base = s.Base, Weights = s.Weights, Deltas = s.Deltas, Most = s.Most, Hash = s.Hash });
                }
            }
            Fits[work.Key] = fit;
            FitOrder.Enqueue(work.Key);
            while (FitOrder.Count > FitsKept)
            {
                Fits.Remove(FitOrder.Dequeue());
            }
        }

        /// <summary>Puts a remembered fit on a body showing the same things, on whichever renderers have those meshes now.</summary>
        private static void PutBack(PlayerBody body, BodyInfo info, Fit fit)
        {
            var work = new Work { Body = body };
            foreach (var part in BodyParts(body))
            {
                var smr = part.Key;
                if (smr == null || !smr.gameObject.activeInHierarchy)
                {
                    continue;
                }
                var mesh = BaseOf(smr.sharedMesh);
                foreach (var t in fit.Targets)
                {
                    if (t.Base == mesh)
                    {
                        work.Targets.Add(new Target { Renderer = smr, Base = mesh, HeadPart = t.HeadPart, Deltas = t.Deltas, Most = t.Most, Hash = t.Hash });
                        break;
                    }
                }
            }
            GearNow(info);
            work.SameCount = SameModNow.Count;
            foreach (var go in HeadGearNow.Union(GrowGearNow).Union(TorsoGearNow))
            {
                if (go == null)
                {
                    continue;
                }
                foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                {
                    if (!(r is MeshRenderer || r is SkinnedMeshRenderer) || !Shown(r))
                    {
                        continue;
                    }
                    var mesh = r is SkinnedMeshRenderer smr ? BaseOf(smr.sharedMesh) : BaseOf(r.GetComponent<MeshFilter>()?.sharedMesh);
                    foreach (var s in fit.Shells)
                    {
                        if (s.Base == mesh)
                        {
                            work.Shells.Add(new Shell { Renderer = r, Base = mesh, Weights = s.Weights, Deltas = s.Deltas, Most = s.Most, Hash = s.Hash });
                            break;
                        }
                    }
                }
            }
            if (States.TryGetValue(body, out var st))
            {
                st.Pieces = PiecesNow();
            }
            Finish(work);
        }

        /// <summary>Lets go of copies whose renderer the game (or the reshape) has given another mesh.</summary>
        private static void CheckClones()
        {
            if (Clones.Count == 0)
            {
                return;
            }
            CloneList.Clear();
            CloneList.AddRange(Clones.Values);
            foreach (var clone in CloneList)
            {
                var smr = clone.Renderer;
                if (clone.Filter != null || smr == null)
                {
                    if (clone.Filter == null || clone.Filter.sharedMesh != clone.Mesh)
                    {
                        Forget(clone);
                    }
                }
                else if (smr.sharedMesh != clone.Mesh)
                {
                    Forget(clone);
                }
            }
        }

        /// <summary>Puts every renderer's own mesh back.</summary>
        public static void ReleaseAll()
        {
            CloneList.Clear();
            CloneList.AddRange(Clones.Values);
            foreach (var clone in CloneList)
            {
                Release(clone);
            }
            States.Clear();
            Fits.Clear();
            FitOrder.Clear();
            TorsoDepth.Clear();
        }

        /// <summary>Puts back the own meshes of one body's fitted renderers at once (it is about to be retargeted).</summary>
        internal static void ReleaseBodyNow(PlayerBody body) => ReleaseBody(body);

        private static void ReleaseBody(PlayerBody body)
        {
            TorsoDepth.Remove(body);
            CloneList.Clear();
            foreach (var clone in Clones.Values)
            {
                if (ReferenceEquals(clone.Body, body))
                {
                    CloneList.Add(clone);
                }
            }
            foreach (var clone in CloneList)
            {
                Release(clone);
            }
        }

        private static void Release(Clone clone)
        {
            if (clone.Filter != null && clone.Filter.sharedMesh == clone.Mesh && clone.Base != null)
            {
                clone.Filter.sharedMesh = clone.Base;
            }
            var smr = clone.Renderer;
            if (smr != null && smr.sharedMesh == clone.Mesh && clone.Base != null)
            {
                var weights = WeightsOf(smr, clone.Base.blendShapeCount);
                smr.sharedMesh = clone.Base;
                for (int s = 0; s < weights.Length; s++)
                {
                    smr.SetBlendShapeWeight(s, weights[s]);
                }
            }
            Forget(clone);
        }

        private static void Forget(Clone clone)
        {
            Component key = clone.Filter != null ? (Component)clone.Filter : clone.Renderer;
            if (key != null && Clones.TryGetValue(key, out var held) && held == clone)
            {
                Clones.Remove(key);
            }
            else
            {
                // The renderer is gone: find it by value.
                Component found = null;
                foreach (var kv in Clones)
                {
                    if (kv.Value == clone)
                    {
                        found = kv.Key;
                        break;
                    }
                }
                if (!ReferenceEquals(found, null))
                {
                    Clones.Remove(found);
                }
            }
            CloneByMesh.Remove(clone.Mesh);
            if (clone.Mesh != null)
            {
                Object.Destroy(clone.Mesh);
            }
        }

        private static float[] WeightsOf(SkinnedMeshRenderer smr, int count)
        {
            var weights = new float[count];
            for (int s = 0; s < count; s++)
            {
                weights[s] = smr.GetBlendShapeWeight(s);
            }
            return weights;
        }

        private static void PruneCaches()
        {
            foreach (var b in Status.Keys.Where(b => b == null).ToList())
            {
                Status.Remove(b);
                StatusLogged.Remove(b);
            }
            var dead = new List<Mesh>();
            float now = Time.realtimeSinceStartup;
            foreach (var mesh in SharedShapes.Keys)
            {
                if (mesh == null)
                {
                    dead.Add(mesh);
                }
            }
            foreach (var mesh in dead)
            {
                SharedShapes.Remove(mesh);
            }
            dead.Clear();
            foreach (var mesh in IslandsOf.Keys.Where(m => m == null).ToList())
            {
                IslandsOf.Remove(mesh);
            }
            foreach (var mesh in OwnShapes.Keys.Where(m => m == null).ToList())
            {
                OwnShapes.Remove(mesh);
            }
            foreach (var kv in Copies)
            {
                // Failed copies (null) stay, so they are not tried again.
                if (kv.Key == null
                    || (kv.Value != null && (!CopyUsedAt.TryGetValue(kv.Key, out float used) || now - used > CopyKeep)))
                {
                    dead.Add(kv.Key);
                }
            }
            foreach (var mesh in dead)
            {
                if (Copies[mesh] != null)
                {
                    Object.Destroy(Copies[mesh]);
                }
                Copies.Remove(mesh);
                CopyUsedAt.Remove(mesh);
            }
            var deadSkins = new List<Component>();
            foreach (var key in SkinRenderers.Keys)
            {
                if (key == null)
                {
                    deadSkins.Add(key);
                }
            }
            foreach (var key in deadSkins)
            {
                SkinRenderers.Remove(key);
            }
            var deadGear = new List<GameObject>();
            foreach (var key in GearRenderers.Keys)
            {
                if (key == null)
                {
                    deadGear.Add(key);
                }
            }
            foreach (var key in deadGear)
            {
                GearRenderers.Remove(key);
                GearListedAt.Remove(key);
            }
        }

        // ---- what is worn and shown ----

        private static IEnumerable<KeyValuePair<Component, bool>> Skins(PlayerBody body)
        {
            foreach (var kv in body.BodySkins)
            {
                if (kv.Key != EBodyModelPart.Hands && kv.Value is Component skin && skin != null && !Plugin.IsExcluded(skin.name))
                {
                    yield return new KeyValuePair<Component, bool>(skin, kv.Key == EBodyModelPart.Head);
                }
            }
        }

        /// <summary>The body's renderers, each with whether it is the head: hers on a retargeted body, else the game's.</summary>
        private static IEnumerable<KeyValuePair<SkinnedMeshRenderer, bool>> BodyParts(PlayerBody body)
        {
            if (RetargetCompat.IsRetargeted(body))
            {
                foreach (var r in RetargetCompat.BodyRenderers(body))
                {
                    if (r is SkinnedMeshRenderer smr && smr != null)
                    {
                        yield return new KeyValuePair<SkinnedMeshRenderer, bool>(smr, false);
                    }
                }
                yield break;
            }
            foreach (var kv in Skins(body))
            {
                foreach (var smr in RenderersOf(kv.Key))
                {
                    yield return new KeyValuePair<SkinnedMeshRenderer, bool>(smr, kv.Value);
                }
            }
        }

        /// <summary>The game's own renderer with the same mesh as one of hers (a worn head copy), or hers if there is none.</summary>
        private static SkinnedMeshRenderer GameSideOf(PlayerBody body, SkinnedMeshRenderer hers, Mesh baseMesh)
        {
            foreach (var kv in Skins(body))
            {
                foreach (var smr in RenderersOf(kv.Key))
                {
                    if (smr != null && smr != hers && BaseOf(smr.sharedMesh) == baseMesh)
                    {
                        return smr;
                    }
                }
            }
            return hers;
        }

        private static SkinnedMeshRenderer[] RenderersOf(Component skin)
        {
            if (!SkinRenderers.TryGetValue(skin, out var renderers))
            {
                SkinRenderers[skin] = renderers = skin.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            }
            return renderers;
        }

        /// <summary>A piece of gear's renderers, the nearest level of detail only.</summary>
        private static List<Renderer> RenderersOf(GameObject gear)
        {
            float now = Time.realtimeSinceStartup;
            if (GearRenderers.TryGetValue(gear, out var list) && GearListedAt.TryGetValue(gear, out var at) && now - at < GearRelist)
            {
                return list;
            }
            var near = new HashSet<Renderer>();
            var far = new HashSet<Renderer>();
            foreach (var group in gear.GetComponentsInChildren<LODGroup>(true))
            {
                var lods = group.GetLODs();
                for (int l = 0; l < lods.Length; l++)
                {
                    foreach (var r in lods[l].renderers)
                    {
                        if (r != null)
                        {
                            (l == 0 ? near : far).Add(r);
                        }
                    }
                }
            }
            list = new List<Renderer>();
            foreach (var r in gear.GetComponentsInChildren<Renderer>(true))
            {
                if ((r is MeshRenderer || r is SkinnedMeshRenderer) && (near.Contains(r) || !far.Contains(r)))
                {
                    list.Add(r);
                }
            }
            GearRenderers[gear] = list;
            GearListedAt[gear] = now;
            return list;
        }

        private static bool Shown(Renderer r)
        {
            return r != null && r.enabled && !r.forceRenderingOff && r.gameObject.activeInHierarchy
                   && r.shadowCastingMode != ShadowCastingMode.ShadowsOnly;
        }

        private static void GearNow(BodyInfo info)
        {
            HeadGearNow.Clear();
            TorsoGearNow.Clear();
            GrowGearNow.Clear();
            TorsoSlots.Clear();
            SameModNow.Clear();
            if (info.OutfitMod != null)
            {
                foreach (var kv in info.GearMod)
                {
                    if (kv.Key != null && string.Equals(kv.Value, info.OutfitMod, StringComparison.OrdinalIgnoreCase))
                    {
                        SameModNow.Add(kv.Key);
                    }
                }
            }
            string same = info.OutfitMod == null ? $"outfit {info.TopName ?? "?"} is the game's own or not from a mod's bundle"
                : $"outfit {info.TopName} from mod {info.OutfitMod}; " + (SameModNow.Count == 0 ? "no gear from that mod"
                    : $"{SameModNow.Count} piece(s) from that mod not eased under, only following the body: " + string.Join(", ", SameModNow.Select(g => g.name)));
            if (same != _lastSame && _sameLogs < 200)
            {
                _lastSame = same;
                _sameLogs++;
                Plugin.Log.LogInfo("Gear fit: " + same);
            }
            // Her head gear is placed, and her hair and head tucked under it, by the retarget: only the torso is fitted on her.
            if (Plugin.FitHeadgearToHead.Value && !info.Retargeted)
            {
                GrowGearNow.AddRange(info.HeadGear.Where(go => !SameModNow.Contains(go)));
            }
            if (Plugin.FitFaceGearToHead.Value && !info.Retargeted)
            {
                GrowGearNow.AddRange(info.FaceGear.Where(go => !SameModNow.Contains(go)));
            }
            if (Plugin.FitHeadToHeadgear.Value && !info.Retargeted)
            {
                HeadGearNow.AddRange(info.HeadGear.Where(go => !SameModNow.Contains(go)));
            }
            if (Plugin.FitHeadToFaceGear.Value && !info.Retargeted)
            {
                foreach (var go in info.FaceGear.Where(g => !SameModNow.Contains(g)))
                {
                    // Glasses rest on the bridge of the nose: pushing the face in under them dents the nose. The face keeps
                    // its shape and the glasses move out over it instead, smoothly, as if resting on a larger nose.
                    if (info.EyeGear.Contains(go))
                    {
                        if (!GrowGearNow.Contains(go))
                        {
                            GrowGearNow.Add(go);
                        }
                    }
                    else
                    {
                        HeadGearNow.Add(go);
                    }
                }
            }
            TorsoLayers.Clear();
            if (Plugin.FitBodyToGear.Value || Plugin.FitGearToGear.Value || Follows(info))
            {
                foreach (var dress in info.Gear)
                {
                    if (dress == null)
                    {
                        continue;
                    }
                    TorsoGearNow.Add(dress.gameObject);
                    if (!info.GearSlots.TryGetValue(dress, out var slot))
                    {
                        continue;
                    }
                    TorsoSlots[dress.gameObject] = slot;
                    if (Plugin.FitGearToGear.Value)
                    {
                        TorsoLayers[dress.gameObject] = slot == EFT.InventoryLogic.EquipmentSlot.ArmorVest ? 0 : slot == EFT.InventoryLogic.EquipmentSlot.TacticalVest ? 1 : slot == EFT.InventoryLogic.EquipmentSlot.Backpack ? 2 : -1;
                    }
                }
            }
        }

        /// <summary>Everything the fit depends on, in one number: what is shown, its weights, the gear and the settings.</summary>
        private static long KeyOf(PlayerBody body, BodyInfo info, out long shape)
        {
            unchecked
            {
                long h = 1469598103934665603L;
                h = Mix(h, (Plugin.FitHeadToHeadgear.Value ? 1 : 0) | (Plugin.FitHeadToFaceGear.Value ? 2 : 0) | (Plugin.FitBodyToGear.Value ? 4 : 0)
                                | (Plugin.FitHeadgearToHead.Value ? 8 : 0) | (Plugin.FitFaceGearToHead.Value ? 16 : 0) | (Plugin.FitGearToGear.Value ? 32 : 0)
                                | (Follows(info) ? 64 : 0));
                // On her, the gear can be bound afresh (a new placement or adjust) under the same meshes.
                h = Mix(h, info.Retargeted ? RetargetCompat.Generation(body) : -1);
                // The weights apart: changed alone, they need no new reading.
                long weights = 1469598103934665603L;
                Transform head = null;
                foreach (var part in BodyParts(body))
                {
                    var smr = part.Key;
                    if (smr == null)
                    {
                        continue;
                    }
                    var drawn = smr.sharedMesh;
                    var mesh = BaseOf(drawn);
                    h = Mix(h, mesh != null ? mesh.GetInstanceID() : 0);
                    h = Mix(h, smr.gameObject.activeInHierarchy ? 1 : 0);
                    weights = MixWeights(weights, smr, drawn != null ? drawn : mesh);
                    if (head == null && part.Value)
                    {
                        head = FindBone(smr.bones, "Base HumanHead");
                    }
                }
                GearNow(info);
                h = MixGear(h, ref weights, HeadGearNow, head);
                h = MixGear(h, ref weights, GrowGearNow, head);
                h = MixGear(h, ref weights, TorsoGearNow, null);
                shape = h;
                h = Mix(h, (int)weights);
                h = Mix(h, (int)(weights >> 32));
                h = Mix(h, Mathf.RoundToInt(Plugin.FitGap.Value * 100f));
                h = Mix(h, Mathf.RoundToInt(Plugin.FitGive.Value * 100f));
                h = Mix(h, Mathf.RoundToInt(Plugin.FitMost.Value * 100f));
                h = Mix(h, Mathf.RoundToInt(Plugin.FitHeadGap.Value * 100f));
                h = Mix(h, Mathf.RoundToInt(Plugin.FitHeadGive.Value * 100f));
                h = Mix(h, Mathf.RoundToInt(Plugin.FitHeadMost.Value * 100f));
                h = Mix(h, Mathf.RoundToInt(Plugin.FitGearMost.Value * 100f));
                h = Mix(h, Mathf.RoundToInt(Plugin.FitHeadFirst.Value * 100f));
                h = Mix(h, Mathf.RoundToInt(Plugin.FitLayerGap.Value * 100f));
                h = Mix(h, Mathf.RoundToInt(Plugin.FitLayerGive.Value * 100f));
                h = Mix(h, Mathf.RoundToInt(Plugin.FitLayerMost.Value * 100f));
                h = Mix(h, Mathf.RoundToInt(ConeSlope * 100f));
                return h == 0 ? 1 : h;
            }
        }

        /// <summary>Which pieces of gear GearNow found, in one number, whatever their order.</summary>
        private static long PiecesNow()
        {
            unchecked
            {
                long h = 0;
                foreach (var go in HeadGearNow.Union(GrowGearNow).Union(TorsoGearNow))
                {
                    if (go != null)
                    {
                        h += Mix(1469598103934665603L, go.GetInstanceID());
                    }
                }
                return h;
            }
        }

        /// <summary>What a fit moves each point by, in one number.</summary>
        private static long HashOf(Vector3[] deltas)
        {
            long h = 1469598103934665603L;
            for (int i = 0; i < deltas.Length; i++)
            {
                var d = deltas[i];
                if (d.x != 0f || d.y != 0f || d.z != 0f)
                {
                    h = Mix(h, i);
                    h = Mix(h, (int)(d.x * 100000f));
                    h = Mix(h, (int)(d.y * 100000f));
                    h = Mix(h, (int)(d.z * 100000f));
                }
            }
            return h;
        }

        private static long MixGear(long h, ref long weights, List<GameObject> gear, Transform head)
        {
            foreach (var go in gear)
            {
                if (go == null)
                {
                    continue;
                }
                foreach (var r in RenderersOf(go))
                {
                    if (!Shown(r))
                    {
                        continue;
                    }
                    if (r is SkinnedMeshRenderer smr)
                    {
                        var drawn = smr.sharedMesh;
                        var mesh = BaseOf(drawn);
                        h = Mix(h, mesh != null ? mesh.GetInstanceID() : 0);
                        weights = MixWeights(weights, smr, drawn != null ? drawn : mesh);
                    }
                    else
                    {
                        var filter = r.GetComponent<MeshFilter>();
                        var own = filter != null ? BaseOf(filter.sharedMesh) : null;
                        h = Mix(h, own != null ? own.GetInstanceID() : 0);
                        if (head != null)
                        {
                            // Where it sits on the head, to 5 mm (a visor or goggles flipped up or down).
                            var p = head.InverseTransformPoint(r.transform.position) * 200f;
                            h = Mix(h, Mathf.RoundToInt(p.x));
                            h = Mix(h, Mathf.RoundToInt(p.y));
                            h = Mix(h, Mathf.RoundToInt(p.z));
                            var f = head.InverseTransformDirection(r.transform.forward) * 20f;
                            h = Mix(h, Mathf.RoundToInt(f.x));
                            h = Mix(h, Mathf.RoundToInt(f.y));
                        }
                    }
                }
            }
            return h;
        }

        /// <summary>
        /// The weights of this mod's own shapes on a renderer. A head's own shapes (face expressions a face mod plays every
        /// frame) are left out: counted, they changed the key each frame, and the fit waited for it to settle forever.
        /// </summary>
        private static long MixWeights(long weights, SkinnedMeshRenderer smr, Mesh drawn)
        {
            if (drawn == null || drawn.blendShapeCount == 0)
            {
                return weights;
            }
            var ours = OwnShapesOf(drawn);
            for (int s = 0; s < ours.Length; s++)
            {
                if (ours[s])
                {
                    weights = Mix(weights, (int)(smr.GetBlendShapeWeight(s) * 2f));
                }
            }
            return weights;
        }

        /// <summary>Which of a mesh's shapes are this mod's own (by name), read once per mesh.</summary>
        private static bool[] OwnShapesOf(Mesh mesh)
        {
            if (OwnShapes.TryGetValue(mesh, out var ours) && ours.Length == mesh.blendShapeCount)
            {
                return ours;
            }
            ours = new bool[mesh.blendShapeCount];
            for (int s = 0; s < ours.Length; s++)
            {
                ours[s] = mesh.GetBlendShapeName(s).StartsWith(MeshBuilder.ShapeName, StringComparison.Ordinal);
            }
            return OwnShapes[mesh] = ours;
        }

        private static readonly Dictionary<Mesh, bool[]> OwnShapes = new Dictionary<Mesh, bool[]>();

        private static long Mix(long h, int value)
        {
            unchecked
            {
                return (h ^ value) * 1099511628211L;
            }
        }

        private static Transform FindBone(Transform[] bones, string name)
        {
            if (bones == null)
            {
                return null;
            }
            foreach (var bone in bones)
            {
                if (bone != null && bone.name == name)
                {
                    return bone;
                }
            }
            return null;
        }

        // ---- reading (main thread) ----

        private static Work Gather(PlayerBody body, BodyInfo info)
        {
            var work = new Work { Body = body, Her = info.Retargeted, Follow = Follows(info) };
            SetNumbers(work);
            Transform head = null, pelvis = null, neck = null;
            var limbs = work.Her ? HerLimbs(body) : null;
            var thighs = work.Her ? HerThighs(body) : null;
            var herHead = work.Her ? RetargetCompat.HerBone(body, "Base HumanHead") : null;
            var wornHead = work.Her ? RetargetCompat.WornHeadBone(body, "Base HumanHead") : null;
            foreach (var part in BodyParts(body))
            {
                var smr = part.Key;
                if (smr == null || !smr.gameObject.activeInHierarchy)
                {
                    continue;
                }
                var target = MakeTarget(smr, part.Value, limbs, herHead, wornHead, thighs);
                if (target == null)
                {
                    continue;
                }
                work.Targets.Add(target);
                var bones = smr.bones;
                head = head != null ? head : FindBone(bones, "Base HumanHead");
                pelvis = pelvis != null ? pelvis : FindBone(bones, SoftRig.PelvisBone);
                neck = neck != null ? neck : FindBone(bones, "Base HumanNeck");
            }
            if (work.Targets.Count == 0)
            {
                _gatherWhy = work.Her ? "no meshes of hers shown to fit to (the retarget is hiding or building her)" : "no body meshes shown (hidden or still loading)";
                return null;
            }
            _gatherWhy = null;
            if (work.Her)
            {
                // Her own skeleton has other names: the retarget says which of her joints stand in for the game's. Her head
                // eases under head gear as the game's does; the retarget only places and scales that gear.
                head = herHead;
                pelvis = RetargetCompat.HerBone(body, SoftRig.PelvisBone);
                neck = RetargetCompat.HerBone(body, "Base HumanNeck");
            }
            work.Follow = work.Follow && VanillaOutline() != null;

            GearNow(info);
            work.SameCount = SameModNow.Count;
            if (head != null && (HeadGearNow.Count > 0 || GrowGearNow.Count > 0))
            {
                work.Head = true;
                work.PutAway = info.Headwear && Plugin.FitHeadToHeadgear.Value;
                work.HeadOrigin = head.position;
                work.HeadBack = Matrix4x4.TRS(head.position, head.rotation, Vector3.one);
                work.HeadFrame = work.HeadBack.inverse;
                AddHeadShells(work);
            }
            if (pelvis != null && neck != null && TorsoGearNow.Count > 0)
            {
                var axis = neck.position - pelvis.position;
                work.Length = axis.magnitude;
                if (work.Length > 0.1f)
                {
                    work.Torso = true;
                    work.BodyGives = Plugin.FitBodyToGear.Value;
                    work.TorsoBack = Matrix4x4.TRS(pelvis.position, Quaternion.FromToRotation(Vector3.up, axis / work.Length), Vector3.one);
                    work.TorsoFrame = work.TorsoBack.inverse;
                    work.HipY = HipHeight(work, thighs);
                    AddShells(work, TorsoGearNow, false);
                }
            }
            return work;
        }

        /// <summary>A body renderer to fit; on her (limbs given), her torso is what is not under her arms, legs and head.</summary>
        private static Target MakeTarget(SkinnedMeshRenderer smr, bool headPart, Transform[] limbs, Transform herHead, Transform wornHead = null, Transform[] thighs = null)
        {
            var mesh = BaseOf(smr.sharedMesh);
            var src = Readable(mesh, false);
            if (src == null)
            {
                return null;
            }
            var bones = smr.bones;
            var mats = Mats(bones, src.bindposes);
            var weights = Il2CppCompat.BoneWeights(src);
            if (mats == null || weights == null || weights.Length != src.vertexCount)
            {
                return null;
            }
            var shapes = new ShapeSet(src);
            shapes.Weigh(smr);
            var torso = new bool[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                torso[i] = limbs != null ? HerTorso(bones[i], limbs) : SoftRig.IsHelper(bones[i]) || TorsoBones.Contains(bones[i].name);
            }
            if (limbs != null)
            {
                LogSplit(smr, bones, torso);
            }
            var headBones = MeshBuilder.HeadBones(bones);
            if (limbs != null)
            {
                // Her joints under her head, and a worn head copy's stand-ins for the game's head bones.
                var hers = HerHeadBones(bones, herHead);
                var worn = HerHeadBones(bones, wornHead);
                for (int i = 0; i < headBones.Length; i++)
                {
                    headBones[i] |= hers[i] || worn[i];
                }
            }
            if (limbs != null)
            {
                // On her every renderer comes as body: the ones mostly on her head (her head, its hair) are the head's.
                int onHead = 0;
                foreach (var w in weights)
                {
                    if (w.boneIndex0 >= 0 && w.boneIndex0 < headBones.Length && headBones[w.boneIndex0])
                    {
                        onHead++;
                    }
                }
                headPart = onHead * 2 > weights.Length;
            }
            int[] island = null, islandSize = null;
            if (headPart)
            {
                Islands(mesh, src, out island, out islandSize);
            }
            return new Target
            {
                Renderer = smr, Base = mesh, HeadPart = headPart, Shapes = shapes, Weights = weights, Mats = mats,
                HeadBone = headBones, TorsoBone = torso, HipBone = thighs != null && thighs.Length > 0 ? UnderAny(bones, thighs) : null, Name = smr.name,
                BuiltIn = headPart ? BuiltInGear.PointsOf(smr, mesh.name, src) : null, Island = island, IslandSize = islandSize,
                Tris = headPart && HeadProbe > 0f ? src.triangles : null
            };
        }

        private static readonly Dictionary<Mesh, KeyValuePair<int[], int[]>> IslandsOf = new Dictionary<Mesh, KeyValuePair<int[], int[]>>();

        /// <summary>Main thread: the separate pieces of a mesh, by the triangles joining its points, worked out once a mesh.</summary>
        private static void Islands(Mesh key, Mesh src, out int[] island, out int[] size)
        {
            if (IslandsOf.TryGetValue(key, out var known) && known.Key.Length == src.vertexCount)
            {
                island = known.Key;
                size = known.Value;
                return;
            }
            int n = src.vertexCount;
            var root = new int[n];
            for (int i = 0; i < n; i++)
            {
                root[i] = i;
            }
            int Find(int x)
            {
                while (root[x] != x)
                {
                    root[x] = root[root[x]];
                    x = root[x];
                }
                return x;
            }
            var tris = src.triangles;
            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                int a = Find(tris[i]);
                root[Find(tris[i + 1])] = a;
                root[Find(tris[i + 2])] = a;
            }
            island = new int[n];
            var number = new Dictionary<int, int>();
            var counts = new List<int>();
            for (int i = 0; i < n; i++)
            {
                int r = Find(i);
                if (!number.TryGetValue(r, out int k))
                {
                    number[r] = k = counts.Count;
                    counts.Add(0);
                }
                island[i] = k;
                counts[k]++;
            }
            size = counts.ToArray();
            IslandsOf[key] = new KeyValuePair<int[], int[]>(island, size);
        }

        private static void AddShells(Work work, List<GameObject> gear, bool head)
        {
            foreach (var go in gear)
            {
                if (go == null)
                {
                    continue;
                }
                foreach (var r in RenderersOf(go))
                {
                    if (!Shown(r))
                    {
                        continue;
                    }
                    var shell = MakeShell(r);
                    if (shell != null)
                    {
                        shell.Head = head;
                        shell.Renderer = r;
                        shell.Layer = TorsoLayers.TryGetValue(go, out int layer) ? layer : -1;
                        shell.Same = SameModNow.Contains(go);
                        work.Shells.Add(shell);
                        if (work.Follow)
                        {
                            PrepareFollow(shell, go);
                        }
                    }
                }
                // What gives way, or follows her, does so at every level of detail.
                if (!TorsoLayers.TryGetValue(go, out int moved))
                {
                    moved = -1;
                }
                if (!(work.Follow && TorsoSlots.ContainsKey(go)) && (moved < 0 || moved > 1))
                {
                    continue;
                }
                var near = RenderersOf(go);
                foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                {
                    if ((r is MeshRenderer || r is SkinnedMeshRenderer) && !near.Contains(r) && Shown(r))
                    {
                        var shell = MakeShell(r);
                        if (shell != null)
                        {
                            shell.Renderer = r;
                            shell.Layer = moved;
                            shell.Far = true;
                            shell.Same = SameModNow.Contains(go);
                            work.Shells.Add(shell);
                            if (work.Follow)
                            {
                                PrepareFollow(shell, go);
                            }
                        }
                    }
                }
            }
        }

        /// <summary>The head gear: what the head gives way to, what grows out, or both; every level of detail of what grows.</summary>
        private static void AddHeadShells(Work work)
        {
            foreach (var go in HeadGearNow.Union(GrowGearNow))
            {
                if (go == null)
                {
                    continue;
                }
                bool grows = GrowGearNow.Contains(go);
                var near = RenderersOf(go);
                foreach (var r in near)
                {
                    if (!Shown(r))
                    {
                        continue;
                    }
                    var shell = MakeShell(r);
                    if (shell != null)
                    {
                        shell.Head = HeadGearNow.Contains(go);
                        shell.Moves = grows;
                        shell.Renderer = r;
                        work.Shells.Add(shell);
                    }
                }
                if (!grows)
                {
                    continue;
                }
                foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                {
                    if ((r is MeshRenderer || r is SkinnedMeshRenderer) && !near.Contains(r) && Shown(r))
                    {
                        var shell = MakeShell(r);
                        if (shell != null)
                        {
                            shell.Moves = true;
                            shell.Mapped = false;
                            shell.Renderer = r;
                            work.Shells.Add(shell);
                        }
                    }
                }
            }
        }

        private static Shell MakeShell(Renderer r)
        {
            if (r is SkinnedMeshRenderer smr)
            {
                var mesh = BaseOf(smr.sharedMesh);
                var src = Readable(mesh, false);
                if (src == null)
                {
                    return null;
                }
                var mats = Mats(smr.bones, src.bindposes);
                var weights = Il2CppCompat.BoneWeights(src);
                if (mats == null || weights == null || weights.Length != src.vertexCount)
                {
                    return null;
                }
                var shapes = new ShapeSet(src);
                shapes.Weigh(smr);
                return new Shell { Shapes = shapes, Weights = weights, Mats = mats, Triangles = src.triangles, Base = mesh };
            }
            var filter = r.GetComponent<MeshFilter>();
            var own = filter != null ? BaseOf(filter.sharedMesh) : null;
            var rigid = Readable(own, true);
            if (rigid == null)
            {
                return null;
            }
            return new Shell { Points = rigid.vertices, Mats = new[] { r.transform.localToWorldMatrix }, Triangles = rigid.triangles, Base = own };
        }

        private static Matrix4x4[] Mats(Transform[] bones, Matrix4x4[] bindposes)
        {
            if (bones == null || bindposes == null || bindposes.Length == 0 || bones.Length != bindposes.Length)
            {
                return null;
            }
            var mats = new Matrix4x4[bones.Length];
            int atRest = 0;
            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] == null)
                {
                    return null;
                }
                // A physics slot (hair, a coat) swings; the fit is taken at its rest pose, on the bone it hangs from, so
                // hair that had swung out at that moment is not left outside the gear.
                var rest = PhysicsAtRest ? PhysicsRest(bones[i]) : null;
                if (rest != null)
                {
                    atRest++;
                }
                mats[i] = (rest != null ? rest : bones[i]).localToWorldMatrix * bindposes[i];
            }
            if (atRest > 0 && atRest != _loggedAtRest)
            {
                _loggedAtRest = atRest;
                Plugin.Log.LogInfo($"Gear fit: {atRest} of {bones.Length} bones are swinging physics slots, fitted at rest");
            }
            return mats;
        }

        // On unless a test turns it off, to compare.
        internal static bool PhysicsAtRest = true;
        private static int _loggedAtRest;
        private static Func<Transform, Transform>[] _logicalBone;

        /// <summary>
        /// The bone a Character Physics slot rests on (it sits exactly there at rest), or null for any other bone or
        /// without Character Physics. Both the plugin on its own and the one inside Complicated Characters Core answer.
        /// </summary>
        private static Transform PhysicsRest(Transform bone)
        {
            if (bone == null || bone.name != "skin")
            {
                return null;
            }
            if (_logicalBone == null)
            {
                var found = new List<Func<Transform, Transform>>();
                foreach (var typeName in new[] { "CharacterPhysics.PhysicsApi", "ComplicatedCharactersCore.Physics.PhysicsApi" })
                {
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        var method = asm.GetType(typeName, false)?.GetMethod("LogicalBone",
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, null, new[] { typeof(Transform) }, null);
                        if (method != null && method.ReturnType == typeof(Transform))
                        {
                            found.Add((Func<Transform, Transform>)Delegate.CreateDelegate(typeof(Func<Transform, Transform>), method));
                        }
                    }
                }
                _logicalBone = found.ToArray();
                Plugin.Log.LogInfo($"Gear fit: physics slots fitted at rest through {found.Count} Character Physics plugin(s)");
            }
            foreach (var ask in _logicalBone)
            {
                try
                {
                    var rest = ask(bone);
                    if (rest != null)
                    {
                        return rest;
                    }
                }
                catch
                {
                }
            }
            // A Character Physics without the call: its slot is a "skin" under a chain of DB_ bones, and every DB_ chain
            // hangs from the bone the slot rests on (or a stand-in that follows it), so that bone is the first one above.
            var up = bone.parent;
            if (up == null || !up.name.StartsWith("DB_", StringComparison.Ordinal))
            {
                return null;
            }
            while (up != null && up.name.StartsWith("DB_", StringComparison.Ordinal))
            {
                up = up.parent;
            }
            if (up != null && !_loggedChainRest)
            {
                _loggedChainRest = true;
                Plugin.Log.LogInfo($"Gear fit: physics slots fitted at rest on the bone their chain hangs from (first: {up.name})");
            }
            return up;
        }

        private static bool _loggedChainRest;

        /// <summary>A readable version of a mesh: itself, or a copy read back from the GPU (kept); null if neither works.</summary>
        private static Mesh Readable(Mesh mesh, bool rigid)
        {
            if (mesh == null)
            {
                return null;
            }
            if (mesh.isReadable)
            {
                return mesh;
            }
            CopyUsedAt[mesh] = Time.realtimeSinceStartup;
            if (Copies.TryGetValue(mesh, out var copy))
            {
                return copy;
            }
            copy = GpuMeshCopy.ReadableCopy(mesh, out string reason, rigid);
            if (copy == null && Warned.Add(mesh.name))
            {
                Plugin.Log.LogInfo($"Gear fit: {mesh.name} {reason}, left out");
            }
            Copies[mesh] = copy;
            return copy;
        }

        // ---- working it out (worker thread: plain math only) ----

        private static void Compute(Work work)
        {
            try
            {
                foreach (var shell in work.Shells)
                {
                    if (shell.Shapes != null && (shell.Points == null || shell.Changed))
                    {
                        shell.Points = shell.Shapes.Apply(shell.Points);
                    }
                }
                foreach (var t in work.Targets)
                {
                    if (t.Points == null || t.Changed)
                    {
                        t.Points = t.Shapes.Apply(t.Points);
                        int count = t.Points.Length;
                        bool fresh = t.Skin == null;
                        if (fresh)
                        {
                            t.World = new Vector3[count];
                            t.Skin = new Matrix4x4[count];
                        }
                        var target = t;
                        Parallel.For(0, count, Cores(), i =>
                        {
                            if (fresh)
                            {
                                target.Skin[i] = Blend(target.Mats, target.Weights[i]);
                            }
                            target.World[i] = target.Skin[i].MultiplyPoint3x4(target.Points[i]);
                        });
                    }
                    t.HeadPull = Cleared(t.HeadPull, t.Points.Length, work.RedoHead);
                    t.TorsoPull = Cleared(t.TorsoPull, t.Points.Length, work.RedoTorso);
                }
                if (work.Head && work.RedoHead)
                {
                    work.Gap = work.HeadGap;
                    work.Give = work.HeadGive;
                    work.Most = work.HeadMost;
                    HeadPass(work);
                }
                if (work.Torso && work.RedoTorso)
                {
                    work.Gap = work.BodyGap;
                    work.Give = work.BodyGive;
                    work.Most = work.BodyMost;
                    TorsoPass(work);
                }
                foreach (var t in work.Targets)
                {
                    int n = t.Points.Length;
                    t.Deltas = new Vector3[n];
                    for (int i = 0; i < n; i++)
                    {
                        var pull = t.HeadPull[i] + t.TorsoPull[i];
                        if (pull.sqrMagnitude < 1e-12f || !Invert3(t.Skin[i], out var back))
                        {
                            continue;
                        }
                        t.Deltas[i] = back.MultiplyVector(pull);
                        t.Most = Math.Max(t.Most, pull.magnitude);
                    }
                    t.Hash = HashOf(t.Deltas);
                    if (!work.Keep)
                    {
                        t.World = null;
                        t.Skin = null;
                        t.Points = null;
                        t.Shapes = null;
                        t.HeadPull = t.TorsoPull = null;
                    }
                }
                foreach (var shell in work.Shells)
                {
                    if (shell.Grown == null)
                    {
                        continue;
                    }
                    shell.Deltas = new Vector3[shell.Points.Length];
                    for (int i = 0; i < shell.Deltas.Length; i++)
                    {
                        var move = shell.Grown[i];
                        if (move.sqrMagnitude < 1e-12f)
                        {
                            continue;
                        }
                        var skin = shell.Weights == null ? shell.Mats[0] : Blend(shell.Mats, shell.Weights[i]);
                        if (Invert3(skin, out var back))
                        {
                            shell.Deltas[i] = back.MultiplyVector(move);
                            shell.Most = Math.Max(shell.Most, move.magnitude);
                        }
                    }
                    shell.Hash = HashOf(shell.Deltas);
                    shell.Grown = null;
                }
            }
            catch (Exception ex)
            {
                work.Error = ex.ToString();
            }
        }

        private static Vector3[] Cleared(Vector3[] pull, int length, bool redo)
        {
            if (pull == null)
            {
                return new Vector3[length];
            }
            if (redo)
            {
                Array.Clear(pull, 0, length);
            }
            return pull;
        }

        /// <summary>A shell's points in the frame given, kept so they are worked out once for each read.</summary>
        private static Vector3[] ReadIn(Shell shell, Matrix4x4 frame, Vector3[] read)
        {
            if (read != null)
            {
                return read;
            }
            var into = new Vector3[shell.Points.Length];
            Parallel.For(0, into.Length, Cores(), i => into[i] = frame.MultiplyPoint3x4(Point(shell, i)));
            return into;
        }

        private static float Share(bool[] bones, BoneWeight w)
        {
            float s = 0f;
            if (w.boneIndex0 < bones.Length && bones[w.boneIndex0]) s += w.weight0;
            if (w.boneIndex1 < bones.Length && bones[w.boneIndex1]) s += w.weight1;
            if (w.boneIndex2 < bones.Length && bones[w.boneIndex2]) s += w.weight2;
            if (w.boneIndex3 < bones.Length && bones[w.boneIndex3]) s += w.weight3;
            return s;
        }

        private static Vector3 Point(Shell shell, int i)
        {
            if (shell.Weights == null)
            {
                return shell.Mats[0].MultiplyPoint3x4(shell.Points[i]);
            }
            return Blend(shell.Mats, shell.Weights[i]).MultiplyPoint3x4(shell.Points[i]);
        }

        /// <summary>How far in a point at distance r goes under a surface at R: eased, never past the most.</summary>
        private static float PullFor(float r, float surface, Work work) => PullFor(r, surface, work, work.Most, work.Most);

        private static float PullFor(float r, float surface, Work work, float most, float fade)
        {
            float bound = surface - work.Gap;
            if (bound <= 0f)
            {
                return 0f;
            }
            float start = Math.Max(bound - work.Give, 0.5f * bound);
            if (r <= start)
            {
                return 0f;
            }
            // Far beyond the gear is outside it (gear in front of it, not around it): fade out rather than dent.
            float over = r - bound;
            float keep = over <= fade ? 1f : over >= 1.5f * fade ? 0f : Smooth(1f - (over - fade) / (0.5f * fade));
            if (keep <= 0f)
            {
                return 0f;
            }
            float give = bound - start;
            float eased = start + give * (1f - (float)Math.Exp(-(r - start) / give));
            return Math.Min(r - eased, most) * keep;
        }

        private static float Smooth(float t)
        {
            return t * t * (3f - 2f * t);
        }

        // ---- the head: a cube map around the middle of the head ----

        private static void HeadPass(Work work)
        {
            // The middle of the head: the box around what only the head moves, near the head bone.
            var lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var hi = -lo;
            bool any = false;
            foreach (var t in work.Targets)
            {
                if (!t.HeadPart)
                {
                    continue;
                }
                for (int i = 0; i < t.World.Length; i++)
                {
                    if (Share(t.HeadBone, t.Weights[i]) < 0.95f)
                    {
                        continue;
                    }
                    var p = work.HeadFrame.MultiplyPoint3x4(t.World[i]);
                    if (p.sqrMagnitude > HeadReach * HeadReach)
                    {
                        continue;
                    }
                    lo = Vector3.Min(lo, p);
                    hi = Vector3.Max(hi, p);
                    any = true;
                }
            }
            if (!any)
            {
                return;
            }
            var center = (lo + hi) * 0.5f;
            var locals = new Dictionary<Shell, Vector3[]>();
            foreach (var shell in work.Shells)
            {
                if (shell.Head || shell.Moves)
                {
                    var read = shell.HeadRead = ReadIn(shell, work.HeadFrame, shell.HeadRead);
                    var local = new Vector3[read.Length];
                    for (int i = 0; i < local.Length; i++)
                    {
                        local[i] = read[i] - center;
                    }
                    locals[shell] = local;
                }
            }

            // How far out the head itself starts in each direction: gear deeper inside than the most is left out.
            var coarse = Filled(6 * CoarseCube * CoarseCube);
            foreach (var t in work.Targets)
            {
                for (int i = 0; i < t.World.Length; i++)
                {
                    if (Share(t.HeadBone, t.Weights[i]) < 0.5f)
                    {
                        continue;
                    }
                    var d = work.HeadFrame.MultiplyPoint3x4(t.World[i]) - center;
                    float r = d.magnitude;
                    if (r > 1e-4f)
                    {
                        int k = CubeIndex(d, CoarseCube);
                        coarse[k] = Math.Min(coarse[k], r);
                    }
                }
            }

            var map = Filled(6 * Cube * Cube);
            var poly = new Vector3[3];
            var clipped = new Vector3[4];
            GrowGear(work, center, coarse, locals, map, poly, clipped);
            Array.Copy(Filled(map.Length), map, map.Length);
            var outer = new float[map.Length];
            for (int k = 0; k < outer.Length; k++)
            {
                outer[k] = float.NegativeInfinity;
            }
            Outer = outer;
            foreach (var shell in work.Shells)
            {
                if (!shell.Head || !shell.Mapped)
                {
                    continue;
                }
                var local = locals[shell];
                var tris = shell.Triangles;
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    CubeTriangle(map, coarse, local[tris[i]], local[tris[i + 1]], local[tris[i + 2]], work.Most, poly, clipped);
                }
            }
            Outer = null;

            ClearRecesses(map, outer);
            int worn = 0;
            foreach (float cell in map)
            {
                if (!float.IsInfinity(cell))
                {
                    worn++;
                }
            }
            float wrap = (float)worn / map.Length;
            float edge = StrapFade + (WrapFade - StrapFade) * (wrap <= WrapFrom ? 0f : wrap >= WrapFull ? 1f : Smooth((wrap - WrapFrom) / (WrapFull - WrapFrom)));

            foreach (var t in work.Targets)
            {
                var target = t;
                var why = new int[8];
                var left = target.Island != null ? new bool[t.World.Length] : null;
                var kind = HeadProbe > 0f ? new byte[t.World.Length] : null;
                Parallel.For(0, t.World.Length, Cores(), i =>
                {
                    float share = Share(target.HeadBone, target.Weights[i]);
                    if (share < 0.01f)
                    {
                        if (HeadProbe > 0f) { System.Threading.Interlocked.Increment(ref why[0]); }
                        return;
                    }
                    var d = work.HeadFrame.MultiplyPoint3x4(target.World[i]) - center;
                    float r = d.magnitude;
                    if (r < 1e-4f)
                    {
                        return;
                    }
                    if (target.BuiltIn != null && target.BuiltIn[i])
                    {
                        // Keeps its shape; under a helmet or hat it goes away inside the head, all of it together.
                        if (work.PutAway)
                        {
                            target.HeadPull[i] = work.HeadBack.MultiplyVector(-d * (share * PutAwayShare));
                        }
                        return;
                    }
                    var dir = d / r;
                    float surface = SphereCone(map, dir, r, work.Give);
                    if (float.IsInfinity(surface) || r <= surface - work.Gap - work.Give)
                    {
                        if (HeadProbe > 0f) { System.Threading.Interlocked.Increment(ref why[float.IsInfinity(surface) ? 1 : 2]); }
                        return;
                    }
                    float cover = Covered(map, dir, out float open);
                    float most = work.Most + (Math.Max(CoveredMost, work.Most) - work.Most) * cover;
                    most += (Math.Min(OpenMost, work.Most) - most) * open;
                    float fade = Math.Min(edge, work.Most) + (most - Math.Min(edge, work.Most)) * cover;
                    if (target.Island != null && target.IslandSize[target.Island[i]] <= PieceMost)
                    {
                        // A small piece (a hair card or lock, not the skin): no face to keep, so under gear it may go in as
                        // far as it stands out (locs standing well off the scalp), not stop part way through the shell.
                        most = Math.Max(most, CoveredMost * (1f - open));
                    }
                    float pull = PullFor(r, surface, work, most, fade) * share;
                    if (pull > 0f)
                    {
                        target.HeadPull[i] = work.HeadBack.MultiplyVector(-dir * pull);
                    }
                    if (left != null && r - (surface - work.Gap) > fade)
                    {
                        // Past the gear far enough that its pull fades: next to a point pulled in fully, it would be
                        // drawn out into a spike.
                        left[i] = true;
                    }
                    if (HeadProbe > 0f)
                    {
                        float over = r - (surface - work.Gap);
                        int k = pull > 0f ? (pull >= most * share - 1e-4f ? 4 : 3) : over >= 1.5f * fade ? 5 : 6;
                        System.Threading.Interlocked.Increment(ref why[k]);
                        kind[i] = (byte)k;
                        if (cover < 0.99f) { System.Threading.Interlocked.Increment(ref why[7]); }
                    }
                });
                int whole = left != null ? WholePieces(target, left) : 0;
                if (HeadProbe > 0f && target.Tris != null)
                {
                    StretchProbe(target, kind, left);
                }
                if (HeadProbe > 0f)
                {
                    Plugin.Log.LogInfo($"Head probe {target.Name}: {whole} small piece(s) moved whole");
                    Plugin.Log.LogInfo($"Head probe {target.Name}: {target.World.Length} points; not head {why[0]}, no gear that way {why[1]}, inside already {why[2]}, " +
                                       $"pulled {why[3]}, pulled to the most {why[4]}, left (far past the gear) {why[5]}, left (other) {why[6]}, under a part cover {why[7]}; edge {edge * 1000f:0} mm, wrap {wrap:0.00}");
                }
            }
        }

        /// <summary>
        /// A small piece of the head (a hair card in a bun) partly pulled in under gear and partly left out past it would be
        /// drawn out into a spike: such a piece moves whole instead, by the mean of its points' pulls, and keeps its shape.
        /// </summary>
        /// <summary>Head probe: the triangles drawn out the most by the pull, with what their corners were.</summary>
        private static void StretchProbe(Target t, byte[] kind, bool[] left)
        {
            var tris = t.Tris;
            var worst = new List<KeyValuePair<float, int>>();
            int over20 = 0;
            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                float most = 0f;
                for (int e = 0; e < 3; e++)
                {
                    int a = tris[i + e], b = tris[i + (e + 1) % 3];
                    if (a < t.HeadPull.Length && b < t.HeadPull.Length)
                    {
                        most = Math.Max(most, (t.HeadPull[a] - t.HeadPull[b]).magnitude);
                    }
                }
                if (most > 0.02f)
                {
                    over20++;
                    worst.Add(new KeyValuePair<float, int>(most, i));
                }
            }
            string[] names = { "nothead", "nogear", "inside", "pulled", "most", "far", "other", "?" };
            string Corner(int v) => names[Math.Min(kind[v], (byte)7)] + (left != null && left[v] ? "/left" : "") + " " + (t.HeadPull[v].magnitude * 1000f).ToString("0") + "mm";
            Plugin.Log.LogInfo($"Head probe {t.Name}: {over20} triangle(s) with corners pulled over 20 mm apart");
            foreach (var w in worst.OrderByDescending(x => x.Key).Take(8))
            {
                int i = w.Value;
                int piece = t.Island != null ? t.Island[tris[i]] : -1;
                Plugin.Log.LogInfo($"Head probe   {w.Key * 1000f:0} mm apart, piece {piece} of {(piece >= 0 ? t.IslandSize[piece] : 0)} points: " +
                                   $"{Corner(tris[i])}; {Corner(tris[i + 1])}; {Corner(tris[i + 2])}");
            }
        }

        private static int WholePieces(Target t, bool[] left)
        {
            int count = t.IslandSize.Length;
            var sum = new Vector3[count];
            var pulled = new int[count];
            var mixed = new bool[count];
            var big = new bool[count];
            var fading = new bool[count]; // a point past the gear still pulled part way
            for (int i = 0; i < left.Length; i++)
            {
                int k = t.Island[i];
                if (t.IslandSize[k] > PieceMost)
                {
                    if (HeadProbe > 0f && left[i])
                    {
                        big[k] = true;
                    }
                    continue;
                }
                if (left[i])
                {
                    mixed[k] = true;
                    if (t.HeadPull[i].sqrMagnitude > 0f)
                    {
                        fading[k] = true;
                    }
                }
                else if (t.HeadPull[i].sqrMagnitude > 0f)
                {
                    sum[k] += t.HeadPull[i];
                    pulled[k]++;
                }
            }
            if (HeadProbe > 0f)
            {
                var sizes = Enumerable.Range(0, count).Where(k => big[k]).Select(k => t.IslandSize[k]).ToList();
                Plugin.Log.LogInfo($"Head probe {t.Name}: {count} pieces, {sizes.Count} too big to move whole with points past the gear" +
                                   (sizes.Count > 0 ? " (" + string.Join(", ", sizes.Take(12)) + ")" : ""));
            }
            int moved = 0;
            for (int k = 0; k < count; k++)
            {
                if (mixed[k] && pulled[k] > 0)
                {
                    sum[k] /= pulled[k];
                    moved++;
                }
                else if (mixed[k] && fading[k])
                {
                    // All of it past the gear, some of it pulled part way as the pull fades: it stays out whole.
                    sum[k] = Vector3.zero;
                    moved++;
                }
                else
                {
                    mixed[k] = false;
                }
            }
            if (moved == 0)
            {
                return 0;
            }
            for (int i = 0; i < left.Length; i++)
            {
                if (mixed[t.Island[i]])
                {
                    t.HeadPull[i] = sum[t.Island[i]];
                }
            }
            return moved;
        }

        /// <summary>
        /// Head gear grows out over what would show through it: the head's points past its surface say how much in their
        /// direction, up to the most set, spreading smoothly over the head from there. Gear the head also goes under grows only
        /// for what going under leaves over. Fills <paramref name="map"/> in passing.
        /// </summary>
        private static void GrowGear(Work work, Vector3 center, float[] coarse, Dictionary<Shell, Vector3[]> locals, float[] map, Vector3[] poly, Vector3[] clipped)
        {
            bool any = false;
            // Gear the head does not go under is apart: it gets no room.
            float[] alone = null;
            foreach (var shell in work.Shells)
            {
                if (!shell.Moves || !shell.Mapped)
                {
                    any |= shell.Moves;
                    continue;
                }
                any = true;
                var into = map;
                if (!shell.Head)
                {
                    into = alone = alone ?? Filled(map.Length);
                }
                var local = locals[shell];
                var tris = shell.Triangles;
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    CubeTriangle(into, coarse, local[tris[i]], local[tris[i + 1]], local[tris[i + 2]], work.Most, poly, clipped);
                }
            }
            if (!any || work.GearMost <= 0f)
            {
                return;
            }
            ClearRecesses(map);
            if (alone != null)
            {
                ClearRecesses(alone);
            }
            var need = new float[6 * GrowCube * GrowCube];
            foreach (var t in work.Targets)
            {
                for (int i = 0; i < t.World.Length; i++)
                {
                    if (Share(t.HeadBone, t.Weights[i]) < 0.5f || (work.PutAway && t.BuiltIn != null && t.BuiltIn[i]))
                    {
                        continue;
                    }
                    var d = work.HeadFrame.MultiplyPoint3x4(t.World[i]) - center;
                    float r = d.magnitude;
                    if (r < 1e-4f)
                    {
                        continue;
                    }
                    int cell = CubeIndex(d, Cube);
                    float over = float.NegativeInfinity;
                    if (!float.IsInfinity(map[cell]))
                    {
                        float seen = Math.Min(SeenRoom, work.HeadFirst);
                        float room = seen + (work.HeadFirst - seen) * Covered(map, d / r, out _);
                        over = r + work.Gap - map[cell] - room;
                    }
                    if (alone != null && !float.IsInfinity(alone[cell]))
                    {
                        over = Math.Max(over, r + work.Gap - alone[cell]);
                    }
                    if (over > 0f)
                    {
                        int k = CubeIndex(d, GrowCube);
                        need[k] = Math.Max(need[k], Math.Min(over, work.GearMost));
                    }
                }
            }
            var dirs = new List<Vector3>();
            var amounts = new List<float>();
            for (int k = 0; k < need.Length; k++)
            {
                if (need[k] > 1e-4f)
                {
                    dirs.Add(CubeDirection(k, GrowCube));
                    amounts.Add(need[k]);
                }
            }
            if (dirs.Count == 0)
            {
                return;
            }
            foreach (var shell in work.Shells)
            {
                if (!shell.Moves)
                {
                    continue;
                }
                var local = locals[shell];
                shell.Grown = new Vector3[local.Length];
                for (int i = 0; i < local.Length; i++)
                {
                    float r = local[i].magnitude;
                    if (r < 1e-4f)
                    {
                        continue;
                    }
                    var dir = local[i] / r;
                    float grow = 0f;
                    for (int c = 0; c < dirs.Count; c++)
                    {
                        float near = (Vector3.Dot(dir, dirs[c]) - GrowReach) / (1f - GrowReach);
                        if (near > 0f)
                        {
                            grow = Math.Max(grow, amounts[c] * Smooth(Math.Min(near, 1f)));
                        }
                    }
                    if (grow > 0f)
                    {
                        local[i] += dir * grow;
                        shell.Grown[i] = work.HeadBack.MultiplyVector(dir * grow);
                    }
                }
            }
        }

        /// <summary>Takes out of the map what is set in between gear on opposite sides: see <see cref="RecessDepth"/>.</summary>
        // While the head's map is drawn: the farthest gear each way, so a cleared pad shows the shell behind it.
        [ThreadStatic] private static float[] Outer;

        private static void ClearRecesses(float[] map, float[] outer = null)
        {
            var clear = new List<int>();
            for (int k = 0; k < map.Length; k++)
            {
                float cell = map[k];
                if (float.IsInfinity(cell))
                {
                    continue;
                }
                var dir = CubeDirection(k, Cube);
                var side = Math.Abs(dir.y) < 0.9f ? Vector3.up : Vector3.right;
                var t1 = Vector3.Cross(dir, side).normalized;
                var t2 = Vector3.Cross(dir, t1);
                float past = cell + RecessDepth;
                bool set = false;
                foreach (float a in RecessAngles)
                {
                    float ca = (float)Math.Cos(a), sa = (float)Math.Sin(a);
                    for (int j = 0; j < Spokes / 2 && !set; j++)
                    {
                        var off = (t1 * SpokeCos[j] + t2 * SpokeSin[j]) * sa;
                        float one = map[CubeIndex(dir * ca + off, Cube)], other = map[CubeIndex(dir * ca - off, Cube)];
                        set = !float.IsInfinity(one) && !float.IsInfinity(other) && one > past && other > past;
                    }
                }
                if (set)
                {
                    clear.Add(k);
                }
            }
            foreach (int k in clear)
            {
                // A pad inside a helmet has the shell behind it: that is the surface there. A mask's eye-hole backing has
                // nothing behind it, so the eye stays open.
                map[k] = outer != null && !float.IsInfinity(outer[k]) && outer[k] > map[k] + RecessDepth ? outer[k] : float.PositiveInfinity;
            }
        }

        private static Vector3 CubeDirection(int index, int size)
        {
            int face = index / (size * size);
            int rest = index - face * size * size;
            int y = rest / size, x = rest - y * size;
            int k = face >> 1;
            var d = new Vector3();
            d[k] = (face & 1) == 0 ? 1f : -1f;
            d[(k + 1) % 3] = (x + 0.5f) / size * 2f - 1f;
            d[(k + 2) % 3] = (y + 0.5f) / size * 2f - 1f;
            return d.normalized;
        }

        /// <summary>How fully gear lies around a direction: 1 under a cover, 0 by a strap, at an edge, in an opening or out in the open.</summary>
        private static float Covered(float[] map, Vector3 dir, out float open)
        {
            var side = Math.Abs(dir.y) < 0.9f ? Vector3.up : Vector3.right;
            var t1 = Vector3.Cross(dir, side).normalized;
            var t2 = Vector3.Cross(dir, t1);
            int hits = 0, looks = 0;
            foreach (float a in CoverAngles)
            {
                float ca = (float)Math.Cos(a), sa = (float)Math.Sin(a);
                for (int j = 0; j < Spokes; j++)
                {
                    looks++;
                    if (!float.IsInfinity(map[CubeIndex(dir * ca + (t1 * SpokeCos[j] + t2 * SpokeSin[j]) * sa, Cube)]))
                    {
                        hits++;
                    }
                }
            }
            float share = (float)hits / looks;
            float cover = share <= CoverFrom ? 0f : share >= CoverFull ? 1f : Smooth((share - CoverFrom) / (CoverFull - CoverFrom));
            // An eye hole is ringed by gear, but what is in it can be seen.
            int empty = float.IsInfinity(map[CubeIndex(dir, Cube)]) ? 1 : 0;
            foreach (float a in OpenAngles)
            {
                float ca = (float)Math.Cos(a), sa = (float)Math.Sin(a);
                for (int j = 0; j < Spokes; j++)
                {
                    if (float.IsInfinity(map[CubeIndex(dir * ca + (t1 * SpokeCos[j] + t2 * SpokeSin[j]) * sa, Cube)]))
                    {
                        empty++;
                    }
                }
            }
            open = cover * Smooth(Math.Min(1f, empty / (OpenShare * (OpenAngles.Length * Spokes + 1))));
            return cover * (1f - open);
        }

        /// <summary>The nearest gear around a direction, raised by how far off to the side it is: a dent fading past edges.</summary>
        private static float SphereCone(float[] map, Vector3 dir, float r, float give)
        {
            float best = map[CubeIndex(dir, Cube)];
            var side = Math.Abs(dir.y) < 0.9f ? Vector3.up : Vector3.right;
            var t1 = Vector3.Cross(dir, side).normalized;
            var t2 = Vector3.Cross(dir, t1);
            float radius = Math.Max(r, 0.05f);
            foreach (float step in HeadSpread)
            {
                float x = step * give;
                float a = x / radius;
                float ca = (float)Math.Cos(a), sa = (float)Math.Sin(a);
                for (int j = 0; j < Spokes; j++)
                {
                    var off = t1 * SpokeCos[j] + t2 * SpokeSin[j];
                    float surface = map[CubeIndex(dir * ca + off * sa, Cube)];
                    if (surface + x * ConeSlope < best)
                    {
                        best = surface + x * ConeSlope;
                    }
                }
            }
            return best;
        }

        private static int CubeIndex(Vector3 d, int size)
        {
            float ax = Math.Abs(d.x), ay = Math.Abs(d.y), az = Math.Abs(d.z);
            int k = ax >= ay && ax >= az ? 0 : ay >= az ? 1 : 2;
            float m = d[k];
            int face = 2 * k + (m < 0f ? 1 : 0);
            float inv = 1f / Math.Abs(m);
            float u = d[(k + 1) % 3] * inv, v = d[(k + 2) % 3] * inv;
            int x = Math.Min(size - 1, Math.Max(0, (int)((u + 1f) * 0.5f * size)));
            int y = Math.Min(size - 1, Math.Max(0, (int)((v + 1f) * 0.5f * size)));
            return (face * size + y) * size + x;
        }

        /// <summary>Draws one gear triangle into the head's cube map: the nearest distance out along each direction it covers.</summary>
        private static void CubeTriangle(float[] map, float[] coarse, Vector3 a, Vector3 b, Vector3 c, float most, Vector3[] poly,
                                         Vector3[] clipped)
        {
            var normal = Vector3.Cross(b - a, c - a);
            float area = normal.magnitude;
            if (area < 1e-10f)
            {
                return;
            }
            normal /= area;
            float plane = Vector3.Dot(normal, a);
            const float near = 1e-4f;
            for (int face = 0; face < 6; face++)
            {
                int k = face >> 1;
                float s = (face & 1) == 0 ? 1f : -1f;
                if (s * a[k] <= near && s * b[k] <= near && s * c[k] <= near)
                {
                    continue;
                }
                // Keep the part in front of this face.
                poly[0] = a;
                poly[1] = b;
                poly[2] = c;
                int count = 0;
                for (int i = 0; i < 3; i++)
                {
                    var p = poly[i];
                    var q = poly[(i + 1) % 3];
                    float dp = s * p[k] - near, dq = s * q[k] - near;
                    if (dp >= 0f)
                    {
                        clipped[count++] = p;
                    }
                    if ((dp >= 0f) != (dq >= 0f))
                    {
                        clipped[count++] = p + (q - p) * (dp / (dp - dq));
                    }
                }
                if (count < 3)
                {
                    continue;
                }
                int ua = (k + 1) % 3, va = (k + 2) % 3;
                for (int i = 0; i < count; i++)
                {
                    var p = clipped[i];
                    float depth = s * p[k];
                    clipped[i] = new Vector3(p[ua] / depth, p[va] / depth, 0f);
                }
                for (int i = 1; i + 1 < count; i++)
                {
                    FaceTriangle(map, coarse, face, k, s, ua, va, clipped[0], clipped[i], clipped[i + 1], normal, plane, most);
                }
            }
        }

        private static void FaceTriangle(float[] map, float[] coarse, int face, int k, float s, int ua, int va,
                                         Vector3 p0, Vector3 p1, Vector3 p2, Vector3 normal, float plane, float most)
        {
            float half = Cube * 0.5f;
            float minU = Math.Min(p0.x, Math.Min(p1.x, p2.x)), maxU = Math.Max(p0.x, Math.Max(p1.x, p2.x));
            float minV = Math.Min(p0.y, Math.Min(p1.y, p2.y)), maxV = Math.Max(p0.y, Math.Max(p1.y, p2.y));
            if (maxU < -1f || minU > 1f || maxV < -1f || minV > 1f)
            {
                return;
            }
            int x0 = Math.Max(0, (int)Math.Floor((minU + 1f) * half - 0.5f));
            int x1 = Math.Min(Cube - 1, (int)Math.Ceiling((maxU + 1f) * half - 0.5f));
            int y0 = Math.Max(0, (int)Math.Floor((minV + 1f) * half - 0.5f));
            int y1 = Math.Min(Cube - 1, (int)Math.Ceiling((maxV + 1f) * half - 0.5f));
            float det = (p1.x - p0.x) * (p2.y - p0.y) - (p2.x - p0.x) * (p1.y - p0.y);
            if (Math.Abs(det) < 1e-12f)
            {
                return;
            }
            float inv = 1f / det;
            var dir = new Vector3();
            for (int y = y0; y <= y1; y++)
            {
                float v = (y + 0.5f) / half - 1f;
                for (int x = x0; x <= x1; x++)
                {
                    float u = (x + 0.5f) / half - 1f;
                    float l1 = ((u - p0.x) * (p2.y - p0.y) - (p2.x - p0.x) * (v - p0.y)) * inv;
                    float l2 = ((p1.x - p0.x) * (v - p0.y) - (u - p0.x) * (p1.y - p0.y)) * inv;
                    if (l1 < -1e-5f || l2 < -1e-5f || l1 + l2 > 1f + 1e-5f)
                    {
                        continue;
                    }
                    dir[k] = s;
                    dir[ua] = u;
                    dir[va] = v;
                    dir.Normalize();
                    float facing = Vector3.Dot(normal, dir);
                    if (Math.Abs(facing) < SideOn)
                    {
                        continue;
                    }
                    float t = plane / facing;
                    if (t <= 0f)
                    {
                        continue;
                    }
                    float inner = coarse[CubeIndex(dir, CoarseCube)];
                    if (!float.IsInfinity(inner) && t < inner - most)
                    {
                        continue; // well inside the head: a strap or pad inside the model, not something to fit under
                    }
                    int index = (face * Cube + y) * Cube + x;
                    if (t < map[index])
                    {
                        map[index] = t;
                    }
                    if (Outer != null && Outer.Length == map.Length && t > Outer[index])
                    {
                        Outer[index] = t;
                    }
                }
            }
        }

        // ---- the torso: a map around the spine ----

        private static void TorsoPass(Work work)
        {
            float bottom = -BelowPelvis;
            int rows = (int)Math.Ceiling((work.Length + AboveNeck - bottom) / Row);
            int coarseRows = (int)Math.Ceiling((work.Length + AboveNeck - bottom) / CoarseRow);

            var coarse = Filled(CoarseAround * coarseRows);
            foreach (var t in work.Targets)
            {
                for (int i = 0; i < t.World.Length; i++)
                {
                    if (Share(t.TorsoBone, t.Weights[i]) < 0.5f)
                    {
                        continue;
                    }
                    var p = work.TorsoFrame.MultiplyPoint3x4(t.World[i]);
                    float r = (float)Math.Sqrt(p.x * p.x + p.z * p.z);
                    int row = (int)((p.y - bottom) / CoarseRow);
                    if (r < 1e-3f || row < 0 || row >= coarseRows)
                    {
                        continue;
                    }
                    int k = row * CoarseAround + AngleIndex(p, CoarseAround);
                    coarse[k] = Math.Min(coarse[k], r);
                }
            }

            if (work.Follow)
            {
                FollowPass(work);
            }

            // From the outside in: each layer gives way to what is already drawn, then holds in what is under it, moved as it is now.
            var map = Filled(Around * rows);
            for (int layer = 2; layer >= -1; layer--)
            {
                var drawn = new List<KeyValuePair<Shell, Vector3[]>>();
                foreach (var shell in work.Shells)
                {
                    if (shell.Head || shell.Moves || shell.Layer != layer)
                    {
                        continue;
                    }
                    shell.TorsoRead = ReadIn(shell, work.TorsoFrame, shell.TorsoRead);
                    var local = (Vector3[])shell.TorsoRead.Clone();
                    if (shell.Grown != null)
                    {
                        // Where it was moved to follow her.
                        for (int i = 0; i < local.Length; i++)
                        {
                            local[i] += work.TorsoFrame.MultiplyVector(shell.Grown[i]);
                        }
                    }
                    if (shell.Same)
                    {
                        continue; // made with the outfit: it only follows the body, and holds nothing in
                    }
                    if (layer >= 0)
                    {
                        GiveWay(work, shell, local, map, rows, bottom);
                    }
                    if (!shell.Far)
                    {
                        drawn.Add(new KeyValuePair<Shell, Vector3[]>(shell, local));
                    }
                }
                foreach (var piece in drawn)
                {
                    var local = piece.Value;
                    var tris = piece.Key.Triangles;
                    for (int i = 0; i + 2 < tris.Length; i += 3)
                    {
                        TubeTriangle(map, rows, coarse, coarseRows, bottom, local[tris[i]], local[tris[i + 1]], local[tris[i + 2]], work.Most);
                    }
                }
            }

            if (!work.BodyGives)
            {
                return;
            }
            foreach (var t in work.Targets)
            {
                var target = t;
                Parallel.For(0, t.World.Length, Cores(), i =>
                {
                    float share = Share(target.TorsoBone, target.Weights[i]);
                    if (share < 0.01f)
                    {
                        return;
                    }
                    var p = work.TorsoFrame.MultiplyPoint3x4(target.World[i]);
                    float r = (float)Math.Sqrt(p.x * p.x + p.z * p.z);
                    if (r < 1e-3f || p.y < bottom || p.y >= bottom + rows * Row)
                    {
                        return;
                    }
                    float angle = (float)Math.Atan2(p.z, p.x);
                    float surface = TubeCone(map, rows, bottom, angle, p.y, r, work.Give);
                    if (float.IsInfinity(surface))
                    {
                        return;
                    }
                    float pull = PullFor(r, surface, work) * share;
                    if (pull > 0f)
                    {
                        var inward = new Vector3(-p.x / r, 0f, -p.z / r);
                        target.TorsoPull[i] = work.TorsoBack.MultiplyVector(inward * pull);
                    }
                });
            }
        }

        /// <summary>Eases a piece of gear in under what is worn over it, by this layer's numbers; its points follow.</summary>
        private static void GiveWay(Work work, Shell shell, Vector3[] local, float[] map, int rows, float bottom)
        {
            float gap = work.Gap, give = work.Give, most = work.Most;
            work.Gap = work.LayerGap;
            work.Give = work.LayerGive;
            work.Most = work.LayerMost;
            var moved = shell.Grown ?? (shell.Grown = new Vector3[local.Length]);
            Parallel.For(0, local.Length, Cores(), i =>
            {
                var p = local[i];
                float r = (float)Math.Sqrt(p.x * p.x + p.z * p.z);
                if (r < 1e-3f || p.y < bottom || p.y >= bottom + rows * Row)
                {
                    return;
                }
                float surface = TubeCone(map, rows, bottom, (float)Math.Atan2(p.z, p.x), p.y, r, work.Give);
                if (float.IsInfinity(surface))
                {
                    return;
                }
                float pull = PullFor(r, surface, work);
                if (pull > 0f)
                {
                    var inward = new Vector3(-p.x / r, 0f, -p.z / r) * pull;
                    moved[i] += work.TorsoBack.MultiplyVector(inward);
                    local[i] = p + inward;
                }
            });
            work.Gap = gap;
            work.Give = give;
            work.Most = most;
        }

        private static int AngleIndex(Vector3 p, int around)
        {
            float a = (float)Math.Atan2(p.z, p.x);
            if (a < 0f)
            {
                a += 2f * Mathf.PI;
            }
            return Math.Min(around - 1, (int)(a / (2f * Mathf.PI) * around));
        }

        private static float TubeAt(float[] map, int rows, float bottom, float angle, float height)
        {
            int row = (int)Math.Floor((height - bottom) / Row);
            if (row < 0 || row >= rows)
            {
                return float.PositiveInfinity;
            }
            float a = angle % (2f * Mathf.PI);
            if (a < 0f)
            {
                a += 2f * Mathf.PI;
            }
            int col = Math.Min(Around - 1, (int)(a / (2f * Mathf.PI) * Around));
            return map[row * Around + col];
        }

        private static float TubeCone(float[] map, int rows, float bottom, float angle, float height, float r, float give)
        {
            float best = TubeAt(map, rows, bottom, angle, height);
            float radius = Math.Max(r, 0.05f);
            foreach (float step in Spread)
            {
                float x = step * give;
                for (int j = 0; j < Spokes; j++)
                {
                    float surface = TubeAt(map, rows, bottom, angle + x * SpokeCos[j] / radius, height + x * SpokeSin[j]);
                    if (surface + x < best)
                    {
                        best = surface + x;
                    }
                }
            }
            return best;
        }

        /// <summary>Draws one gear triangle into the torso's map: the nearest distance out from the spine at each height and angle.</summary>
        private static void TubeTriangle(float[] map, int rows, float[] coarse, int coarseRows, float bottom, Vector3 a, Vector3 b, Vector3 c, float most)
        {
            var normal = Vector3.Cross(b - a, c - a);
            float area = normal.magnitude;
            if (area < 1e-10f)
            {
                return;
            }
            normal /= area;
            float ra = (float)Math.Sqrt(a.x * a.x + a.z * a.z);
            float rb = (float)Math.Sqrt(b.x * b.x + b.z * b.z);
            float rc = (float)Math.Sqrt(c.x * c.x + c.z * c.z);
            if (ra < 0.01f || rb < 0.01f || rc < 0.01f)
            {
                return;
            }
            float scale = Around / (2f * Mathf.PI);
            float xa = Angle(a) * scale, xb = Angle(b) * scale, xc = Angle(c) * scale;
            float halfWay = Around * 0.5f;
            if (Math.Max(xa, Math.Max(xb, xc)) - Math.Min(xa, Math.Min(xb, xc)) > halfWay)
            {
                // Across the seam: bring the low ones round.
                if (xa < halfWay) xa += Around;
                if (xb < halfWay) xb += Around;
                if (xc < halfWay) xc += Around;
            }
            float ya = (a.y - bottom) / Row, yb = (b.y - bottom) / Row, yc = (c.y - bottom) / Row;
            int x0 = (int)Math.Floor(Math.Min(xa, Math.Min(xb, xc)) - 0.5f);
            int x1 = (int)Math.Ceiling(Math.Max(xa, Math.Max(xb, xc)) - 0.5f);
            int y0 = Math.Max(0, (int)Math.Floor(Math.Min(ya, Math.Min(yb, yc)) - 0.5f));
            int y1 = Math.Min(rows - 1, (int)Math.Ceiling(Math.Max(ya, Math.Max(yb, yc)) - 0.5f));
            if (x1 - x0 > Around / 4)
            {
                return; // a sliver right by the spine, spread over a quarter of the way round
            }
            float det = (xb - xa) * (yc - ya) - (xc - xa) * (yb - ya);
            if (Math.Abs(det) < 1e-9f)
            {
                return;
            }
            float inv = 1f / det;
            for (int y = y0; y <= y1; y++)
            {
                float v = y + 0.5f;
                float height = bottom + v * Row;
                for (int x = x0; x <= x1; x++)
                {
                    float u = x + 0.5f;
                    float l1 = ((u - xa) * (yc - ya) - (xc - xa) * (v - ya)) * inv;
                    float l2 = ((xb - xa) * (v - ya) - (u - xa) * (yb - ya)) * inv;
                    if (l1 < -1e-5f || l2 < -1e-5f || l1 + l2 > 1f + 1e-5f)
                    {
                        continue;
                    }
                    float angle = u / scale;
                    var dir = new Vector3((float)Math.Cos(angle), 0f, (float)Math.Sin(angle));
                    float facing = Vector3.Dot(normal, dir);
                    if (Math.Abs(facing) < SideOn)
                    {
                        continue;
                    }
                    var from = new Vector3(0f, height, 0f);
                    float t = Vector3.Dot(normal, a - from) / facing;
                    if (t <= 0f)
                    {
                        continue;
                    }
                    int col = ((x % Around) + Around) % Around;
                    int coarseRow = (int)((height - bottom) / CoarseRow);
                    if (coarseRow >= 0 && coarseRow < coarseRows)
                    {
                        float inner = coarse[coarseRow * CoarseAround + col * CoarseAround / Around];
                        if (!float.IsInfinity(inner) && t < inner - most)
                        {
                            continue;
                        }
                    }
                    int index = y * Around + col;
                    if (t < map[index])
                    {
                        map[index] = t;
                    }
                }
            }
        }

        private static float Angle(Vector3 p)
        {
            float a = (float)Math.Atan2(p.z, p.x);
            return a < 0f ? a + 2f * Mathf.PI : a;
        }

        // ---- small math ----

        private static float[] Filled(int length)
        {
            var map = new float[length];
            for (int i = 0; i < length; i++)
            {
                map[i] = float.PositiveInfinity;
            }
            return map;
        }

        private static Matrix4x4 Blend(Matrix4x4[] mats, BoneWeight w)
        {
            var m = new Matrix4x4();
            AddScaled(ref m, mats, w.boneIndex0, w.weight0);
            AddScaled(ref m, mats, w.boneIndex1, w.weight1);
            AddScaled(ref m, mats, w.boneIndex2, w.weight2);
            AddScaled(ref m, mats, w.boneIndex3, w.weight3);
            m.m33 = 1f;
            return m;
        }

        private static void AddScaled(ref Matrix4x4 m, Matrix4x4[] mats, int bone, float w)
        {
            if (w <= 0f || bone < 0 || bone >= mats.Length)
            {
                return;
            }
            var b = mats[bone];
            m.m00 += b.m00 * w; m.m01 += b.m01 * w; m.m02 += b.m02 * w; m.m03 += b.m03 * w;
            m.m10 += b.m10 * w; m.m11 += b.m11 * w; m.m12 += b.m12 * w; m.m13 += b.m13 * w;
            m.m20 += b.m20 * w; m.m21 += b.m21 * w; m.m22 += b.m22 * w; m.m23 += b.m23 * w;
        }

        /// <summary>The inverse of a matrix's 3x3 part, to take a move in the world back into the mesh's own space.</summary>
        private static bool Invert3(Matrix4x4 m, out Matrix4x4 inv)
        {
            float a = m.m00, b = m.m01, c = m.m02, d = m.m10, e = m.m11, f = m.m12, g = m.m20, h = m.m21, i = m.m22;
            float ca = e * i - f * h, cb = f * g - d * i, cc = d * h - e * g;
            float det = a * ca + b * cb + c * cc;
            inv = new Matrix4x4();
            if (Math.Abs(det) < 1e-12f)
            {
                return false;
            }
            float id = 1f / det;
            inv.m00 = ca * id;
            inv.m01 = (c * h - b * i) * id;
            inv.m02 = (b * f - c * e) * id;
            inv.m10 = cb * id;
            inv.m11 = (a * i - c * g) * id;
            inv.m12 = (c * d - a * f) * id;
            inv.m20 = cc * id;
            inv.m21 = (b * g - a * h) * id;
            inv.m22 = (a * e - b * d) * id;
            inv.m33 = 1f;
            return true;
        }

        // ---- putting it on (main thread) ----

        private static void Finish(Work work)
        {
            if (work.Body == null)
            {
                return;
            }
            if (work.Error != null)
            {
                return; // logged by the caller, once per different failure
            }
            LogFollow(work);
            int fitted = 0;
            float deepest = 0f, torso = 0f;
            foreach (var t in work.Targets)
            {
                var smr = t.Renderer;
                if (smr == null || t.Base == null || BaseOf(smr.sharedMesh) != t.Base)
                {
                    continue; // changed meanwhile: worked out again on the next check
                }
                // A worn head copy on her draws its game-side head's mesh (a mesh put on the copy is put back): that one gets it.
                if (t.HeadPart && RetargetCompat.IsRetargeted(work.Body))
                {
                    smr = GameSideOf(work.Body, smr, t.Base);
                }
                if (t.Most < LeastPull)
                {
                    if (Clones.TryGetValue(smr, out var old))
                    {
                        Release(old);
                    }
                    continue;
                }
                if (Place(smr, t.Base, t.Deltas, t.Hash, work.Body, false) != null)
                {
                    fitted++;
                    deepest = Math.Max(deepest, t.Most);
                    if (!t.HeadPart)
                    {
                        torso = Math.Max(torso, t.Most);
                    }
                }
            }
            TorsoDepth[work.Body] = torso;
            FinishGear(work);
            var doneInfo = Reshaper.InfoOf(work.Body);
            if (doneInfo != null)
            {
                SetStatus(work.Body, StatusOf(doneInfo, fitted, deepest, work.SameCount));
            }
            if (fitted > 0 && _logged < 5)
            {
                _logged++;
                Plugin.Log.LogInfo($"Gear fit: {fitted} meshes eased in under gear, by up to {deepest * 1000f:0.#} mm");
            }
        }

        /// <summary>Puts the grown gear on, and takes back any this body no longer wears or that needs no growing now.</summary>
        private static void FinishGear(Work work)
        {
            var kept = new HashSet<Clone>();
            foreach (var shell in work.Shells)
            {
                if (shell.Deltas == null || shell.Most < LeastPull || shell.Renderer == null || shell.Base == null)
                {
                    continue;
                }
                var clone = Place(shell.Renderer, shell.Base, shell.Deltas, shell.Hash, work.Body, true);
                if (clone != null)
                {
                    kept.Add(clone);
                }
            }
            CloneList.Clear();
            foreach (var clone in Clones.Values)
            {
                if (clone.Gear && clone.Body == work.Body && !kept.Contains(clone))
                {
                    CloneList.Add(clone);
                }
            }
            foreach (var clone in CloneList)
            {
                Release(clone);
            }
        }

        /// <summary>
        /// Gives a renderer these moves on a copy of its mesh. A copy it already has only has its points written again, which is
        /// quick enough to follow a slider. Rigid gear has the copy on its filter.
        /// </summary>
        private static Clone Place(Renderer r, Mesh mesh, Vector3[] deltas, long hash, PlayerBody body, bool gear)
        {
            var smr = r as SkinnedMeshRenderer;
            var filter = smr == null ? r.GetComponent<MeshFilter>() : null;
            Component holder = smr != null ? smr : (Component)filter;
            if (holder == null)
            {
                return null;
            }
            var now = smr != null ? smr.sharedMesh : filter.sharedMesh;
            if (BaseOf(now) != mesh)
            {
                return null; // changed meanwhile: worked out again on the next check
            }
            Clones.TryGetValue(holder, out var old);
            if (old != null && old.Base == mesh && old.Mesh == now && old.Now.Length == deltas.Length)
            {
                old.Body = body; // pooled gear moves between bodies
                if (old.Hash != hash)
                {
                    old.Hash = hash;
                    SetPoints(old, deltas);
                }
                return old;
            }
            var src = Readable(mesh, smr == null);
            if (src == null)
            {
                return null;
            }
            var copy = Object.Instantiate(src);
            copy.name = mesh.name + "_fit";
            var clone = new Clone { Renderer = smr, Filter = filter, Body = body, Base = mesh, Mesh = copy, Gear = gear, Hash = hash, Rest = src.vertices };
            clone.Now = new Vector3[clone.Rest.Length];
            SetPoints(clone, deltas);
            if (smr != null)
            {
                var weights = WeightsOf(smr, mesh.blendShapeCount);
                smr.sharedMesh = copy;
                for (int s = 0; s < weights.Length; s++)
                {
                    smr.SetBlendShapeWeight(s, weights[s]);
                }
            }
            else
            {
                filter.sharedMesh = copy;
            }
            if (old != null)
            {
                Forget(old);
            }
            Clones[holder] = clone;
            CloneByMesh[copy] = clone;
            return clone;
        }

        private static void SetPoints(Clone clone, Vector3[] deltas)
        {
            for (int i = 0; i < clone.Now.Length; i++)
            {
                clone.Now[i] = clone.Rest[i] + deltas[i];
            }
            // The triangles never change, so they are not checked again (each frame while a page slider is dragged).
            clone.Mesh.SetVertices(clone.Now, 0, clone.Now.Length, MeshUpdateFlags.DontValidateIndices);
        }
    }
}
