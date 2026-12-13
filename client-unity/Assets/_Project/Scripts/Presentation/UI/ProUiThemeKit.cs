using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Velo.Presentation.UI
{
    public enum ProSurfaceStyle : byte
    {
        Flat = 0,
        Card = 1,
        HudGlass = 2,
        Pill = 3,
        Button = 4,
        Input = 5
    }

    /// <summary>
    /// Procedural AAA Modern Sports UI Kit (Zero external textures, 100% self-contained):
    /// Generates crisp anti-aliased 9-slice SDF rounded-rectangle Sprites with glassmorphism hairline
    /// borders, subtle top specular highlights, modern OS typography (Avenir Next / SF Pro / Segoe UI),
    /// and smooth tactile button hover/press states. Disposed cleanly with the UI controller.
    /// </summary>
    public sealed class ProUiThemeKit : IDisposable
    {
        // Modern Aero Dark Palette ("VELO Pro Studio")
        public static readonly Color BgCanvasDark    = new Color(0.035f, 0.050f, 0.090f, 0.96f);
        public static readonly Color BgTopBar        = new Color(0.045f, 0.065f, 0.115f, 0.99f);
        public static readonly Color BgSidebar       = new Color(0.055f, 0.078f, 0.135f, 0.98f);
        public static readonly Color BgCard          = new Color(0.095f, 0.130f, 0.205f, 0.95f);
        public static readonly Color BgCardElevated  = new Color(0.135f, 0.185f, 0.285f, 0.98f);
        public static readonly Color BgCardSelected  = new Color(0.165f, 0.235f, 0.360f, 1.00f);
        public static readonly Color BgInputField    = new Color(0.050f, 0.075f, 0.125f, 1.00f);
        public static readonly Color BgHudGlass      = new Color(0.040f, 0.060f, 0.105f, 0.80f);
        public static readonly Color BgHudSubBox     = new Color(0.110f, 0.155f, 0.245f, 0.86f);

        public static readonly Color CorsaOrange     = new Color(1.00f, 0.39f, 0.09f, 1.0f);
        public static readonly Color ElectricCyan    = new Color(0.12f, 0.68f, 0.98f, 1.0f);
        public static readonly Color EmeraldGreen    = new Color(0.14f, 0.82f, 0.46f, 1.0f);
        public static readonly Color SolarGold       = new Color(0.98f, 0.78f, 0.14f, 1.0f);
        public static readonly Color CrimsonRed      = new Color(0.92f, 0.23f, 0.27f, 1.0f);
        public static readonly Color TextPrimary     = new Color(0.97f, 0.98f, 1.00f, 1.0f);
        public static readonly Color TextMuted       = new Color(0.64f, 0.72f, 0.83f, 1.0f);
        public static readonly Color HairlineDivider = new Color(1.00f, 1.00f, 1.00f, 0.10f);

        public Font Font { get; }
        public Sprite CardSprite { get; }
        public Sprite HudGlassSprite { get; }
        public Sprite PillSprite { get; }
        public Sprite ButtonSprite { get; }
        public Sprite InputSprite { get; }

        private readonly List<UnityEngine.Object> _ownedAssets = new List<UnityEngine.Object>(16);
        private bool _disposed;

        public ProUiThemeKit()
        {
            Font = ResolveModernFont();
            CardSprite     = CreateRounded9SliceSprite(64, radiusPx: 14f, borderPx: 1.4f, topSheen: 0.10f, borderAlpha: 0.22f);
            HudGlassSprite = CreateRounded9SliceSprite(64, radiusPx: 15f, borderPx: 1.5f, topSheen: 0.12f, borderAlpha: 0.26f);
            PillSprite     = CreateRounded9SliceSprite(64, radiusPx: 26f, borderPx: 1.4f, topSheen: 0.12f, borderAlpha: 0.24f);
            ButtonSprite   = CreateRounded9SliceSprite(64, radiusPx: 10f, borderPx: 1.2f, topSheen: 0.16f, borderAlpha: 0.22f);
            InputSprite    = CreateRounded9SliceSprite(64, radiusPx: 8f,  borderPx: 1.3f, topSheen: 0.02f, borderAlpha: 0.28f);
        }

        public Sprite GetSprite(ProSurfaceStyle style)
        {
            switch (style)
            {
                case ProSurfaceStyle.Card:     return CardSprite;
                case ProSurfaceStyle.HudGlass: return HudGlassSprite;
                case ProSurfaceStyle.Pill:     return PillSprite;
                case ProSurfaceStyle.Button:   return ButtonSprite;
                case ProSurfaceStyle.Input:    return InputSprite;
                default:                       return null;
            }
        }

        public void ApplySurface(Image img, Color color, ProSurfaceStyle style)
        {
            if (img == null) return;
            Sprite sp = GetSprite(style);
            img.sprite = sp;
            img.type = sp != null ? Image.Type.Sliced : Image.Type.Simple;
            img.pixelsPerUnitMultiplier = 1.0f;
            img.color = color;
        }

        public static void ApplyProButtonColors(Button btn, Color baseColor)
        {
            if (btn == null) return;
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.12f, 1.12f, 1.12f, 1.0f);
            cb.pressedColor = new Color(0.82f, 0.84f, 0.88f, 1.0f);
            cb.selectedColor = Color.white;
            cb.disabledColor = new Color(0.55f, 0.55f, 0.58f, 0.7f);
            cb.colorMultiplier = 1.0f;
            cb.fadeDuration = 0.08f;
            btn.colors = cb;
            if (btn.targetGraphic is Image img)
            {
                img.color = baseColor;
            }
        }

        public static void AddDropShadow(GameObject obj, float alpha = 0.42f, float offsetY = -3.0f)
        {
            if (obj == null) return;
            Shadow sh = obj.GetComponent<Shadow>() ?? obj.AddComponent<Shadow>();
            sh.effectColor = new Color(0.0f, 0.0f, 0.0f, alpha);
            sh.effectDistance = new Vector2(0.0f, offsetY);
        }

        public static void AddTextLegibilityShadow(Text txt)
        {
            if (txt == null) return;
            Shadow sh = txt.GetComponent<Shadow>() ?? txt.gameObject.AddComponent<Shadow>();
            sh.effectColor = new Color(0.0f, 0.0f, 0.0f, 0.58f);
            sh.effectDistance = new Vector2(0.0f, -1.5f);
        }

        public static Font ResolveModernFont()
        {
            if (!Application.isBatchMode)
            {
                string[] preferred =
                {
                    "Avenir Next",
                    "SF Pro Display",
                    "Helvetica Neue",
                    "Segoe UI",
                    "Inter",
                    "Helvetica",
                    "Arial"
                };

                try
                {
                    string[] installed = Font.GetOSInstalledFontNames();
                    if (installed != null && installed.Length > 0)
                    {
                        for (int p = 0; p < preferred.Length; p++)
                        {
                            for (int i = 0; i < installed.Length; i++)
                            {
                                if (string.Equals(installed[i], preferred[p], StringComparison.OrdinalIgnoreCase))
                                {
                                    Font f = Font.CreateDynamicFontFromOSFont(installed[i], 18);
                                    if (f != null) return f;
                                }
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    // Fallback cleanly to Unity built-in font
                }
            }

            Font builtin = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            return builtin != null ? builtin : Font.CreateDynamicFontFromOSFont("Arial", 18);
        }

        /// <summary>
        /// Generates an anti-aliased SDF rounded-rectangle 9-slice sprite with subtle top specular sheen
        /// and crisp glass hairline rim. Color is tinted via Image.color so one sprite works for any palette!
        /// </summary>
        private Sprite CreateRounded9SliceSprite(int size, float radiusPx, float borderPx, float topSheen, float borderAlpha)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false)
            {
                name = $"ProUI_Rounded_{radiusPx:F0}",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            Color32[] pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            float r = Mathf.Clamp(radiusPx, 2.0f, half - 2.0f);
            float innerHalf = half - r;

            for (int y = 0; y < size; y++)
            {
                float vNorm = y / (float)(size - 1); // 0 = bottom, 1 = top
                float py = y - half;
                int row = y * size;

                for (int x = 0; x < size; x++)
                {
                    float px = x - half;
                    float qx = Mathf.Abs(px) - innerHalf;
                    float qy = Mathf.Abs(py) - innerHalf;
                    float outDist = Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) + Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f));
                    float inDist = Mathf.Min(Mathf.Max(qx, qy), 0f);
                    float sdf = outDist + inDist - r; // <= 0 inside rounded rect

                    // 1 px smooth anti-aliasing on outer edge
                    float alpha = Mathf.Clamp01(0.5f - sdf);
                    if (alpha <= 0.002f)
                    {
                        pixels[row + x] = new Color32(255, 255, 255, 0);
                        continue;
                    }

                    // Subtle vertical gradient (slightly brighter toward top for elevated glass feel)
                    float shade = Mathf.Lerp(0.88f, 1.0f, vNorm);
                    // Crisp top highlight sheen
                    if (vNorm > 0.72f)
                    {
                        float sheenT = (vNorm - 0.72f) / 0.28f;
                        shade = Mathf.Min(1.0f, shade + sheenT * sheenT * topSheen);
                    }

                    // Glass hairline rim along inner perimeter (brighter at top edge)
                    float rimMask = Mathf.Clamp01(1.0f - Mathf.Abs(sdf + borderPx * 0.5f) / Mathf.Max(0.6f, borderPx));
                    float rimBoost = rimMask * borderAlpha * Mathf.Lerp(0.45f, 1.35f, vNorm);
                    float finalLum = Mathf.Clamp01(shade + rimBoost);

                    byte c = (byte)Mathf.RoundToInt(finalLum * 255f);
                    byte a = (byte)Mathf.RoundToInt(alpha * 255f);
                    pixels[row + x] = new Color32(c, c, c, a);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);

            float borderSlice = Mathf.Clamp(Mathf.Ceil(r + 2f), 4f, size * 0.45f);
            Vector4 border = new Vector4(borderSlice, borderSlice, borderSlice, borderSlice);
            Sprite sp = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0u, SpriteMeshType.FullRect, border);
            sp.name = tex.name;

            _ownedAssets.Add(sp);
            _ownedAssets.Add(tex);
            return sp;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            for (int i = 0; i < _ownedAssets.Count; i++)
            {
                if (_ownedAssets[i] != null)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(_ownedAssets[i]);
                    else UnityEngine.Object.DestroyImmediate(_ownedAssets[i]);
                }
            }
            _ownedAssets.Clear();
        }
    }
}
