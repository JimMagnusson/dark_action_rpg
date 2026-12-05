using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Tools > Dither Pipeline > Build Knight Test Scene
    /// Creates the materials and a test scene: the downloaded knight (Texture ID mode, no Blender changes),
    /// a reference sphere (Material ID mode), ground and stone pillars, one key light with shadows and
    /// a low-res camera.
    /// </summary>
    public static class DitherTestSceneBuilder
    {
        const string Root = "Assets/DitherPipeline";
        const string MatFolder = Root + "/Materials";
        const string KnightFolder = Root + "/Knight";
        internal const string KnightFbx = KnightFolder + "/knight_combat.fbx";
        const string ScenePath = Root + "/DitherKnightTest.unity";
        internal const string ShaderName = "DitherPipeline/RampLit";

        // Ramp rows (see DitherTextureGenerator.Rows)
        const int RowArmour = 0, RowCloak = 1, RowLeather = 4, RowFur = 6, RowStone = 8, RowGround = 9;

        [MenuItem("Tools/Dither Pipeline/Build Knight Test Scene")]
        public static void Build()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            BuildInternal();
            Debug.Log("[DitherPipeline] Test scene built: " + ScenePath + ". Press Play to see the low-res view.");
        }

        public static void BuildInternal()
        {
            DitherTextureGenerator.GenerateAll(false);
            Directory.CreateDirectory(MatFolder);

            var shader = Shader.Find(ShaderName);
            if (shader == null) { Debug.LogError("[DitherPipeline] Shader not found: " + ShaderName); return; }

            var ramp = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.RampPath);
            var noise = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.NoisePath);
            var grunge = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.GrungePath);

            // ---- Materials
            var knightMat = GetMaterial("Knight_Dither", shader, ramp, noise, grunge);
            knightMat.SetFloat("_IdSource", 2); // Texture: match albedo + metallic to key colours
            knightMat.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(KnightFolder + "/BaseColor.png"));
            knightMat.SetTexture("_MetallicMap", AssetDatabase.LoadAssetAtPath<Texture2D>(KnightFolder + "/Metallic.png"));
            knightMat.SetTexture("_OcclusionMap", AssetDatabase.LoadAssetAtPath<Texture2D>(KnightFolder + "/AO.png"));
            knightMat.SetFloat("_KeyCount", 4);
            knightMat.SetColor("_Key0", new Color(0.55f, 0.55f, 0.55f, 1f)); knightMat.SetFloat("_KeyRow0", RowArmour);
            knightMat.SetColor("_Key1", new Color(0.16f, 0.14f, 0.13f, 0f)); knightMat.SetFloat("_KeyRow1", RowLeather);
            knightMat.SetColor("_Key2", new Color(0.80f, 0.80f, 0.80f, 0f)); knightMat.SetFloat("_KeyRow2", RowFur);
            knightMat.SetColor("_Key3", new Color(0.38f, 0.36f, 0.34f, 0f)); knightMat.SetFloat("_KeyRow3", RowCloak);
            knightMat.SetFloat("_MetalWeight", 4);
            knightMat.SetFloat("_AlbedoDetail", 0.4f);
            knightMat.SetFloat("_SpecFromMetallic", 1);
            knightMat.SetFloat("_CavitySource", 2); // the model's AO texture
            knightMat.SetFloat("_CavityStrength", 0.45f);
            knightMat.SetFloat("_GrungeCoords", 0); // UV0: does not swim on animated meshes
            knightMat.SetTextureScale("_GrungeTex", new Vector2(3, 3));
            knightMat.SetFloat("_GrungeStrength", 0.25f);
            knightMat.SetFloat("_Cull", 0f); // single-sided helmet shell: render the inside through the visor

            var sphereMat = GetMaterial("Sphere_Armour_Dither", shader, ramp, noise, grunge);
            sphereMat.SetFloat("_IdSource", 0); sphereMat.SetFloat("_RampRow", RowArmour);
            sphereMat.SetFloat("_GrungeCoords", 2); sphereMat.SetFloat("_GrungeScale", 1.5f);
            sphereMat.SetFloat("_GrungeStrength", 0.3f);

            var groundMat = GetMaterial("Ground_Dither", shader, ramp, noise, grunge);
            groundMat.SetFloat("_IdSource", 0); groundMat.SetFloat("_RampRow", RowGround);
            groundMat.SetFloat("_GrungeCoords", 2); groundMat.SetFloat("_GrungeScale", 0.25f);
            groundMat.SetFloat("_GrungeStrength", 0.35f); groundMat.SetFloat("_SpecStrength", 0f);
            groundMat.SetFloat("_RimStrength", 0f);

            var stoneMat = GetMaterial("Stone_Dither", shader, ramp, noise, grunge);
            stoneMat.SetFloat("_IdSource", 0); stoneMat.SetFloat("_RampRow", RowStone);
            stoneMat.SetFloat("_GrungeCoords", 2); stoneMat.SetFloat("_GrungeScale", 0.6f);
            stoneMat.SetFloat("_GrungeStrength", 0.4f); stoneMat.SetFloat("_SpecStrength", 0f);

            AssetDatabase.SaveAssets();

            // ---- Scene
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = Color.black; // ambient comes from the shader's _Ambient
            RenderSettings.skybox = null;

            var lightGo = new GameObject("Key Light");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.2f;
            light.color = Color.white;
            light.shadows = LightShadows.Soft;
            // From the front-left of the camera, so the knight's front is lit and shadows fall behind it.
            lightGo.transform.rotation = Quaternion.Euler(40f, 145f, 0f);

            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = HexColor("#2A2D2C");
            cam.fieldOfView = 35f;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100f;
            cam.allowMSAA = false;
            camGo.transform.position = new Vector3(0.7f, 1.6f, 6.0f);
            camGo.transform.LookAt(new Vector3(0.7f, 1.0f, -0.4f));
            var camData = camGo.AddComponent<UniversalAdditionalCameraData>();
            camData.renderPostProcessing = false; // tonemapping/grading would shift the palette
            camData.antialiasing = AntialiasingMode.None;
            var lowRes = camGo.AddComponent<LowResCamera>();
            lowRes.internalHeight = 1080;
            lowRes.grainSize = 1;
            camGo.AddComponent<PaletteSwitcher>(); // starts on "Halftone dots (fine)"

            // Dark fantasy ruins, moon, fog; also sets the light, sky colour and DitherFog on the camera.
            DitherEnvironmentBuilder.Build();

            var knight = PlaceModel(KnightFbx, "Knight (Texture ID mode)", r => knightMat,
                targetHeight: 1.9f, targetLength: 0f, position: Vector3.zero, yaw: 0f,
                controllerPath: KnightFolder + "/Knight_Test.controller", preferredClip: null);
            if (knight != null) knight.AddComponent<Turntable>().degreesPerSecond = 15f;

            AddDemon();
            DitherPlayerSetup.SetUp(); // playable knight + third-person camera
            DitherSteppedSetup.ApplyToScene(); // every character animates at the same stepped 12 fps

            EditorSceneManager.SaveScene(scene, ScenePath);
        }

        const int RowBone = 2, RowBlood = 7, RowEmber = 15;

        /// <summary>
        /// Makes the demon FBX itself use the dither materials (import remap) and a sensible size,
        /// then fixes every demon already in the open scene. After this, dragging Demon.fbx into
        /// any scene gives a correctly coloured demon.
        /// </summary>
        [MenuItem("Tools/Dither Pipeline/Fix Monsters In Open Scene")]
        public static void FixMonstersMenu()
        {
            if (AssetDatabase.LoadAssetAtPath<GameObject>(DemonFbx) == null)
            {
                Debug.LogWarning("[DitherPipeline] No monster models found.");
                return;
            }
            var (demonSlots, demonEyes) = CreateDemonMaterials();
            SetUpModelImport(DemonFbx, n => demonSlots.TryGetValue(n, out var m) ? m : null, DemonLength);
            EnsureDemonClipSettings(); // reimport (if any) before touching scene instances

            int fixedCount = 0;
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            foreach (var root in scene.GetRootGameObjects())
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                {
                    var go = t.gameObject;
                    if (!PrefabUtility.IsAnyPrefabInstanceRoot(go)) continue;
                    var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(go);
                    string path = source != null ? AssetDatabase.GetAssetPath(source) : null;
                    if (path != DemonFbx) continue;

                    foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                    {
                        // Drop any material overrides so the remapped slot materials show, then set the eyes.
                        PrefabUtility.RevertObjectOverride(r, InteractionMode.AutomatedAction);
                        if (IsDemonEye(r)) r.sharedMaterials = Enumerable.Repeat(demonEyes, r.sharedMaterials.Length).ToArray();
                        if (r is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = true;
                    }
                    SetUpDemonAnimation(go);
                    // A monster dropped at the origin overlaps the knight: move it to its spot.
                    if (go.transform.position.sqrMagnitude < 0.01f)
                    {
                        go.transform.rotation = Quaternion.Euler(0f, DemonYaw, 0f);
                        var b = GetBounds(go);
                        go.transform.position += DemonPosition - new Vector3(b.center.x, b.min.y, b.center.z);
                    }
                    fixedCount++;
                }
            if (fixedCount > 0) EditorSceneManager.MarkSceneDirty(scene);
            DitherSteppedSetup.ApplyToScene(); // same stepped frame rate for every animated character
            Debug.Log($"[DitherPipeline] Monster imports set up (dither materials, scale); fixed {fixedCount} monster(s) in the scene.");
        }

        /// <summary>
        /// Remaps every material of a model file to a dither material (chosen by source material name)
        /// and sets the import scale so the model's longest side is targetLength metres.
        /// </summary>
        internal static void SetUpModelImport(string fbxPath, System.Func<string, Material> remap, float targetLength, bool byHeight = false)
        {
            var importer = (ModelImporter)AssetImporter.GetAtPath(fbxPath);
            if (importer == null) return;

            bool changed = false;
            var sourceNames = AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<Material>().Select(m => m.name)
                .Concat(importer.GetExternalObjectMap().Keys.Where(k => k.type == typeof(Material)).Select(k => k.name))
                .Distinct().ToArray();
            foreach (var name in sourceNames)
            {
                var target = remap(name);
                if (target == null) continue;
                var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), name);
                if (importer.GetExternalObjectMap().TryGetValue(id, out var current) && current == target) continue;
                importer.AddRemap(id, target);
                changed = true;
            }
            if (changed) importer.SaveAndReimport();

            // Scale the import itself so the model has the right size wherever it is placed.
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var probe = (GameObject)PrefabUtility.InstantiatePrefab(model);
            var b = GetBounds(probe);
            float length = byHeight ? b.size.y : Mathf.Max(b.size.x, b.size.y, b.size.z);
            Object.DestroyImmediate(probe);
            if (length > 0.0001f && Mathf.Abs(length - targetLength) / targetLength > 0.1f)
            {
                importer.globalScale *= targetLength / length;
                importer.SaveAndReimport();
                Debug.Log($"[DitherPipeline] {fbxPath} import scale set to {importer.globalScale:0.####} (was {length:0.##} m).");
            }
        }

        // ---------------------------------------------------------------- Demon
        const string DemonFolder = Root + "/Demon";
        const string DemonFbx = DemonFolder + "/Demon.fbx";
        static readonly Vector3 DemonPosition = new Vector3(-2.3f, 0f, -1.4f);
        const float DemonYaw = 120f, DemonLength = 2.6f;

        [MenuItem("Tools/Dither Pipeline/Add Demon To Open Scene")]
        public static void AddDemonMenu()
        {
            var go = AddDemon();
            if (go != null)
            {
                Selection.activeGameObject = go;
                EditorSceneManager.MarkSceneDirty(go.scene);
                DitherSteppedSetup.ApplyToScene();
            }
        }

        static bool IsDemonEye(Renderer r) => r.name.ToLowerInvariant().Contains("ojos");

        static GameObject AddDemon()
        {
            if (AssetDatabase.LoadAssetAtPath<GameObject>(DemonFbx) == null) return null;
            var (slots, eyes) = CreateDemonMaterials();
            SetUpModelImport(DemonFbx, name => slots.TryGetValue(name, out var m) ? m : null, DemonLength);
            EnsureDemonClipSettings();

            // Eyes are their own objects and get the glowing material.
            var go = PlaceModel(DemonFbx, "Demon (Texture ID mode, per slot)",
                r => IsDemonEye(r) ? eyes : null, // null = keep the remapped per-slot dither material
                targetHeight: 0f, targetLength: DemonLength, position: DemonPosition, yaw: DemonYaw,
                controllerPath: null, preferredClip: null);
            if (go != null) SetUpDemonAnimation(go);
            return go;
        }

        /// <summary>
        /// Idle loops; Attack and Hit are triggers that play once and return to Idle.
        /// Transitions have no blend time: the clips are stepped (12 fps), so a cut fits the style.
        /// </summary>
        /// <summary>Idle loops, Attack/Hit play once. Reimports only when something changes.</summary>
        static void EnsureDemonClipSettings()
        {
            var importer = (ModelImporter)AssetImporter.GetAtPath(DemonFbx);
            if (importer == null) return;
            var settings = importer.clipAnimations.Length > 0 ? importer.clipAnimations : importer.defaultClipAnimations;
            if (settings.Length == 0) return;
            bool changed = importer.clipAnimations.Length == 0;
            foreach (var c in settings)
            {
                bool loop = c.name.Contains("Idle");
                if (c.loopTime != loop) { c.loopTime = loop; changed = true; }
            }
            if (changed)
            {
                importer.clipAnimations = settings;
                importer.SaveAndReimport();
            }
        }

        static void SetUpDemonAnimation(GameObject go)
        {
            EnsureDemonClipSettings();
            var clips = LoadClips(DemonFbx);
            if (clips.Length == 0) { Debug.LogWarning("[DitherPipeline] Demon FBX has no animation clips."); return; }
            AnimationClip Clip(string n) => clips.FirstOrDefault(c => c.name.Contains(n));
            var idleClip = Clip("Idle");
            if (idleClip == null) { Debug.LogWarning("[DitherPipeline] Demon Idle clip not found."); return; }

            string path = DemonFolder + "/Demon_Test.controller";
            AssetDatabase.DeleteAsset(path);
            var controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            var sm = controller.layers[0].stateMachine;
            var idle = sm.AddState("Idle");
            idle.motion = idleClip;
            sm.defaultState = idle;
            foreach (var name in new[] { "Attack", "Hit" })
            {
                var clip = Clip(name);
                if (clip == null) continue;
                controller.AddParameter(name, AnimatorControllerParameterType.Trigger);
                var state = sm.AddState(name);
                state.motion = clip;
                var enter = sm.AddAnyStateTransition(state);
                enter.AddCondition(UnityEditor.Animations.AnimatorConditionMode.If, 0f, name);
                enter.duration = 0f;
                enter.canTransitionToSelf = false;
                var back = state.AddTransition(idle);
                back.hasExitTime = true;
                back.exitTime = 1f;
                back.duration = 0f;
            }
            AssetDatabase.SaveAssets();

            var animator = go.GetComponent<Animator>();
            if (animator == null) animator = go.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            // J / K test keys live on the camera.
            var cam = Camera.main;
            if (cam != null && cam.GetComponent<MonsterAnimTester>() == null) cam.gameObject.AddComponent<MonsterAnimTester>();
            Debug.Log($"[DitherPipeline] Demon animation set up: {string.Join(", ", clips.Select(c => c.name))}. Play: J = Attack, K = Hit.");
        }

        /// <summary>
        /// One dither material per source material slot. Each uses Texture ID mode on that slot's own
        /// base colour (a few keys per part) and the slot's AO map as cavity.
        /// </summary>
        static (System.Collections.Generic.Dictionary<string, Material> slots, Material eyes) CreateDemonMaterials()
        {
            var shader = Shader.Find(ShaderName);
            var ramp = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.RampPath);
            var noise = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.NoisePath);
            var grunge = AssetDatabase.LoadAssetAtPath<Texture2D>(DitherTextureGenerator.GrungePath);
            const int RowSkin = 3;

            Material Slot(string slot, float albedoDetail, params (Color key, int row)[] keys)
            {
                var m = GetMaterial("Demon_" + slot + "_Dither", shader, ramp, noise, grunge);
                m.SetFloat("_IdSource", 2);
                m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"{DemonFolder}/Demon_{slot}_BaseColor.png"));
                m.SetTexture("_MetallicMap", null);
                m.SetFloat("_MetalWeight", 0f);
                m.SetFloat("_KeyCount", keys.Length);
                for (int i = 0; i < keys.Length; i++)
                {
                    m.SetColor("_Key" + i, keys[i].key);
                    m.SetFloat("_KeyRow" + i, keys[i].row);
                }
                m.SetFloat("_AlbedoDetail", albedoDetail);
                m.SetFloat("_SpecFromMetallic", 0f);
                m.SetFloat("_SpecStrength", 0.2f);
                m.SetFloat("_CavitySource", 2);
                m.SetTexture("_OcclusionMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"{DemonFolder}/Demon_{slot}_AO.png"));
                m.SetFloat("_CavityStrength", 0.5f);
                m.SetFloat("_GrungeCoords", 0);
                m.SetTextureScale("_GrungeTex", new Vector2(3, 3));
                m.SetFloat("_GrungeStrength", 0.15f);
                m.SetFloat("_Cull", 0f); // thin parts (wings, legs) seen from both sides
                return m;
            }

            var slots = new System.Collections.Generic.Dictionary<string, Material>
            {
                // Pale lilac flesh with dark veins: one key, strong detail keeps the veins.
                ["body"] = Slot("body", 0.5f, (new Color(0.62f, 0.58f, 0.68f), RowSkin)),
                ["head"] = Slot("head", 0.5f, (new Color(0.66f, 0.60f, 0.68f), RowSkin), (new Color(0.40f, 0.18f, 0.22f), RowBlood)),
                // Bug body: dark red flesh, orange patches, pale greyish plates.
                ["bicho"] = Slot("bicho", 0.35f, (new Color(0.36f, 0.08f, 0.12f), RowBlood),
                    (new Color(0.62f, 0.36f, 0.16f), RowLeather), (new Color(0.48f, 0.44f, 0.46f), RowBone)),
                // Spikes and teeth: pale bone, near-black tips, magenta roots.
                ["puas_y_dientes"] = Slot("puas_y_dientes", 0.35f, (new Color(0.76f, 0.70f, 0.66f), RowBone),
                    (new Color(0.15f, 0.13f, 0.15f), RowLeather), (new Color(0.40f, 0.08f, 0.25f), RowBlood)),
                // Small legs: grey with red cuts.
                ["ojos_y_patitas"] = Slot("ojos_y_patitas", 0.35f, (new Color(0.38f, 0.38f, 0.44f), RowLeather),
                    (new Color(0.38f, 0.05f, 0.06f), RowBlood)),
            };

            var eyes = GetMaterial("Demon_Eyes_Dither", shader, ramp, noise, grunge);
            eyes.SetFloat("_IdSource", 0);
            eyes.SetFloat("_RampRow", RowEmber);
            eyes.SetFloat("_Ambient", 0.7f);
            eyes.SetFloat("_Exposure", 1.5f);
            eyes.SetFloat("_GrungeStrength", 0f);

            AssetDatabase.SaveAssets();
            return (slots, eyes);
        }

        // ---------------------------------------------------------------- Shared model placement
        /// <summary>
        /// Instantiates a model, assigns materials, scales it (to a height, or to its longest side),
        /// stands it on the ground at a position and loops one of its animation clips.
        /// </summary>
        static GameObject PlaceModel(string fbxPath, string name, System.Func<Renderer, Material> materialFor,
            float targetHeight, float targetLength, Vector3 position, float yaw, string controllerPath, string preferredClip)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            if (model == null) { Debug.LogWarning("[DitherPipeline] Model not found at " + fbxPath); return null; }

            var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
            go.name = name;

            foreach (var r in go.GetComponentsInChildren<Renderer>())
            {
                var mat = materialFor(r);
                if (mat != null) r.sharedMaterials = Enumerable.Repeat(mat, r.sharedMaterials.Length).ToArray();
                if (r is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = true; // bounds follow the animation
            }

            var bounds = GetBounds(go);
            float current = targetLength > 0f ? Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z) : bounds.size.y;
            float target = targetLength > 0f ? targetLength : targetHeight;
            if (current > 0.0001f) go.transform.localScale *= target / current;
            go.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            bounds = GetBounds(go);
            go.transform.position += position - new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);

            // Loop an animation clip (the preferred one if present) so the shading can be checked in motion.
            var clips = controllerPath != null ? LoadClips(fbxPath) : new AnimationClip[0];
            if (clips.Length > 0)
            {
                var importer = (ModelImporter)AssetImporter.GetAtPath(fbxPath);
                var settings = importer.clipAnimations.Length > 0 ? importer.clipAnimations : importer.defaultClipAnimations;
                if (settings.Any(c => !c.loopTime))
                {
                    foreach (var c in settings) c.loopTime = true;
                    importer.clipAnimations = settings;
                    importer.SaveAndReimport();
                    clips = LoadClips(fbxPath);
                }
                var clip = (preferredClip != null ? clips.FirstOrDefault(c => c.name.Contains(preferredClip)) : null) ?? clips[0];
                var controller = AnimatorController.CreateAnimatorControllerAtPathWithClip(controllerPath, clip);
                var animator = go.GetComponent<Animator>();
                if (animator == null) animator = go.AddComponent<Animator>();
                animator.runtimeAnimatorController = controller;
                animator.applyRootMotion = false;
                Debug.Log($"[DitherPipeline] {name}: playing '{clip.name}' (clips: {string.Join(", ", clips.Select(c => c.name))}).");
            }
            return go;
        }

        static AnimationClip[] LoadClips(string fbxPath) =>
            AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<AnimationClip>()
                .Where(c => !c.name.StartsWith("__preview__")).ToArray();

        static Bounds GetBounds(GameObject go)
        {
            // Skinned meshes: bake the current pose and measure real vertex positions
            // (renderer.bounds of a skinned mesh in edit mode can be far off).
            var renderers = go.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0) return new Bounds(go.transform.position, Vector3.zero);
            bool any = false;
            var b = new Bounds();
            void Add(Vector3 p) { if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p); }
            var baked = new Mesh();
            foreach (var r in renderers)
            {
                if (r is SkinnedMeshRenderer smr && smr.sharedMesh != null)
                {
                    smr.BakeMesh(baked, true);
                    var m = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
                    foreach (var v in baked.vertices) Add(m.MultiplyPoint3x4(v));
                }
                else
                {
                    Add(r.bounds.min);
                    Add(r.bounds.max);
                }
            }
            Object.DestroyImmediate(baked);
            return b;
        }

        internal static Material GetMaterial(string name, Shader shader, Texture2D ramp, Texture2D noise, Texture2D grunge)
        {
            string path = MatFolder + "/" + name + ".mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader) { name = name };
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.shader = shader;
            mat.SetTexture("_RampTex", ramp);
            mat.SetTexture("_DitherTex", noise);
            mat.SetTexture("_GrungeTex", grunge);
            mat.SetFloat("_Ambient", 0.18f);
            mat.SetFloat("_Wrap", 0.25f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        static Color HexColor(string hex)
        {
            ColorUtility.TryParseHtmlString(hex, out var c);
            return c;
        }
    }
}
