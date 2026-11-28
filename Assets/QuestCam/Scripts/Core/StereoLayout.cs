using UnityEngine;

namespace QuestCam
{
    /// <summary>How the two eye images are packed into one frame.</summary>
    public enum StereoLayout
    {
        Mono = 0,
        SideBySide = 1,
        TopBottom = 2,
    }

    public static class StereoLayoutUtil
    {
        public static bool IsStereo(this StereoLayout layout) => layout != StereoLayout.Mono;

        /// <summary>Size of the packed frame for a given per-eye size.</summary>
        public static Vector2Int FrameSize(this StereoLayout layout, Vector2Int eye)
        {
            switch (layout)
            {
                case StereoLayout.SideBySide: return new Vector2Int(eye.x * 2, eye.y);
                case StereoLayout.TopBottom: return new Vector2Int(eye.x, eye.y * 2);
                default: return eye;
            }
        }

        /// <summary>Aspect ratio of the packed frame.</summary>
        public static float Aspect(this StereoLayout layout, Vector2Int eye)
        {
            var size = layout.FrameSize(eye);
            return size.y <= 0 ? 1f : (float)size.x / size.y;
        }

        public static string ShortLabel(this StereoLayout layout)
        {
            switch (layout)
            {
                case StereoLayout.SideBySide: return "SBS";
                case StereoLayout.TopBottom: return "OU";
                default: return "2D";
            }
        }

        public static string DisplayName(this StereoLayout layout)
        {
            switch (layout)
            {
                case StereoLayout.SideBySide: return "Стерео SBS (гориз.)";
                case StereoLayout.TopBottom: return "Стерео OU (верт.)";
                default: return "Обычный 2D";
            }
        }

        public static StereoLayout Next(this StereoLayout layout)
        {
            switch (layout)
            {
                case StereoLayout.Mono: return StereoLayout.SideBySide;
                case StereoLayout.SideBySide: return StereoLayout.TopBottom;
                default: return StereoLayout.Mono;
            }
        }
    }
}
