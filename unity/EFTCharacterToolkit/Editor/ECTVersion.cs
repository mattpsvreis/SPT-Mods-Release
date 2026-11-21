using UnityEditor;
using UnityEngine;

namespace EFTCharacterToolkit
{
    [InitializeOnLoad]
    public static class ECTVersion
    {
        public const string Version = "1.2.1";
        public const string Date = "2026-11-21";

        static ECTVersion() => Debug.Log($"[EFT Character Toolkit] v{Version} ({Date}) loaded");
    }
}
