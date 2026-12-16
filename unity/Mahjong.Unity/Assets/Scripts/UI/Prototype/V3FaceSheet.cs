#nullable enable
using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mahjong.Unity.UI.Prototype
{
    /// <summary>
    /// Canonical 37-tile face index catalog (0..36) shared between resource loading,
    /// atlas packing, and entity 0..135 mapping.
    /// </summary>
    public static class V3FaceCatalog
    {
        public const int TileTypeCount = 37;

        public static readonly string[] OrderedResourceNames =
        {
            "man1", "man2", "man3", "man4", "man5", "man6", "man7", "man8", "man9",
            "pin1", "pin2", "pin3", "pin4", "pin5", "pin6", "pin7", "pin8", "pin9",
            "sou1", "sou2", "sou3", "sou4", "sou5", "sou6", "sou7", "sou8", "sou9",
            "wind1", "wind2", "wind3", "wind4",
            "dragon1", "dragon2", "dragon3",
            "man5r", "pin5r", "sou5r"
        };

        public static bool TryMapTileIdToFaceIndex(uint tileId, out int faceIndex)
        {
            if (tileId > 135u)
            {
                faceIndex = -1;
                return false;
            }

            if (tileId == 19u) { faceIndex = 34; return true; }
            if (tileId == 91u) { faceIndex = 35; return true; }
            if (tileId == 55u) { faceIndex = 36; return true; }

            int kind = (int)(tileId >> 2);
            if (kind < 9)
            {
                faceIndex = kind;
            }
            else if (kind < 18)
            {
                faceIndex = kind + 9;
            }
            else if (kind < 27)
            {
                faceIndex = kind - 9;
            }
            else
            {
                faceIndex = kind;
            }

            return true;
        }

        public static string? GetResourceName(uint tileId)
        {
            return TryMapTileIdToFaceIndex(tileId, out int faceIndex)
                ? OrderedResourceNames[faceIndex]
                : null;
        }
    }

    // Pack the project's 37 printed designs once. A padded white cell shares the
    // same material for every unprinted surface, seam and shadow in the mesh.
    public static class V3FaceSheet
    {
        private const int Size = 2048, CellW = 128, CellH = 192, W = 112, H = 144;
        public static readonly Vector2 White = new Vector2(.97f, .97f);

        public static Rect UV(int tile, int style)
        {
            int cell = tile + 37 * style;
            return new Rect((cell % 16 * CellW + 8.5f) / Size, (cell / 16 * CellH + 12.5f) / Size, (W - 1f) / Size, (H - 1f) / Size);
        }

        public static Texture2D Pack(Sprite[] sprites)
        {
            if (sprites == null || sprites.Length < V3FaceCatalog.TileTypeCount)
            {
                throw new ArgumentException("V3 requires all 37 face sprites.", nameof(sprites));
            }

            for (int i = 0; i < V3FaceCatalog.TileTypeCount; i++)
            {
                if (sprites[i] == null || sprites[i].texture == null)
                {
                    throw new ArgumentException($"Missing face sprite at index {i}.", nameof(sprites));
                }
            }

            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                var headless = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = "V3 tile ink (headless)" };
                headless.SetPixel(0, 0, Color.white);
                headless.Apply(false, true);
                return headless;
            }

            var target = RenderTexture.GetTemporary(W, H, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var old = RenderTexture.active;
            var scratch = new Texture2D(W, H, TextureFormat.RGBA32, false);
            var atlas = new Texture2D(Size, Size, TextureFormat.RGBA32, true)
            {
                name = "V3 tile ink",
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4
            };
            try
            {
                var colors = new Color32[Size * Size];
                for (int i = 0; i < colors.Length; i++) colors[i] = new Color32(255, 255, 255, 0);
                for (int i = 0; i < V3FaceCatalog.TileTypeCount; i++)
                {
                    var sprite = sprites[i];
                    var r = sprite.rect;
                    var tex = sprite.texture;
                    var scale = new Vector2(.668f * r.width / tex.width, .704f * r.height / tex.height);
                    var offset = new Vector2((r.x + .085f * r.width) / tex.width, (r.y + .069f * r.height) / tex.height);
                    Graphics.Blit(tex, target, scale, offset);
                    RenderTexture.active = target;
                    scratch.ReadPixels(new Rect(0, 0, W, H), 0, 0, false);
                    var pixels = scratch.GetPixels32();
                    for (int k = 0; k < pixels.Length; k++)
                    {
                        Color32 p = pixels[k];
                        int min = Math.Min(p.r, Math.Min(p.g, p.b));
                        // Strip the mint chassis baked into the source art.
                        if (min >= 204) continue;
                        byte opacity = (byte)Math.Min(p.a, Math.Min(255, (204 - min) * 3));
                        bool red = p.r > p.g && p.r > p.b, green = p.g > p.b && !red;
                        for (int style = 0; style < 3; style++)
                        {
                            int cell = i + 37 * style;
                            int dst = (cell / 16 * CellH + 12 + k / W) * Size + cell % 16 * CellW + 8 + k % W;
                            Color32 ink = p;
                            if (style == 2) ink = red ? new Color32(255, 137, 117, 255) : green ? new Color32(120, 224, 183, 255) : new Color32(255, 225, 160, 255);
                            ink.a = opacity;
                            colors[dst] = ink;
                        }
                    }
                }
                for (int y = 1900; y < Size; y++)
                    for (int x = 1900; x < Size; x++)
                        colors[y * Size + x] = new Color32(255, 255, 255, 255);
                atlas.SetPixels32(colors);
                atlas.Apply(true, true);
                return atlas;
            }
            finally
            {
                RenderTexture.active = old;
                RenderTexture.ReleaseTemporary(target);
                if (Application.isPlaying) UnityEngine.Object.Destroy(scratch);
                else UnityEngine.Object.DestroyImmediate(scratch);
            }
        }
    }
}
