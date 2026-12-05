using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DitherPipeline.World;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Tools > Dither Pipeline > Abyss > ...
    ///   Create Abyss Scene       : settings asset + materials + a scene with player, camera, streamer
    ///   Build Edit-Mode Preview  : generates the octree around the player into the open scene (not saved)
    /// Batch: Unity.exe -batchmode -projectPath ... -executeMethod DitherPipeline.Editor.AbyssSetup.BatchCheck -worldOut C:/dir -quit
    /// The procedural forest world (World/ProceduralWorld.unity) is separate and untouched.
    /// </summary>
    public static class AbyssSetup
    {
        public const string Folder = "Assets/DitherPipeline/World/Abyss";
        public const string SettingsPath = Folder + "/AbyssSettings.asset";
        public const string ScenePath = Folder + "/Abyss.unity";
        const string MatFolder = "Assets/DitherPipeline/Materials";

        [MenuItem("Tools/Dither Pipeline/Abyss/Create Abyss Scene")]
        public static void CreateSceneMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            CreateScene(EnsureAssets());
            Debug.Log("[Abyss] Scene created: " + ScenePath + ". Press Play. Tools > Dither Pipeline > Abyss > Abyss Map shows the layout and cross-sections.");
        }

        [MenuItem("Tools/Dither Pipeline/Abyss/Build Edit-Mode Preview")]
        public static void BuildPreviewMenu()
        {
            var streamer = UnityEngine.Object.FindFirstObjectByType<AbyssStreamer>();
            if (streamer == null) { Debug.LogError("[Abyss] No AbyssStreamer in the open scene."); return; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var root = streamer.BuildEditorPreview();
            Debug.Log($"[Abyss] Preview built in {sw.ElapsedMilliseconds} ms (not saved with the scene).");
            if (root != null) Selection.activeGameObject = root;
        }

        [MenuItem("Tools/Dither Pipeline/Abyss/Clear Edit-Mode Preview")]
        public static void ClearPreviewMenu() => AbyssStreamer.ClearEditorPreview();

        [MenuItem("Tools/Dither Pipeline/Abyss/Re-bake Exposure")]
        public static void RebakeMenu()
        {
            var s = EnsureAssets();
            var path = AbyssExposure.CachePath(s);
            if (File.Exists(path)) File.Delete(path);
            using var e = AbyssExposure.BakeOrLoad(s);
            Debug.Log($"[Abyss] Exposure baked in {e.bakeMs:0} ms -> {path}");
        }

        // ------------------------------------------------------------------ assets
        public static AbyssSettings EnsureAssets()
        {
            Directory.CreateDirectory(Folder);
            var settings = AssetDatabase.LoadAssetAtPath<AbyssSettings>(SettingsPath);
            if (settings == null)
            {
                settings = ScriptableObject.CreateInstance<AbyssSettings>();
                AssetDatabase.CreateAsset(settings, SettingsPath);
            }
            var shader = Shader.Find(DitherTestSceneBuilder.ShaderName);
            var ramp = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.RampPath);
            var noise = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.NoisePath);
            var grunge = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.GrungePath);
            var terrain = DitherTestSceneBuilder.GetMaterial("Abyss_Terrain_Dither", shader, ramp, noise, grunge);
            terrain.SetFloat("_IdSource", 1);         // palette row from vertex colour R
            terrain.SetFloat("_CavitySource", 1);     // cavity = local occlusion x sky exposure, vertex colour G
            terrain.SetFloat("_CavityStrength", 0.45f);
            terrain.SetFloat("_GrungeCoords", 3);
            terrain.SetFloat("_GrungeScale", 0.18f);
            terrain.SetFloat("_GrungeStrength", 0.35f);
            terrain.SetFloat("_WearFromVertexB", 0);
            terrain.SetFloat("_SpecStrength", 0f);
            terrain.SetFloat("_RimStrength", 0.05f);
            terrain.SetFloat("_FogAmount", 1f);
            terrain.SetFloat("_Cull", 0f);
            terrain.enableInstancing = true;
            EditorUtility.SetDirty(terrain);
            settings.terrainMaterial = terrain;
            if (settings.waterMaterial == null)
                settings.waterMaterial = AssetDatabase.LoadAssetAtPath<Material>(MatFolder + "/World_Water_Dither.mat");

            // Scatter layers reuse the forest world's materials (stone, dead wood, pine needles).
            if (settings.layers == null || settings.layers.Count == 0) settings.ResetLayers();
            Material Load(string n) => AssetDatabase.LoadAssetAtPath<Material>(MatFolder + "/" + n + ".mat");
            var stone = Load("Env_Stone_Dither") ?? terrain;
            var wood = Load("Env_DeadWood_Dither") ?? stone;
            var needles = Load("World_PineNeedles_Dither") ?? wood;
            foreach (var m in new[] { stone, wood, needles }) if (m != null && !m.enableInstancing) { m.enableInstancing = true; EditorUtility.SetDirty(m); }
            foreach (var L in settings.layers)
            {
                if (L.meshKind == ProceduralMeshKind.Custom && L.materials != null && L.materials.Length > 0) continue;
                L.materials = L.meshKind switch
                {
                    ProceduralMeshKind.Pine => new[] { wood, needles },
                    ProceduralMeshKind.DeadTree or ProceduralMeshKind.DeadBush or ProceduralMeshKind.Stump or ProceduralMeshKind.HangingRoots => new[] { wood },
                    _ => new[] { stone },
                };
            }
            if (settings.grassMaterial == null) settings.grassMaterial = Load("World_Grass_Dither");

            // Waterfall and mist: RampLit with dithered alpha from a generated, tileable texture.
            var mistTex = EnsureTexture(Folder + "/Abyss_Mist.png", 256, 256, MistAlpha);
            var fallTex = EnsureTexture(Folder + "/Abyss_Waterfall.png", 64, 256, WaterfallAlpha);
            settings.mistMaterial = AlphaMaterial("Abyss_Mist_Dither", shader, ramp, noise, grunge, mistTex, 14, 0.75f, 0.5f);
            settings.waterfallMaterial = AlphaMaterial("Abyss_Waterfall_Dither", shader, ramp, noise, grunge, fallTex, 2, 0.6f, 0.45f);
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            return settings;
        }

        static Material AlphaMaterial(string name, Shader shader, Texture2D ramp, Texture2D noise, Texture2D grunge, Texture2D tex, int row, float ambient, float cutoff)
        {
            var m = DitherTestSceneBuilder.GetMaterial(name, shader, ramp, noise, grunge);
            m.SetFloat("_IdSource", 0);
            m.SetFloat("_RampRow", row);
            m.SetTexture("_BaseMap", tex);
            m.SetFloat("_AlphaClip", 1f);
            m.SetFloat("_DitherAlpha", 1f);
            m.SetFloat("_Cutoff", cutoff);
            m.SetFloat("_Ambient", ambient);
            m.SetFloat("_Exposure", 1f);
            m.SetFloat("_GrungeStrength", 0f);
            m.SetFloat("_SpecStrength", 0f);
            m.SetFloat("_RimStrength", 0f);
            m.SetFloat("_CavitySource", 0);
            m.SetFloat("_FogAmount", 1f);
            m.SetFloat("_Cull", 0f);
            m.EnableKeyword("_ALPHACLIP_ON");
            EditorUtility.SetDirty(m);
            return m;
        }

        // ------------------------------------------------------------------ generated textures
        static Texture2D EnsureTexture(string path, int w, int h, Func<float, float, float> alpha)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    px[y * w + x] = new Color32(255, 255, 255, (byte)Mathf.Clamp(Mathf.RoundToInt(alpha(x / (float)w, y / (float)h) * 255f), 0, 255));
            tex.SetPixels32(px);
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(path) is TextureImporter imp)
            {
                imp.alphaIsTransparency = true;
                imp.wrapMode = TextureWrapMode.Repeat;
                imp.filterMode = FilterMode.Bilinear;
                imp.mipmapEnabled = false;
                imp.textureCompression = TextureImporterCompression.Uncompressed;
                imp.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        /// <summary>Tileable value noise on a period-sized lattice.</summary>
        static float Tile(float u, float v, int period, int seed)
        {
            float x = u * period, y = v * period;
            int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
            float fx = x - x0, fy = y - y0;
            fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
            float H(int i, int j)
            {
                i = ((i % period) + period) % period; j = ((j % period) + period) % period;
                uint h = WorldHash.Hash(i, j, (uint)seed, 0x77u);
                return WorldHash.ToFloat01(h);
            }
            return Mathf.Lerp(Mathf.Lerp(H(x0, y0), H(x0 + 1, y0), fx), Mathf.Lerp(H(x0, y0 + 1), H(x0 + 1, y0 + 1), fx), fy);
        }

        static float MistAlpha(float u, float v)
        {
            float n = Tile(u, v, 4, 1) * 0.5f + Tile(u, v, 8, 2) * 0.3f + Tile(u, v, 16, 3) * 0.2f;
            return Mathf.SmoothStep(0.25f, 0.85f, n);
        }

        static float WaterfallAlpha(float u, float v)
        {
            // Vertical streaks: noise stretched along v, brighter in the middle of the sheet.
            float streak = Tile(u, v * 0.125f, 16, 4) * 0.6f + Tile(u, v * 0.25f, 32, 5) * 0.4f;
            float centre = 1f - Mathf.Abs(u - 0.5f) * 0.6f;
            return Mathf.Clamp01(Mathf.SmoothStep(0.2f, 0.75f, streak) * centre + 0.1f);
        }

        // ------------------------------------------------------------------ scene
        public static Scene CreateScene(AbyssSettings settings)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (settings == null || !settings) settings = AssetDatabase.LoadAssetAtPath<AbyssSettings>(SettingsPath);
            RenderSettings.skybox = null;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.2f, 0.2f, 0.22f);

            var lightGo = new GameObject("Moonlight");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1f;
            light.shadows = LightShadows.Soft;
            lightGo.transform.rotation = Quaternion.Euler(38f, 140f, 0f);

            var world = new GameObject("Abyss");
            var streamer = world.AddComponent<AbyssStreamer>();
            streamer.settings = settings;
            world.AddComponent<AbyssNavMesh>();
            world.AddComponent<AbyssStats>();
            streamer.GetSpawn(out var spawnPos, out var spawnRot);

            GameObject player;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/DitherPipeline/Player.prefab");
            if (prefab != null && prefab.GetComponent<PlayerController>() != null)
                player = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            else
            {
                player = new GameObject("Player");
                var cc = player.AddComponent<CharacterController>();
                cc.height = 1.9f; cc.center = new Vector3(0, 0.95f, 0); cc.radius = 0.35f;
                player.AddComponent<PlayerController>();
            }
            player.name = "Player";
            player.transform.SetPositionAndRotation(spawnPos, spawnRot);
            streamer.player = player.transform;

            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 7000f; // the floor of a 5 km shaft from the rim
            cam.clearFlags = CameraClearFlags.SolidColor;
            ColorUtility.TryParseHtmlString(DitherTextureGenerator.DefaultSky, out var sky);
            cam.backgroundColor = sky;
            camGo.AddComponent<AudioListener>();
            camGo.AddComponent<LowResCamera>().internalHeight = 360;
            var fog = camGo.AddComponent<DitherFog>();
            ConfigureFog(fog, settings);
            fog.enabled = settings.fogEnabled;
            var tpc = camGo.AddComponent<ThirdPersonCamera>();
            tpc.target = player.transform;
            camGo.transform.position = spawnPos + Vector3.up * 2.4f + spawnRot * Vector3.back * 4.5f;
            camGo.transform.LookAt(spawnPos + Vector3.up * 1.5f);
            if (player.GetComponent<PlayerController>() is PlayerController pc) pc.cameraTransform = camGo.transform;

            var moonMat = AssetDatabase.LoadAssetAtPath<Material>(MatFolder + "/Env_Moon_Dither.mat");
            var moon = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            moon.name = "Moon";
            UnityEngine.Object.DestroyImmediate(moon.GetComponent<Collider>());
            moon.transform.localScale = Vector3.one * 60f;
            var mr = moon.GetComponent<MeshRenderer>();
            mr.sharedMaterial = moonMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            var anchor = moon.AddComponent<SkyAnchor>();
            anchor.target = camGo.transform;
            anchor.offset = Quaternion.Euler(0f, spawnRot.eulerAngles.y, 0f) * new Vector3(0f, 380f, 1500f);
            moon.transform.position = camGo.transform.position + anchor.offset;

            EditorSceneManager.SaveScene(scene, ScenePath);
            Selection.activeGameObject = world;
            return scene;
        }

        /// <summary>Long views across the pit from the rim; the fog closes in and darkens as you descend.</summary>
        public static void ConfigureFog(DitherFog fog, AbyssSettings s)
        {
            fog.start = 70f;
            fog.end = 1400f;
            fog.strength = 0.8f;
            fog.depthProfile = true;
            fog.surfaceY = s.rimY;
            // The deep fog is reached a few hundred metres down and then holds, however deep the pit is.
            float deep = Mathf.Max(s.pitFloorY + 30f, s.rimY - 600f);
            fog.deepY = deep;
            fog.deepStart = 12f;
            fog.deepEnd = 170f;
            fog.heightFogStrength = 0.5f;
            fog.heightFogTop = s.rimY - 10f;
            fog.heightFogBottom = deep + 10f;
            fog.heightFogNear = 60f;
        }

        // ------------------------------------------------------------------ batch check
        public static void BatchCheck()
        {
            string outDir = GetArg("-worldOut") ?? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "WorldCheck"));
            Directory.CreateDirectory(outDir);
            try
            {
                var settings = EnsureAssets();
                var p = settings.BuildParams();
                float yLo = settings.pitFloorY - 60f, yHi = settings.maxHeight + 60f;

                var cachePath = AbyssExposure.CachePath(settings);
                if (File.Exists(cachePath)) File.Delete(cachePath);
                var exposure = AbyssExposure.BakeOrLoad(settings);
                Debug.Log($"[Abyss] Exposure bake {exposure.bakeMs:0} ms ({exposure.dims}), cached at {cachePath}");

                void Save(string name, Texture2D tex)
                {
                    File.WriteAllBytes(Path.Combine(outDir, name + ".png"), tex.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(tex);
                }
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Save("abyss_top", AbyssMapRenderer.Render(settings, AbyssMapMode.TopDown, 1024, 1024, 2048f));
                Save("abyss_top_pit", AbyssMapRenderer.Render(settings, AbyssMapMode.TopDown, 768, 768, settings.pitRadius * 1.35f));
                Save("abyss_section_0", AbyssMapRenderer.Render(settings, AbyssMapMode.CrossSection, 1600, 500, 2000f, 0f, yLo, yHi, exposure));
                Save("abyss_section_pit", AbyssMapRenderer.Render(settings, AbyssMapMode.CrossSection, 700, Mathf.Clamp(Mathf.RoundToInt(700f * (settings.rimY + 60f - yLo) / (Mathf.Max(settings.pitRadius, settings.bellRadius) * 2.3f)), 400, 2400), Mathf.Max(settings.pitRadius, settings.bellRadius) * 1.15f, settings.spiralStartAngle + 30f, yLo, settings.rimY + 60f, exposure));
                Save("abyss_section_pit_top", AbyssMapRenderer.Render(settings, AbyssMapMode.CrossSection, 1600, 640, Mathf.Max(settings.pitRadius, settings.bellRadius) * 1.15f, settings.spiralStartAngle + 30f, settings.rimY - 1600f, settings.rimY + 60f, exposure));
                // Horizontal slices through the shaft: rock dark, air light. Wall features show as shapes off the wall.
                {
                    var pp = settings.BuildParams();
                    int res = 400;
                    float ext = Mathf.Max(settings.pitRadius, settings.bellRadius) * 1.15f;
                    foreach (int depth in new[] { 120, 300, 800, 1500 })
                    {
                        float y = settings.rimY - depth;
                        var tex = new Texture2D(res, res, TextureFormat.RGB24, false);
                        var px = new Color32[res * res];
                        for (int j = 0; j < res; j++)
                            for (int i = 0; i < res; i++)
                            {
                                float2 xz = new float2((i + 0.5f) / res * 2f - 1f, (j + 0.5f) / res * 2f - 1f) * ext;
                                var col = AbyssField.Column(pp, xz);
                                bool rock = AbyssField.Density(pp, col, new float3(xz.x, y, xz.y)) > 0f;
                                bool ring = Mathf.Abs(col.r - col.pitR0) < ext / res * 1.2f || Mathf.Abs(col.r - col.bellR0) < ext / res * 1.2f;
                                px[j * res + i] = ring ? new Color32(220, 140, 40, 255) : rock ? new Color32(60, 55, 50, 255) : new Color32(205, 214, 224, 255);
                            }
                        tex.SetPixels32(px);
                        tex.Apply();
                        Save($"abyss_slice_{depth}", tex);
                    }
                    // Tier plans: floor green (darker where hills are low), openings light, wall rock dark.
                    for (int k = 0; k < pp.tierCount; k++)
                    {
                        var tex = new Texture2D(res, res, TextureFormat.RGB24, false);
                        var px = new Color32[res * res];
                        for (int j = 0; j < res; j++)
                            for (int i = 0; i < res; i++)
                            {
                                float2 xz = new float2((i + 0.5f) / res * 2f - 1f, (j + 0.5f) / res * 2f - 1f) * ext;
                                var col = AbyssField.Column(pp, xz);
                                float ty = AbyssTiers.TierY(pp, k);
                                Color32 c;
                                if (col.r > AbyssField.WallRadius(pp, col, ty)) c = new Color32(60, 55, 50, 255);
                                else if (AbyssTiers.Edge(pp, k, xz) > 0f)
                                {
                                    float h = Mathf.InverseLerp(ty - pp.tierHills, ty + pp.tierHills, AbyssTiers.TopY(pp, k, xz));
                                    c = Color32.Lerp(new Color32(50, 85, 40, 255), new Color32(130, 160, 80, 255), h);
                                }
                                else c = new Color32(205, 214, 224, 255);
                                px[j * res + i] = c;
                            }
                        tex.SetPixels32(px);
                        tex.Apply();
                        Save($"abyss_tier_{k}", tex);
                    }
                }
                Debug.Log($"[Abyss] Maps: {sw.ElapsedMilliseconds} ms");
                exposure.Dispose();

                // With the spiral path on: is the way down really walkable?
                var route = new AbyssRoute.Report { reachedFloor = true, problems = new List<Vector3>() };
                if (settings.spiralPath)
                {
                    sw.Restart();
                    route = AbyssRoute.Validate(p);
                    Debug.Log($"[Abyss] Spiral route {route} ({sw.ElapsedMilliseconds} ms)");
                    foreach (var prob in route.problems) Debug.Log($"[Abyss]   route problem near {prob}");
                }
                else Debug.Log("[Abyss] Spiral path off: the way down is climbing.");
                for (int depth = 300; depth <= 4500; depth += 1400)
                    Debug.Log(AbyssRoute.FindLedge(p, depth, 0f, out var lp, out _) ? $"[Abyss] Ledge near {depth} m down at {lp}" : $"[Abyss] No ledge found near {depth} m down");

                var outlets = AbyssFeatures.FindOutlets(p);
                Debug.Log($"[Abyss] River outlets (waterfalls): {outlets.Count} " + string.Join(", ", outlets.Select(o => $"{o.angle * Mathf.Rad2Deg:0}° {o.width:0}m")));

                CreateScene(settings);
                settings = AssetDatabase.LoadAssetAtPath<AbyssSettings>(SettingsPath);
                var streamer = UnityEngine.Object.FindFirstObjectByType<AbyssStreamer>();
                streamer.GetSpawn(out var spawn, out var rot);
                Debug.Log($"[Abyss] Spawn {spawn} facing {rot.eulerAngles.y:0}");

                GameObject Preview(Vector3 at, string label)
                {
                    sw.Restart();
                    var root = streamer.BuildEditorPreview(at);
                    var filters = root.GetComponentsInChildren<MeshFilter>();
                    long tris = filters.Where(f => f.sharedMesh != null && f.name.StartsWith("Chunk")).Sum(f => (long)f.sharedMesh.triangles.Length / 3);
                    var byLayer = root.GetComponentsInChildren<MeshRenderer>().Where(r => r.transform.parent != null && r.transform.parent.name == "Scatter")
                        .GroupBy(r => r.name).Select(g => $"{g.Key} {g.Count()}");
                    Debug.Log($"[Abyss] Preview {label}: {sw.ElapsedMilliseconds} ms, {tris} terrain triangles, scatter: {string.Join(", ", byLayer)}");
                    return root;
                }

                var cam = Camera.main;
                var fog = cam.GetComponent<DitherFog>();
                // Renders follow the scene's fog toggle; -noFog forces it off.
                bool fogOn = fog.enabled && !System.Environment.GetCommandLineArgs().Contains("-noFog");
                void Shot(string name, Vector3 pos, Vector3 lookAt)
                {
                    cam.transform.position = pos;
                    cam.transform.LookAt(lookAt);
                    fog.enabled = false; if (fogOn) fog.enabled = true;
                    foreach (var a in UnityEngine.Object.FindObjectsByType<SkyAnchor>(FindObjectsSortMode.None)) a.SendMessage("LateUpdate", SendMessageOptions.DontRequireReceiver);
                    DitherPreviewRenderer.Render(Path.Combine(outDir, name + ".png"), 360, 3);
                }

                Preview(spawn, "at spawn");
                Vector3 fwd = rot * Vector3.forward;
                Shot("view_spawn", spawn + Vector3.up * 2.2f - fwd * 4.5f, spawn + Vector3.up * 1.5f + fwd * 10f);
                // From the lip itself (the spawn sits back from the edge), looking down the shaft past the far wall.
                Vector3 rimOut = new Vector3(spawn.x, 0f, spawn.z).normalized;
                Vector3 rimLip = spawn - rimOut * 24f + Vector3.up * 4f;
                Shot("view_rim_into_pit", rimLip, new Vector3(0f, spawn.y - 500f, 0f) - rimOut * 60f);
                Shot("view_across_pit", spawn + Vector3.up * 3f, new Vector3(-spawn.x, 0f, -spawn.z));
                Shot("view_high", spawn + Vector3.up * 320f - new Vector3(spawn.x, 0, spawn.z).normalized * 350f, new Vector3(0, settings.pitFloorY * 0.5f, 0));

                if (outlets.Count > 0)
                {
                    // Look at the first waterfall from mid-air out over the pit, a little way round, facing the wall.
                    float a = outlets[0].angle;
                    float2 d = new float2(Mathf.Cos(a), Mathf.Sin(a));
                    var col = AbyssField.Column(p, d * p.pitRadius);
                    float a2 = a + 60f / col.pitR0;
                    float2 d2 = new float2(Mathf.Cos(a2), Mathf.Sin(a2));
                    var col2 = AbyssField.Column(p, d2 * p.pitRadius);
                    float2 xz = d2 * (col2.pitR0 - 170f);
                    var eye = new Vector3(xz.x, settings.rimY - 30f, xz.y);
                    var lip = new Vector3(d.x * col.pitR0, settings.rimY - 90f, d.y * col.pitR0);
                    Preview(eye, "at a waterfall");
                    Shot("view_waterfall", eye, lip);
                }

                // Wall features: standing on a shelf, the shelf seen from out in the shaft, and a pillar.
                foreach (int depth in new[] { 150, 600 })
                {
                    if (!AbyssWall.FindShelf(p, depth, 0, out var top, out var outward, out float width)) { Debug.LogWarning($"[Abyss] No shelf near {depth} m"); continue; }
                    Debug.Log($"[Abyss] Shelf near {depth} m down: top {top}, {width:0} m out from the wall");
                    var tangent = new Vector3(-outward.z, 0f, outward.x);
                    var air = top - outward * (width + 120f) + tangent * 90f + Vector3.up * 25f;
                    Preview(Vector3.Lerp(top, air, 0.5f), $"at a shelf {depth} m down");
                    Shot($"view_shelf_{depth}", top + Vector3.up * 2.2f + outward * (width * 0.3f), top - outward * 300f - Vector3.up * 60f);
                    Shot($"view_shelf_{depth}_air", air, top - Vector3.up * 20f);
                    Shot($"view_shelf_{depth}_wall", top - outward * 330f + Vector3.up * 40f, top + outward * 40f - Vector3.up * 80f);
                }
                if (AbyssWall.FindPillar(p, 400f, out var ptop, out var pout, out float plen))
                {
                    Debug.Log($"[Abyss] Pillar top {ptop}, {plen:0} m long");
                    var tangent = new Vector3(-pout.z, 0f, pout.x);
                    var eye = ptop - pout * 260f + tangent * 140f - Vector3.up * plen * 0.3f;
                    Preview(Vector3.Lerp(ptop, eye, 0.5f), "at a pillar");
                    Shot("view_pillar", eye, ptop - Vector3.up * plen * 0.4f);
                }
                else Debug.LogWarning("[Abyss] No pillar found");

                // Tiers: standing on the floor looking out and towards the well, and from the air above.
                for (int k = 0; k < p.tierCount; k++)
                {
                    if (!AbyssTiers.FindTop(p, k, p.wellRadius + 260f, 0.6f + k * 1.9f, out var tpos)) { Debug.LogWarning($"[Abyss] No tier {k} floor found"); continue; }
                    Debug.Log($"[Abyss] Tier {k} floor at {tpos}");
                    var outward = new Vector3(tpos.x, 0f, tpos.z).normalized;
                    var tangent = new Vector3(-outward.z, 0f, outward.x);
                    Preview(tpos, $"on tier {k}");
                    Shot($"view_tier_{k}", tpos + Vector3.up * 2.2f, tpos + outward * 300f + tangent * 120f + Vector3.up * 15f);
                    Shot($"view_tier_{k}_well", tpos + Vector3.up * 2.2f, tpos - outward * 300f - Vector3.up * 40f);
                    Shot($"view_tier_{k}_along", tpos + Vector3.up * 2.2f, tpos + tangent * 300f + Vector3.up * 5f);
                    Shot($"view_tier_{k}_air", tpos - outward * 250f + tangent * 200f + Vector3.up * 160f, tpos);
                }

                // On a ledge part of the way down: along the wall, out across the shaft, and down into it.
                foreach (int depth in new[] { 1200, 3000 })
                {
                    if (!AbyssRoute.FindLedge(p, depth, settings.spiralStartAngle * Mathf.Deg2Rad, out var ledge, out var outward)) { Debug.LogWarning($"[Abyss] No ledge near {depth} m for the preview"); continue; }
                    Preview(ledge, $"on a ledge {depth} m down");
                    var tangent = new Vector3(-outward.z, 0f, outward.x);
                    Shot($"view_ledge_{depth}", ledge + Vector3.up * 2.2f - tangent * 5f - outward * 1.5f, ledge + Vector3.up * 1.2f + tangent * 14f);
                    Shot($"view_ledge_{depth}_across", ledge + Vector3.up * 2.2f - outward * 2f, ledge - outward * 900f + Vector3.up * 40f);
                    Shot($"view_ledge_{depth}_down", ledge + Vector3.up * 2.2f - outward * 3f, ledge - outward * 250f - Vector3.up * 700f);
                }

                // The pit floor, looking up.
                float sa = settings.spiralStartAngle * Mathf.Deg2Rad;
                float2 floorXZ = -new float2(Mathf.Cos(sa), Mathf.Sin(sa)) * 90f;
                float floorY = AbyssField.SurfaceY(p, floorXZ, settings.rimY - 40f);
                var floorPos = new Vector3(floorXZ.x, floorY, floorXZ.y);
                Preview(floorPos, "on the floor");
                Shot("view_floor_up", floorPos + Vector3.up * 2f, floorPos + new Vector3(-floorXZ.x * 2f, 1500f, -floorXZ.y * 2f));

                AbyssStreamer.ClearEditorPreview();
                if (!route.Ok) Debug.LogWarning("[Abyss] The spiral route has problems (see above).");
                Debug.Log("[Abyss] Batch check done: " + outDir);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorApplication.Exit(1);
            }
        }

        static string GetArg(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            return null;
        }
    }
}
