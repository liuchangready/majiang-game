using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Mahjong.Unity.UI
{
    public sealed class FontFallbackResolver
    {
        private readonly UiFontCatalog _catalog;
        private readonly HashSet<int> _missingGlyphsLogged = new HashSet<int>();
        private readonly object _gate = new object();

        private static FontFallbackResolver? _instance;
        private static bool _eventHooked;
        public static Func<string, int, Font?>? WindowsSystemFontProviderForTest;

        public static FontFallbackResolver Instance => _instance ??= InitializeDefault();

        public static FontFallbackResolver InitializeDefault(UiFontCatalog? catalog = null)
        {
            if (_instance != null)
            {
                HookEvent();
                return _instance;
            }

            if (catalog == null)
            {
                catalog = ScriptableObject.CreateInstance<UiFontCatalog>();
            }
            _instance = new FontFallbackResolver(catalog);
            HookEvent();
            return _instance;
        }

        // The bundled Chinese font is a subset. Keep Windows fonts on the player's
        // machine and let TextMesh Pro resolve additional glyphs when needed.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RegisterWindowsChineseFallback()
        {
            if (Application.platform != RuntimePlatform.WindowsPlayer || TMP_Settings.instance == null) return;
            string required = "蜗牛一路留痕臭鼬余味悠长每张多留局猫头鹰明察秋毫看破落汗偷天换日开局点千术对关选取消点击用·次◀▶";
            string[] paths = Font.GetPathsToOSFonts();
            foreach (string file in new[] { "msyh.ttc", "seguisym.ttf", "simhei.ttf", "simsun.ttc" })
            {
                string? path = Array.Find(paths, p => string.Equals(System.IO.Path.GetFileName(p), file, StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrEmpty(path)) continue;
                var asset = TMP_FontAsset.CreateFontAsset(path, 0, 36, 4,
                    UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA, 1024, 1024);
                if (asset == null) continue;
                asset.TryAddCharacters(required, out string missing);
                TMP_Settings.fallbackFontAssets ??= new List<TMP_FontAsset>();
                TMP_Settings.fallbackFontAssets.Add(asset);
                Instance._catalog.AddFallback(asset);
                if (string.IsNullOrEmpty(missing)) return;
                required = missing;
            }
            Debug.LogWarning("Windows fonts are missing UI characters: " + required);
        }

        public static void HookEvent()
        {
            if (_eventHooked) return;
            _eventHooked = true;
            TMPro_EventManager.TEXT_CHANGED_EVENT.Add(OnTextChanged);
        }

        /// <summary>Loads and primes Windows' built-in UI font for Lite-only labels absent from the bundled subset.</summary>
        public static Font? CreateWindowsSystemFont(string text, int size)
        {
            if (WindowsSystemFontProviderForTest != null) return WindowsSystemFontProviderForTest(text, size);
            if (Application.platform != RuntimePlatform.WindowsPlayer && Application.platform != RuntimePlatform.WindowsEditor)
                return null;
            if (string.IsNullOrEmpty(text) || size < 1) return null;

            Font osFont = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Noto Sans SC", "SimSun" }, size);
            if (osFont == null)
            {
                Debug.LogWarning("LOCAL_LITE_FONT_OS_SOURCE_MISSING");
                return null;
            }
            osFont.RequestCharactersInTexture(text, size, FontStyle.Normal);
            for (int i = 0; i < text.Length; i++)
            {
                if (!osFont.GetCharacterInfo(text[i], out _, size, FontStyle.Normal))
                {
                    Debug.LogWarning("LOCAL_LITE_FONT_OS_GLYPH_MISSING face=" + osFont.name + " codepoint=" + ((int)text[i]).ToString("X4"));
                    return null;
                }
            }
            return osFont;
        }

        private static void OnTextChanged(UnityEngine.Object obj)
        {
            if (obj is TMP_Text tmp)
            {
                var resolver = Instance;
                if (resolver._catalog.PrimaryFont == null && tmp.font != null)
                {
                    resolver._catalog.PrimaryFont = tmp.font;
                }
                else if (tmp.font != null && tmp.font != resolver._catalog.PrimaryFont)
                {
                    resolver._catalog.AddFallback(tmp.font);
                }

                if (tmp.font != null && tmp.font.fallbackFontAssetTable != null)
                {
                    foreach (var fb in tmp.font.fallbackFontAssetTable)
                    {
                        if (fb != null) resolver._catalog.AddFallback(fb);
                    }
                }

                string s = tmp.text;
                if (!string.IsNullOrEmpty(s))
                {
                    for (int i = 0; i < s.Length; i++)
                    {
                        int codepoint = char.ConvertToUtf32(s, i);
                        if (char.IsSurrogatePair(s, i))
                        {
                            i++;
                        }
                        resolver.ResolveCharacter(codepoint, out _);
                    }
                }
            }
        }

        public FontFallbackResolver(UiFontCatalog catalog)
        {
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        public bool HasGlyph(int unicodeCodepoint)
        {
            return ResolveCharacter(unicodeCodepoint, out _);
        }

        public bool ResolveCharacter(int unicodeCodepoint, out TMP_FontAsset? matchingFont)
        {
            matchingFont = null;

            if (_catalog.PrimaryFont != null && _catalog.PrimaryFont.HasCharacter(unicodeCodepoint))
            {
                matchingFont = _catalog.PrimaryFont;
                return true;
            }

            foreach (var fallback in _catalog.FallbackFonts)
            {
                if (fallback != null && fallback.HasCharacter(unicodeCodepoint))
                {
                    matchingFont = fallback;
                    return true;
                }
            }

            lock (_gate)
            {
                if (!_missingGlyphsLogged.Contains(unicodeCodepoint))
                {
                    _missingGlyphsLogged.Add(unicodeCodepoint);
                    Debug.LogWarning($"UI_FONT_GLYPH_MISSING:U+{unicodeCodepoint:X4}");
                }
            }

            return false;
        }

        public bool IsGlyphMissingLogged(int unicodeCodepoint)
        {
            lock (_gate)
            {
                return _missingGlyphsLogged.Contains(unicodeCodepoint);
            }
        }

        public int MissingGlyphsLoggedCount
        {
            get
            {
                lock (_gate)
                {
                    return _missingGlyphsLogged.Count;
                }
            }
        }
    }
}
