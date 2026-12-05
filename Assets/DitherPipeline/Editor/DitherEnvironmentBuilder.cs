using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Tools > Dither Pipeline > Build Dark Fantasy Environment
    /// Procedurally builds a ruined arena around the characters: uneven ground, broken flagstones,
    /// a ruined colonnade, a gothic arch framing the moon, crumbling walls, dead trees, gravestones,
    /// braziers with flickering light and distant mountain/castle silhouettes, plus darkness fog.
    /// Everything uses the RampLit dither shader and palette rows, so palettes and patterns switch with it.
    /// Re-running replaces the previous "Environment" object (same random seed = same layout).
    /// </summary>
    public static class DitherEnvironmentBuilder
    {
        const string EnvFolder = "Assets/DitherPipeline/Environment";
        const string MeshFolder = EnvFolder + "/Meshes";
        static readonly Vector3 ArenaCenter = new Vector3(0.4f, 0f, -1.2f);
        const float ArenaRadius = 5.6f;
        const int RowBone = 2, RowSteel = 5, RowStone = 8, RowGround = 9, RowWood = 10, RowEmber = 15;

        struct Mats { public Material stone, floor, ground, wood, iron, fire, moon, distant; }

        [MenuItem("Tools/Dither Pipeline/Build Dark Fantasy Environment")]
        public static void BuildMenu()
        {
            var root = Build();
            Selection.activeGameObject = root;
            EditorSceneManager.MarkSceneDirty(root.scene);
            Debug.Log("[DitherPipeline] Dark fantasy environment built. Fog settings are on the camera (DitherFog).");
        }

        public static GameObject Build()
        {
            // Remove the old test scenery and any previous environment.
            foreach (var go in SceneManager.GetActiveScene().GetRootGameObjects())
                if (go.name == "Environment" || go.name == "Ground" || go.name.StartsWith("Pillar ") ||
                    go.name.StartsWith("Reference Sphere"))
                    Object.DestroyImmediate(go);

            Directory.CreateDirectory(MeshFolder);
            var rng = new System.Random(1234);
            var m = CreateMaterials();
            var root = new GameObject("Environment");

            BuildGround(root.transform, m);
            BuildFlagstones(root.transform, m, rng);
            BuildColonnade(root.transform, m, rng);
            BuildArch(root.transform, m, rng);
            BuildWalls(root.transform, m, rng);
            BuildTrees(root.transform, m, rng);
            BuildGraves(root.transform, m, rng);
            BuildBraziers(root.transform, m);
            BuildDistantSilhouettes(root.transform, m, rng);
            BuildMoon(root.transform, m);
            SetUpLightCameraAndFog();

            AssetDatabase.SaveAssets();
            return root;
        }

        // ------------------------------------------------------------------ materials
        static Mats CreateMaterials()
        {
            var shader = Shader.Find(DitherTestSceneBuilder.ShaderName);
            var ramp = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.RampPath);
            var noise = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.NoisePath);
            var grunge = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.GrungePath);

            Material Env(string name, int row, float grungeScale, float grungeStrength, bool doubleSided = false)
            {
                var mat = DitherTestSceneBuilder.GetMaterial("Env_" + name + "_Dither", shader, ramp, noise, grunge);
                mat.SetFloat("_IdSource", 0);
                mat.SetFloat("_RampRow", row);
                mat.SetFloat("_GrungeCoords", 3); // world space: one continuous pattern over all blocks
                mat.SetFloat("_GrungeScale", grungeScale);
                mat.SetFloat("_GrungeStrength", grungeStrength);
                mat.SetFloat("_SpecStrength", 0f);
                mat.SetFloat("_RimStrength", 0.05f);
                mat.SetFloat("_FogAmount", 1f);
                mat.SetFloat("_Cull", doubleSided ? 0f : 2f);
                EditorUtility.SetDirty(mat);
                return mat;
            }

            var m = new Mats
            {
                stone = Env("Stone", RowStone, 0.7f, 0.4f),
                floor = Env("Flagstone", RowStone, 0.9f, 0.45f),
                ground = Env("Ground", RowGround, 0.25f, 0.35f, doubleSided: true),
                wood = Env("DeadWood", RowWood, 1.2f, 0.3f, doubleSided: true),
                iron = Env("Iron", RowSteel, 1.5f, 0.3f),
                fire = Env("Fire", RowEmber, 1f, 0f),
                moon = Env("Moon", RowBone, 0.35f, 0.3f),
                distant = Env("Distant", RowStone, 0.1f, 0f, doubleSided: true),
            };
            m.iron.SetFloat("_SpecStrength", 0.35f);
            m.fire.SetFloat("_Ambient", 0.85f);   // glows in the dark
            m.fire.SetFloat("_Exposure", 1.4f);
            m.fire.SetFloat("_FogAmount", 0.4f);
            m.moon.SetFloat("_Ambient", 1f);      // self-lit
            m.moon.SetFloat("_Exposure", 1.25f);
            m.moon.SetFloat("_FogAmount", 0f);    // the sky is not fogged
            m.moon.SetFloat("_GrungeCoords", 2);  // craters in object space
            return m;
        }

        // ------------------------------------------------------------------ helpers
        static float Smooth(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        /// <summary>Flat arena, low uneven hills around it, higher ground towards the horizon.</summary>
        public static float GroundHeight(float x, float z)
        {
            float r = new Vector2(x - ArenaCenter.x, z - ArenaCenter.z).magnitude;
            float hills = Mathf.PerlinNoise(x * 0.08f + 31.7f, z * 0.08f + 12.3f) * 1.4f
                        + Mathf.PerlinNoise(x * 0.31f + 5.1f, z * 0.31f + 77.2f) * 0.25f;
            float far = 2.5f + Mathf.PerlinNoise(x * 0.04f + 3.3f, z * 0.04f + 9.9f) * 3f;
            return -0.05f + Smooth(6.5f, 14f, r) * hills + Smooth(18f, 34f, r) * far;
        }

        static Vector3 OnGround(float x, float z, float yOffset = 0f) => new Vector3(x, GroundHeight(x, z) + yOffset, z);

        static float Rand(System.Random rng, float a, float b) => a + (float)rng.NextDouble() * (b - a);

        static GameObject Prim(PrimitiveType type, string name, Transform parent, Vector3 pos, Vector3 scale,
            Quaternion rot, Material mat, bool castShadows = true)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            go.transform.localScale = scale;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            if (!castShadows) r.shadowCastingMode = ShadowCastingMode.Off;
            return go;
        }

        static GameObject MeshObject(string name, Transform parent, Mesh mesh, Material mat, bool castShadows = true)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            if (!castShadows) r.shadowCastingMode = ShadowCastingMode.Off;
            return go;
        }

        static Mesh SaveMesh(Mesh mesh, string name)
        {
            mesh.name = name;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            string path = MeshFolder + "/" + name + ".asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        static Mesh BuildMesh(List<Vector3> verts, List<int> tris, string name)
        {
            var mesh = new Mesh();
            if (verts.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            return SaveMesh(mesh, name);
        }

        static Transform Group(Transform parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        // Tapered tube between two points (tree branches, stakes). Winding does not matter: materials are double-sided
        // and the shader flips the normal on back faces.
        static void AddTube(List<Vector3> v, List<int> t, Vector3 a, Vector3 b, float r0, float r1, int sides)
        {
            Vector3 dir = (b - a).normalized;
            Vector3 side = Vector3.Cross(dir, Mathf.Abs(dir.y) < 0.95f ? Vector3.up : Vector3.right).normalized;
            Vector3 up2 = Vector3.Cross(side, dir);
            int start = v.Count;
            for (int i = 0; i <= sides; i++)
            {
                float ang = i * Mathf.PI * 2f / sides;
                Vector3 o = side * Mathf.Cos(ang) + up2 * Mathf.Sin(ang);
                v.Add(a + o * r0);
                v.Add(b + o * r1);
            }
            for (int i = 0; i < sides; i++)
            {
                int k = start + i * 2;
                t.Add(k); t.Add(k + 1); t.Add(k + 2);
                t.Add(k + 1); t.Add(k + 3); t.Add(k + 2);
            }
        }

        static void AddCone(List<Vector3> v, List<int> t, Vector3 baseCenter, float radius, float height, int sides)
        {
            int apex = v.Count;
            v.Add(baseCenter + Vector3.up * height);
            int ring = v.Count;
            for (int i = 0; i < sides; i++)
            {
                float a = i * Mathf.PI * 2f / sides;
                v.Add(baseCenter + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius);
            }
            for (int i = 0; i < sides; i++)
            {
                t.Add(apex); t.Add(ring + (i + 1) % sides); t.Add(ring + i);
            }
        }

        // ------------------------------------------------------------------ ground
        static void BuildGround(Transform root, Mats m)
        {
            const float size = 90f;
            const int res = 150;
            var verts = new List<Vector3>((res + 1) * (res + 1));
            var tris = new List<int>(res * res * 6);
            for (int j = 0; j <= res; j++)
                for (int i = 0; i <= res; i++)
                {
                    float x = ArenaCenter.x - size / 2f + size * i / res;
                    float z = ArenaCenter.z - size / 2f + size * j / res;
                    verts.Add(new Vector3(x, GroundHeight(x, z), z));
                }
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    int k = j * (res + 1) + i;
                    tris.Add(k); tris.Add(k + res + 1); tris.Add(k + 1);
                    tris.Add(k + 1); tris.Add(k + res + 1); tris.Add(k + res + 2);
                }
            var ground = MeshObject("Ground", root, BuildMesh(verts, tris, "Env_Ground"), m.ground);
            ground.AddComponent<MeshCollider>().sharedMesh = ground.GetComponent<MeshFilter>().sharedMesh; // walkable
        }

        // ------------------------------------------------------------------ broken flagstone arena
        static void BuildFlagstones(Transform root, Mats m, System.Random rng)
        {
            var g = Group(root, "Flagstones");
            Prim(PrimitiveType.Cube, "Slab", g, ArenaCenter + new Vector3(0, -0.06f, 0), new Vector3(1.1f, 0.12f, 1.1f),
                Quaternion.Euler(0, 12, 0), m.floor);
            for (float r = 1.05f; r < ArenaRadius; r += 1.0f)
            {
                int count = Mathf.RoundToInt(2f * Mathf.PI * r / 1.0f);
                for (int i = 0; i < count; i++)
                {
                    if (rng.NextDouble() < 0.14 + 0.06 * (r / ArenaRadius)) continue; // missing, broken stones
                    float a = (i + Rand(rng, -0.08f, 0.08f)) / count * Mathf.PI * 2f;
                    var pos = ArenaCenter + new Vector3(Mathf.Cos(a) * r, -0.06f + Rand(rng, -0.025f, 0.02f), Mathf.Sin(a) * r);
                    var rot = Quaternion.Euler(Rand(rng, -2.5f, 2.5f), -a * Mathf.Rad2Deg + Rand(rng, -5f, 5f), Rand(rng, -2.5f, 2.5f));
                    float arc = 2f * Mathf.PI * r / count;
                    Prim(PrimitiveType.Cube, "Slab", g, pos, new Vector3(0.9f, 0.12f, arc * 0.92f), rot, m.floor);
                }
            }
        }

        // ------------------------------------------------------------------ ruined colonnade
        static void BuildColonnade(Transform root, Mats m, System.Random rng)
        {
            var g = Group(root, "Colonnade");
            const float ringRadius = 7.6f;
            const int count = 12;
            int fallenIndex = 7; // back-left
            for (int i = 0; i < count; i++)
            {
                float a = i / (float)count * Mathf.PI * 2f + 0.13f;
                var basePos = ArenaCenter + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * ringRadius;
                if (basePos.z > ArenaCenter.z + 4.0f) continue;                       // keep the camera side open
                if (basePos.z < -7f && Mathf.Abs(basePos.x - 0.7f) < 3.6f) continue;  // the gothic arch stands here
                basePos.y = GroundHeight(basePos.x, basePos.z);
                var p = Group(g, "Pillar_" + i);

                Prim(PrimitiveType.Cube, "Plinth", p, basePos + Vector3.up * 0.15f, new Vector3(1.25f, 0.5f, 1.25f),
                    Quaternion.Euler(0, Rand(rng, 0, 90), 0), m.stone);

                if (i == fallenIndex)
                {
                    // Fallen pillar: drums lying in a broken line, pointing inwards.
                    var inward = (ArenaCenter - basePos).normalized;
                    var across = Vector3.Cross(Vector3.up, inward);
                    for (int d = 0; d < 5; d++)
                    {
                        var pos = basePos + inward * (1.2f + d * 0.95f) + across * Rand(rng, -0.25f, 0.25f);
                        pos.y = GroundHeight(pos.x, pos.z) + 0.32f;
                        var rot = Quaternion.LookRotation(inward + across * Rand(rng, -0.3f, 0.3f)) * Quaternion.Euler(90f, 0f, 0f);
                        Prim(PrimitiveType.Cylinder, "FallenDrum", p, pos, new Vector3(0.72f, 0.44f, 0.72f), rot, m.stone);
                    }
                    continue;
                }

                // Standing pillar of stacked drums; most are broken off at random heights.
                bool intact = rng.NextDouble() < 0.3;
                int drums = intact ? 6 : 1 + rng.Next(5);
                float y = basePos.y + 0.4f;
                for (int d = 0; d < drums; d++)
                {
                    bool top = d == drums - 1 && !intact;
                    var rot = Quaternion.Euler(top ? Rand(rng, -9f, 9f) : Rand(rng, -1.5f, 1.5f), Rand(rng, 0, 360), top ? Rand(rng, -9f, 9f) : 0f);
                    var off = new Vector3(Rand(rng, -0.04f, 0.04f), 0f, Rand(rng, -0.04f, 0.04f));
                    float h = top ? Rand(rng, 0.35f, 0.8f) : 0.9f;
                    Prim(PrimitiveType.Cylinder, "Drum", p, new Vector3(basePos.x, y + h / 2f, basePos.z) + off,
                        new Vector3(0.78f, h / 2f, 0.78f), rot, m.stone);
                    y += h;
                }
                if (intact)
                    Prim(PrimitiveType.Cube, "Capital", p, new Vector3(basePos.x, y + 0.18f, basePos.z), new Vector3(1.15f, 0.36f, 1.15f),
                        Quaternion.Euler(0, Rand(rng, 0, 90), 0), m.stone);

                // Rubble around broken pillars.
                int rubble = intact ? 1 : 3 + rng.Next(4);
                for (int k = 0; k < rubble; k++)
                {
                    float ra = Rand(rng, 0, Mathf.PI * 2f), rr = Rand(rng, 0.8f, 2.0f);
                    var pos = basePos + new Vector3(Mathf.Cos(ra), 0, Mathf.Sin(ra)) * rr;
                    float s = Rand(rng, 0.2f, 0.55f);
                    pos.y = GroundHeight(pos.x, pos.z) + s * 0.3f;
                    Prim(PrimitiveType.Cube, "Rubble", p, pos, new Vector3(s, s * Rand(rng, 0.5f, 0.9f), s * Rand(rng, 0.7f, 1.3f)),
                        Quaternion.Euler(Rand(rng, -25, 25), Rand(rng, 0, 360), Rand(rng, -25, 25)), m.stone);
                }
            }
        }

        // ------------------------------------------------------------------ gothic arch (frames the moon)
        static void BuildArch(Transform root, Mats m, System.Random rng)
        {
            var g = Group(root, "Gothic Arch");
            const float cx = 0.7f, z = -9.0f, pierHalfGap = 2.2f, pierWidth = 1.3f, springY = 5.2f, depth = 1.3f;
            float xl = cx - pierHalfGap, xr = cx + pierHalfGap;
            float baseY = Mathf.Min(GroundHeight(xl, z), GroundHeight(xr, z)) - 0.3f;

            foreach (var x in new[] { xl, xr })
            {
                Prim(PrimitiveType.Cube, "Pier", g, new Vector3(x, (baseY + springY) / 2f, z), new Vector3(pierWidth, springY - baseY, depth),
                    Quaternion.identity, m.stone);
                Prim(PrimitiveType.Cube, "PierBase", g, new Vector3(x, baseY + 0.45f, z), new Vector3(pierWidth + 0.35f, 0.9f, depth + 0.35f),
                    Quaternion.identity, m.stone);
            }

            // Equilateral pointed arch: each half is an arc centred on the opposite spring point.
            float innerL = xl + pierWidth / 2f, innerR = xr - pierWidth / 2f;
            float span = innerR - innerL;
            const int blocksPerSide = 7;
            const float thickness = 0.75f;
            for (int side = 0; side < 2; side++)
            {
                var center = new Vector3(side == 0 ? innerR : innerL, springY, z);
                float a0 = side == 0 ? 180f : 0f, a1 = side == 0 ? 120f : 60f;
                for (int b = 0; b < blocksPerSide; b++)
                {
                    if (side == 1 && b == blocksPerSide - 2) continue; // one stone has fallen out
                    float u = (b + 0.5f) / blocksPerSide;
                    float ang = Mathf.Lerp(a0, a1, u) * Mathf.Deg2Rad;
                    float rMid = span + thickness / 2f;
                    var pos = center + new Vector3(Mathf.Cos(ang), Mathf.Sin(ang), 0f) * rMid;
                    float arcLen = Mathf.Abs(a1 - a0) * Mathf.Deg2Rad * rMid / blocksPerSide;
                    var rot = Quaternion.Euler(Rand(rng, -2, 2), Rand(rng, -2, 2), ang * Mathf.Rad2Deg - 90f);
                    Prim(PrimitiveType.Cube, "Voussoir", g, pos, new Vector3(arcLen * 0.97f, thickness, depth * 0.95f), rot, m.stone);
                }
            }
            float apexY = springY + span * Mathf.Sin(60f * Mathf.Deg2Rad) + thickness;
            Prim(PrimitiveType.Cube, "Keystone", g, new Vector3(cx, apexY, z), new Vector3(0.45f, 0.9f, depth * 1.05f),
                Quaternion.Euler(0, 0, 4f), m.stone);
            // The fallen voussoir lies at the foot of the arch.
            var fallen = new Vector3(cx + 1.0f, 0f, z + 1.4f);
            fallen.y = GroundHeight(fallen.x, fallen.z) + 0.2f;
            Prim(PrimitiveType.Cube, "FallenStone", g, fallen, new Vector3(0.9f, 0.7f, 1.1f), Quaternion.Euler(12, 35, 70), m.stone);
        }

        // ------------------------------------------------------------------ crumbling walls
        static void BuildWalls(Transform root, Mats m, System.Random rng)
        {
            var g = Group(root, "Ruined Walls");
            const float z = -9.4f, bw = 1.0f, bh = 0.6f, bd = 0.8f;
            foreach (var (x0, x1) in new[] { (-11f, -1.6f), (3.0f, 12f) })
            {
                for (float x = x0; x < x1; x += bw)
                {
                    float edge = Mathf.Min(x - x0, x1 - x) / 3f;  // walls crumble towards their ends
                    float h = (1.5f + 3.2f * Mathf.PerlinNoise(x * 0.35f + 4.4f, 1.7f)) * Mathf.Clamp01(edge + 0.35f);
                    int rows = Mathf.Max(1, Mathf.RoundToInt(h / bh));
                    float gy = GroundHeight(x, z) - 0.25f;
                    for (int row = 0; row < rows; row++)
                    {
                        if (row > 0 && rng.NextDouble() < 0.08) continue;
                        float stagger = (row % 2) * bw * 0.5f;
                        var pos = new Vector3(x + stagger + Rand(rng, -0.03f, 0.03f), gy + bh * (row + 0.5f), z + Rand(rng, -0.05f, 0.05f));
                        Prim(PrimitiveType.Cube, "Block", g, pos, new Vector3(bw * 0.97f, bh * 0.96f, bd),
                            Quaternion.Euler(Rand(rng, -1.5f, 1.5f), Rand(rng, -3, 3), Rand(rng, -1.5f, 1.5f)), m.stone);
                    }
                    if (rng.NextDouble() < 0.35) // fallen blocks in front of the wall
                    {
                        var pos = new Vector3(x + Rand(rng, -0.4f, 0.4f), 0f, z + Rand(rng, 0.8f, 2.2f));
                        pos.y = GroundHeight(pos.x, pos.z) + 0.2f;
                        Prim(PrimitiveType.Cube, "FallenBlock", g, pos, new Vector3(bw, bh, bd) * Rand(rng, 0.6f, 0.95f),
                            Quaternion.Euler(Rand(rng, -30, 30), Rand(rng, 0, 360), Rand(rng, -30, 30)), m.stone);
                    }
                }
            }
        }

        // ------------------------------------------------------------------ dead trees (strong silhouettes)
        static void Branch(List<Vector3> v, List<int> t, System.Random rng, Vector3 start, Vector3 dir, float len, float r, int depth)
        {
            Vector3 jitter() => new Vector3(Rand(rng, -1, 1), Rand(rng, -1, 1), Rand(rng, -1, 1));
            Vector3 mid = start + dir * len * 0.5f + jitter() * len * 0.08f;
            Vector3 dir2 = (dir + jitter() * 0.3f).normalized;
            Vector3 end = mid + dir2 * len * 0.5f;
            AddTube(v, t, start, mid, r, r * 0.85f, 7);
            AddTube(v, t, mid, end, r * 0.85f, r * 0.65f, 7);
            if (depth <= 0)
            {
                AddTube(v, t, end, end + dir2 * len * 0.35f, r * 0.65f, 0.004f, 5); // thin twig tip
                return;
            }
            int n = depth >= 3 ? 3 : 2 + rng.Next(2);
            for (int i = 0; i < n; i++)
            {
                Vector3 nd = (dir2 * 0.55f + jitter() * 0.85f + Vector3.up * 0.2f).normalized;
                Branch(v, t, rng, end, nd, len * Rand(rng, 0.55f, 0.75f), r * 0.6f, depth - 1);
            }
        }

        static void BuildTrees(Transform root, Mats m, System.Random rng)
        {
            var g = Group(root, "Dead Trees");
            var spots = new[]
            {
                new Vector2(-6.8f, -6.4f), new Vector2(8.8f, -5.6f), new Vector2(-10.5f, 1.2f),
                new Vector2(11.5f, 0.4f), new Vector2(-4.5f, -14f), new Vector2(6.5f, -15f), new Vector2(-16f, -9f),
            };
            for (int i = 0; i < spots.Length; i++)
            {
                var v = new List<Vector3>();
                var t = new List<int>();
                float height = Rand(rng, 4.5f, 7f);
                var lean = new Vector3(Rand(rng, -0.25f, 0.25f), 1f, Rand(rng, -0.25f, 0.25f)).normalized;
                Branch(v, t, rng, Vector3.down * 0.3f, lean, height * 0.55f, Rand(rng, 0.18f, 0.28f), 4);
                var go = MeshObject("DeadTree_" + i, g, BuildMesh(v, t, "Env_DeadTree_" + i), m.wood);
                go.transform.position = OnGround(spots[i].x, spots[i].y);
                go.transform.rotation = Quaternion.Euler(0f, Rand(rng, 0, 360), 0f);
            }
        }

        // ------------------------------------------------------------------ graves
        static void BuildGraves(Transform root, Mats m, System.Random rng)
        {
            var g = Group(root, "Graves");
            for (int i = 0; i < 16; i++)
            {
                bool left = i % 2 == 0;
                float x = (left ? -1f : 1f) * Rand(rng, 8.8f, 13f) + ArenaCenter.x;
                float z = Rand(rng, -8f, 3.5f);
                float h = Rand(rng, 0.8f, 1.4f);
                var gp = Group(g, "Grave_" + i);
                gp.position = OnGround(x, z, -0.15f);
                gp.rotation = Quaternion.Euler(Rand(rng, -14f, 14f), Rand(rng, -25f, 25f) + (left ? 90f : -90f), Rand(rng, -10f, 10f));
                Prim(PrimitiveType.Cube, "Stone", gp, new Vector3(0, h / 2f, 0), new Vector3(0.62f, h, 0.16f), Quaternion.identity, m.stone);
                if (rng.NextDouble() < 0.7) // rounded top
                    Prim(PrimitiveType.Cylinder, "Top", gp, new Vector3(0, h, 0), new Vector3(0.62f, 0.08f, 0.62f),
                        Quaternion.Euler(90f, 0f, 0f), m.stone);
                if (rng.NextDouble() < 0.3) // grave cross instead of / on top
                    Prim(PrimitiveType.Cube, "CrossBar", gp, new Vector3(0, h * 0.75f, 0), new Vector3(0.95f, 0.14f, 0.16f), Quaternion.identity, m.stone);
            }
        }

        // ------------------------------------------------------------------ braziers with flickering fire
        static void BuildBraziers(Transform root, Mats m)
        {
            var g = Group(root, "Braziers");
            foreach (var spot in new[] { new Vector2(-2.6f, -7.5f), new Vector2(4.0f, -7.5f) })
            {
                var b = Group(g, "Brazier");
                b.position = OnGround(spot.x, spot.y);
                for (int l = 0; l < 3; l++)
                {
                    float a = l * 120f;
                    var dir = Quaternion.Euler(0, a, 0) * Vector3.forward;
                    Prim(PrimitiveType.Cylinder, "Leg", b, dir * 0.22f + Vector3.up * 0.55f, new Vector3(0.07f, 0.58f, 0.07f),
                        Quaternion.AngleAxis(-12f, Vector3.Cross(Vector3.up, dir)), m.iron);
                }
                Prim(PrimitiveType.Cylinder, "Bowl", b, Vector3.up * 1.12f, new Vector3(0.85f, 0.1f, 0.85f), Quaternion.identity, m.iron);
                var flames = new List<Transform>();
                for (int f = 0; f < 4; f++)
                {
                    var off = Quaternion.Euler(0, f * 97f, 0) * Vector3.forward * (f == 0 ? 0f : 0.18f);
                    float s = f == 0 ? 0.42f : 0.28f;
                    var flame = Prim(PrimitiveType.Sphere, "Flame", b, Vector3.up * (1.3f + s * 0.6f) + off,
                        new Vector3(s, s * 2.1f, s), Quaternion.Euler(0, f * 40f, f * 7f), m.fire, castShadows: false);
                    Object.DestroyImmediate(flame.GetComponent<Collider>());
                    flames.Add(flame.transform);
                }
                var lightGo = new GameObject("Fire Light");
                lightGo.transform.SetParent(b, false);
                lightGo.transform.localPosition = Vector3.up * 1.9f;
                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Point;
                light.range = 8f;
                light.intensity = 3f;
                light.color = new Color(1f, 0.6f, 0.3f); // colour is ignored by the palette shader; only brightness counts
                light.shadows = LightShadows.None;
                var flicker = lightGo.AddComponent<TorchFlicker>();
                flicker.baseIntensity = 3f;
                flicker.flames = flames.ToArray();
            }
        }

        // ------------------------------------------------------------------ distant mountains and castle
        static void BuildDistantSilhouettes(Transform root, Mats m, System.Random rng)
        {
            var g = Group(root, "Distant Silhouettes");

            // Jagged mountain ridge ring.
            var v = new List<Vector3>();
            var t = new List<int>();
            const int seg = 120;
            for (int i = 0; i <= seg; i++)
            {
                float a = i / (float)seg * Mathf.PI * 2f;
                float r = 62f + 6f * Mathf.PerlinNoise(a * 2f, 3.1f);
                float h = 7f + 11f * Mathf.PerlinNoise(a * 3.3f, 8.8f) + (i % 7 == 3 ? Rand(rng, 2f, 7f) : 0f);
                var dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                v.Add(ArenaCenter + dir * r + Vector3.down * 4f);
                v.Add(ArenaCenter + dir * (r + 4f) + Vector3.up * h);
            }
            for (int i = 0; i < seg; i++)
            {
                int k = i * 2;
                t.Add(k); t.Add(k + 1); t.Add(k + 2);
                t.Add(k + 1); t.Add(k + 3); t.Add(k + 2);
            }
            MeshObject("Mountain Ridge", g, BuildMesh(v, t, "Env_MountainRidge"), m.distant, castShadows: false);

            // A ruined castle on the horizon: towers with spires.
            var cv = new List<Vector3>();
            var ct = new List<int>();
            var castle = new Vector3(-24f, 0f, -46f);
            castle.y = GroundHeight(castle.x, castle.z) - 1f;
            var towers = new[]
            {
                (off: new Vector3(0, 0, 0), w: 3.2f, h: 16f), (off: new Vector3(5.5f, 0, 1.5f), w: 2.4f, h: 21f),
                (off: new Vector3(-5f, 0, 2f), w: 2.6f, h: 12f), (off: new Vector3(10f, 0, -1f), w: 2.0f, h: 14f),
                (off: new Vector3(2.5f, 0, 6f), w: 4.5f, h: 9f),
            };
            foreach (var tw in towers)
            {
                var basePos = castle + tw.off;
                AddTube(cv, ct, basePos, basePos + Vector3.up * tw.h, tw.w / 2f, tw.w / 2f * 0.92f, 6);
                if (tw.h > 11f) AddCone(cv, ct, basePos + Vector3.up * tw.h, tw.w * 0.62f, tw.h * 0.45f, 6);
            }
            AddTube(cv, ct, castle + new Vector3(-5f, 4f, 2f), castle + new Vector3(10f, 4f, -1f), 2.2f, 2.2f, 4); // curtain wall
            MeshObject("Castle", g, BuildMesh(cv, ct, "Env_Castle"), m.distant, castShadows: false);
        }

        // ------------------------------------------------------------------ moon
        static void BuildMoon(Transform root, Mats m)
        {
            // Placed so it sits inside the gothic arch as seen from the test camera.
            var cam = Camera.main;
            var from = cam != null ? cam.transform.position : new Vector3(0.7f, 1.6f, 6f);
            var dir = (new Vector3(0.7f, 5.6f, -9f) - from).normalized;
            var moon = Prim(PrimitiveType.Sphere, "Moon", root, from + dir * 110f, Vector3.one * 13f, Quaternion.identity, m.moon, castShadows: false);
            Object.DestroyImmediate(moon.GetComponent<Collider>());
        }

        // ------------------------------------------------------------------ light, camera, fog
        static void SetUpLightCameraAndFog()
        {
            foreach (var light in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (light.type == LightType.Directional)
                {
                    // Low, raking moonlight from the side: long shadows, half-lit faces.
                    light.transform.rotation = Quaternion.Euler(32f, 122f, 0f);
                    light.intensity = 1.0f;
                    light.shadows = LightShadows.Soft;
                }

            var cam = Camera.main;
            if (cam != null)
            {
                cam.farClipPlane = 250f;
                ColorUtility.TryParseHtmlString(DitherTextureGenerator.DefaultSky, out var sky);
                cam.backgroundColor = sky;
                if (cam.GetComponent<DitherFog>() == null) cam.gameObject.AddComponent<DitherFog>();
            }
            DitherTextureGenerator.WritePaletteSet(); // refresh palette sky colours
        }
    }
}
