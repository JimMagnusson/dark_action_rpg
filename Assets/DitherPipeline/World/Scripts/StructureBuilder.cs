using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace DitherPipeline.World
{
    /// <summary>
    /// Builds a structure on its flattened site from primitives, seeded by the site, so the same site
    /// always looks the same. The spawn arena reuses the shape language of the hand-built test arena
    /// (flagstones, broken colonnade, gothic arch, braziers, graves).
    /// </summary>
    public static class StructureBuilder
    {
        struct Mats { public Material stone, floor, wood, iron, fire; }

        static float R(System.Random rng, float a, float b) => a + (float)rng.NextDouble() * (b - a);

        public static GameObject Build(StructureSite site, WorldGenSettings settings, Transform parent, Mesh[] deadTrees, bool forPreview)
        {
            var root = new GameObject(((StructureType)site.type) + " Site");
            root.transform.SetParent(parent, false);
            root.transform.localPosition = new Vector3(site.center.x, site.height, site.center.y);
            root.transform.localRotation = Quaternion.Euler(0f, site.yaw * Mathf.Rad2Deg, 0f);
            var m = new Mats
            {
                stone = settings.stoneMaterial, floor = settings.flagstoneMaterial != null ? settings.flagstoneMaterial : settings.stoneMaterial,
                wood = settings.woodMaterial, iron = settings.ironMaterial, fire = settings.fireMaterial,
            };
            var rng = new System.Random((int)site.seed);
            var t = root.transform;
            switch ((StructureType)site.type)
            {
                case StructureType.Arena: Arena(t, m, rng, deadTrees); break;
                case StructureType.Graveyard: Graveyard(t, m, rng, deadTrees); break;
                case StructureType.ChapelRuin: Chapel(t, m, rng); break;
                default: StoneCircle(t, m, rng); break;
            }
            if (!forPreview)
            {
                // Static-batch everything except the flickering flames, which TorchFlicker animates.
                var still = new List<GameObject>();
                foreach (var r in root.GetComponentsInChildren<MeshRenderer>())
                    if (r.sharedMaterial != m.fire) still.Add(r.gameObject);
                StaticBatchingUtility.Combine(still.ToArray(), root);
            }
            return root;
        }

        // ------------------------------------------------------------------ helpers
        static GameObject Prim(PrimitiveType type, Transform parent, Vector3 pos, Vector3 scale, Quaternion rot, Material mat,
                               bool collider = true, bool castShadows = true)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = type.ToString();
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            go.transform.localScale = scale;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            if (!castShadows) r.shadowCastingMode = ShadowCastingMode.Off;
            if (!collider) DestroyCollider(go);
            return go;
        }

        static void DestroyCollider(GameObject go)
        {
            var c = go.GetComponent<Collider>();
            if (c == null) return;
            if (Application.isPlaying) Object.Destroy(c); else Object.DestroyImmediate(c);
        }

        static Transform Group(Transform parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        static void Brazier(Transform parent, Vector3 pos, Mats m)
        {
            var b = Group(parent, "Brazier");
            b.localPosition = pos;
            for (int l = 0; l < 3; l++)
            {
                var dir = Quaternion.Euler(0, l * 120f, 0) * Vector3.forward;
                Prim(PrimitiveType.Cylinder, b, dir * 0.22f + Vector3.up * 0.55f, new Vector3(0.07f, 0.58f, 0.07f),
                    Quaternion.AngleAxis(-12f, Vector3.Cross(Vector3.up, dir)), m.iron, collider: false);
            }
            Prim(PrimitiveType.Cylinder, b, Vector3.up * 1.12f, new Vector3(0.85f, 0.1f, 0.85f), Quaternion.identity, m.iron);
            var flames = new List<Transform>();
            for (int f = 0; f < 4; f++)
            {
                var off = Quaternion.Euler(0, f * 97f, 0) * Vector3.forward * (f == 0 ? 0f : 0.18f);
                float s = f == 0 ? 0.42f : 0.28f;
                var flame = Prim(PrimitiveType.Sphere, b, Vector3.up * (1.3f + s * 0.6f) + off, new Vector3(s, s * 2.1f, s),
                    Quaternion.Euler(0, f * 40f, f * 7f), m.fire, collider: false, castShadows: false);
                flames.Add(flame.transform);
            }
            var lightGo = new GameObject("Fire Light");
            lightGo.transform.SetParent(b, false);
            lightGo.transform.localPosition = Vector3.up * 1.9f;
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 8f;
            light.intensity = 3f;
            light.color = new Color(1f, 0.6f, 0.3f);
            light.shadows = LightShadows.None;
            var flicker = lightGo.AddComponent<TorchFlicker>();
            flicker.baseIntensity = 3f;
            flicker.flames = flames.ToArray();
        }

        static void Grave(Transform parent, Vector3 pos, float yawDeg, Mats m, System.Random rng)
        {
            float h = R(rng, 0.8f, 1.4f);
            var g = Group(parent, "Grave");
            g.localPosition = pos + Vector3.down * 0.15f;
            g.localRotation = Quaternion.Euler(R(rng, -12f, 12f), yawDeg + R(rng, -15f, 15f), R(rng, -9f, 9f));
            Prim(PrimitiveType.Cube, g, new Vector3(0, h / 2f, 0), new Vector3(0.62f, h, 0.16f), Quaternion.identity, m.stone);
            if (rng.NextDouble() < 0.7)
                Prim(PrimitiveType.Cylinder, g, new Vector3(0, h, 0), new Vector3(0.62f, 0.08f, 0.62f), Quaternion.Euler(90f, 0f, 0f), m.stone, collider: false);
            if (rng.NextDouble() < 0.3)
                Prim(PrimitiveType.Cube, g, new Vector3(0, h * 0.75f, 0), new Vector3(0.95f, 0.14f, 0.16f), Quaternion.identity, m.stone, collider: false);
        }

        static void DeadTree(Transform parent, Vector3 pos, Mesh[] trees, Mats m, System.Random rng)
        {
            if (trees == null || trees.Length == 0 || m.wood == null) return;
            var go = new GameObject("Dead Tree");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(0, R(rng, 0, 360), 0);
            go.AddComponent<MeshFilter>().sharedMesh = trees[rng.Next(trees.Length)];
            go.AddComponent<MeshRenderer>().sharedMaterial = m.wood;
            var cap = go.AddComponent<CapsuleCollider>();
            cap.radius = 0.25f; cap.height = 4f; cap.center = Vector3.up * 2f;
        }

        static void WallRun(Transform parent, Vector3 from, Vector3 to, float maxHeight, Mats m, System.Random rng)
        {
            const float bw = 1.0f, bh = 0.6f, bd = 0.8f;
            Vector3 dir = (to - from);
            float len = dir.magnitude;
            dir /= len;
            var rot = Quaternion.LookRotation(Vector3.Cross(dir, Vector3.up));
            float noiseOff = R(rng, 0f, 100f);
            for (float d = 0f; d < len; d += bw)
            {
                float edge = Mathf.Min(d, len - d) / 3f;
                float h = (0.8f + (maxHeight - 0.8f) * Mathf.PerlinNoise(d * 0.35f + noiseOff, 1.7f)) * Mathf.Clamp01(edge + 0.35f);
                int rows = Mathf.Max(1, Mathf.RoundToInt(h / bh));
                for (int row = 0; row < rows; row++)
                {
                    if (row > 0 && rng.NextDouble() < 0.1) continue;
                    float stagger = (row % 2) * bw * 0.5f;
                    var pos = from + dir * Mathf.Min(d + stagger, len - bw * 0.5f) + Vector3.up * (bh * (row + 0.5f) - 0.25f);
                    Prim(PrimitiveType.Cube, parent, pos, new Vector3(bw * 0.97f, bh * 0.96f, bd),
                        rot * Quaternion.Euler(R(rng, -1.5f, 1.5f), 90f + R(rng, -3, 3), R(rng, -1.5f, 1.5f)), m.stone);
                }
                if (rng.NextDouble() < 0.3)
                {
                    var side = Vector3.Cross(Vector3.up, dir) * (rng.NextDouble() < 0.5 ? -1f : 1f);
                    var pos = from + dir * d + side * R(rng, 0.8f, 2f) + Vector3.up * 0.15f;
                    Prim(PrimitiveType.Cube, parent, pos, new Vector3(bw, bh, bd) * R(rng, 0.6f, 0.95f),
                        Quaternion.Euler(R(rng, -30, 30), R(rng, 0, 360), R(rng, -30, 30)), m.stone);
                }
            }
        }

        static void GothicArch(Transform parent, Vector3 center, Mats m, System.Random rng)
        {
            var g = Group(parent, "Gothic Arch");
            g.localPosition = center;
            const float pierHalfGap = 2.2f, pierWidth = 1.3f, springY = 5.2f, depth = 1.3f;
            foreach (var x in new[] { -pierHalfGap, pierHalfGap })
            {
                Prim(PrimitiveType.Cube, g, new Vector3(x, springY / 2f - 0.15f, 0), new Vector3(pierWidth, springY + 0.3f, depth), Quaternion.identity, m.stone);
                Prim(PrimitiveType.Cube, g, new Vector3(x, 0.3f, 0), new Vector3(pierWidth + 0.35f, 0.9f, depth + 0.35f), Quaternion.identity, m.stone);
            }
            float innerL = -pierHalfGap + pierWidth / 2f, innerR = pierHalfGap - pierWidth / 2f;
            float span = innerR - innerL;
            const int blocksPerSide = 7;
            const float thickness = 0.75f;
            int missing = rng.Next(blocksPerSide);
            for (int side = 0; side < 2; side++)
            {
                var c = new Vector3(side == 0 ? innerR : innerL, springY, 0f);
                float a0 = side == 0 ? 180f : 0f, a1 = side == 0 ? 120f : 60f;
                for (int b = 0; b < blocksPerSide; b++)
                {
                    if (side == 1 && b == missing && b > 1) continue;
                    float u = (b + 0.5f) / blocksPerSide;
                    float ang = Mathf.Lerp(a0, a1, u) * Mathf.Deg2Rad;
                    float rMid = span + thickness / 2f;
                    var pos = c + new Vector3(Mathf.Cos(ang), Mathf.Sin(ang), 0f) * rMid;
                    float arcLen = Mathf.Abs(a1 - a0) * Mathf.Deg2Rad * rMid / blocksPerSide;
                    Prim(PrimitiveType.Cube, g, pos, new Vector3(arcLen * 0.97f, thickness, depth * 0.95f),
                        Quaternion.Euler(R(rng, -2, 2), R(rng, -2, 2), ang * Mathf.Rad2Deg - 90f), m.stone);
                }
            }
            float apexY = springY + span * Mathf.Sin(60f * Mathf.Deg2Rad) + thickness;
            Prim(PrimitiveType.Cube, g, new Vector3(0, apexY, 0), new Vector3(0.45f, 0.9f, depth * 1.05f), Quaternion.Euler(0, 0, 4f), m.stone);
        }

        // ------------------------------------------------------------------ structure types
        static void Arena(Transform root, Mats m, System.Random rng, Mesh[] trees)
        {
            const float arenaRadius = 5.6f;
            var floor = Group(root, "Flagstones");
            Prim(PrimitiveType.Cube, floor, new Vector3(0, -0.06f, 0), new Vector3(1.1f, 0.12f, 1.1f), Quaternion.Euler(0, 12, 0), m.floor);
            for (float r = 1.05f; r < arenaRadius; r += 1.0f)
            {
                int count = Mathf.RoundToInt(2f * Mathf.PI * r);
                for (int i = 0; i < count; i++)
                {
                    if (rng.NextDouble() < 0.14 + 0.06 * (r / arenaRadius)) continue;
                    float a = (i + R(rng, -0.08f, 0.08f)) / count * Mathf.PI * 2f;
                    var pos = new Vector3(Mathf.Cos(a) * r, -0.06f + R(rng, -0.025f, 0.02f), Mathf.Sin(a) * r);
                    var rot = Quaternion.Euler(R(rng, -2.5f, 2.5f), -a * Mathf.Rad2Deg + R(rng, -5f, 5f), R(rng, -2.5f, 2.5f));
                    float arc = 2f * Mathf.PI * r / count;
                    Prim(PrimitiveType.Cube, floor, pos, new Vector3(0.9f, 0.12f, arc * 0.92f), rot, m.floor);
                }
            }

            // Broken colonnade, open towards +Z (the approach), arch and walls at -Z.
            var col = Group(root, "Colonnade");
            const float ringRadius = 7.6f;
            for (int i = 0; i < 12; i++)
            {
                float a = i / 12f * Mathf.PI * 2f + 0.13f;
                var basePos = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * ringRadius;
                if (basePos.z > 4f) continue;
                if (basePos.z < -6f && Mathf.Abs(basePos.x) < 3.6f) continue;
                var p = Group(col, "Pillar");
                Prim(PrimitiveType.Cube, p, basePos + Vector3.up * 0.15f, new Vector3(1.25f, 0.5f, 1.25f), Quaternion.Euler(0, R(rng, 0, 90), 0), m.stone);
                bool intact = rng.NextDouble() < 0.3;
                int drums = intact ? 6 : 1 + rng.Next(5);
                float y = 0.4f;
                for (int d = 0; d < drums; d++)
                {
                    bool top = d == drums - 1 && !intact;
                    float h = top ? R(rng, 0.35f, 0.8f) : 0.9f;
                    Prim(PrimitiveType.Cylinder, p, basePos + new Vector3(R(rng, -0.04f, 0.04f), y + h / 2f, R(rng, -0.04f, 0.04f)),
                        new Vector3(0.78f, h / 2f, 0.78f),
                        Quaternion.Euler(top ? R(rng, -9f, 9f) : 0f, R(rng, 0, 360), top ? R(rng, -9f, 9f) : 0f), m.stone);
                    y += h;
                }
                if (intact)
                    Prim(PrimitiveType.Cube, p, basePos + Vector3.up * (y + 0.18f), new Vector3(1.15f, 0.36f, 1.15f), Quaternion.Euler(0, R(rng, 0, 90), 0), m.stone);
                for (int k = 0, rubble = intact ? 1 : 3 + rng.Next(4); k < rubble; k++)
                {
                    float ra = R(rng, 0, Mathf.PI * 2f), rr = R(rng, 0.8f, 2.0f);
                    float s = R(rng, 0.2f, 0.55f);
                    Prim(PrimitiveType.Cube, p, basePos + new Vector3(Mathf.Cos(ra) * rr, s * 0.3f, Mathf.Sin(ra) * rr),
                        new Vector3(s, s * R(rng, 0.5f, 0.9f), s * R(rng, 0.7f, 1.3f)),
                        Quaternion.Euler(R(rng, -25, 25), R(rng, 0, 360), R(rng, -25, 25)), m.stone);
                }
            }

            GothicArch(root, new Vector3(0f, 0f, -7.8f), m, rng);
            var walls = Group(root, "Ruined Walls");
            WallRun(walls, new Vector3(-12f, 0f, -8.2f), new Vector3(-2.8f, 0f, -8.2f), 4.7f, m, rng);
            WallRun(walls, new Vector3(2.8f, 0f, -8.2f), new Vector3(12f, 0f, -8.2f), 4.7f, m, rng);

            Brazier(root, new Vector3(-3.2f, 0f, -6.4f), m);
            Brazier(root, new Vector3(3.2f, 0f, -6.4f), m);

            var graves = Group(root, "Graves");
            for (int i = 0; i < 14; i++)
            {
                bool left = i % 2 == 0;
                Grave(graves, new Vector3((left ? -1f : 1f) * R(rng, 9f, 13f), 0f, R(rng, -6.5f, 4.5f)), left ? 90f : -90f, m, rng);
            }
            DeadTree(root, new Vector3(-7.5f, 0f, -5.5f), trees, m, rng);
            DeadTree(root, new Vector3(9.5f, 0f, -4.5f), trees, m, rng);
        }

        static void Graveyard(Transform root, Mats m, System.Random rng, Mesh[] trees)
        {
            float half = R(rng, 7f, 9.5f);
            // Iron fence of posts with a gate gap at +Z.
            var fence = Group(root, "Fence");
            for (float d = -half; d <= half; d += 0.9f)
            {
                foreach (var p in new[] { new Vector3(d, 0, -half), new Vector3(d, 0, half), new Vector3(-half, 0, d), new Vector3(half, 0, d) })
                {
                    if (p.z > half - 0.1f && Mathf.Abs(p.x) < 1.4f) continue;   // gate
                    if (rng.NextDouble() < 0.12) continue;                      // missing posts
                    float h = R(rng, 1.1f, 1.5f);
                    Prim(PrimitiveType.Cube, fence, p + Vector3.up * (h / 2f - 0.1f), new Vector3(0.07f, h, 0.07f),
                        Quaternion.Euler(R(rng, -7, 7), 0, R(rng, -7, 7)), m.iron, collider: false);
                }
            }
            // Fence colliders: one box per side (minus the gate).
            foreach (var (c, s) in new[]
            {
                (new Vector3(0, 0.6f, -half), new Vector3(half * 2f, 1.2f, 0.15f)),
                (new Vector3(-half, 0.6f, 0), new Vector3(0.15f, 1.2f, half * 2f)),
                (new Vector3(half, 0.6f, 0), new Vector3(0.15f, 1.2f, half * 2f)),
                (new Vector3(-(half + 1.4f) / 2f, 0.6f, half), new Vector3(half - 1.4f, 1.2f, 0.15f)),
                (new Vector3((half + 1.4f) / 2f, 0.6f, half), new Vector3(half - 1.4f, 1.2f, 0.15f)),
            })
            {
                var go = new GameObject("Fence Collider");
                go.transform.SetParent(fence, false);
                go.transform.localPosition = c;
                go.AddComponent<BoxCollider>().size = s;
            }

            var graves = Group(root, "Graves");
            for (float z = -half + 1.5f; z < half - 1.5f; z += R(rng, 1.8f, 2.3f))
                for (float x = -half + 1.3f; x < half - 1.3f; x += R(rng, 1.3f, 1.7f))
                {
                    if (Mathf.Abs(x) < 1.1f) continue;           // central aisle
                    if (rng.NextDouble() < 0.25) continue;
                    Grave(graves, new Vector3(x + R(rng, -0.2f, 0.2f), 0, z), 0f, m, rng);
                }

            if (rng.NextDouble() < 0.6)
            {
                // Crypt at the back.
                var crypt = Group(root, "Crypt");
                crypt.localPosition = new Vector3(0, 0, -half + 2.2f);
                Prim(PrimitiveType.Cube, crypt, new Vector3(0, 1.2f, 0), new Vector3(3f, 2.4f, 2.6f), Quaternion.identity, m.stone);
                Prim(PrimitiveType.Cube, crypt, new Vector3(0, 2.7f, 0), new Vector3(3.4f, 0.4f, 3f), Quaternion.identity, m.stone);
                Prim(PrimitiveType.Cube, crypt, new Vector3(0, 0.9f, 1.31f), new Vector3(1f, 1.7f, 0.05f), Quaternion.identity, m.iron, collider: false);
            }
            DeadTree(root, new Vector3(R(rng, -half, half) * 0.6f, 0, R(rng, -half, half) * 0.6f), trees, m, rng);
            if (rng.NextDouble() < 0.5) Brazier(root, new Vector3(1.6f, 0, half + 1.2f), m);
        }

        static void Chapel(Transform root, Mats m, System.Random rng)
        {
            float halfW = R(rng, 3.5f, 4.5f), halfL = R(rng, 6f, 8f);
            float wallH = R(rng, 3.5f, 6f);
            var walls = Group(root, "Walls");
            WallRun(walls, new Vector3(-halfW, 0, -halfL), new Vector3(-halfW, 0, halfL), wallH, m, rng);
            WallRun(walls, new Vector3(halfW, 0, -halfL), new Vector3(halfW, 0, halfL), wallH, m, rng);
            WallRun(walls, new Vector3(-halfW, 0, -halfL), new Vector3(halfW, 0, -halfL), wallH * 1.2f, m, rng);
            WallRun(walls, new Vector3(-halfW, 0, halfL), new Vector3(-2.9f, 0, halfL), wallH, m, rng);
            WallRun(walls, new Vector3(2.9f, 0, halfL), new Vector3(halfW, 0, halfL), wallH, m, rng);
            GothicArch(root, new Vector3(0, 0, halfL), m, rng);

            // Broken floor and altar.
            var floor = Group(root, "Floor");
            for (float z = -halfL + 0.6f; z < halfL - 0.4f; z += 1.1f)
                for (float x = -halfW + 0.6f; x < halfW - 0.4f; x += 1.1f)
                    if (rng.NextDouble() > 0.3)
                        Prim(PrimitiveType.Cube, floor, new Vector3(x, -0.05f, z), new Vector3(1f, 0.12f, 1f),
                            Quaternion.Euler(R(rng, -2, 2), R(rng, -4, 4), R(rng, -2, 2)), m.floor);
            Prim(PrimitiveType.Cube, root, new Vector3(0, 0.5f, -halfL + 1.6f), new Vector3(2.2f, 1f, 1f), Quaternion.identity, m.stone);
            if (rng.NextDouble() < 0.7)
            {
                Brazier(root, new Vector3(-1.8f, 0, -halfL + 2.6f), m);
                Brazier(root, new Vector3(1.8f, 0, -halfL + 2.6f), m);
            }
            // Fallen pillars along the nave.
            for (int i = 0, n = 2 + rng.Next(3); i < n; i++)
            {
                var basePos = new Vector3(R(rng, -1.5f, 1.5f), 0.35f, R(rng, -halfL + 3f, halfL - 2f));
                var rot = Quaternion.Euler(90f, R(rng, 0, 360), 0f);
                Prim(PrimitiveType.Cylinder, root, basePos, new Vector3(0.7f, R(rng, 0.8f, 1.6f), 0.7f), rot, m.stone);
            }
        }

        static void StoneCircle(Transform root, Mats m, System.Random rng)
        {
            int count = 7 + rng.Next(5);
            float radius = R(rng, 5.5f, 7.5f);
            for (int i = 0; i < count; i++)
            {
                float a = i / (float)count * Mathf.PI * 2f + R(rng, -0.08f, 0.08f);
                var pos = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius;
                float h = R(rng, 2.2f, 3.8f);
                if (rng.NextDouble() < 0.2)
                {
                    // Fallen stone.
                    Prim(PrimitiveType.Cube, root, pos + Vector3.up * 0.4f, new Vector3(1.1f, 0.8f, h),
                        Quaternion.Euler(R(rng, -8, 8), -a * Mathf.Rad2Deg + R(rng, -30, 30), R(rng, -8, 8)), m.stone);
                    continue;
                }
                Prim(PrimitiveType.Cube, root, pos + Vector3.up * (h / 2f - 0.3f), new Vector3(R(rng, 0.9f, 1.4f), h, R(rng, 0.5f, 0.8f)),
                    Quaternion.Euler(R(rng, -7, 7), -a * Mathf.Rad2Deg + 90f + R(rng, -10, 10), R(rng, -7, 7)), m.stone);
            }
            Prim(PrimitiveType.Cube, root, new Vector3(0, 0.35f, 0), new Vector3(2.2f, 0.7f, 1.2f), Quaternion.Euler(0, R(rng, 0, 180), 0), m.stone);
            if (rng.NextDouble() < 0.6) Brazier(root, new Vector3(0, 0, 2.2f), m);
        }
    }
}
