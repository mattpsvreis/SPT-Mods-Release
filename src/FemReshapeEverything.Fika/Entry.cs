using UnityEngine;

namespace FemReshapeEverything.Fika
{
    /// <summary>
    /// Shares each player's own body shape in a Fika raid, so everyone sees everyone else's character as its player set it
    /// up. FemReshapeEverything calls this once it has checked that Fika is running: this assembly is built on Fika's types
    /// and must never be loaded without it.
    /// </summary>
    public static class Entry
    {
        public static void Init(GameObject host)
        {
            ShapeNet.Init(host);
        }
    }
}
