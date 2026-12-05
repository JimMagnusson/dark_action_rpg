using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace DitherPipeline.World
{
    /// <summary>
    /// 3D dithered mist for the Abyss: the tier haze sheets' look (a dithered alpha cutout of the mist pattern,
    /// shaded like the Abyss_Mist_Dither material) as a volume instead of a flat plane. A full-screen pass
    /// marches each pixel's view ray through the mist pattern made 3D (inside
    /// drifting banks that fill the whole pit); where it first beats the pixel's dither threshold, the mist is drawn
    /// as a palette colour, otherwise the scene is left untouched. Clear around the camera.
    /// Put it on the camera. Works in edit mode (and the batch previews) as well as in play mode.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(Camera))]
    public class AbyssVolumetricFog : MonoBehaviour, IDitherFadeGate
    {
        public Shader shader;
        [Tooltip("Optional; found in the scene when empty.")]
        public AbyssStreamer streamer;
        [Tooltip("The mist values to use. Empty = AbyssSettings.mistSettings (the one to tune: World/Abyss/AbyssMistSettings).")]
        public AbyssMistSettings mistOverride;

        public bool showInSceneView = true;

        public bool AllowDitherFade => isActiveAndEnabled && Mist.distanceDitherFade;

        AbyssMistSettings _defaults;
        /// <summary>The mist values in use: the override, else the world settings' mist asset, else built-in defaults.</summary>
        public AbyssMistSettings Mist
        {
            get
            {
                if (mistOverride != null) return mistOverride;
                if (streamer == null) streamer = FindFirstObjectByType<AbyssStreamer>();
                if (streamer != null && streamer.settings != null && streamer.settings.mistSettings != null) return streamer.settings.mistSettings;
                if (_defaults == null) _defaults = ScriptableObject.CreateInstance<AbyssMistSettings>();
                _defaults.hideFlags = HideFlags.HideAndDontSave;
                return _defaults;
            }
        }

        Material _mat;
        FogPass _pass;
        Texture3D _light, _noise, _white;
        uint _lightKey;
        AbyssSettings _lightSettings;

        static readonly int LightTexId = Shader.PropertyToID("_FogLight");
        static readonly int NoiseTexId = Shader.PropertyToID("_FogNoise");
        static readonly int LightMinId = Shader.PropertyToID("_FogLightMin");
        static readonly int LightSizeId = Shader.PropertyToID("_FogLightSize");
        static readonly int MarchId = Shader.PropertyToID("_FogMarch");
        static readonly int BandY0Id = Shader.PropertyToID("_FogBandY0");
        static readonly int SlabId = Shader.PropertyToID("_FogSlab");
        static readonly int BankId = Shader.PropertyToID("_FogBank");
        static readonly int BandCountId = Shader.PropertyToID("_FogBandCount");
        static readonly int BandId = Shader.PropertyToID("_FogBand");
        static readonly int ShapeId = Shader.PropertyToID("_FogShape");
        static readonly int WindId = Shader.PropertyToID("_FogWind");
        static readonly int ShadeId = Shader.PropertyToID("_FogShade");
        static readonly int LookId = Shader.PropertyToID("_FogLook");
        static readonly int RampId = Shader.PropertyToID("_FogRamp");
        static readonly int RampSizeId = Shader.PropertyToID("_FogRampSize");
        static readonly int DitherTexId = Shader.PropertyToID("_FogDitherTex");
        static readonly int DitherSizeId = Shader.PropertyToID("_FogDitherSize");

        void OnEnable()
        {
            if (shader == null) shader = Shader.Find("Hidden/DitherPipeline/AbyssVolumetricFog");
            if (shader == null) { Debug.LogWarning("[Abyss] Volumetric fog shader missing."); enabled = false; return; }
            _mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _pass = new FogPass(_mat);
            RenderPipelineManager.beginCameraRendering += OnBeginCamera;
            LinkDitherFade(true);
        }

        void OnDisable()
        {
            LinkDitherFade(false);
            RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
            Kill(ref _mat);
            Kill(ref _light);
            Kill(ref _noise);
            Kill(ref _white);
            Kill(ref _defaults);
            _lightKey = 0;
            _pass = null;
        }

        void OnValidate() { if (isActiveAndEnabled) LinkDitherFade(true); }

        /// <summary>The far-dither fade follows this component's distanceDitherFade (off by default: with 4 palette
        /// bands, dark ground without dither rounds to black, and the mist leaves surfaces as they are).</summary>
        void LinkDitherFade(bool on)
        {
            if (!TryGetComponent<DitherDistanceFade>(out var fade)) return;
            var m = Mist;
            fade.linkedTo = this;
            fade.Apply(on && m.distanceDitherFade);
        }

        static void Kill<T>(ref T o) where T : Object
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
            o = null;
        }

        void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
        {
            if (_mat == null || DitherLook.Off) return; // dither look switched off (B): no mist either
            bool game = cam.cameraType == CameraType.Game && cam.gameObject == gameObject;
            bool scene = showInSceneView && cam.cameraType == CameraType.SceneView;
            if (!game && !scene) return;
            if (!Prepare()) return;
            var data = cam.GetUniversalAdditionalCameraData();
            if (data == null || data.scriptableRenderer == null) return;
            data.scriptableRenderer.EnqueuePass(_pass);
        }

        /// <summary>Finds the world, (re)builds the light grid when the world changed, and pushes the settings to the material.</summary>
        bool Prepare()
        {
            if (streamer == null) streamer = FindFirstObjectByType<AbyssStreamer>();
            if (streamer == null || streamer.settings == null) return false;
            var s = streamer.settings;
            var m = Mist;

            EnsureLight(s);
            EnsureNoise();

            _mat.SetTexture(LightTexId, _light != null ? _light : White());
            _mat.SetTexture(NoiseTexId, _noise);
            if (_light != null)
            {
                _mat.SetVector(LightMinId, (Vector3)_lightMin);
                _mat.SetVector(LightSizeId, (Vector3)_lightSize);
            }
            else
            {
                _mat.SetVector(LightMinId, new Vector4(-1e5f, -1e5f, -1e5f, 0f));
                _mat.SetVector(LightSizeId, new Vector4(2e5f, 2e5f, 2e5f, 0f));
            }

            float clear = Mathf.Max(0f, m.mistClearRadius);
            _mat.SetVector(MarchId, new Vector4(m.marchSteps, m.mistMaxDistance, clear, Mathf.Max(clear + 1f, m.mistFullRadius)));

            // The air the mist fills: the pit from (near) the bottom of the tiers up to a little below the rim.
            var p = s.BuildParams();
            float yTop = p.rimY - m.topDepth;
            float yBottom = Mathf.Max(p.pitFloorY, p.rimY - s.layerDepth - 400f);
            _mat.SetVector(SlabId, new Vector4(yBottom, yTop, Mathf.Max(1f, m.verticalFade), 0f));
            var ys = new Vector4(-1e6f, -1e6f, -1e6f, -1e6f);
            int tiers = Mathf.Min(4, p.tierCount);
            for (int k = 0; k < tiers; k++) ys[k] = AbyssTiers.TierY(p, k) + m.floorBoostHeight;
            _mat.SetVector(BandY0Id, ys);
            _mat.SetFloat(BandCountId, m.floorBoost > 0f ? tiers : 0);
            _mat.SetVector(BandId, new Vector4(Mathf.Max(1f, m.floorBoostThickness), 1f / Mathf.Max(10f, m.patternScale), m.verticalSquash, m.floorBoost));
            _mat.SetVector(ShapeId, new Vector4(m.cutoff, m.ditherAmount, 1f / Mathf.Max(10f, m.bankScale), 0f));
            _mat.SetVector(BankId, new Vector4(m.bankSquash, m.bankEdge, m.thinMist, BankThreshold(m.puffCoverage) - m.bankEdge * 0.5f));
            float t = Application.isPlaying ? Time.time : 0f;
            _mat.SetVector(WindId, m.wind * t);

            // Shading: the mist material's, so the volume matches the sheets.
            var mm = m.fromMistMaterial ? s.mistMaterial : null;
            float useRow = mm != null && mm.HasFloat("_RampRow") ? mm.GetFloat("_RampRow") : m.row;
            float useAmbient = mm != null && mm.HasFloat("_Ambient") ? mm.GetFloat("_Ambient") : m.ambient;
            float useWrap = mm != null && mm.HasFloat("_Wrap") ? mm.GetFloat("_Wrap") : m.wrap;
            float exposure = mm != null && mm.HasFloat("_Exposure") ? mm.GetFloat("_Exposure") : 1f;
            float grain = mm != null && mm.HasFloat("_DitherPixelSize") ? mm.GetFloat("_DitherPixelSize") : 1f;
            _mat.SetVector(ShadeId, new Vector4(useAmbient, useWrap, m.brightness * exposure, m.enclosedAmbient));

            // Palette: the global one (PaletteSwitcher) if set, otherwise the mist (or terrain) material's ramp.
            Texture ramp = Shader.GetGlobalTexture("_DitherPaletteTex");
            Vector4 rampSize = Shader.GetGlobalVector("_DitherPaletteSize");
            if (ramp == null || rampSize.x <= 0f)
            {
                var rm = mm != null && mm.HasTexture("_RampTex") ? mm : s.terrainMaterial;
                ramp = rm != null && rm.HasTexture("_RampTex") ? rm.GetTexture("_RampTex") : null;
                rampSize = ramp != null ? new Vector4(ramp.width, ramp.height, 0f, 0f) : Vector4.zero;
            }
            if (ramp == null) return false;
            _mat.SetTexture(RampId, ramp);
            _mat.SetVector(RampSizeId, rampSize);
            var dm = mm != null && mm.HasTexture("_DitherTex") && mm.GetTexture("_DitherTex") != null ? mm : s.terrainMaterial;
            var dither = dm != null && dm.HasTexture("_DitherTex") ? dm.GetTexture("_DitherTex") : null;
            if (dither != null)
            {
                _mat.SetTexture(DitherTexId, dither);
                _mat.SetVector(DitherSizeId, new Vector4(dither.width, dither.height, 0f, 0f));
            }
            _mat.SetVector(LookId, new Vector4(Mathf.Clamp(useRow, 0, rampSize.y - 1f), m.shadeDither, grain, 0f));
            return true;
        }

        float3 _lightMin, _lightSize;

        void EnsureLight(AbyssSettings s)
        {
            var m = Mist;
            var exposure = streamer.Exposure; // null in the edit-mode preview: the bake then loads its own
            uint key = s.ShapeHash() ^ ((uint)m.lightFactor << 28) ^ (uint)s.seed * 2654435761u;
            if (_light != null && key == _lightKey && _lightSettings == s) return;
            Kill(ref _light);
            using (var fl = AbyssFogLight.BakeOrLoad(s, exposure, m.lightFactor))
            {
                Debug.Log($"[Abyss] Fog light {(fl.fromCache ? "loaded" : "baked")} in {fl.bakeMs:0} ms ({fl.dims.x}x{fl.dims.y}x{fl.dims.z}, {fl.cell} m).");
                _light = fl.CreateTexture();
                _lightMin = fl.min;
                _lightSize = (float3)fl.dims * fl.cell;
            }
            _lightKey = key;
            _lightSettings = s;
        }

        /// <summary>The mist texture's pattern in 3D: a tileable 64^3 fbm of value noise with the same octaves and
        /// weights as AbyssSetup.MistAlpha (periods 4, 8, 16; 0.5, 0.3, 0.2). The shader applies its smoothstep.</summary>
        void EnsureNoise()
        {
            if (_noise != null) return;
            const int n = 64;
            var bytes = new byte[n * n * n];
            for (int z = 0; z < n; z++)
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float3 q = new float3(x, y, z) / n;
                        float v = ValueNoise(q, 4, 1) * 0.5f + ValueNoise(q, 8, 2) * 0.3f + ValueNoise(q, 16, 3) * 0.2f;
                        bytes[(z * n + y) * n + x] = (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);
                    }
            _noise = new Texture3D(n, n, n, TextureFormat.R8, false)
            {
                name = "AbyssMistNoise", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave,
            };
            _noiseBytes = bytes;
            _bankQuantiles = null;
            _noise.SetPixelData(bytes, 0);
            _noise.Apply(false, true);
        }

        /// <summary>Periodic value noise in [0,1] (smoothstep-interpolated lattice hashes), period cells per unit.</summary>
        static float ValueNoise(float3 q, int period, uint seed)
        {
            float3 x = q * period;
            int3 i0 = (int3)math.floor(x);
            float3 f = x - i0;
            f = f * f * (3f - 2f * f);
            float H(int3 c)
            {
                c = ((c % period) + period) % period;
                uint h = math.hash(new uint4((uint)c.x, (uint)c.y, (uint)c.z, seed));
                return (h & 0xffff) / 65535f;
            }
            float c000 = H(i0), c100 = H(i0 + new int3(1, 0, 0)), c010 = H(i0 + new int3(0, 1, 0)), c110 = H(i0 + new int3(1, 1, 0));
            float c001 = H(i0 + new int3(0, 0, 1)), c101 = H(i0 + new int3(1, 0, 1)), c011 = H(i0 + new int3(0, 1, 1)), c111 = H(i0 + new int3(1, 1, 1));
            float a = math.lerp(math.lerp(c000, c100, f.x), math.lerp(c010, c110, f.x), f.y);
            float b = math.lerp(math.lerp(c001, c101, f.x), math.lerp(c011, c111, f.x), f.y);
            return math.lerp(a, b, f.z);
        }

        // ------------------------------------------------------------------ puff coverage
        // The shader's BankNoise, evaluated on the CPU from the same texture data, so the puff threshold can be set
        // from a coverage fraction: sample it at many random points once, sort, read off the quantile.
        static readonly float3x3 BankRotA = new float3x3(0.788f, 0.0f, -0.616f, 0.184f, 0.954f, 0.235f, 0.588f, -0.299f, 0.752f);
        static readonly float3x3 BankRotB = new float3x3(0.276f, 0.743f, 0.610f, -0.906f, 0.044f, 0.421f, 0.286f, -0.668f, 0.688f);
        byte[] _noiseBytes;
        float[] _bankQuantiles;

        float BankThreshold(float coverage)
        {
            if (_noiseBytes == null) return 0.6f;
            if (_bankQuantiles == null)
            {
                const int samples = 16384;
                var v = new float[samples];
                var rng = new Unity.Mathematics.Random(0x9E3779B9u);
                for (int i = 0; i < samples; i++)
                {
                    float3 u = rng.NextFloat3() * 7.3f;
                    v[i] = SampleNoise(math.mul(BankRotA, u) + 0.61f) * 0.6f + SampleNoise(math.mul(BankRotB, u) * 0.43f + 0.17f) * 0.4f;
                }
                System.Array.Sort(v);
                _bankQuantiles = v;
            }
            float q = Mathf.Clamp01(1f - coverage);
            int idx = Mathf.Clamp(Mathf.RoundToInt(q * (_bankQuantiles.Length - 1)), 0, _bankQuantiles.Length - 1);
            return coverage <= 0f ? 2f : _bankQuantiles[idx];
        }

        /// <summary>Trilinear, repeating sample of the 64^3 noise, like the GPU's bilinear Texture3D lookup.</summary>
        float SampleNoise(float3 uvw)
        {
            const int n = 64;
            float3 c = uvw * n - 0.5f;
            int3 i0 = (int3)math.floor(c);
            float3 f = c - i0;
            float V(int3 i)
            {
                i = ((i % n) + n) % n;
                return _noiseBytes[(i.z * n + i.y) * n + i.x] / 255f;
            }
            float a = math.lerp(math.lerp(V(i0), V(i0 + new int3(1, 0, 0)), f.x), math.lerp(V(i0 + new int3(0, 1, 0)), V(i0 + new int3(1, 1, 0)), f.x), f.y);
            float b = math.lerp(math.lerp(V(i0 + new int3(0, 0, 1)), V(i0 + new int3(1, 0, 1)), f.x), math.lerp(V(i0 + new int3(0, 1, 1)), V(i0 + new int3(1, 1, 1)), f.x), f.y);
            return math.lerp(a, b, f.z);
        }

        Texture3D White()
        {
            if (_white != null) return _white;
            _white = new Texture3D(1, 1, 1, TextureFormat.RG16, false) { hideFlags = HideFlags.DontSave };
            _white.SetPixelData(new byte[] { 0, 255 }, 0);
            _white.Apply(false, true);
            return _white;
        }

        // ------------------------------------------------------------------ render pass
        class FogPass : ScriptableRenderPass
        {
            readonly Material _mat;

            class PassData
            {
                public TextureHandle source;
                public Material material;
            }

            public FogPass(Material mat)
            {
                _mat = mat;
                // After opaques (and the alpha-tested waterfalls) so the depth texture is complete.
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
                ConfigureInput(ScriptableRenderPassInput.Depth);
                requiresIntermediateTexture = true;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var res = frameData.Get<UniversalResourceData>();
                if (res.isActiveTargetBackBuffer || _mat == null) return;
                var src = res.activeColorTexture;
                var desc = renderGraph.GetTextureDesc(src);
                desc.name = "AbyssFogColor";
                desc.clearBuffer = false;
                var dst = renderGraph.CreateTexture(desc);

                using (var builder = renderGraph.AddRasterRenderPass<PassData>("Abyss Volumetric Fog", out var data))
                {
                    data.source = src;
                    data.material = _mat;
                    builder.UseTexture(src);
                    if (res.cameraDepthTexture.IsValid()) builder.UseTexture(res.cameraDepthTexture);
                    builder.SetRenderAttachment(dst, 0);
                    builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
                        Blitter.BlitTexture(ctx.cmd, d.source, new Vector4(1f, 1f, 0f, 0f), d.material, 0));
                }
                res.cameraColor = dst;
            }
        }
    }
}
