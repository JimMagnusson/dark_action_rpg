using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using static Unity.Mathematics.math;

namespace DitherPipeline.World
{
    /// <summary>
    /// Structure sites on a coarse grid: one candidate per cell, rolled from the cell hash and accepted
    /// only if the ground is flat enough and dry. The spawn arena is the first acceptable spot near the origin.
    /// Results are cached; everything is still a pure function of the seed.
    /// </summary>
    public class WorldSites
    {
        const uint SaltSite = 77u;
        readonly WorldGenSettings _settings;
        readonly WorldFieldParams _p;
        readonly Dictionary<long, StructureSite?> _cache = new Dictionary<long, StructureSite?>();
        readonly float _cell;
        StructureSite? _spawn;

        public WorldSites(WorldGenSettings settings)
        {
            _settings = settings;
            _p = settings.BuildParams();
            _cell = Mathf.Max(64f, settings.structureCellSize);
        }

        /// <summary>Largest distance from a site centre at which it can still affect terrain or scatter.</summary>
        public const float MaxInfluence = 32f;

        static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;

        public int2 CellOf(float2 pos) => (int2)floor(pos / _cell);

        public StructureSite Spawn
        {
            get
            {
                if (_spawn == null) _spawn = FindSpawn();
                return _spawn.Value;
            }
        }

        StructureSite FindSpawn()
        {
            var (flat, blend) = WorldGenSettings.StructureRadii(StructureType.Arena);
            // Spiral outwards from the origin; the first dry, flat-enough spot is the spawn arena.
            for (int ring = 0; ring < 40; ring++)
            {
                int steps = ring == 0 ? 1 : ring * 8;
                for (int i = 0; i < steps; i++)
                {
                    float a = ring == 0 ? 0f : i / (float)steps * PI * 2f;
                    float2 c = ring == 0 ? float2(0f) : float2(cos(a), sin(a)) * ring * 24f;
                    if (Evaluate(c, flat, blend, maxStepScale: 1.5f, out float h))
                        return MakeSite(c, h, StructureType.Arena, flat, blend, 0xA5E7A5u);
                }
            }
            return MakeSite(float2(0f), WorldFields.Height(_p, float2(0f), default), StructureType.Arena, flat, blend, 0xA5E7A5u);
        }

        static StructureSite MakeSite(float2 c, float h, StructureType type, float flat, float blend, uint seed)
        {
            return new StructureSite
            {
                center = c, height = h, flatRadius = flat, blendRadius = blend, clearRadius = flat + 2f,
                yaw = WorldHash.ToFloat01(WorldHash.Mix(seed)) * PI * 2f, type = (int)type, seed = seed,
            };
        }

        /// <summary>Is this a valid site? Dry, away from rivers and not too steep. Returns the flattened height.</summary>
        bool Evaluate(float2 c, float flat, float blend, float maxStepScale, out float height)
        {
            var empty = default(NativeArray<StructureSite>);
            var s = WorldFields.Sample(_p, c, empty);
            height = s.height;
            if (s.riverDist < flat + blend + 4f || s.waterDepth > -0.5f) return false;
            float min = s.height, max = s.height, sum = s.height;
            for (int i = 0; i < 8; i++)
            {
                float a = i / 8f * PI * 2f;
                float h = WorldFields.Height(_p, c + float2(cos(a), sin(a)) * flat, empty);
                min = Mathf.Min(min, h); max = Mathf.Max(max, h); sum += h;
            }
            height = sum / 9f;
            return max - min <= _settings.structureMaxStep * maxStepScale;
        }

        public StructureSite? GetSite(int cx, int cz)
        {
            long key = Key(cx, cz);
            if (_cache.TryGetValue(key, out var cached)) return cached;
            var spawn = Spawn;
            StructureSite? result;
            if (all(CellOf(spawn.center) == int2(cx, cz))) result = spawn;
            else result = Roll(cx, cz, spawn);
            _cache[key] = result;
            return result;
        }

        StructureSite? Roll(int cx, int cz, StructureSite spawn)
        {
            uint state = WorldHash.Hash(cx, cz, _p.seed, SaltSite);
            if (WorldHash.ToFloat01(state) >= _settings.structureChance) return null;

            var weights = _settings.structureWeights;
            float total = 0f;
            foreach (var w in weights) total += Mathf.Max(0f, w.weight);
            if (total <= 0f) return null;
            float pick = WorldHash.NextFloat(ref state) * total;
            var type = StructureType.Graveyard;
            foreach (var w in weights)
            {
                pick -= Mathf.Max(0f, w.weight);
                if (pick <= 0f) { type = w.type; break; }
            }

            var (flat, blend) = WorldGenSettings.StructureRadii(type);
            float margin = flat + blend + 8f;
            float2 min = float2(cx, cz) * _cell + margin;
            float span = _cell - 2f * margin;
            // A few tries inside the cell before giving up.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                float2 c = min + float2(WorldHash.NextFloat(ref state), WorldHash.NextFloat(ref state)) * span;
                if (distance(c, spawn.center) < spawn.flatRadius + spawn.blendRadius + flat + blend + 20f) continue;
                if (Evaluate(c, flat, blend, 1f, out float h))
                    return MakeSite(c, h, type, flat, blend, WorldHash.Next(ref state));
            }
            return null;
        }

        /// <summary>All sites whose influence reaches the rectangle [min, max] (world XZ).</summary>
        public void GetSitesNear(float2 min, float2 max, List<StructureSite> result)
        {
            result.Clear();
            int2 c0 = CellOf(min - MaxInfluence), c1 = CellOf(max + MaxInfluence);
            for (int z = c0.y; z <= c1.y; z++)
                for (int x = c0.x; x <= c1.x; x++)
                {
                    var s = GetSite(x, z);
                    if (s == null) continue;
                    float2 c = s.Value.center;
                    float r = s.Value.flatRadius + s.Value.blendRadius;
                    if (c.x + r < min.x || c.x - r > max.x || c.y + r < min.y || c.y - r > max.y) continue;
                    result.Add(s.Value);
                }
        }

        public NativeArray<StructureSite> GetSitesNear(float2 min, float2 max, Allocator allocator)
        {
            var list = new List<StructureSite>();
            GetSitesNear(min, max, list);
            var arr = new NativeArray<StructureSite>(list.Count, allocator);
            for (int i = 0; i < list.Count; i++) arr[i] = list[i];
            return arr;
        }

        /// <summary>One-off query of the full field at a world position (main thread).</summary>
        public FieldSample SampleAt(float2 pos)
        {
            using (var sites = GetSitesNear(pos, pos, Allocator.Temp))
                return WorldFields.Sample(_p, pos, sites);
        }
    }
}
