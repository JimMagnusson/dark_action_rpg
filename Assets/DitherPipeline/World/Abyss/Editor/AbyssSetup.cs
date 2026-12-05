using System;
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
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            return settings;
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
            cam.farClipPlane = 4000f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            ColorUtility.TryParseHtmlString(DitherTextureGenerator.DefaultSky, out var sky);
            cam.backgroundColor = sky;
            camGo.AddComponent<AudioListener>();
            camGo.AddComponent<LowResCamera>().internalHeight = 360;
            var fog = camGo.AddComponent<DitherFog>();
            ConfigureFog(fog, settings);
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
            fog.deepY = s.pitFloorY + 30f;
            fog.deepStart = 12f;
            fog.deepEnd = 170f;
            fog.heightFogStrength = 0.5f;
            fog.heightFogTop = s.rimY - 10f;
            fog.heightFogBottom = s.pitFloorY + 40f;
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

                var swBake = System.Diagnostics.Stopwatch.StartNew();
                var cachePath = AbyssExposure.CachePath(settings);
                if (File.Exists(cachePath)) File.Delete(cachePath);
                var exposure = AbyssExposure.BakeOrLoad(settings);
                Debug.Log($"[Abyss] Exposure bake {exposure.bakeMs:0} ms ({exposure.dims}), cached at {cachePath}");
                int surfaceCells = 0;
                for (int i = 0; i < exposure.exposure.Length; i++) { byte b = exposure.exposure[i]; if (b != 0 && b != 255) surfaceCells++; }
                Debug.Log($"[Abyss] Exposure cells with partial sky: {surfaceCells}");

                void Save(string name, Texture2D tex)
                {
                    File.WriteAllBytes(Path.Combine(outDir, name + ".png"), tex.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(tex);
                }
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Save("abyss_top", AbyssMapRenderer.Render(settings, AbyssMapMode.TopDown, 1024, 1024, 2048f));
                Save("abyss_top_pit", AbyssMapRenderer.Render(settings, AbyssMapMode.TopDown, 768, 768, 480f));
                Debug.Log($"[Abyss] Top maps: {sw.ElapsedMilliseconds} ms");
                sw.Restart();
                Save("abyss_section_0", AbyssMapRenderer.Render(settings, AbyssMapMode.CrossSection, 1600, 400, 2000f, 0f, -360f, 640f, exposure));
                Save("abyss_section_90", AbyssMapRenderer.Render(settings, AbyssMapMode.CrossSection, 1600, 400, 2000f, 90f, -360f, 640f, exposure));
                Save("abyss_section_pit", AbyssMapRenderer.Render(settings, AbyssMapMode.CrossSection, 1200, 600, 450f, settings.spiralStartAngle + 30f, -340f, 60f, exposure));
                Debug.Log($"[Abyss] Sections: {sw.ElapsedMilliseconds} ms");
                exposure.Dispose();

                var scene = CreateScene(settings);
                settings = AssetDatabase.LoadAssetAtPath<AbyssSettings>(SettingsPath);
                var streamer = UnityEngine.Object.FindFirstObjectByType<AbyssStreamer>();
                streamer.GetSpawn(out var spawn, out var rot);
                Debug.Log($"[Abyss] Spawn {spawn} facing {rot.eulerAngles.y:0}");

                sw.Restart();
                var root = streamer.BuildEditorPreview(spawn);
                var filters = root.GetComponentsInChildren<MeshFilter>();
                long tris = filters.Where(f => f.sharedMesh != null).Sum(f => (long)f.sharedMesh.triangles.Length / 3);
                Debug.Log($"[Abyss] Preview at spawn: {sw.ElapsedMilliseconds} ms, {root.transform.childCount} chunk objects, {tris} triangles");

                var cam = Camera.main;
                var fog = cam.GetComponent<DitherFog>();
                void Shot(string name, Vector3 pos, Vector3 lookAt)
                {
                    cam.transform.position = pos;
                    cam.transform.LookAt(lookAt);
                    fog.enabled = false; fog.enabled = true;
                    foreach (var a in UnityEngine.Object.FindObjectsByType<SkyAnchor>(FindObjectsSortMode.None)) a.SendMessage("LateUpdate", SendMessageOptions.DontRequireReceiver);
                    DitherPreviewRenderer.Render(Path.Combine(outDir, name + ".png"), 360, 3);
                }
                Vector3 fwd = rot * Vector3.forward;
                Shot("view_spawn", spawn + Vector3.up * 2.2f - fwd * 4.5f, spawn + Vector3.up * 1.5f + fwd * 10f);
                Shot("view_rim_into_pit", spawn + Vector3.up * 3f, new Vector3(0f, -120f, 0f));
                Shot("view_across_pit", spawn + Vector3.up * 3f, new Vector3(-spawn.x, 0f, -spawn.z));
                Shot("view_high", spawn + Vector3.up * 220f - new Vector3(spawn.x, 0, spawn.z).normalized * 300f, new Vector3(0, -150f, 0));

                // Down on the spiral path, half a turn in.
                float a = p.spiralStartAngle + Mathf.PI;
                float2 dir = new float2(Mathf.Cos(a), Mathf.Sin(a));
                var col = AbyssField.Column(p, dir * p.pitRadius);
                float pathTop = AbyssField.SpiralTopY(p, 0.5f);
                float pathR = AbyssField.PitRadius(p, col, pathTop) - p.spiralWidth * 0.5f;
                float pathY = AbyssField.SurfaceY(p, dir * pathR, pathTop + 3f);
                Debug.Log($"[Abyss] Spiral half-turn: expected top {pathTop:0.0}, surface found {pathY:0.0} at r {pathR:0.0}");
                var pathPos = new Vector3(dir.x * pathR, pathY, dir.y * pathR);
                sw.Restart();
                root = streamer.BuildEditorPreview(pathPos);
                Debug.Log($"[Abyss] Preview on the path: {sw.ElapsedMilliseconds} ms, {root.transform.childCount} chunk objects");
                var tangent = new Vector3(-dir.y, 0f, dir.x);
                Shot("view_path", pathPos + Vector3.up * 2.2f - tangent * 5f, pathPos + Vector3.up * 1.2f + tangent * 12f);
                Shot("view_path_out", pathPos + Vector3.up * 2.2f, new Vector3(0f, pathY - 60f, 0f));

                // The pit floor.
                float2 floorXZ = new float2(-dir.x, -dir.y) * 60f;
                float floorY = AbyssField.SurfaceY(p, floorXZ, p.rimY - 30f);
                var floorPos = new Vector3(floorXZ.x, floorY, floorXZ.y);
                root = streamer.BuildEditorPreview(floorPos);
                Debug.Log($"[Abyss] Pit floor at {floorPos}");
                Shot("view_floor_up", floorPos + Vector3.up * 2f, floorPos + new Vector3(dir.x * 200f, 160f, dir.y * 200f));

                AbyssStreamer.ClearEditorPreview();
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
