using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace DitherPipeline.World
{
    /// <summary>
    /// Settings for the Abyss world: one bounded world with a sinkhole in the centre, a terraced
    /// cliff belt, a mountain ring and a world wall. Generated from the seed; nothing is stored.
    /// </summary>
    [CreateAssetMenu(menuName = "Dither Pipeline/Abyss Settings", fileName = "AbyssSettings")]
    public class AbyssSettings : ScriptableObject
    {
        public int seed = 1337;

        [Header("Pit")]
        public float pitRadius = 540f;
        [Range(0f, 0.5f)] public float pitShapeAmp = 0.18f;
        public float rimY = 8f;
        public float pitFloorY = -560f;
        public float floorNoise = 20f;
        [Tooltip("Rubble slope piled up against the pit walls (m).")]
        public float talus = 30f;
        public float lakeLevelAboveFloor = -3f;
        [Tooltip("Vertical distance between wall ledges (m).")]
        public float ledgeSpacing = 55f;
        [Tooltip("How far each ledge steps into the pit (m).")]
        public float ledgeWidth = 20f;
        public float ledgeVariation = 7f;
        [Tooltip("Recess under each ledge lip (m): overhangs.")]
        public float undercut = 7f;
        [Tooltip("Ledge width kept on sheer walls, as a fraction of ledgeWidth (0 = no ledges there).")]
        public float sheerLedgeFraction = 0.45f;

        [Header("Rock noise on steep faces")]
        public float wallNoiseAmp = 7f;
        public float wallNoiseScale = 0.03f;
        [Tooltip("Vertical frequency multiplier: >1 makes horizontal strata.")]
        public float wallNoiseStretch = 2.4f;

        [Header("Spiral path")]
        [Tooltip("Height lost per full turn around the pit (m).")]
        public float spiralPitch = 340f;
        public float spiralWidth = 7f;
        public float spiralThickness = 5f;
        [Tooltip("Angle (degrees) where the path leaves the rim.")]
        public float spiralStartAngle = 200f;

        [Header("Zones (distance from the centre, m)")]
        public float plateauHills = 7f;
        public float beltStart = 860f;
        public float beltEnd = 1250f;
        public float beltHeight = 160f;
        public float terraceSpacing = 26f;
        [Range(0.5f, 0.98f)] public float terraceSharpness = 0.9f;
        public float mountainStart = 1200f;
        public float mountainEnd = 1580f;
        public float mountainHeight = 240f;
        public float edgeStart = 1620f;
        public float edgeEnd = 1880f;
        public float edgeHeight = 470f;
        public float maxHeight = 490f;
        public float warpAmp = 120f;
        public float warpScale = 0.0016f;

        [Header("Canyons and rivers")]
        public float canyonFrequency = 0.5f;
        public float canyonWidth = 75f;
        [Tooltip("Rise of the canyon floor per metre outward from the belt.")]
        public float canyonSlope = 0.07f;
        public float riverWidth = 14f;
        public float riverDepth = 3f;

        [Header("Pillars in the pit")]
        public float pillarCell = 140f;
        [Range(0f, 1f)] public float pillarChance = 0.45f;
        public float pillarRadiusMin = 12f;
        public float pillarRadiusMax = 30f;
        [Tooltip("Pillar tops, as a fraction of the pit depth below the rim.")]
        public Vector2 pillarTopDepth = new Vector2(0.06f, 0.6f);

        [Header("Streaming (octree of cubic chunks)")]
        [Tooltip("Edge of a finest-level chunk (m).")]
        public float baseChunkSize = 32f;
        [Tooltip("Cells per chunk edge at every level (finest voxel = baseChunkSize / cells).")]
        public int cellsPerChunk = 32;
        [Tooltip("Coarsest level: chunk edge = baseChunkSize * 2^rootLevel.")]
        public int rootLevel = 5;
        [Tooltip("A chunk splits when the player is closer than lodFactor * its size.")]
        public float lodFactor = 1.6f;
        [Tooltip("Chunks at this level or finer get colliders.")]
        public int colliderMaxLevel = 1;
        public int maxConcurrentJobs = 24;
        public int maxAppliesPerFrame = 6;

        [Header("Exposure bake (sky visibility)")]
        public float exposureCell = 16f;
        public int exposureRays = 24;
        [Tooltip("Cavity value (vertex G) where the sky is completely hidden.")]
        [Range(0f, 1f)] public float exposureMin = 0.35f;

        [Header("Scatter (layered biggest first)")]
        [Tooltip("Simplified meshes with distance and dithered cross-fades. Off = full detail only with a hard cut-off (for comparison).")]
        public bool scatterLods = true;
        [Tooltip("Placed in list order; later layers keep clear of earlier ones.")]
        public List<AbyssLayer> layers = new List<AbyssLayer>();
        [Tooltip("Radius around the spawn point kept free of scatter that avoids the path (m).")]
        public float spawnClearRadius = 12f;

        [Header("Grass (on up-facing ground of the finest chunks)")]
        public bool grassEnabled = true;
        [Tooltip("Blades per square metre at full density.")]
        public float grassPerSquareMetre = 9f;
        public int grassMaxPerChunk = 30000;
        public Vector2 grassHeight = new Vector2(0.3f, 0.75f);
        public Vector2 grassWidth = new Vector2(0.09f, 0.16f);
        [Tooltip("Sky exposure below which grass thins out (moss and bare rock in the dark).")]
        public float grassMinExposure = 0.35f;
        public Material grassMaterial;

        [Header("Waterfalls and mist")]
        public bool waterfalls = true;
        public bool pitMist = false;
        [Tooltip("Mist layers between the floor and this depth below the rim.")]
        public float mistTopDepth = 160f;
        public int mistLayers = 7;
        public Material waterfallMaterial;
        public Material mistMaterial;

        [Header("Debug")]
        [Tooltip("Distance, depth and height fog on the camera. Off for now to judge draw distance; applied live in play mode.")]
        public bool fogEnabled = false;

        [Header("Palette rows")]
        public int paletteRows = 16;
        public int groundRow = 9, forestFloorRow = 1, stoneRow = 8, greyRow = 14, rustRow = 12, snowRow = 2;

        [Header("Materials")]
        public Material terrainMaterial;
        public Material waterMaterial;

        public float WorldHalfExtent => baseChunkSize * (1 << rootLevel) * 2f;
        public float PitDepth => rimY - pitFloorY;

        public AbyssParams BuildParams()
        {
            uint s = (uint)seed;
            float3 O3(uint salt)
            {
                var a = WorldHash.SeedOffset(s, salt);
                var b = WorldHash.SeedOffset(s, salt + 1000u);
                return new float3(a.x, b.x, a.y);
            }
            return new AbyssParams
            {
                seed = s,
                oWarp = WorldHash.SeedOffset(s, 101), oWarp2 = WorldHash.SeedOffset(s, 102),
                oPit = WorldHash.SeedOffset(s, 103), oHills = WorldHash.SeedOffset(s, 104),
                oBelt = WorldHash.SeedOffset(s, 105), oTerrace = WorldHash.SeedOffset(s, 106),
                oMount = WorldHash.SeedOffset(s, 107), oCanyon = WorldHash.SeedOffset(s, 108),
                oCanyonGate = WorldHash.SeedOffset(s, 109), oFloor = WorldHash.SeedOffset(s, 110),
                oForest = WorldHash.SeedOffset(s, 111), oSheer = WorldHash.SeedOffset(s, 112),
                oLedge = O3(113) * 0.01f, oRock = O3(114) * 0.1f, oRock2 = O3(115) * 0.1f,

                pitRadius = pitRadius, pitShapeAmp = pitShapeAmp, rimY = rimY, pitFloorY = pitFloorY,
                floorNoise = floorNoise, talus = talus, lakeY = pitFloorY + lakeLevelAboveFloor,
                ledgeSpacing = Mathf.Max(4f, ledgeSpacing), ledgeWidth = ledgeWidth, ledgeVar = ledgeVariation, undercut = undercut, sheerLedge = Mathf.Clamp01(sheerLedgeFraction),
                wallNoiseAmp = wallNoiseAmp, wallNoiseScale = wallNoiseScale, wallNoiseStretch = wallNoiseStretch,

                spiralPitch = Mathf.Max(20f, spiralPitch), spiralWidth = spiralWidth, spiralThickness = spiralThickness,
                spiralStartAngle = spiralStartAngle * Mathf.Deg2Rad,

                plateauHills = plateauHills, beltStart = beltStart, beltEnd = beltEnd, beltHeight = beltHeight,
                terraceSpacing = Mathf.Max(2f, terraceSpacing), terraceSharpness = terraceSharpness,
                mountainStart = mountainStart, mountainEnd = mountainEnd, mountainHeight = mountainHeight,
                edgeStart = edgeStart, edgeEnd = edgeEnd, edgeHeight = edgeHeight, maxHeight = maxHeight,
                warpAmp = warpAmp, warpScale = warpScale,

                canyonFreq = canyonFrequency, canyonWidth = canyonWidth, canyonSlope = canyonSlope,
                riverWidth = riverWidth, riverDepth = riverDepth,

                pillarCell = pillarCell, pillarChance = pillarChance, pillarRadiusMin = pillarRadiusMin, pillarRadiusMax = pillarRadiusMax,
                pillarDepthMin = pillarTopDepth.x * PitDepth, pillarDepthMax = pillarTopDepth.y * PitDepth,
            };
        }

        /// <summary>Exposure grid bounds: the whole world, from below the pit floor to above the highest peak.</summary>
        public void ExposureBounds(out float3 min, out int3 dims)
        {
            float half = WorldHalfExtent;
            int nxz = Mathf.CeilToInt(half * 2f / exposureCell);
            float yMin = Mathf.Floor((pitFloorY - 120f) / exposureCell) * exposureCell;
            int ny = Mathf.CeilToInt((maxHeight + 80f - yMin) / exposureCell);
            min = new float3(-half, yMin, -half);
            dims = new int3(nxz, ny, nxz);
        }

        /// <summary>A hash of everything that shapes the terrain (exposure cache key).</summary>
        public uint ShapeHash()
        {
            var json = JsonUtility.ToJson(BuildParams());
            uint h = 2166136261u;
            foreach (char ch in json) { h ^= ch; h *= 16777619u; }
            h ^= (uint)(exposureCell * 100f); h *= 16777619u;
            h ^= (uint)exposureRays; h *= 16777619u;
            return h;
        }

        /// <summary>Default layers, biggest first (PEAK-style): boulders, trees, roots, rocks, shrubs.</summary>
        public void ResetLayers()
        {
            float deep = rimY - 60f;
            layers = new List<AbyssLayer>
            {
                new AbyssLayer
                {
                    name = "Boulders", meshKind = ProceduralMeshKind.Boulder, cellSize = 16f, maxLevel = 3, maxDensity = 0.35f,
                    densityLow = 0.3f, densityHigh = 0.75f, minNormalY = 0.35f, clearance = 3f,
                    scaleRange = new Vector2(1.6f, 4.2f), alignToNormal = 0.6f, sink = 0.35f,
                    renderDistance = 700f, collider = ColliderShape.Sphere, colliderRadius = 1.1f, colliderDistance = 60f,
                },
                new AbyssLayer
                {
                    name = "Pines", meshKind = ProceduralMeshKind.Pine, cellSize = 8f, maxLevel = 3, maxDensity = 0.55f,
                    densityLow = 0.25f, densityHigh = 0.6f, forestWeight = 0.85f, minNormalY = 0.8f, minExposure = 0.45f,
                    minY = deep, clearance = 1.6f, scaleRange = new Vector2(0.8f, 1.35f), maxTilt = 4f, sink = 0.3f,
                    renderDistance = 750f, collider = ColliderShape.Capsule, colliderRadius = 0.35f, colliderHeight = 6f, colliderDistance = 45f,
                },
                new AbyssLayer
                {
                    name = "Dead Trees", meshKind = ProceduralMeshKind.DeadTree, cellSize = 16f, maxLevel = 2, maxDensity = 0.45f,
                    densityLow = 0.2f, densityHigh = 0.7f, minNormalY = 0.75f, maxExposure = 0.7f,
                    maxY = deep, clearance = 2f, scaleRange = new Vector2(0.9f, 1.6f), maxTilt = 10f, sink = 0.3f,
                    renderDistance = 300f, collider = ColliderShape.Capsule, colliderRadius = 0.3f, colliderHeight = 5f, colliderDistance = 45f,
                },
                new AbyssLayer
                {
                    name = "Hanging Roots", meshKind = ProceduralMeshKind.HangingRoots, cellSize = 4f, maxLevel = 1, maxDensity = 0.3f,
                    densityLow = 0.45f, densityHigh = 0.8f, minNormalY = -0.25f, maxNormalY = 0.3f, maxExposure = 0.85f,
                    maxY = rimY + 4f, avoidPath = false, hang = true, clearance = 0.5f,
                    scaleRange = new Vector2(0.8f, 1.8f), castShadows = false, renderDistance = 140f,
                },
                new AbyssLayer
                {
                    name = "Rocks", meshKind = ProceduralMeshKind.Rock, cellSize = 4f, maxLevel = 1, maxDensity = 0.3f,
                    densityLow = 0.3f, densityHigh = 0.8f, minNormalY = 0.5f, clearance = 0.6f,
                    scaleRange = new Vector2(0.6f, 1.6f), alignToNormal = 0.7f, sink = 0.15f, castShadows = false, renderDistance = 120f,
                },
                new AbyssLayer
                {
                    name = "Shrubs", meshKind = ProceduralMeshKind.DeadBush, cellSize = 2f, maxLevel = 0, maxDensity = 0.35f,
                    densityLow = 0.35f, densityHigh = 0.75f, forestWeight = -0.3f, minNormalY = 0.7f, clearance = 0.4f,
                    scaleRange = new Vector2(1f, 2.2f), maxTilt = 8f, sink = 0.05f, castShadows = false, renderDistance = 60f,
                },
            };
        }
    }
}
