using System;
using System.IO;
using DitherPipeline.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Tools > Dither Pipeline > World > ...
    ///   Create Procedural World Scene : settings asset + materials + a new scene with player, camera, streamer
    ///   Build Edit-Mode Preview        : generates the area around the player into the open scene (not saved)
    ///   Clear Edit-Mode Preview
    /// Batch: Unity.exe -batchmode -projectPath ... -executeMethod DitherPipeline.Editor.WorldSetup.BatchCheck -worldOut C:/dir -quit
    /// </summary>
    public static class WorldSetup
    {
        public const string Folder = "Assets/DitherPipeline/World";
        public const string SettingsPath = Folder + "/WorldGenSettings.asset";
        public const string ScenePath = Folder + "/ProceduralWorld.unity";
        const string MatFolder = "Assets/DitherPipeline/Materials";
        const int RowFur = 6, RowCloak = 1, RowBone = 2, RowSteel = 5, RowStone = 8, RowGround = 9, RowWood = 10, RowEmber = 15;

        // ------------------------------------------------------------------ menus
        [MenuItem("Tools/Dither Pipeline/World/Create Procedural World Scene")]
        public static void CreateSceneMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var settings = EnsureAssets();
            CreateScene(settings);
            Debug.Log("[World] Procedural world scene created: " + ScenePath +
                      ". Press Play. F removes the nearest tree/rock (saved), F5 saves, F8 forgets changes. " +
                      "Tools > Dither Pipeline > World > World Map shows the whole world.");
        }

        [MenuItem("Tools/Dither Pipeline/World/Update Settings Materials")]
        public static void UpdateMaterialsMenu()
        {
            var s = EnsureAssets();
            Selection.activeObject = s;
        }

        [MenuItem("Tools/Dither Pipeline/World/Build Edit-Mode Preview")]
        public static void BuildPreviewMenu()
        {
            var streamer = UnityEngine.Object.FindFirstObjectByType<WorldStreamer>();
            if (streamer == null) { Debug.LogError("[World] No WorldStreamer in the open scene."); return; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var root = streamer.BuildEditorPreview(2);
            Debug.Log($"[World] Preview built in {sw.ElapsedMilliseconds} ms (not saved with the scene).");
            if (root != null) Selection.activeGameObject = root;
        }

        [MenuItem("Tools/Dither Pipeline/World/Clear Edit-Mode Preview")]
        public static void ClearPreviewMenu() => WorldStreamer.ClearEditorPreview();

        // ------------------------------------------------------------------ assets
        public static WorldGenSettings EnsureAssets()
        {
            Directory.CreateDirectory(Folder);
            var settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(SettingsPath);
            if (settings == null)
            {
                settings = ScriptableObject.CreateInstance<WorldGenSettings>();
                settings.ResetLayers();
                AssetDatabase.CreateAsset(settings, SettingsPath);
            }
            AssignMaterials(settings);
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            return settings;
        }

        static Material RampMat(string name, Action<Material> configure, bool overwrite)
        {
            string path = MatFolder + "/" + name + ".mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing != null && !overwrite)
            {
                existing.enableInstancing = true;
                EditorUtility.SetDirty(existing);
                return existing;
            }
            var shader = Shader.Find(DitherTestSceneBuilder.ShaderName);
            var ramp = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.RampPath);
            var noise = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.NoisePath);
            var grunge = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.GrungePath);
            var mat = DitherTestSceneBuilder.GetMaterial(name, shader, ramp, noise, grunge);
            mat.SetFloat("_IdSource", 0);
            mat.SetFloat("_GrungeCoords", 3);
            mat.SetFloat("_SpecStrength", 0f);
            mat.SetFloat("_RimStrength", 0.05f);
            mat.SetFloat("_FogAmount", 1f);
            mat.SetFloat("_Cull", 2f);
            configure(mat);
            mat.enableInstancing = true;
            EditorUtility.SetDirty(mat);
            return mat;
        }

        static void Env(Material m, int row, float grungeScale, float grungeStrength, bool doubleSided)
        {
            m.SetFloat("_RampRow", row);
            m.SetFloat("_GrungeScale", grungeScale);
            m.SetFloat("_GrungeStrength", grungeStrength);
            m.SetFloat("_Cull", doubleSided ? 0f : 2f);
        }

        static void AssignMaterials(WorldGenSettings s)
        {
            // Environment materials shared with the hand-built arena (kept if they exist).
            var stone = RampMat("Env_Stone_Dither", m => Env(m, RowStone, 0.7f, 0.4f, false), false);
            var floor = RampMat("Env_Flagstone_Dither", m => Env(m, RowStone, 0.9f, 0.45f, false), false);
            var wood = RampMat("Env_DeadWood_Dither", m => Env(m, RowWood, 1.2f, 0.3f, true), false);
            var iron = RampMat("Env_Iron_Dither", m => { Env(m, RowSteel, 1.5f, 0.3f, false); m.SetFloat("_SpecStrength", 0.35f); }, false);
            var fire = RampMat("Env_Fire_Dither", m =>
            {
                Env(m, RowEmber, 1f, 0f, false);
                m.SetFloat("_Ambient", 0.85f); m.SetFloat("_Exposure", 1.4f); m.SetFloat("_FogAmount", 0.4f);
            }, false);
            RampMat("Env_Moon_Dither", m =>
            {
                Env(m, RowBone, 0.35f, 0.3f, false);
                m.SetFloat("_Ambient", 1f); m.SetFloat("_Exposure", 1.25f); m.SetFloat("_FogAmount", 0f); m.SetFloat("_GrungeCoords", 2);
            }, false);

            // World-specific materials (always refreshed).
            s.terrainMaterial = RampMat("World_Terrain_Dither", m =>
            {
                m.SetFloat("_IdSource", 1);      // rows come from the terrain mesh's vertex colours
                m.SetFloat("_GrungeScale", 0.25f);
                m.SetFloat("_GrungeStrength", 0.35f);
                m.SetFloat("_CavitySource", 0);
                m.SetFloat("_WearFromVertexB", 0);
                m.SetFloat("_Cull", 0f);
            }, true);
            s.waterMaterial = RampMat("World_Water_Dither", m =>
            {
                // Black water with moonlit glints: almost no diffuse, a tight specular and a rim at grazing angles.
                Env(m, RowSteel, 0.12f, 0.12f, false);
                m.SetFloat("_SpecStrength", 1f); m.SetFloat("_SpecPower", 90f); m.SetFloat("_Wrap", 0f);
                m.SetFloat("_Ambient", 0.04f); m.SetFloat("_Exposure", 0.35f); m.SetFloat("_RimStrength", 0.35f); m.SetFloat("_RimPower", 6f);
            }, true);
            var needles = RampMat("World_PineNeedles_Dither", m => { Env(m, RowCloak, 1.4f, 0.35f, true); m.SetFloat("_Ambient", 0.12f); }, true);

            s.stoneMaterial = stone; s.flagstoneMaterial = floor; s.woodMaterial = wood; s.ironMaterial = iron; s.fireMaterial = fire;

            foreach (var L in s.layers)
            {
                switch (L.meshKind)
                {
                    case ProceduralMeshKind.Pine: L.materials = new[] { wood, needles }; break;
                    case ProceduralMeshKind.DeadTree:
                    case ProceduralMeshKind.Stump:
                    case ProceduralMeshKind.DeadBush: L.materials = new[] { wood }; break;
                    case ProceduralMeshKind.Custom: if (L.materials == null || L.materials.Length == 0) L.materials = new[] { stone }; break;
                    default: L.materials = new[] { stone }; break;
                }
            }

            // Grass.
            s.grassCompute = AssetDatabase.LoadAssetAtPath<ComputeShader>(Folder + "/Shaders/GrassScatter.compute");
            var grassShader = Shader.Find("DitherPipeline/RampGrass");
            if (grassShader != null)
            {
                string path = MatFolder + "/World_Grass_Dither.mat";
                var grass = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (grass == null)
                {
                    grass = new Material(grassShader) { name = "World_Grass_Dither" };
                    AssetDatabase.CreateAsset(grass, path);
                }
                grass.shader = grassShader;
                grass.SetTexture("_RampTex", AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.RampPath));
                grass.SetTexture("_DitherTex", AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.NoisePath));
                grass.SetFloat("_RampRow", RowCloak);
                EditorUtility.SetDirty(grass);
                s.grassMaterial = grass;
            }
        }

        // ------------------------------------------------------------------ scene
        public static Scene CreateScene(WorldGenSettings settings)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            // Opening a scene can unload assets nothing references yet: reload the settings.
            if (settings == null) settings = AssetDatabase.LoadAssetAtPath<WorldGenSettings>(SettingsPath);
            RenderSettings.skybox = null;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.2f, 0.2f, 0.22f);

            var lightGo = new GameObject("Moonlight");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1f;
            light.shadows = LightShadows.Soft;
            lightGo.transform.rotation = Quaternion.Euler(32f, 122f, 0f);

            // Spawn: the generator decides where the arena is; put the player there already.
            var spawn = new WorldSites(settings).Spawn;
            var spawnPos = new Vector3(spawn.center.x, spawn.height + 0.05f, spawn.center.y);
            var spawnRot = Quaternion.Euler(0f, spawn.yaw * Mathf.Rad2Deg + 180f, 0f);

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
                var body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                UnityEngine.Object.DestroyImmediate(body.GetComponent<Collider>());
                body.transform.SetParent(player.transform, false);
                body.transform.localPosition = new Vector3(0, 0.95f, 0);
                body.transform.localScale = new Vector3(0.7f, 0.95f, 0.7f);
                body.GetComponent<Renderer>().sharedMaterial = settings.stoneMaterial;
            }
            player.name = "Player";
            player.transform.SetPositionAndRotation(spawnPos, spawnRot);
            if (player.GetComponent<WorldInteractor>() == null) player.AddComponent<WorldInteractor>();

            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 600f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            ColorUtility.TryParseHtmlString(DitherTextureGenerator.DefaultSky, out var sky);
            cam.backgroundColor = sky;
            camGo.AddComponent<AudioListener>();
            var low = camGo.AddComponent<LowResCamera>();
            low.internalHeight = 360;
            camGo.AddComponent<DitherFog>();
            var tpc = camGo.AddComponent<ThirdPersonCamera>();
            tpc.target = player.transform;
            var back = spawnRot * Vector3.back;
            camGo.transform.position = spawnPos + Vector3.up * 2.4f + back * 4.5f;
            camGo.transform.LookAt(spawnPos + Vector3.up * 1.5f);
            if (player.GetComponent<PlayerController>() is PlayerController pc) pc.cameraTransform = camGo.transform;

            var world = new GameObject("World");
            var streamer = world.AddComponent<WorldStreamer>();
            streamer.settings = settings;
            streamer.player = player.transform;
            streamer.viewCamera = cam;
            world.AddComponent<WorldNavMesh>();
            player.GetComponent<WorldInteractor>().world = streamer;

            var moonMat = AssetDatabase.LoadAssetAtPath<Material>(MatFolder + "/Env_Moon_Dither.mat");
            var moon = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            moon.name = "Moon";
            UnityEngine.Object.DestroyImmediate(moon.GetComponent<Collider>());
            moon.transform.localScale = Vector3.one * 13f;
            var mr = moon.GetComponent<MeshRenderer>();
            mr.sharedMaterial = moonMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            var anchor = moon.AddComponent<SkyAnchor>();
            anchor.target = camGo.transform;
            // In front of the player's first view, above the arena's arch.
            anchor.offset = Quaternion.Euler(0f, spawnRot.eulerAngles.y, 0f) * new Vector3(0f, 45f, 100f);
            moon.transform.position = camGo.transform.position + anchor.offset;

            Directory.CreateDirectory(Folder);
            EditorSceneManager.SaveScene(scene, ScenePath);
            Selection.activeGameObject = world;
            return scene;
        }

        // ------------------------------------------------------------------ batch check
        /// <summary>Compiles, creates assets and scene, renders maps and an edit-mode preview to PNGs.</summary>
        public static void BatchCheck()
        {
            string outDir = GetArg("-worldOut") ?? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "WorldCheck"));
            Directory.CreateDirectory(outDir);
            try
            {
                var settings = EnsureAssets();
                var spawn = new WorldSites(settings).Spawn;
                var c = new Vector2(spawn.center.x, spawn.center.y);
                Debug.Log($"[World] Spawn at ({spawn.center.x:0.0}, {spawn.center.y:0.0}) h={spawn.height:0.00} yaw={spawn.yaw:0.00}");

                void Map(string name, float mpp, int size, WorldMapMode mode, Vector2 centre)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var tex = WorldMapRenderer.Render(settings, centre, mpp, size, mode);
                    File.WriteAllBytes(Path.Combine(outDir, name + ".png"), tex.EncodeToPNG());
                    Debug.Log($"[World] Map {name}: {sw.ElapsedMilliseconds} ms");
                    UnityEngine.Object.DestroyImmediate(tex);
                }
                Map("map_overview_8km", 8f, 1024, WorldMapMode.Composite, c);
                Map("map_forest_8km", 8f, 512, WorldMapMode.Forest, c);
                Map("map_water_8km", 8f, 512, WorldMapMode.WaterAndPaths, c);
                Map("map_spawn_1km", 2f, 512, WorldMapMode.Composite, c);
                Map("map_spawn_250m", 0.5f, 512, WorldMapMode.Composite, c);

                var scene = CreateScene(settings);
                var streamer = UnityEngine.Object.FindFirstObjectByType<WorldStreamer>();
                var sw2 = System.Diagnostics.Stopwatch.StartNew();
                var root = streamer.BuildEditorPreview(2);
                int renderers = root.GetComponentsInChildren<MeshRenderer>().Length;
                Debug.Log($"[World] Preview: {sw2.ElapsedMilliseconds} ms, {root.transform.childCount} root children, {renderers} renderers");

                // Let ExecuteAlways components (fog, sky anchor) apply, then render.
                foreach (var f in UnityEngine.Object.FindObjectsByType<DitherFog>(FindObjectsSortMode.None)) { f.enabled = false; f.enabled = true; }
                DitherPreviewRenderer.Render(Path.Combine(outDir, "view_spawn.png"), 360, 3);
                var cam = Camera.main;
                // A second, higher view looking over the land.
                cam.transform.position += Vector3.up * 25f + cam.transform.forward * -20f;
                cam.transform.LookAt(cam.transform.position + cam.transform.forward * 50f + Vector3.down * 18f);
                var fog = cam.GetComponent<DitherFog>();
                fog.start = 60f; fog.end = 200f; fog.enabled = false; fog.enabled = true;
                DitherPreviewRenderer.Render(Path.Combine(outDir, "view_overhead.png"), 360, 3);
                WorldStreamer.ClearEditorPreview();
                Debug.Log("[World] Batch check done: " + outDir);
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
