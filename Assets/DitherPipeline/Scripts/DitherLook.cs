using UnityEngine;

namespace DitherPipeline
{
    /// <summary>
    /// Global on/off switch for the whole dither look (B in Play mode, via LowResCamera). Off = every RampLit and
    /// grass material shades smoothly between its palette bands with no dither, the low-res camera renders at full
    /// screen resolution, and the Abyss mist is skipped. For comparing against the plain scene.
    /// </summary>
    public static class DitherLook
    {
        static readonly int OffId = Shader.PropertyToID("_DitherOff");
        static bool _off;

        /// <summary>True while the dither look is switched off.</summary>
        public static bool Off
        {
            get => _off;
            set
            {
                _off = value;
                Shader.SetGlobalFloat(OffId, value ? 1f : 0f);
            }
        }

        // Domain reloads are off in some setups: start every Play session with the look on.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetOnPlay() => Off = false;
    }
}
