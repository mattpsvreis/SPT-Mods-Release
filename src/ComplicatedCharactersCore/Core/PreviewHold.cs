// While the FACES page makes its expression previews, head tracking and physics leave every character at rest, so each picture
// shows the face as made, looking straight ahead, with the hair hanging as built. The hold is kept alive by the picture taker each
// frame it works and runs out by itself a second after the last one, so a stopped or failed batch never leaves characters held.
using UnityEngine;

namespace ComplicatedCharactersCore
{
    internal static class PreviewHold
    {
        static float _until;

        /// <summary>Head tracking and physics rest while this is on.</summary>
        internal static bool On => Time.unscaledTime < _until;

        internal static void Keep() => _until = Time.unscaledTime + 1f;

        internal static void Release() => _until = 0f;
    }
}
