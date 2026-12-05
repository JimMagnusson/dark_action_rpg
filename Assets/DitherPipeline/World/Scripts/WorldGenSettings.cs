using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace DitherPipeline.World
{
    public enum ColliderShape { None, Capsule, Box, Sphere }

    /// <summary>Meshes the world can generate on its own (no art assets needed). Custom = use customMeshes.</summary>
    public enum ProceduralMeshKind { DeadTree, Pine, Rock, Boulder, Gravestone, Stump, DeadBush, Custom, HangingRoots }

    public enum StructureType { Arena = 0, Graveyard = 1, ChapelRuin = 2, StoneCircle = 3 }

    [Serializable]
    public class ScatterLayer
    {
        public string name = "Layer";
        public bool enabled = true;

        [Header("Cells and density")]
        [Tooltip("One placement roll per cell. Smaller = denser maximum and more work.")]
        public float cellSize = 4f;
        [Tooltip("Chance a cell gets an object where density is at its highest.")]
        [Range(0f, 1f)] public float maxDensity = 0.5f;
        [Tooltip("Density everywhere, before the density noise adds to it.")]
        [Range(0f, 1f)] public float baseDensity = 0.1f;
        [Tooltip("Frequency of this layer's own density noise (1 / metres).")]
        public float densityFrequency = 0.01f;
        [Range(0f, 1f)] public float densityLow = 0.35f;
        [Range(0f, 1f)] public float densityHigh = 0.7f;
        [Tooltip("+1: only in forests. -1: only in the open. 0: ignore forest coverage.")]
        [Range(-1f, 1f)] public float forestWeight = 0f;

        [Header("Constraints")]
        public float minSlope = 0f;
        public float maxSlope = 35f;
        public float minHeight = -1000f;
        public float maxHeight = 1000f;
        [Tooltip("Minimum distance (m) from a river or lake edge.")]
        public float waterMargin = 1.5f;
        public bool avoidPaths = true;
        public float pathMargin = 1f;
        public bool avoidClearings = true;
        public bool avoidStructures = true;

        [Header("Instance")]
        [Range(0f, 1f)] public float jitter = 0.9f;
        public Vector2 scaleRange = new Vector2(0.8f, 1.25f);
        [Tooltip("Random tilt in degrees.")]
        public float maxTilt = 5f;
        [Tooltip("0 = upright, 1 = follows the ground normal.")]
        [Range(0f, 1f)] public float alignToSlope = 0f;
        [Tooltip("Sink into the ground (metres at scale 1) so bases never float on slopes.")]
        public float sink = 0.2f;

        [Header("Variants (species patches)")]
        public ProceduralMeshKind meshKind = ProceduralMeshKind.Rock;
        [Range(1, 16)] public int variantCount = 6;
        public Mesh[] customMeshes;
        [Tooltip("How strongly a low-frequency patch noise picks the variant (1 = clean patches, 0 = random mix).")]
        [Range(0f, 1f)] public float patchInfluence = 0.7f;
        public float patchFrequency = 0.008f;

        [Header("Rendering")]
        [Tooltip("One material per submesh (procedural trees: 0 = wood, 1 = foliage).")]
        public Material[] materials;
        public bool castShadows = true;
        public float renderDistance = 160f;

        [Header("Physics and navigation")]
        public ColliderShape collider = ColliderShape.None;
        public float colliderRadius = 0.3f;
        public float colliderHeight = 4f;
        public Vector3 colliderBox = new Vector3(0.6f, 1f, 0.2f);
        [Tooltip("Colliders exist only within this distance of the player (pooled).")]
        public float colliderDistance = 35f;
    }

    [Serializable]
    public class StructureWeight
    {
        public StructureType type;
        public float weight = 1f;
    }

    /// <summary>
    /// All the rules of the procedural world. Change the seed for a different world; the same seed
    /// always gives the same world. Create via Tools > Dither Pipeline > World > Create Procedural World Scene.
    /// </summary>
    [CreateAssetMenu(menuName = "Dither Pipeline/World Gen Settings", fileName = "WorldGenSettings")]
    public class WorldGenSettings : ScriptableObject
    {
        public int seed = 1337;

        [Header("Chunks and streaming")]
        [Tooltip("Chunk size in metres.")]
        public float chunkSize = 64f;
        [Tooltip("Quads per chunk side at LOD 0 (32 = 2 m grid). LOD 1 and 2 halve it each time.")]
        public int chunkResolution = 32;
        [Tooltip("Chunk rings (Chebyshev distance) at LOD 0 / LOD 1; beyond that LOD 2 up to viewRadiusChunks.")]
        public int lod0Radius = 1;
        public int lod1Radius = 3;
        public int viewRadiusChunks = 6;
        public float skirtDepth = 4f;
        [Tooltip("Ground colliders exist on LOD 0 chunks only.")]
        public int maxConcurrentChunkJobs = 6;
        public int maxChunkAppliesPerFrame = 2;
        [Tooltip("Shift everything back to the origin when the player is this far out (float precision).")]
        public float floatingOriginThreshold = 2048f;

        [Header("Height")]
        public float baseHeight = 0f;
        public float continentFrequency = 0.0004f;
        public float continentAmplitude = 25f;
        public float hillFrequency = 0.0055f;
        public float hillAmplitude = 12f;
        [Range(1, 6)] public int hillOctaves = 4;
        public float mountainFrequency = 0.0016f;
        public float mountainAmplitude = 55f;
        public float mountainMaskFrequency = 0.00035f;
        [Range(0f, 1f)] public float mountainMaskLow = 0.55f;
        [Range(0f, 1f)] public float mountainMaskHigh = 0.8f;

        [Header("Rivers and lakes")]
        public float riverFrequency = 0.0007f;
        public float riverHalfWidth = 4f;
        public float bankWidth = 8f;
        public float valleyWidth = 70f;
        public float riverDepth = 2f;
        public float waterDrop = 0.8f;
        public float riverWarpFrequency = 0.002f;
        public float riverWarpAmplitude = 120f;
        public float lakeFrequency = 0.0015f;
        [Range(0f, 1f)] public float lakeThreshold = 0.72f;
        public float lakeWiden = 35f;

        [Header("Paths")]
        public float pathFrequency = 0.0017f;
        public float pathHalfWidth = 1.2f;
        public float pathWarpFrequency = 0.006f;
        public float pathWarpAmplitude = 30f;
        public float pathPresenceFrequency = 0.0008f;
        [Range(0f, 1f)] public float pathPresenceThreshold = 0.42f;

        [Header("Forests")]
        public float forestFrequency = 0.0025f;
        [Range(0f, 1f)] public float forestLow = 0.42f;
        [Range(0f, 1f)] public float forestHigh = 0.62f;
        public float clearingFrequency = 0.012f;
        [Range(0f, 1f)] public float clearingThreshold = 0.8f;

        [Header("Ground colours (palette rows)")]
        public int paletteRows = 16;
        public int groundRow = 9;
        public int forestFloorRow = 1;
        public int pathRow = 4;
        public int rockRow = 8;
        public int bankRow = 8;
        public float rockSlope = 38f;

        [Header("Materials")]
        [Tooltip("RampLit, Material ID Source = Vertex Colour (rows come from the mesh).")]
        public Material terrainMaterial;
        public Material waterMaterial;
        public Material stoneMaterial;
        public Material flagstoneMaterial;
        public Material woodMaterial;
        public Material ironMaterial;
        public Material fireMaterial;

        [Header("Scatter")]
        public List<ScatterLayer> layers = new List<ScatterLayer>();

        [Header("Grass (GPU)")]
        public bool grassEnabled = true;
        public ComputeShader grassCompute;
        public Material grassMaterial;
        public float grassCellSize = 0.25f;
        public float grassDistance = 42f;
        public float grassFadeStart = 28f;
        public Vector2 grassHeight = new Vector2(0.3f, 0.7f);
        public Vector2 grassWidth = new Vector2(0.09f, 0.16f);
        public int grassCapacity = 262144;
        public float grassFrequency = 0.02f;
        [Range(0f, 1f)] public float grassLow = 0.2f;
        [Range(0f, 1f)] public float grassHigh = 0.6f;

        [Header("Structures")]
        [Tooltip("One structure candidate per cell of this size (metres).")]
        public float structureCellSize = 384f;
        [Range(0f, 1f)] public float structureChance = 0.6f;
        [Tooltip("Largest allowed height difference across a site before it is rejected.")]
        public float structureMaxStep = 6f;
        public List<StructureWeight> structureWeights = new List<StructureWeight>
        {
            new StructureWeight { type = StructureType.Graveyard, weight = 1.2f },
            new StructureWeight { type = StructureType.ChapelRuin, weight = 1f },
            new StructureWeight { type = StructureType.StoneCircle, weight = 0.8f },
            new StructureWeight { type = StructureType.Arena, weight = 0.3f },
        };

        [Header("Player changes")]
        [Tooltip("Prefabs the player can place; placements are saved by index.")]
        public GameObject[] placeablePrefabs;
        public string saveFileName = "world_{seed}.json";

        public uint Seed => (uint)seed;

        public static (float flat, float blend) StructureRadii(StructureType t)
        {
            switch (t)
            {
                case StructureType.Arena: return (16f, 14f);
                case StructureType.Graveyard: return (12f, 12f);
                case StructureType.ChapelRuin: return (11f, 12f);
                default: return (9f, 10f);
            }
        }

        public WorldFieldParams BuildParams()
        {
            uint s = Seed;
            return new WorldFieldParams
            {
                seed = s,
                oCont = WorldHash.SeedOffset(s, 1), oHills = WorldHash.SeedOffset(s, 2), oMount = WorldHash.SeedOffset(s, 3),
                oMountMask = WorldHash.SeedOffset(s, 4), oRiver = WorldHash.SeedOffset(s, 5), oWarpA = WorldHash.SeedOffset(s, 6),
                oWarpB = WorldHash.SeedOffset(s, 7), oLake = WorldHash.SeedOffset(s, 8), oPath = WorldHash.SeedOffset(s, 9),
                oPathWarpA = WorldHash.SeedOffset(s, 10), oPathWarpB = WorldHash.SeedOffset(s, 11), oPathPresence = WorldHash.SeedOffset(s, 12),
                oForest = WorldHash.SeedOffset(s, 13), oClearing = WorldHash.SeedOffset(s, 14), oGrass = WorldHash.SeedOffset(s, 15),

                baseHeight = baseHeight, continentFrequency = continentFrequency, continentAmplitude = continentAmplitude,
                hillFrequency = hillFrequency, hillAmplitude = hillAmplitude, hillOctaves = hillOctaves,
                mountainFrequency = mountainFrequency, mountainAmplitude = mountainAmplitude,
                mountainMaskFrequency = mountainMaskFrequency, mountainMaskLow = mountainMaskLow, mountainMaskHigh = mountainMaskHigh,

                riverFrequency = riverFrequency, riverHalfWidth = riverHalfWidth, bankWidth = bankWidth, valleyWidth = valleyWidth,
                riverDepth = riverDepth, waterDrop = waterDrop, riverWarpFrequency = riverWarpFrequency,
                riverWarpAmplitude = riverWarpAmplitude, lakeFrequency = lakeFrequency, lakeThreshold = lakeThreshold, lakeWiden = lakeWiden,

                pathFrequency = pathFrequency, pathHalfWidth = pathHalfWidth, pathWarpFrequency = pathWarpFrequency,
                pathWarpAmplitude = pathWarpAmplitude, pathPresenceFrequency = pathPresenceFrequency, pathPresenceThreshold = pathPresenceThreshold,

                forestFrequency = forestFrequency, forestLow = forestLow, forestHigh = forestHigh,
                clearingFrequency = clearingFrequency, clearingThreshold = clearingThreshold,
                grassFrequency = grassFrequency, grassLow = grassLow, grassHigh = grassHigh,
            };
        }

        /// <summary>Cell size snapped so a whole number of cells fits in a chunk (cells never straddle chunks).</summary>
        public float SnappedCellSize(float cellSize)
        {
            int n = Mathf.Max(1, Mathf.RoundToInt(chunkSize / Mathf.Max(0.1f, cellSize)));
            return chunkSize / n;
        }

        public ScatterLayerParams BuildLayerParams(int index)
        {
            var L = layers[index];
            uint s = Seed;
            return new ScatterLayerParams
            {
                layerIndex = index,
                salt = 1000u + (uint)index * 7919u,
                cellSize = SnappedCellSize(L.cellSize),
                maxDensity = L.maxDensity, baseDensity = L.baseDensity, densityFrequency = L.densityFrequency,
                densityLow = L.densityLow, densityHigh = Mathf.Max(L.densityHigh, L.densityLow + 0.001f),
                densityOffset = WorldHash.SeedOffset(s, 200u + (uint)index),
                forestWeight = L.forestWeight,
                minSlope = L.minSlope, maxSlope = L.maxSlope, minHeight = L.minHeight, maxHeight = L.maxHeight,
                waterMargin = L.waterMargin, pathMargin = L.pathMargin,
                avoidPaths = L.avoidPaths ? 1 : 0, avoidClearings = L.avoidClearings ? 1 : 0, avoidStructures = L.avoidStructures ? 1 : 0,
                jitter = L.jitter, scaleMin = L.scaleRange.x, scaleMax = L.scaleRange.y,
                maxTilt = math.radians(L.maxTilt), alignToSlope = L.alignToSlope, sink = L.sink,
                variantCount = Mathf.Max(1, L.meshKind == ProceduralMeshKind.Custom && L.customMeshes != null && L.customMeshes.Length > 0
                    ? L.customMeshes.Length : L.variantCount),
                patchInfluence = L.patchInfluence, patchFrequency = L.patchFrequency,
                patchOffset = WorldHash.SeedOffset(s, 300u + (uint)index),
            };
        }

        /// <summary>Default layers for a dark-fantasy forest. Materials are filled in by the setup tool.</summary>
        public void ResetLayers()
        {
            layers = new List<ScatterLayer>
            {
                new ScatterLayer
                {
                    name = "Pines", cellSize = 4f, maxDensity = 0.6f, jitter = 1f, baseDensity = 0.35f, densityFrequency = 0.02f,
                    densityLow = 0.2f, densityHigh = 0.6f, forestWeight = 1f, maxSlope = 38f, meshKind = ProceduralMeshKind.Pine,
                    variantCount = 6, scaleRange = new Vector2(0.75f, 1.4f), maxTilt = 3f, sink = 0.3f, renderDistance = 200f,
                    collider = ColliderShape.Capsule, colliderRadius = 0.3f, colliderHeight = 6f, patchInfluence = 0.5f,
                },
                new ScatterLayer
                {
                    name = "Dead Trees", cellSize = 7f, maxDensity = 0.3f, baseDensity = 0.15f, densityFrequency = 0.01f,
                    densityLow = 0.3f, densityHigh = 0.8f, forestWeight = -0.5f, maxSlope = 35f, meshKind = ProceduralMeshKind.DeadTree,
                    variantCount = 8, scaleRange = new Vector2(0.8f, 1.3f), maxTilt = 8f, sink = 0.3f, renderDistance = 200f,
                    collider = ColliderShape.Capsule, colliderRadius = 0.25f, colliderHeight = 4f, patchInfluence = 0.3f,
                },
                new ScatterLayer
                {
                    name = "Rocks", cellSize = 5f, maxDensity = 0.22f, baseDensity = 0.3f, densityFrequency = 0.015f,
                    densityLow = 0.4f, densityHigh = 0.8f, maxSlope = 70f, meshKind = ProceduralMeshKind.Rock, variantCount = 8,
                    scaleRange = new Vector2(0.4f, 1.4f), maxTilt = 25f, alignToSlope = 0.7f, sink = 0.25f, renderDistance = 120f,
                    avoidPaths = true, avoidClearings = false, waterMargin = -2f,
                    collider = ColliderShape.Sphere, colliderRadius = 0.45f, castShadows = true,
                },
                new ScatterLayer
                {
                    name = "Boulders", cellSize = 22f, maxDensity = 0.4f, baseDensity = 0.05f, densityFrequency = 0.004f,
                    densityLow = 0.45f, densityHigh = 0.75f, maxSlope = 45f, meshKind = ProceduralMeshKind.Boulder, variantCount = 4,
                    scaleRange = new Vector2(1f, 2.4f), maxTilt = 15f, alignToSlope = 0.5f, sink = 0.6f, renderDistance = 260f,
                    collider = ColliderShape.Sphere, colliderRadius = 1.1f, colliderDistance = 45f,
                },
                new ScatterLayer
                {
                    name = "Stumps", cellSize = 9f, maxDensity = 0.2f, baseDensity = 0.2f, forestWeight = 1f,
                    meshKind = ProceduralMeshKind.Stump, variantCount = 4, scaleRange = new Vector2(0.8f, 1.3f), maxTilt = 6f,
                    sink = 0.1f, renderDistance = 90f, collider = ColliderShape.Capsule, colliderRadius = 0.35f, colliderHeight = 0.8f,
                },
                new ScatterLayer
                {
                    name = "Dead Bushes", cellSize = 3f, maxDensity = 0.22f, baseDensity = 0.25f, densityFrequency = 0.03f,
                    forestWeight = -0.3f, meshKind = ProceduralMeshKind.DeadBush, variantCount = 6, scaleRange = new Vector2(0.6f, 1.3f),
                    maxTilt = 10f, sink = 0.05f, renderDistance = 80f, castShadows = false, collider = ColliderShape.None,
                },
                new ScatterLayer
                {
                    name = "Lone Graves", cellSize = 9f, maxDensity = 0.35f, baseDensity = 0f, densityFrequency = 0.006f,
                    densityLow = 0.78f, densityHigh = 0.9f, maxSlope = 20f, meshKind = ProceduralMeshKind.Gravestone, variantCount = 6,
                    scaleRange = new Vector2(0.85f, 1.15f), maxTilt = 12f, sink = 0.1f, renderDistance = 100f,
                    collider = ColliderShape.Box, colliderBox = new Vector3(0.65f, 1.3f, 0.2f),
                },
            };
        }

        void Reset() => ResetLayers();
    }
}
