using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// Runs mesh builds on background threads. Meshes someone is wearing go first; prewarm jobs (which only fill the
    /// disk cache) use the remaining threads and always leave one free when there is more than one.
    /// </summary>
    internal static class BuildQueue
    {
        private static readonly Dictionary<Mesh, BuildJob> Jobs = new Dictionary<Mesh, BuildJob>();
        private static readonly Queue<BuildJob> Foreground = new Queue<BuildJob>();
        private static readonly Queue<BuildJob> Prewarm = new Queue<BuildJob>();
        private static readonly ConcurrentQueue<BuildJob> Finished = new ConcurrentQueue<BuildJob>();
        private static int _running;
        // How many builds run now, read by each build to share "Background threads" out between them.
        internal static int Running => Math.Max(1, Volatile.Read(ref _running));
        private static int _generation;
        // The job whose mesh is being finished a few blend shape frames per frame (MeshBuilder.FinishStep).
        private static BuildJob _finishing;

        public static bool IsPending(Mesh original)
        {
            return Jobs.ContainsKey(original) || (_finishing != null && _finishing.Original == original);
        }

        public static int Waiting => Foreground.Count + Prewarm.Count + _running;

        /// <summary>The worn meshes still being built, with whether each has started, and the threads in use (for the log).</summary>
        public static string WornWaitingNames() =>
            string.Join(", ", Jobs.Values.Where(j => j.CreateMesh).Select(j => $"{j.Name} ({j.Progress})")) +
            $"; {_running} running, {Foreground.Count} queued worn, {Prewarm.Count} queued prewarm, generation {_generation}";

        /// <summary>A mesh someone is wearing is still being built (prewarm jobs do not count).</summary>
        public static bool WornWaiting
        {
            get
            {
                foreach (var job in Jobs.Values)
                {
                    if (job.CreateMesh)
                    {
                        return true;
                    }
                }
                return _finishing != null;
            }
        }

        public static void Request(Mesh original, string[] boneNames, bool[] headBone, bool createMesh, bool gear)
        {
            if (_finishing != null && _finishing.Original == original)
            {
                return; // its mesh is being finished (only worn meshes take more than one frame)
            }
            if (Jobs.TryGetValue(original, out var job))
            {
                // Someone is now wearing a mesh that was only being prewarmed: give it the mesh and move it up.
                if (createMesh && !job.CreateMesh)
                {
                    job.CreateMesh = true;
                    if (!job.Started)
                    {
                        Foreground.Enqueue(job);
                    }
                }
                return;
            }
            job = new BuildJob
            {
                Original = original, Name = original.name, BoneNames = boneNames, HeadBone = headBone,
                CreateMesh = createMesh, Gear = gear, Generation = _generation
            };
            Jobs[original] = job;
            (createMesh ? Foreground : Prewarm).Enqueue(job);
        }

        /// <summary>
        /// Forgets every queued job; running ones finish and are thrown away. With stopRunning they stop at their next
        /// stage instead: for a rebuild whose settings make their results useless even for the disk cache.
        /// </summary>
        public static void Cancel(bool stopRunning)
        {
            _generation++;
            if (stopRunning)
            {
                foreach (var job in Jobs.Values)
                {
                    job.Cancelled = true;
                }
            }
            Jobs.Clear();
            Foreground.Clear();
            Prewarm.Clear();
        }

        /// <summary>Drops cache-only jobs. A mesh someone is wearing stays queued and is still built.</summary>
        public static void DropPrewarm()
        {
            Prewarm.Clear();
            var drop = new List<Mesh>();
            foreach (var kv in Jobs)
            {
                if (kv.Value.CreateMesh)
                {
                    continue;
                }
                kv.Value.Cancelled = true;
                if (!kv.Value.Started)
                {
                    drop.Add(kv.Key);
                }
            }
            foreach (var mesh in drop)
            {
                Jobs.Remove(mesh);
            }
        }

        /// <summary>
        /// Main thread, every frame: finishes completed jobs and starts new ones within the time budget.
        /// onDone gets the job and its mesh, or null and a reason if it failed, or null and no reason for prewarm.
        /// </summary>
        public static void Pump(float budgetMs, Action<BuildJob, FemMesh, string> onDone)
        {
            var sw = Stopwatch.StartNew();
            bool first = true;
            if (_finishing != null)
            {
                first = false;
                FinishSome(budgetMs, onDone);
            }
            while (_finishing == null && (first || sw.ElapsedMilliseconds < budgetMs) && Finished.TryDequeue(out var job))
            {
                first = false;
                _running--;
                if (job.Generation != _generation)
                {
                    MeshBuilder.Discard(job);
                    continue;
                }
                if (job.Original != null && !job.CaughtUp && MeshBuilder.NeedsCatchUp(job))
                {
                    // Someone put on a mesh that was only being prewarmed: the stages it skipped (seconds on a large
                    // mesh) run on a worker, not here.
                    job.CaughtUp = true;
                    _running++;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            job.Step("catching up");
                            MeshBuilder.CatchUp(job);
                        }
                        catch (Exception ex)
                        {
                            job.Error = ex;
                        }
                        job.Mark("done");
                        Finished.Enqueue(job);
                    });
                    continue;
                }
                Jobs.Remove(job.Original);
                if (job.Original == null)
                {
                    MeshBuilder.Discard(job);
                    continue;
                }
                if (job.Error != null)
                {
                    MeshBuilder.Discard(job);
                    onDone(job, null, $"build failed: {job.Error}");
                    continue;
                }
                _finishing = job;
                FinishSome(budgetMs - (float)sw.Elapsed.TotalMilliseconds, onDone);
            }

            int threads = Mathf.Clamp(Plugin.BackgroundThreads.Value, 1, 8);
            first = true;
            while (_running < threads && (first || sw.ElapsedMilliseconds < budgetMs))
            {
                var job = Next(Foreground);
                if (job == null && _running < Math.Max(1, threads - 1))
                {
                    job = Next(Prewarm);
                }
                if (job == null)
                {
                    break;
                }
                first = false;
                job.Started = true;
                if (job.Original == null)
                {
                    Jobs.Remove(job.Original);
                    continue;
                }

                bool ok;
                string reason;
                try
                {
                    ok = MeshBuilder.Prepare(job, out reason);
                }
                catch (Exception ex)
                {
                    MeshBuilder.Discard(job);
                    ok = false;
                    reason = $"preparing failed: {ex.Message}";
                }
                if (!ok)
                {
                    Jobs.Remove(job.Original);
                    onDone(job, null, reason ?? "could not be prepared");
                    continue;
                }

                _running++;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        MeshBuilder.Compute(job);
                        if (job.CreateMesh)
                        {
                            job.Step("frames");
                            MeshBuilder.MakeFrames(job);
                            if (job.LooksMade)
                            {
                                // Otherwise it began as a prewarm: the catch-up makes the looks and then these.
                                job.Step("shape frames");
                                MeshBuilder.MakeUploads(job);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        job.Error = ex;
                    }
                    job.Mark("done");
                    Finished.Enqueue(job);
                });
            }
        }

        /// <summary>
        /// Main thread: hands the finishing job's next blend shape frames to its mesh within the budget (at least one),
        /// and passes the mesh on once it is complete.
        /// </summary>
        private static void FinishSome(float budgetMs, Action<BuildJob, FemMesh, string> onDone)
        {
            var job = _finishing;
            if (job.Generation != _generation || job.Original == null)
            {
                // A rebuild started, or the mesh is gone, while it was being finished.
                _finishing = null;
                MeshBuilder.Drop(job);
                return;
            }
            try
            {
                if (!MeshBuilder.FinishStep(job, Math.Max(1f, budgetMs), out var mesh))
                {
                    return;
                }
                _finishing = null;
                onDone(job, mesh, null);
            }
            catch (Exception ex)
            {
                _finishing = null;
                onDone(job, null, $"finishing failed: {ex}");
            }
        }

        private static BuildJob Next(Queue<BuildJob> queue)
        {
            while (queue.Count > 0)
            {
                var job = queue.Dequeue();
                if (!job.Started && job.Generation == _generation)
                {
                    return job;
                }
            }
            return null;
        }
    }
}
