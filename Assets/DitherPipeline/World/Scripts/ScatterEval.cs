using Unity.Collections;
using Unity.Mathematics;
using static Unity.Mathematics.math;
using Quat = Unity.Mathematics.quaternion;

namespace DitherPipeline.World
{
    /// <summary>Blittable copy of one ScatterLayer for Burst jobs.</summary>
    public struct ScatterLayerParams
    {
        public int layerIndex;
        public uint salt;
        public float cellSize;
        public float maxDensity, baseDensity, densityFrequency, densityLow, densityHigh;
        public float2 densityOffset;
        public float forestWeight;      // > 0: more in forests, < 0: more in the open, 0: ignore
        public float minSlope, maxSlope, minHeight, maxHeight;
        public float waterMargin, pathMargin;
        public int avoidPaths, avoidClearings, avoidStructures;
        public float jitter, scaleMin, scaleMax, maxTilt, alignToSlope, sink;
        public int variantCount;
        public float patchInfluence, patchFrequency;
        public float2 patchOffset;
    }

    public struct ScatterInstance
    {
        public float3 position;   // world space
        public Quat rotation;
        public float scale;
        public int layer;
        public int variant;
        public ulong id;          // stable id: layer + global cell, used to save removals
    }

    /// <summary>
    /// The per-cell placement rule: each cell hashes its coordinates with the world seed, rolls a number,
    /// keeps it if the roll is under the local density, then rejects it if any constraint fails
    /// (water, slope, path, clearing, structure). No global solver: cells are independent.
    /// </summary>
    public static class ScatterEval
    {
        public static ulong MakeId(int layer, int2 cell)
        {
            ulong x = (ulong)((uint)(cell.x + (1 << 27)) & 0xFFFFFFFu);
            ulong z = (ulong)((uint)(cell.y + (1 << 27)) & 0xFFFFFFFu);
            return ((ulong)(layer & 0xFF) << 56) | (x << 28) | z;
        }

        public static int LayerOfId(ulong id) => (int)(id >> 56);

        public static int2 CellOfId(ulong id)
        {
            int x = (int)((id >> 28) & 0xFFFFFFFu) - (1 << 27);
            int z = (int)(id & 0xFFFFFFFu) - (1 << 27);
            return new int2(x, z);
        }

        /// <summary>Density before constraints (0..1), at a world position.</summary>
        public static float Density(in WorldFieldParams p, in ScatterLayerParams L, float2 pos)
        {
            float n = WorldNoise.Fbm01(pos * L.densityFrequency + L.densityOffset, 2);
            float d = saturate(L.baseDensity + smoothstep(L.densityLow, L.densityHigh, n) * (1f - L.baseDensity));
            if (L.forestWeight != 0f)
            {
                float f = WorldFields.Forest(p, pos);
                d *= L.forestWeight > 0f ? lerp(1f, f, L.forestWeight) : lerp(1f, 1f - f, -L.forestWeight);
            }
            return d * L.maxDensity;
        }

        public static bool TryCell(in WorldFieldParams p, in ScatterLayerParams L, int2 cell,
                                   NativeArray<StructureSite> sites, out ScatterInstance inst)
        {
            inst = default;
            uint state = WorldHash.Hash(cell.x, cell.y, p.seed, L.salt);
            float roll = WorldHash.ToFloat01(state);
            float jx = WorldHash.NextFloat(ref state);
            float jz = WorldHash.NextFloat(ref state);
            float2 pos = (new float2(cell) + 0.5f + (new float2(jx, jz) - 0.5f) * L.jitter) * L.cellSize;

            // 1. The roll: cheap, rejects most cells before any terrain sampling.
            if (roll >= Density(p, L, pos)) return false;

            // 2. Constraints.
            var s = WorldFields.Sample(p, pos, sites);
            if (s.waterDepth > -0.05f || s.riverDist < L.waterMargin) return false;
            if (L.avoidPaths != 0 && s.pathDist < L.pathMargin) return false;
            if (L.avoidStructures != 0 && (s.structureClear > 0f || s.structure > 0.6f)) return false;
            if (L.avoidClearings != 0 && WorldHash.NextFloat(ref state) < s.clearing) return false;
            if (s.height < L.minHeight || s.height > L.maxHeight) return false;

            float2 g = WorldFields.Gradient(p, pos, sites);
            float slope = WorldFields.SlopeDegrees(g);
            if (slope < L.minSlope || slope > L.maxSlope) return false;

            // 3. The instance: variant from species patches, random yaw / tilt / scale.
            float scale = lerp(L.scaleMin, L.scaleMax, WorldHash.NextFloat(ref state));
            float yaw = WorldHash.NextFloat(ref state) * PI * 2f;
            float tiltAngle = WorldHash.NextFloat(ref state) * L.maxTilt;
            float tiltDir = WorldHash.NextFloat(ref state) * PI * 2f;

            int variant = 0;
            if (L.variantCount > 1)
            {
                float patch = WorldNoise.Noise01(pos * L.patchFrequency + L.patchOffset);
                variant = (int)(patch * L.variantCount);
                if (WorldHash.NextFloat(ref state) >= L.patchInfluence)
                    variant = (int)(WorldHash.Next(ref state) % (uint)L.variantCount);
                variant = clamp(variant, 0, L.variantCount - 1);
            }

            float3 up = new float3(0f, 1f, 0f);
            float3 normal = normalize(new float3(-g.x, 1f, -g.y));
            Quat align = FromTo(up, normalize(lerp(up, normal, L.alignToSlope)));
            Quat tilt = Quat.AxisAngle(new float3(cos(tiltDir), 0f, sin(tiltDir)), tiltAngle);
            Quat rot = mul(align, mul(tilt, Quat.RotateY(yaw)));

            inst.position = new float3(pos.x, s.height - L.sink * scale, pos.y);
            inst.rotation = rot;
            inst.scale = scale;
            inst.layer = L.layerIndex;
            inst.variant = variant;
            inst.id = MakeId(L.layerIndex, cell);
            return true;
        }

        public static Quat FromTo(float3 from, float3 to)
        {
            float d = dot(from, to);
            if (d > 0.99999f) return Quat.identity;
            if (d < -0.99999f) return Quat.AxisAngle(new float3(1f, 0f, 0f), PI);
            float3 axis = normalize(cross(from, to));
            return Quat.AxisAngle(axis, acos(clamp(d, -1f, 1f)));
        }
    }
}
