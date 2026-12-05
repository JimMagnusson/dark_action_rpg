using UnityEngine;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace DitherPipeline
{
    /// <summary>
    /// Renders this camera into a small point-filtered render texture (e.g. 360 px tall)
    /// and shows it full-screen, so every pixel and dither grain is a fixed chunky pixel.
    /// Active in Play mode only; the Scene view stays full resolution.
    ///
    /// Runtime keys:  ] or =  next resolution preset   [ or -  previous preset
    ///                G  cycle dither grain size (1-4 px)   P / Shift+P  palette (PaletteSwitcher)
    ///                B  dither look on / off (off = smooth shading at full resolution, no mist)
    ///                T  choppy / smooth animation   0  back to the standard preset (DitherLookPreset)   H  toggle the label
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class LowResCamera : MonoBehaviour
    {
        [Tooltip("Start from the standard look (Resources/DitherLookPreset, or the preset below): resolution, grain, palette, pattern and choppy animation. 0 resets to it in Play mode.")]
        public bool usePreset = true;
        [Tooltip("Empty = the standard preset (Resources/DitherLookPreset).")]
        public DitherLookPreset preset;

        [Tooltip("Internal render height in pixels. The look is tuned around 320-480. Can be changed while playing.")]
        [Range(90, 1080)] public int internalHeight = 1080;

        [Tooltip("Heights the keyboard shortcuts step through.")]
        public int[] presets = { 120, 180, 240, 270, 320, 360, 400, 480, 540, 720, 1080 };

        [Tooltip("Size of one dither grain in internal pixels, for every RampLit material. " +
                 "Higher resolution + grain 2-3 gives crisp edges with coarse print grain.")]
        [Range(1, 4)] public int grainSize = 1;

        [Tooltip("Add a PaletteSwitcher in Play mode if the camera doesn't have one.")]
        public bool addPaletteSwitcher = true;

        static readonly int GrainScaleId = Shader.PropertyToID("_DitherGrainScale");
        readonly System.Collections.Generic.Dictionary<string, string> _info = new System.Collections.Generic.Dictionary<string, string>();
        int _startGrain;
        int _lastGrain = -1;

        [Tooltip("Show the current resolution in the corner of the screen.")]
        public bool showLabel = true;

        [Tooltip("Seconds the label stays visible after a change (0 = always visible).")]
        public float labelSeconds = 2.5f;

        Camera _cam;
        RenderTexture _rt;
        GameObject _presenter;
        RawImage _image;
        Text _label;
        int _startHeight;
        float _labelTimer;
        int _lastScreenW, _lastScreenH, _lastHeight;
        bool _lastOff;

        void OnEnable()
        {
            _cam = GetComponent<Camera>();
            var p = ActivePreset;
            if (p != null) { internalHeight = p.internalHeight; grainSize = p.grainSize; }
            DitherLook.Off = p != null && !p.ditherEnabled;
            _startHeight = internalHeight;
            _startGrain = grainSize;
            CreatePresenter();
            Rebuild();
            ApplyGrain();
            if (addPaletteSwitcher && GetComponent<PaletteSwitcher>() == null)
                gameObject.AddComponent<PaletteSwitcher>();
            ShowLabel();
        }

        /// <summary>The preset this camera starts from (null when usePreset is off or there is none).</summary>
        public DitherLookPreset ActivePreset => usePreset ? (preset != null ? preset : DitherLookPreset.Standard) : null;

        /// <summary>Back to the preset (or the starting resolution and grain without one): resolution, grain, palette, pattern, animation.</summary>
        public void ResetToPreset()
        {
            var p = ActivePreset;
            internalHeight = p != null ? p.internalHeight : _startHeight;
            grainSize = p != null ? p.grainSize : _startGrain;
            DitherLook.Off = p != null && !p.ditherEnabled;
            if (p != null)
            {
                if (TryGetComponent<PaletteSwitcher>(out var ps)) ps.ApplyPreset(p);
                p.ApplyAnimation();
            }
            ShowLabel();
        }

        /// <summary>Switches the whole dither look off or back on (B).</summary>
        public void ToggleDither()
        {
            DitherLook.Off = !DitherLook.Off;
            ShowLabel();
        }

        /// <summary>Extra line items for the on-screen label (e.g. the palette name).</summary>
        public void SetInfo(string key, string value)
        {
            _info[key] = value;
            ShowLabel();
        }

        void ApplyGrain()
        {
            grainSize = Mathf.Clamp(grainSize, 1, 4);
            _lastGrain = grainSize;
            Shader.SetGlobalFloat(GrainScaleId, grainSize);
        }

        void OnDisable()
        {
            DitherLook.Off = false;
            Shader.SetGlobalFloat(GrainScaleId, 1f);
            if (_cam != null) _cam.targetTexture = null;
            if (_rt != null) { _rt.Release(); Destroy(_rt); _rt = null; }
            if (_presenter != null) Destroy(_presenter);
        }

        void Update()
        {
#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.rightBracketKey.wasPressedThisFrame || kb.equalsKey.wasPressedThisFrame || kb.numpadPlusKey.wasPressedThisFrame) StepPreset(+1);
                if (kb.leftBracketKey.wasPressedThisFrame || kb.minusKey.wasPressedThisFrame || kb.numpadMinusKey.wasPressedThisFrame) StepPreset(-1);
                if (kb.gKey.wasPressedThisFrame) grainSize = grainSize % 4 + 1;
                if (kb.digit0Key.wasPressedThisFrame) ResetToPreset();
                if (kb.hKey.wasPressedThisFrame) { showLabel = !showLabel; ShowLabel(); }
                if (kb.bKey.wasPressedThisFrame) ToggleDither();
            }
#else
            if (Input.GetKeyDown(KeyCode.RightBracket) || Input.GetKeyDown(KeyCode.Equals)) StepPreset(+1);
            if (Input.GetKeyDown(KeyCode.LeftBracket) || Input.GetKeyDown(KeyCode.Minus)) StepPreset(-1);
            if (Input.GetKeyDown(KeyCode.G)) grainSize = grainSize % 4 + 1;
            if (Input.GetKeyDown(KeyCode.Alpha0)) ResetToPreset();
            if (Input.GetKeyDown(KeyCode.H)) { showLabel = !showLabel; ShowLabel(); }
            if (Input.GetKeyDown(KeyCode.B)) ToggleDither();
#endif
            if (grainSize != _lastGrain) { ApplyGrain(); ShowLabel(); }
            if (_labelTimer > 0f) _labelTimer -= Time.unscaledDeltaTime;
            if (_label != null)
                _label.enabled = showLabel && (labelSeconds <= 0f || _labelTimer > 0f);
        }

        void LateUpdate()
        {
            if (Screen.width != _lastScreenW || Screen.height != _lastScreenH || internalHeight != _lastHeight || DitherLook.Off != _lastOff)
            {
                Rebuild();
                ShowLabel();
            }
        }

        /// <summary>Move to the next (+1) or previous (-1) preset, starting from the preset nearest the current height.</summary>
        public void StepPreset(int direction)
        {
            if (presets == null || presets.Length == 0) return;
            int nearest = 0;
            for (int i = 1; i < presets.Length; i++)
                if (Mathf.Abs(presets[i] - internalHeight) < Mathf.Abs(presets[nearest] - internalHeight)) nearest = i;

            int target = nearest;
            if (direction > 0 && presets[nearest] <= internalHeight) target = nearest + 1;
            else if (direction < 0 && presets[nearest] >= internalHeight) target = nearest - 1;
            internalHeight = presets[Mathf.Clamp(target, 0, presets.Length - 1)];
            ShowLabel();
        }

        void ShowLabel()
        {
            _labelTimer = labelSeconds;
            if (_label == null || _rt == null) return;
            var sb = new System.Text.StringBuilder();
            sb.Append(DitherLook.Off ? $"DITHER OFF (B)    Res: {_rt.width} x {_rt.height}" : $"Internal res: {_rt.width} x {_rt.height}    Grain: {grainSize} px");
            foreach (var kv in _info) sb.Append($"    {kv.Key}: {kv.Value}");
            sb.Append("\n[ / ] resolution    G grain    P / Shift+P palette    N / Shift+N pattern    B dither on/off    T choppy anim    0 standard preset    H hide");
            _label.text = sb.ToString();
        }

        void Rebuild()
        {
            _lastScreenW = Screen.width;
            _lastScreenH = Screen.height;
            _lastHeight = internalHeight;
            _lastOff = DitherLook.Off;

            // Dither look off: render at full screen resolution.
            int h = DitherLook.Off ? Mathf.Max(16, Screen.height) : Mathf.Max(16, internalHeight);
            int w = Mathf.Max(16, Mathf.RoundToInt(h * (float)Screen.width / Mathf.Max(1, Screen.height)));

            _cam.targetTexture = null;
            if (_rt != null) { _rt.Release(); Destroy(_rt); }

            _rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32)
            {
                name = "LowResTarget",
                filterMode = FilterMode.Point,
                antiAliasing = 1,
                useMipMap = false,
            };
            _rt.Create();
            _cam.targetTexture = _rt;
            if (_image != null) _image.texture = _rt;
        }

        void CreatePresenter()
        {
            // A camera that draws nothing but clears the screen, plus an overlay canvas with the low-res image.
            _presenter = new GameObject("LowResPresenter") { hideFlags = HideFlags.DontSave };

            var presenterCam = _presenter.AddComponent<Camera>();
            presenterCam.clearFlags = CameraClearFlags.SolidColor;
            presenterCam.backgroundColor = Color.black;
            presenterCam.cullingMask = 0;
            presenterCam.depth = _cam.depth + 1;

            var canvasGo = new GameObject("LowResCanvas");
            canvasGo.transform.SetParent(_presenter.transform, false);
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = -1000; // stay behind any game UI

            var imageGo = new GameObject("LowResImage");
            imageGo.transform.SetParent(canvasGo.transform, false);
            _image = imageGo.AddComponent<RawImage>();
            _image.raycastTarget = false;
            Stretch(_image.rectTransform);

            // Resolution label, drawn at full screen resolution on top of the image.
            var labelGo = new GameObject("LowResLabel");
            labelGo.transform.SetParent(canvasGo.transform, false);
            _label = labelGo.AddComponent<Text>();
            _label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _label.fontSize = 18;
            _label.color = new Color(0.93f, 0.8f, 0.77f, 1f);
            _label.alignment = TextAnchor.UpperLeft;
            _label.raycastTarget = false;
            var shadow = labelGo.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.8f);
            shadow.effectDistance = new Vector2(1f, -1f);
            var lr = _label.rectTransform;
            lr.anchorMin = new Vector2(0f, 1f);
            lr.anchorMax = new Vector2(1f, 1f);
            lr.pivot = new Vector2(0f, 1f);
            lr.anchoredPosition = new Vector2(12f, -10f);
            lr.sizeDelta = new Vector2(-24f, 52f);
        }

        static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }
    }
}
