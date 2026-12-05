using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace DitherPipeline.World
{
    /// <summary>
    /// GPU grass. Each nearby LOD-0 chunk uploads a tiny field texture (height, grass density) baked by
    /// the chunk job; a compute shader rolls one blade per grass cell (hash per cell, like the CPU scatter),
    /// appends the survivors to a buffer, and one indirect draw renders them all. Nothing is stored.
    /// </summary>
    public class GrassRenderer
    {
        struct Blade { public float3 position; public float yaw, height, width, lean, tint; }
        const int BladeStride = 32;
        const int VerticesPerBlade = 15;

        readonly WorldGenSettings _settings;
        readonly ComputeShader _cs;
        readonly Material _material;
        readonly GraphicsBuffer _blades;
        readonly GraphicsBuffer _args;
        readonly MaterialPropertyBlock _props = new MaterialPropertyBlock();
        readonly int _kScatter;
        readonly GraphicsBuffer _counter;
        readonly uint[] _counterReset = { 0 };
        readonly uint[] _argsReset = { VerticesPerBlade, 0, 0, 0 };

        static readonly int FieldId = Shader.PropertyToID("_Field");
        static readonly int BladesId = Shader.PropertyToID("_Blades");
        static readonly int CounterId = Shader.PropertyToID("_Counter");

        public bool Valid { get; }

        public GrassRenderer(WorldGenSettings settings)
        {
            _settings = settings;
            _cs = settings.grassCompute;
            _material = settings.grassMaterial;
            Valid = _cs != null && _material != null && SystemInfo.supportsComputeShaders;
            if (!Valid) return;
            _kScatter = _cs.FindKernel("Scatter");
            _blades = new GraphicsBuffer(GraphicsBuffer.Target.Append, settings.grassCapacity, BladeStride);
            _counter = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            _args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, 4, sizeof(uint));
            _props.SetBuffer(BladesId, _blades);
        }

        public void Render(IEnumerable<WorldChunk> chunks, Vector3 origin, Vector3 cameraLocal, Vector3 cameraForward)
        {
            if (!Valid) return;
            _args.SetData(_argsReset);
            _counter.SetData(_counterReset);
            _blades.SetCounterValue(0);

            float cell = _settings.grassCellSize;
            int cellsPerChunk = Mathf.Max(1, Mathf.RoundToInt(_settings.chunkSize / cell));
            cell = _settings.chunkSize / cellsPerChunk;

            _cs.SetBuffer(_kScatter, BladesId, _blades);
            _cs.SetBuffer(_kScatter, CounterId, _counter);
            _cs.SetInt("_Capacity", _settings.grassCapacity);
            _cs.SetInt("_Seed", _settings.seed);
            _cs.SetInt("_CellsPerChunk", cellsPerChunk);
            _cs.SetFloat("_CellSize", cell);
            _cs.SetFloat("_ChunkSize", _settings.chunkSize);
            _cs.SetFloat("_MaxDistance", _settings.grassDistance);
            _cs.SetFloat("_FadeStart", _settings.grassFadeStart);
            _cs.SetVector("_CameraPos", cameraLocal);
            _cs.SetVector("_CameraForward", cameraForward);
            _cs.SetVector("_HeightRange", _settings.grassHeight);
            _cs.SetVector("_WidthRange", _settings.grassWidth);

            int groups = Mathf.CeilToInt(cellsPerChunk / 8f);
            bool any = false;
            foreach (var chunk in chunks)
            {
                if (chunk.grassTexture == null) continue;
                Vector3 min = chunk.WorldMin - origin;
                // Skip chunks entirely out of grass range.
                float cx = Mathf.Clamp(cameraLocal.x, min.x, min.x + _settings.chunkSize);
                float cz = Mathf.Clamp(cameraLocal.z, min.z, min.z + _settings.chunkSize);
                float dx = cx - cameraLocal.x, dz = cz - cameraLocal.z;
                if (dx * dx + dz * dz > _settings.grassDistance * _settings.grassDistance) continue;

                _cs.SetTexture(_kScatter, FieldId, chunk.grassTexture);
                _cs.SetInt("_FieldSize", chunk.grassTexture.width);
                _cs.SetInts("_ChunkCell", chunk.coord.x * cellsPerChunk, chunk.coord.y * cellsPerChunk);
                _cs.SetVector("_ChunkLocalMin", new Vector4(min.x, min.z, 0f, 0f));
                _cs.Dispatch(_kScatter, groups, groups, 1);
                any = true;
            }
            if (!any) return;
            GraphicsBuffer.CopyCount(_blades, _args, sizeof(uint)); // instance count = blades appended

            var rp = new RenderParams(_material)
            {
                worldBounds = new Bounds(cameraLocal, Vector3.one * (_settings.grassDistance * 2f + 50f)),
                matProps = _props,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = true,
            };
            Graphics.RenderPrimitivesIndirect(rp, MeshTopology.Triangles, _args, 1);
        }

        readonly uint[] _readback = new uint[4];

        /// <summary>Blades drawn last frame (synchronous GPU readback: debugging only).</summary>
        public int ReadBladeCountSlow()
        {
            if (!Valid) return -1;
            _args.GetData(_readback);
            return (int)_readback[1];
        }

        public void Dispose()
        {
            _blades?.Release();
            _args?.Release();
            _counter?.Release();
        }
    }
}
