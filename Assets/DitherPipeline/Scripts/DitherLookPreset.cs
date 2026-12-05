using UnityEngine;

namespace DitherPipeline
{
    /// <summary>
    /// The standard dither look: what every scene starts with in Play mode and what the 0 key resets to.
    /// Edit Resources/DitherLookPreset (the "Standard" preset). Cameras can opt out (LowResCamera.usePreset)
    /// or point at a different preset asset.
    /// </summary>
    [CreateAssetMenu(menuName = "Dither Pipeline/Look Preset", fileName = "DitherLookPreset")]
    public class DitherLookPreset : ScriptableObject
    {
        [Header("Dither look")]
        [Tooltip("Start with the dither look on. B toggles it in Play mode (off = smooth shading, full resolution, no mist).")]
        public bool ditherEnabled = true;

        [Header("Resolution")]
        [Tooltip("Internal render height in pixels.")]
        [Range(90, 1080)] public int internalHeight = 1080;
        [Tooltip("Size of one dither grain in internal pixels.")]
        [Range(1, 4)] public int grainSize = 1;

        [Header("Palette and pattern (by name; empty = keep the camera's own)")]
        public string palette = "Vermis (default)";
        public string pattern = "Halftone dots (fine)";

        [Header("Animation")]
        [Tooltip("Choppy (stepped, stop-motion) animation on every SteppedAnimator. T toggles it in Play mode.")]
        public bool choppyAnimation = true;
        [Tooltip("Frame rate of the choppy animation.")]
        [Range(4f, 30f)] public float animationFps = 12f;

        static DitherLookPreset _standard;
        static bool _loaded;

        /// <summary>Resources/DitherLookPreset, or null if there is none.</summary>
        public static DitherLookPreset Standard
        {
            get
            {
                if (!_loaded || _standard == null) { _standard = Resources.Load<DitherLookPreset>("DitherLookPreset"); _loaded = true; }
                return _standard;
            }
        }

        /// <summary>Applies the animation part to every SteppedAnimator in the scene.</summary>
        public void ApplyAnimation()
        {
            foreach (var s in FindObjectsByType<SteppedAnimator>(FindObjectsSortMode.None))
            {
                s.stepped = choppyAnimation;
                s.framesPerSecond = animationFps;
            }
        }
    }
}
