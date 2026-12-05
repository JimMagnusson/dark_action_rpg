using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace DitherPipeline
{
    /// <summary>
    /// Swaps the ramp atlas for every DitherPipeline/RampLit material at runtime (via a global shader texture)
    /// and sets the camera background to match.  Keys: P next palette, Shift+P or O previous.
    /// Added automatically by LowResCamera in Play mode if it isn't on the camera already.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class PaletteSwitcher : MonoBehaviour
    {
        [Tooltip("Leave empty to load Resources/DitherPaletteSet.")]
        public DitherPaletteSet paletteSet;
        public int startIndex = 0;
        [Tooltip("Also change the camera background colour to the palette's own.")]
        public bool applyBackground = true;

        [Tooltip("Dither pattern to start with, by name. Falls back to the first pattern if not found.")]
        public string startPattern = DefaultPattern;
        public const string DefaultPattern = "Halftone dots (fine)";

        static readonly int PaletteTexId = Shader.PropertyToID("_DitherPaletteTex");
        static readonly int PaletteSizeId = Shader.PropertyToID("_DitherPaletteSize");
        static readonly int PatternTexId = Shader.PropertyToID("_DitherPatternTex");
        static readonly int PatternSizeId = Shader.PropertyToID("_DitherPatternSize");

        Camera _cam;
        Color _originalBackground;
        int _index;
        int _pattern;

        public string CurrentName =>
            paletteSet != null && paletteSet.palettes.Count > 0 ? paletteSet.palettes[_index].name : "material default";

        void OnEnable()
        {
            _cam = GetComponent<Camera>();
            _originalBackground = _cam.backgroundColor;
            if (paletteSet == null) paletteSet = Resources.Load<DitherPaletteSet>("DitherPaletteSet");
            _index = startIndex;
            _pattern = paletteSet != null ? Mathf.Max(0, paletteSet.patterns.FindIndex(p => p.name == startPattern)) : 0;
            var lowRes = GetComponent<LowResCamera>();
            var preset = lowRes != null ? lowRes.ActivePreset : null;
            if (preset != null) SelectByName(preset);
            Apply();
            ApplyPattern();
        }

        /// <summary>Switches to the preset's palette and pattern (by name; empty or unknown names leave them as they are).</summary>
        public void ApplyPreset(DitherLookPreset preset)
        {
            if (preset == null) return;
            SelectByName(preset);
            Apply();
            ApplyPattern();
        }

        void SelectByName(DitherLookPreset preset)
        {
            if (paletteSet == null) return;
            int pi = string.IsNullOrEmpty(preset.palette) ? -1 : paletteSet.palettes.FindIndex(e => e.name == preset.palette);
            if (pi >= 0) _index = pi;
            int ti = string.IsNullOrEmpty(preset.pattern) ? -1 : paletteSet.patterns.FindIndex(e => e.name == preset.pattern);
            if (ti >= 0) _pattern = ti;
        }

        void OnDisable()
        {
            // Back to each material's own ramp and noise (globals outlive Play mode in the editor).
            Shader.SetGlobalVector(PaletteSizeId, Vector4.zero);
            Shader.SetGlobalVector(PatternSizeId, Vector4.zero);
            if (_cam != null) _cam.backgroundColor = _originalBackground;
        }

        void Update()
        {
#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb == null) return;
            bool shift = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
            if (kb.pKey.wasPressedThisFrame) Step(shift ? -1 : +1);
            if (kb.oKey.wasPressedThisFrame) Step(-1);
            if (kb.nKey.wasPressedThisFrame) StepPattern(shift ? -1 : +1);
#else
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (Input.GetKeyDown(KeyCode.P)) Step(shift ? -1 : +1);
            if (Input.GetKeyDown(KeyCode.O)) Step(-1);
            if (Input.GetKeyDown(KeyCode.N)) StepPattern(shift ? -1 : +1);
#endif
        }

        public void StepPattern(int direction)
        {
            if (paletteSet == null || paletteSet.patterns.Count == 0) return;
            int count = paletteSet.patterns.Count;
            _pattern = ((_pattern + direction) % count + count) % count;
            ApplyPattern();
        }

        void ApplyPattern()
        {
            var lowRes = GetComponent<LowResCamera>();
            if (paletteSet == null || paletteSet.patterns.Count == 0)
            {
                Shader.SetGlobalVector(PatternSizeId, Vector4.zero);
                if (lowRes != null) lowRes.SetInfo("Pattern", "material default");
                return;
            }
            _pattern = Mathf.Clamp(_pattern, 0, paletteSet.patterns.Count - 1);
            var entry = paletteSet.patterns[_pattern];
            if (entry.texture == null) { Shader.SetGlobalVector(PatternSizeId, Vector4.zero); return; }

            Shader.SetGlobalTexture(PatternTexId, entry.texture);
            Shader.SetGlobalVector(PatternSizeId, new Vector4(entry.texture.width, entry.texture.height, 0f, 0f));
            if (lowRes != null) lowRes.SetInfo("Pattern", entry.name);
        }

        public void Step(int direction)
        {
            if (paletteSet == null || paletteSet.palettes.Count == 0) return;
            int count = paletteSet.palettes.Count;
            _index = ((_index + direction) % count + count) % count;
            Apply();
        }

        void Apply()
        {
            var lowRes = GetComponent<LowResCamera>();
            if (paletteSet == null || paletteSet.palettes.Count == 0)
            {
                Shader.SetGlobalVector(PaletteSizeId, Vector4.zero);
                if (lowRes != null) lowRes.SetInfo("Palette", "none found (run Tools > Dither Pipeline > Regenerate Textures)");
                return;
            }

            _index = Mathf.Clamp(_index, 0, paletteSet.palettes.Count - 1);
            var entry = paletteSet.palettes[_index];
            if (entry.ramp == null) { Shader.SetGlobalVector(PaletteSizeId, Vector4.zero); return; }

            Shader.SetGlobalTexture(PaletteTexId, entry.ramp);
            Shader.SetGlobalVector(PaletteSizeId, new Vector4(entry.ramp.width, entry.ramp.height, 0f, 0f));
            if (applyBackground) _cam.backgroundColor = entry.background;
            if (lowRes != null) lowRes.SetInfo("Palette", $"{entry.name}  ({_index + 1}/{paletteSet.palettes.Count})");
        }
    }
}
