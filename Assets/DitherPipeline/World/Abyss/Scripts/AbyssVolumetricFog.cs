using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace DitherPipeline.World
{
    /// <summary>
    /// Raymarched volumetric fog for the Abyss, drawn in palette space so the dithered look survives.
    /// Per pixel (at the low internal resolution) a ray is marched from the camera to the depth buffer
    /// through a density field: haze that thickens with depth, valley fog lying on each tier, and slow
    /// 3D noise for wisps. The air is lit by a baked light grid (AbyssFogLight), so shafts under the well
    /// and the skylights glow and enclosed air stays dark. The result is not blended in colour: a
    /// dither decides per pixel between the scene and a haze colour taken from the palette, so every
    /// pixel is still a palette colour.
    /// Put it on the camera. Works in edit mode (and the batch previews) as well as in play mode.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(Camera))]
    public class AbyssVolumetricFog : MonoBehaviour
    {
        public Shader shader;
        [Tooltip("Optional; found in the scene when empty.")]
        public AbyssStreamer streamer;

        [Header("March")]
        [Range(8, 96)] public int steps = 40;
        [Tooltip("Rays stop here (m). Beyond it the fog is taken as reached.")]
        public float maxDistance = 2500f;
        [Tooltip("Multiplies every density below; 1 = as set.")]
        [Range(0f, 4f)] public float densityScale = 1f;

        [Header("Distance from the camera")]
        [Tooltip("No fog within this distance (m): the area around the player stays clear.")]
        public float clearRadius = 35f;
        [Tooltip("Fog reaches its full density at this distance (m).")]
        public float fullRadius = 220f;

        [Header("Aerial haze (smooth, thickens with depth)")]
        [Tooltip("Haze density (per m) just below the rim.")]
        public float rimDensity = 0.00006f;
        [Tooltip("Haze density (per m) at deepDepth and below.")]
        public float deepDensity = 0.00028f;
        [Tooltip("Depth below the rim (m) where the haze reaches deepDensity.")]
        public float deepDepth = 1400f;
        [Tooltip("Haze density above the rim (on the surface).")]
        public float surfaceDensity = 0f;

        [Header("Fog clumps (patchy banks, some places thick, others clear)")]
        [Tooltip("Density (per m) inside a clump anywhere in the pit.")]
        public float clumpDensity = 0.004f;
        [Tooltip("Extra clump density in a band lying on each tier (valley fog).")]
        public float tierDensity = 0.006f;
        [Tooltip("Height of the band's centre relative to the tier's base level (m).")]
        public float tierFogHeight = -10f;
        [Tooltip("Half thickness of the band (m).")]
        public float tierFogThickness = 40f;
        [Tooltip("Size of a clump (m).")]
        public float clumpScale = 170f;
        [Tooltip("How much of a foggy region is filled with clumps.")]
        [Range(0f, 1f)] public float clumpCoverage = 0.35f;
        [Tooltip("Size of the foggy and clear regions (m).")]
        public float regionScale = 900f;
        [Tooltip("How much of the world is a foggy region.")]
        [Range(0f, 1f)] public float regionCoverage = 0.5f;
        [Tooltip("Drift of the clumps (m/s).")]
        public Vector3 wind = new Vector3(2.5f, 0.4f, 1.2f);

        [Header("Light")]
        [Tooltip("Brightness of fog in complete darkness (enclosed caves).")]
        [Range(0f, 1f)] public float ambient = 0.06f;
        [Tooltip("Brightness added by open sky above the air.")]
        [Range(0f, 2f)] public float skyLight = 0.45f;
        [Tooltip("Brightness added by direct light (the shafts).")]
        [Range(0f, 3f)] public float directLight = 1.1f;
        [Tooltip("Extra dust density (per m) inside the shafts, so light shafts show as columns.")]
        public float shaftDust = 0.0008f;
        [Tooltip("Light grid cell = this x the exposure cell (2 = 32 m).")]
        [Range(1, 4)] public int lightFactor = 2;

        [Header("Look")]
        [Tooltip("Palette row the fog takes its colours from.")]
        public int hazeRow = 14;
        [Tooltip("At most this much of the way from a surface's own brightness to the fog's (keeps far shapes readable).")]
        [Range(0f, 1f)] public float maxOpacity = 0.65f;
        [Tooltip("Scales the fog's brightness before it picks a palette band (below 1 keeps it off the brightest bands).")]
        [Range(0f, 1.5f)] public float brightness = 0.8f;
        [Tooltip("Where the fog is at least this thick, surfaces take the haze row's colours instead of their own.")]
        [Range(0f, 1f)] public float hazeColourAt = 0.45f;
        public bool showInSceneView = true;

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
        static readonly int HazeId = Shader.PropertyToID("_FogHaze");
        static readonly int TierId = Shader.PropertyToID("_FogTier");
        static readonly int TierYId = Shader.PropertyToID("_FogTierY");
        static readonly int NoiseId = Shader.PropertyToID("_FogNoiseParams");
        static readonly int WindId = Shader.PropertyToID("_FogWind");
        static readonly int LightingId = Shader.PropertyToID("_FogLighting");
        static readonly int LookId = Shader.PropertyToID("_FogLook");
        static readonly int NearId = Shader.PropertyToID("_FogNear");
        static readonly int RampId = Shader.PropertyToID("_FogRamp");
        static readonly int RampSizeId = Shader.PropertyToID("_FogRampSize");
        static readonly int NoiseFallbackId = Shader.PropertyToID("_FogDitherTex");
        static readonly int NoiseFallbackSizeId = Shader.PropertyToID("_FogDitherSize");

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
            _lightKey = 0;
            _pass = null;
        }

        /// <summary>The far-dither fade only makes sense with the fog lifting far brightness: with 4 palette bands, dark
        /// distant ground without dither rounds to black. So it follows the fog on and off.</summary>
        void LinkDitherFade(bool on)
        {
            if (!TryGetComponent<DitherDistanceFade>(out var fade)) return;
            fade.linkedTo = this;
            fade.Apply(on);
        }

        static void Kill<T>(ref T o) where T : Object
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
            o = null;
        }

        void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
        {
            if (_mat == null) return;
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

            EnsureLight(s);
            EnsureNoise();

            float rim = s.rimY;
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

            float yBottom = Mathf.Max(s.pitFloorY, rim - s.layerDepth - 400f);
            _mat.SetVector(MarchId, new Vector4(steps, maxDistance, yBottom, rim + (surfaceDensity > 0f ? 150f : 20f)));
            _mat.SetFloat("_FogRimY", rim);
            _mat.SetVector(HazeId, new Vector4(rimDensity * densityScale, deepDensity * densityScale, Mathf.Max(1f, deepDepth), surfaceDensity * densityScale));
            _mat.SetVector(TierId, new Vector4(tierDensity * densityScale, Mathf.Max(1f, tierFogThickness), clumpDensity * densityScale, 0f));
            _mat.SetVector(NearId, new Vector4(Mathf.Max(0f, clearRadius), Mathf.Max(clearRadius + 1f, fullRadius), 0f, 0f));

            var p = s.BuildParams();
            var ty = new Vector4(1e6f, 1e6f, 1e6f, 1e6f);
            int tiers = Mathf.Min(4, p.tierCount);
            for (int k = 0; k < tiers; k++) ty[k] = AbyssTiers.TierY(p, k) + tierFogHeight;
            _mat.SetVector(TierYId, ty);
            _mat.SetFloat("_FogTierCount", tiers);
            _mat.SetFloat("_FogTierSpacing", p.tierSpacing);

            float t = Application.isPlaying ? Time.time : 0f;
            _mat.SetVector(NoiseId, new Vector4(1f / Mathf.Max(10f, clumpScale), clumpCoverage, 1f / Mathf.Max(10f, regionScale), regionCoverage));
            _mat.SetVector(WindId, wind * t);
            _mat.SetVector(LightingId, new Vector4(ambient, skyLight, directLight, shaftDust * densityScale));

            // Palette: the global one (PaletteSwitcher) if set, otherwise the terrain material's ramp.
            Texture ramp = Shader.GetGlobalTexture("_DitherPaletteTex");
            Vector4 rampSize = Shader.GetGlobalVector("_DitherPaletteSize");
            if (ramp == null || rampSize.x <= 0f)
            {
                ramp = s.terrainMaterial != null && s.terrainMaterial.HasTexture("_RampTex") ? s.terrainMaterial.GetTexture("_RampTex") : null;
                rampSize = ramp != null ? new Vector4(ramp.width, ramp.height, 0f, 0f) : Vector4.zero;
            }
            if (ramp == null) return false;
            _mat.SetTexture(RampId, ramp);
            _mat.SetVector(RampSizeId, rampSize);
            var dither = s.terrainMaterial != null && s.terrainMaterial.HasTexture("_DitherTex") ? s.terrainMaterial.GetTexture("_DitherTex") : null;
            if (dither != null)
            {
                _mat.SetTexture(NoiseFallbackId, dither);
                _mat.SetVector(NoiseFallbackSizeId, new Vector4(dither.width, dither.height, 0f, 0f));
            }
            _mat.SetVector(LookId, new Vector4(Mathf.Clamp(hazeRow, 0, rampSize.y - 1f), maxOpacity, hazeColourAt, brightness));
            return true;
        }

        float3 _lightMin, _lightSize;

        void EnsureLight(AbyssSettings s)
        {
            var exposure = streamer.Exposure; // null in the edit-mode preview: the bake then loads its own
            uint key = s.ShapeHash() ^ ((uint)lightFactor << 28) ^ (uint)s.seed * 2654435761u;
            if (_light != null && key == _lightKey && _lightSettings == s) return;
            Kill(ref _light);
            using (var fl = AbyssFogLight.BakeOrLoad(s, exposure, lightFactor))
            {
                Debug.Log($"[Abyss] Fog light {(fl.fromCache ? "loaded" : "baked")} in {fl.bakeMs:0} ms ({fl.dims.x}x{fl.dims.y}x{fl.dims.z}, {fl.cell} m).");
                _light = fl.CreateTexture();
                _lightMin = fl.min;
                _lightSize = (float3)fl.dims * fl.cell;
            }
            _lightKey = key;
            _lightSettings = s;
        }

        /// <summary>A tileable 32^3 fbm of periodic Perlin noise, for the wisps.</summary>
        void EnsureNoise()
        {
            if (_noise != null) return;
            const int n = 32;
            var bytes = new byte[n * n * n];
            for (int z = 0; z < n; z++)
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float3 q = new float3(x, y, z) / n;
                        float v = noise.pnoise(q * 4f, 4f) * 0.55f + noise.pnoise(q * 8f + 13.1f, 8f) * 0.3f + noise.pnoise(q * 16f + 7.7f, 16f) * 0.15f;
                        bytes[(z * n + y) * n + x] = (byte)Mathf.Clamp(Mathf.RoundToInt((v * 0.85f + 0.5f) * 255f), 0, 255);
                    }
            _noise = new Texture3D(n, n, n, TextureFormat.R8, false)
            {
                name = "AbyssFogNoise", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave,
            };
            _noise.SetPixelData(bytes, 0);
            _noise.Apply(false, true);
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
