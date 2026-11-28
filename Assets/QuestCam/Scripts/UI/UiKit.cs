using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace QuestCam.UI
{
    /// <summary>Small procedural UGUI toolkit (no prefabs, no scenes to hand-edit).</summary>
    public static class UiKit
    {
        public static readonly Color ColorBg = new(0.055f, 0.085f, 0.10f, 0.92f);
        public static readonly Color ColorPanel = new(0.105f, 0.16f, 0.18f, 1f);
        public static readonly Color ColorPanelAlt = new(0.18f, 0.19f, 0.22f, 1f);
        public static readonly Color ColorAccent = new(0.24f, 0.62f, 1f, 1f);
        public static readonly Color ColorAccentSoft = new(0.15f, 0.38f, 0.39f, 1f);
        public static readonly Color ColorDanger = new(0.93f, 0.24f, 0.28f, 1f);
        public static readonly Color ColorText = new(0.96f, 0.97f, 1f, 1f);
        public static readonly Color ColorTextDim = new(0.66f, 0.69f, 0.76f, 1f);
        public static readonly Color ColorOk = new(0.35f, 0.85f, 0.5f, 1f);

        private static Font _font;

        public static Font Font
        {
            get
            {
                if (_font != null) return _font;
                try
                {
                    _font = Font.CreateDynamicFontFromOSFont(
                        new[] { "Roboto", "Noto Sans", "Droid Sans", "Arial" }, 48);
                }
                catch (Exception) { _font = null; }

                if (_font == null)
                {
                    try { _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); }
                    catch (Exception) { _font = null; }
                }
                return _font;
            }
        }

        public static RectTransform CreateRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
            rt.localPosition = Vector3.zero;
            return rt;
        }

        private static readonly Dictionary<int, Sprite> RoundedSprites = new();

        /// <summary>Procedurally generated rounded-rect sprite, sliced so it keeps its corners.</summary>
        public static Sprite GetRoundedSprite(int radius)
        {
            radius = Mathf.Clamp(radius, 2, 64);
            if (RoundedSprites.TryGetValue(radius, out var cached)) return cached;

            int size = radius * 2 + 2;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                name = $"QuestCam_Round{radius}",
            };
            var pixels = new Color32[size * size];
            float r = radius;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f;
                    float py = y + 0.5f;
                    float cx = Mathf.Clamp(px, r, size - r);
                    float cy = Mathf.Clamp(py, r, size - r);
                    float d = Mathf.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
                    float a = Mathf.Clamp01(r - d + 0.5f);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false);

            var sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
                SpriteMeshType.FullRect, new Vector4(radius, radius, radius, radius));
            RoundedSprites[radius] = sprite;
            return sprite;
        }

        public static RectTransform CreateRoundedPanel(string name, Transform parent, Color color, int radius)
        {
            var rt = CreateRect(name, parent);
            var img = rt.gameObject.AddComponent<Image>();
            img.sprite = GetRoundedSprite(radius);
            img.type = Image.Type.Sliced;
            img.color = color;
            img.raycastTarget = false;
            return rt;
        }

        public static Button CreateRoundedButton(string name, Transform parent, string label, int fontSize,
            Action onClick, Color background, int radius)
        {
            var rt = CreateRoundedPanel(name, parent, background, radius);
            var img = rt.GetComponent<Image>();
            img.raycastTarget = true;

            var btn = rt.gameObject.AddComponent<Button>();
            btn.targetGraphic = img;
            var colors = btn.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.45f, 1.45f, 1.45f, 1f);
            colors.pressedColor = new Color(0.75f, 0.75f, 0.75f, 1f);
            colors.selectedColor = new Color(1.2f, 1.2f, 1.2f, 1f);
            colors.disabledColor = new Color(0.5f, 0.5f, 0.5f, 0.4f);
            colors.fadeDuration = 0.06f;
            btn.colors = colors;
            if (onClick != null) btn.onClick.AddListener(() => onClick());

            var text = CreateText("Label", rt, label, fontSize, TextAnchor.MiddleCenter, ColorText);
            Stretch(text.rectTransform, 10f, 4f, 10f, 4f);
            return btn;
        }

        public static Image CreatePanel(string name, Transform parent, Color color)
        {
            var rt = CreateRect(name, parent);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        public static Text CreateText(string name, Transform parent, string text, int size,
            TextAnchor anchor = TextAnchor.MiddleCenter, Color? color = null)
        {
            var rt = CreateRect(name, parent);
            var t = rt.gameObject.AddComponent<Text>();
            t.font = Font;
            t.text = text;
            t.fontSize = size;
            t.color = color ?? ColorText;
            t.alignment = anchor;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            t.supportRichText = true;
            return t;
        }

        public static Button CreateButton(string name, Transform parent, string label, int fontSize,
            Action onClick, Color? bg = null, Color? textColor = null)
        {
            var rt = CreateRect(name, parent);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = bg ?? ColorPanelAlt;
            img.raycastTarget = true;

            var btn = rt.gameObject.AddComponent<Button>();
            btn.targetGraphic = img;
            var colors = btn.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.35f, 1.35f, 1.35f, 1f);
            colors.pressedColor = new Color(0.7f, 0.7f, 0.7f, 1f);
            colors.selectedColor = new Color(1.2f, 1.2f, 1.2f, 1f);
            colors.disabledColor = new Color(0.5f, 0.5f, 0.5f, 0.5f);
            colors.fadeDuration = 0.06f;
            btn.colors = colors;
            if (onClick != null) btn.onClick.AddListener(() => onClick());

            var text = CreateText("Label", rt, label, fontSize, TextAnchor.MiddleCenter, textColor ?? ColorText);
            Stretch(text.rectTransform, 12f, 8f, 12f, 8f);
            return btn;
        }

        public static void Stretch(RectTransform rt, float left = 0f, float bottom = 0f, float right = 0f, float top = 0f)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        public static void SetAnchor(RectTransform rt, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax)
        {
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
        }

        public static void SetAnchoredRect(RectTransform rt, Vector2 anchor, Vector2 pivot, Vector2 position, Vector2 size)
        {
            rt.anchorMin = anchor;
            rt.anchorMax = anchor;
            rt.pivot = pivot;
            rt.anchoredPosition = position;
            rt.sizeDelta = size;
        }

        /// <summary>Row with a label on the left and a value/cycle button on the right.</summary>
        public static Button CreateValueRow(string name, Transform parent, string label, out Text valueText,
            Action onClick)
        {
            var row = CreatePanel(name, parent, new Color(1f, 1f, 1f, 0.04f));
            var lbl = CreateText("Label", row.transform, label, 26, TextAnchor.MiddleLeft, ColorTextDim);
            SetAnchoredRect(lbl.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(20f, 0f),
                new Vector2(420f, 40f));

            var btn = CreateButton("Value", row.transform, "", 26, onClick, ColorPanelAlt);
            var btnRt = (RectTransform)btn.transform;
            SetAnchoredRect(btnRt, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-16f, 0f),
                new Vector2(300f, 46f));
            valueText = btn.GetComponentInChildren<Text>();
            return btn;
        }
    }
}
