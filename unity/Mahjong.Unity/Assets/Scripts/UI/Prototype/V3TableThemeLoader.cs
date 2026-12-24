#nullable enable
using System;
using UnityEngine;

namespace Mahjong.Unity.UI.Prototype
{
    [Serializable]
    public sealed class V3TableThemeConfig
    {
        public int schemaVersion = 1;
        public string feltResource = V3TableThemeLoader.DefaultFeltResource;
        public string tileFacesFolder = V3TableThemeLoader.DefaultTileFacesFolder;
        public int facePreset = 0;
        public int edgePreset = 0;
        public int backPreset = 0;
        public int meldDepth = 230;
        public int riverDepth = 200;
        public bool perspective = true;
        public string[] faceColorsHex = { "FFFDF6", "D4EEE9", "213242" };
        public string[] edgeColorsHex = { "BAAA91", "5CA88E", "DCA34F" };
        public string[] backColorsHex = { "E49A32", "126455", "283E81" };
    }

    public sealed class V3TableResources
    {
        public V3TableResources(
            V3TableThemeConfig config,
            Sprite? feltSprite,
            Sprite[] faceSprites,
            V3Appearance defaultAppearance)
        {
            Config = config ?? throw new ArgumentNullException(nameof(config));
            FeltSprite = feltSprite;
            FaceSprites = faceSprites ?? throw new ArgumentNullException(nameof(faceSprites));
            DefaultAppearance = defaultAppearance ?? throw new ArgumentNullException(nameof(defaultAppearance));
        }

        public V3TableThemeConfig Config { get; }
        public Sprite? FeltSprite { get; }
        public Sprite[] FaceSprites { get; }
        public V3Appearance DefaultAppearance { get; }

        public bool HasAllFaceSprites
        {
            get
            {
                if (FaceSprites.Length < V3FaceCatalog.TileTypeCount) return false;
                for (int i = 0; i < V3FaceCatalog.TileTypeCount; i++)
                {
                    if (FaceSprites[i] == null) return false;
                }
                return true;
            }
        }
    }

    /// <summary>
    /// Loads V3 table felt, 37 face sprites, and replaceable theme/surface parameters
    /// from Unity Resources so both Editor and Windows Player load identically.
    /// </summary>
    public static class V3TableThemeLoader
    {
        public const string DefaultThemeResource = "TableV3/v3-table-theme";
        public const string DefaultFeltResource = "Prototype/Table/mahjong-table-felt-inset";
        public const string DefaultTileFacesFolder = "TileFaces";

        public static V3TableThemeConfig LoadConfig(string? themeResource = null)
        {
            string path = string.IsNullOrWhiteSpace(themeResource) ? DefaultThemeResource : themeResource!;
            TextAsset? asset = Resources.Load<TextAsset>(path);
            if (asset != null && !string.IsNullOrWhiteSpace(asset.text))
            {
                try
                {
                    V3TableThemeConfig? parsed = JsonUtility.FromJson<V3TableThemeConfig>(asset.text);
                    if (parsed != null)
                    {
                        NormalizeConfig(parsed);
                        return parsed;
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("V3_THEME_CONFIG_PARSE_FAILED: " + ex.Message);
                }
            }

            var fallback = new V3TableThemeConfig();
            NormalizeConfig(fallback);
            return fallback;
        }

        public static V3TableResources Load(string? themeResource = null)
        {
            V3TableThemeConfig config = LoadConfig(themeResource);
            Sprite? felt = Resources.Load<Sprite>(config.feltResource);
            var sprites = new Sprite[V3FaceCatalog.TileTypeCount];
            for (int i = 0; i < V3FaceCatalog.TileTypeCount; i++)
            {
                string spritePath = config.tileFacesFolder + "/" + V3FaceCatalog.OrderedResourceNames[i];
                sprites[i] = Resources.Load<Sprite>(spritePath);
            }

            V3Appearance appearance = BuildAppearance(config);
            return new V3TableResources(config, felt, sprites, appearance);
        }

        public static V3Appearance BuildAppearance(V3TableThemeConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            var appearance = new V3Appearance
            {
                face = Mathf.Clamp(config.facePreset, 0, 2),
                edge = Mathf.Clamp(config.edgePreset, 0, 2),
                back = Mathf.Clamp(config.backPreset, 0, 2),
                meldDepth = Mathf.Clamp(config.meldDepth, 100, 230),
                riverDepth = Mathf.Clamp(config.riverDepth, 100, 220),
                facePalette = ParsePalette(config.faceColorsHex, new[] { "FFFDF6", "D4EEE9", "213242" }),
                edgePalette = ParsePalette(config.edgeColorsHex, new[] { "BAAA91", "5CA88E", "DCA34F" }),
                backPalette = ParsePalette(config.backColorsHex, new[] { "E49A32", "126455", "283E81" })
            };
            return appearance;
        }

        private static void NormalizeConfig(V3TableThemeConfig config)
        {
            if (string.IsNullOrWhiteSpace(config.feltResource)) config.feltResource = DefaultFeltResource;
            if (string.IsNullOrWhiteSpace(config.tileFacesFolder)) config.tileFacesFolder = DefaultTileFacesFolder;
            config.facePreset = Mathf.Clamp(config.facePreset, 0, 2);
            config.edgePreset = Mathf.Clamp(config.edgePreset, 0, 2);
            config.backPreset = Mathf.Clamp(config.backPreset, 0, 2);
            config.meldDepth = Mathf.Clamp(config.meldDepth, 100, 230);
            config.riverDepth = Mathf.Clamp(config.riverDepth, 100, 220);
        }

        private static Color[] ParsePalette(string[]? hexes, string[] defaults)
        {
            string[] source = hexes != null && hexes.Length > 0 ? hexes : defaults;
            var colors = new Color[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                string raw = source[i] ?? string.Empty;
                if (!raw.StartsWith("#", StringComparison.Ordinal)) raw = "#" + raw;
                if (!ColorUtility.TryParseHtmlString(raw, out colors[i]))
                {
                    string fallback = "#" + defaults[Mathf.Clamp(i, 0, defaults.Length - 1)];
                    ColorUtility.TryParseHtmlString(fallback, out colors[i]);
                }
            }
            return colors;
        }
    }
}
