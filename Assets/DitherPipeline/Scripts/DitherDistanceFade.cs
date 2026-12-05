using UnityEngine;

namespace DitherPipeline
{
    /// <summary>A linked component that decides itself whether the fade may run (not just whether it is enabled).</summary>
    public interface IDitherFadeGate { bool AllowDitherFade { get; } }

    /// <summary>
    /// Less dither on far surfaces. Distant terrain covers only a few pixels per feature, so full-strength
    /// dither there turns into salt-and-pepper noise; fading it out with distance leaves flat palette bands.
    /// Applies to every RampLit and grass material (surface dither and dithered alpha). Works in edit mode too.
    ///
    /// Careful: with only a few palette bands, dark areas need the dither to stay visible: without it,
    /// anything below half a band rounds to the darkest colour. So it can be linked to another component
    /// (or to an IDitherFadeGate, such as the Abyss mist, which decides itself) and is only active while that one allows it.
    /// </summary>
    [ExecuteAlways]
    public class DitherDistanceFade : MonoBehaviour
    {
        [Tooltip("Distance (m) where the dither starts to fade.")]
        public float start = 40f;
        [Tooltip("Distance (m) where the dither has faded to its far strength.")]
        public float end = 300f;
        [Tooltip("Dither strength left beyond the end distance (0 = flat bands, 1 = no fade).")]
        [Range(0f, 1f)] public float farStrength = 0.1f;
        [Tooltip("Only fade while this component is enabled (empty = always). The volumetric fog links itself here.")]
        public Behaviour linkedTo;

        static readonly int FadeId = Shader.PropertyToID("_DitherDistanceFade");

        void OnEnable() => Apply(null);
        void OnValidate() => Apply(null);
        void LateUpdate() => Apply(null); // follows the linked component; cheap
        void OnDisable() => Shader.SetGlobalVector(FadeId, Vector4.zero);

        /// <summary>Pushes the settings (or "off") to the shaders now. linkedActive overrides the linked component's
        /// state (it may still read as enabled while it is being disabled).</summary>
        public void Apply(bool? linkedActive = null)
        {
            bool linked = linkedActive ?? (linkedTo == null || (linkedTo is IDitherFadeGate gate ? gate.AllowDitherFade : linkedTo.isActiveAndEnabled));
            bool active = isActiveAndEnabled && linked;
            Shader.SetGlobalVector(FadeId, active ? new Vector4(start, Mathf.Max(end, start + 0.01f), farStrength, 0f) : Vector4.zero);
        }
    }
}
