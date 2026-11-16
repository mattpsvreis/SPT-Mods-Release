using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>The page's button icons, built into the plugin and made into sprites once.</summary>
    internal static class ButtonIcons
    {
        private static readonly Dictionary<string, Sprite> Made = new Dictionary<string, Sprite>();

        /// <summary>The icon of that name, or null if it could not be read (the button then keeps its word).</summary>
        internal static Sprite Get(string name)
        {
            if (Made.TryGetValue(name, out var sprite))
            {
                return sprite;
            }
            try
            {
                using (var stream = typeof(ButtonIcons).Assembly.GetManifestResourceStream(name + ".png"))
                using (var bytes = new MemoryStream())
                {
                    stream.CopyTo(bytes);
                    var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { hideFlags = HideFlags.HideAndDontSave };
                    if (!texture.LoadImage(bytes.ToArray()))
                    {
                        throw new InvalidOperationException("not an image");
                    }
                    texture.wrapMode = TextureWrapMode.Clamp;
                    sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f));
                    sprite.hideFlags = HideFlags.HideAndDontSave;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Button icon {name}: {ex.Message}");
                sprite = null;
            }
            Made[name] = sprite;
            return sprite;
        }
    }
}
