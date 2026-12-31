using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EFT;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// Fem's own server part, asked once whether it is there (POST /fem/hello) and used to wear a head for real
    /// (POST /fem/head): the stock server keeps no head choice. The client works without it; heads are then a look only.
    /// </summary>
    internal static class FemServer
    {
        /// <summary>True once the server part answered that it saves heads, false when it did not answer, null until asked.</summary>
        internal static bool? SavesHeads { get; private set; }

        private static bool _asking;

        /// <summary>Raised on the main thread's next redraw once the answer is in.</summary>
        internal static event Action Answered;

        internal static void Ask()
        {
            if (SavesHeads != null || _asking)
            {
                return;
            }
            _asking = true;
            Probe();
        }

        private static async void Probe()
        {
            bool saves = false;
            try
            {
                string answer = await SPTushonka.Common.Http.RequestHandler.PostJsonAsync("/fem/hello", "{}");
                saves = HelloSavesHeads(answer);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogDebug($"Fem server part: no answer to /fem/hello ({ex.GetType().Name})");
            }
            SavesHeads = saves;
            _asking = false;
            Plugin.Log.LogInfo($"Fem server part: {(saves ? "there, heads can be worn for real" : "not there, heads are a look only")}");
            try
            {
                Answered?.Invoke();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Fem server part: {ex}");
            }
        }

        static bool HelloSavesHeads(string answer)
        {
            if (string.IsNullOrEmpty(answer)) return false;
            var hello = Il2CppCompat.JsonRead<HelloAnswer>(answer);
            return hello != null && hello.head;
        }

        sealed class HelloAnswer
        {
            public bool head { get; set; }
        }

        sealed class HeadAnswer
        {
            public bool ok { get; set; }
            public string error { get; set; }
        }

        /// <summary>Wears the head for real on the server; null when it took it, otherwise why not.</summary>
        internal static async Task<string> WearHead(MongoID head)
        {
            try
            {
                string body = Il2CppCompat.Json(new { Head = head.ToString() });
                string answer = await SPTushonka.Common.Http.RequestHandler.PostJsonAsync("/fem/head", body);
                if (string.IsNullOrEmpty(answer))
                {
                    return "Fem's server part did not answer";
                }
                var root = Il2CppCompat.JsonRead<HeadAnswer>(answer);
                if (root == null)
                {
                    return "Fem's server part did not answer";
                }
                return root.ok ? null : root.error ?? "the server said no";
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Catalogue: head {head} not saved: {ex}");
                return "see the log";
            }
        }
    }
}
