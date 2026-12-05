using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Tools > Dither Pipeline > Set Up Player Knight
    /// Turns the knight into a playable character: Idle/Run Animator driven by speed, a CharacterController
    /// with WASD movement, and an orbiting third-person camera (which keeps the low-res dither view).
    /// </summary>
    public static class DitherPlayerSetup
    {
        const string ControllerPath = "Assets/DitherPipeline/Knight/Knight_Player.controller";
        const string KnightMaterialPath = "Assets/DitherPipeline/Materials/Knight_Dither.mat";
        const float KnightHeight = 1.9f;

        [MenuItem("Tools/Dither Pipeline/Set Up Player Knight")]
        public static void SetUpMenu()
        {
            var player = SetUp();
            if (player == null) return;
            Selection.activeGameObject = player;
            EditorSceneManager.MarkSceneDirty(player.scene);
            Debug.Log("[DitherPipeline] Player ready. Play: click the Game view to capture the mouse, WASD to run, " +
                      "Shift to walk, mouse to orbit, scroll to zoom, Esc to release the cursor.");
        }

        public static GameObject SetUp()
        {
            string fbx = DitherTestSceneBuilder.KnightFbx;
            var knightMat = AssetDatabase.LoadAssetAtPath<Material>(KnightMaterialPath);

            // 1. Import: dither material on every slot, 1.9 m tall, Idle and Run loop.
            if (knightMat != null) DitherTestSceneBuilder.SetUpModelImport(fbx, _ => knightMat, KnightHeight, byHeight: true);

            // Mixamo clips retargeted in Blender and baked into the knight FBX (Idle/Walk/Run/Attack/AttackAlt).
            var mixamo = DitherMixamoSetup.TrySetUp(fbx);
            if (mixamo != null)
            {
                ContinueSetUp(fbx, knightMat, mixamo, out var p);
                DitherSteppedSetup.ApplyToScene();
                return p;
            }

            var importer = (ModelImporter)AssetImporter.GetAtPath(fbx);
            var settings = importer.clipAnimations.Length > 0 ? importer.clipAnimations : importer.defaultClipAnimations;
            if (settings.Length > 0 && (importer.clipAnimations.Length == 0 || settings.Any(c => !c.loopTime)))
            {
                foreach (var c in settings) c.loopTime = true;
                importer.clipAnimations = settings;
                importer.SaveAndReimport();
            }
            var clips = AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<AnimationClip>()
                .Where(c => !c.name.StartsWith("__preview__")).ToArray();
            var idleClip = clips.FirstOrDefault(c => c.name.Contains("Idle"));
            var runClip = clips.FirstOrDefault(c => c.name.Contains("Run"));
            AnimatorController controller = null;
            if (idleClip == null || runClip == null)
                Debug.LogWarning("[DitherPipeline] No Idle/Run clips on the knight yet: the player moves but is not animated.");
            else
                controller = BuildController(idleClip, runClip);
            ContinueSetUp(fbx, knightMat, controller, out var player);
            DitherSteppedSetup.ApplyToScene();
            return player;
        }

        // Idle <-> Run on Speed. No blend time: cuts suit stepped animation.
        static AnimatorController BuildController(AnimationClip idleClip, AnimationClip runClip)
        {
            AssetDatabase.DeleteAsset(ControllerPath);
            var controller = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
            controller.AddParameter("Speed", AnimatorControllerParameterType.Float);
            var sm = controller.layers[0].stateMachine;
            var idle = sm.AddState("Idle");
            idle.motion = idleClip;
            var run = sm.AddState("Run");
            run.motion = runClip;
            run.speedParameter = "Speed";      // walking (Speed 0.5) plays the run cycle at half speed
            run.speedParameterActive = true;
            sm.defaultState = idle;
            var toRun = idle.AddTransition(run);
            toRun.hasExitTime = false; toRun.duration = 0f;
            toRun.AddCondition(AnimatorConditionMode.Greater, 0.1f, "Speed");
            var toIdle = run.AddTransition(idle);
            toIdle.hasExitTime = false; toIdle.duration = 0f;
            toIdle.AddCondition(AnimatorConditionMode.Less, 0.1f, "Speed");
            AssetDatabase.SaveAssets();
            return controller;
        }

        static void ContinueSetUp(string fbx, Material knightMat, AnimatorController controller, out GameObject player)
        {
            // 3. Find the knight in the scene (or place one) and build the player around it.
            var scene = SceneManager.GetActiveScene();
            GameObject knight = null;
            foreach (var root in scene.GetRootGameObjects())
                if (knight == null)
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    if (PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject) &&
                        AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromOriginalSource(t.gameObject)) == fbx)
                    { knight = t.gameObject; break; }

            Vector3 spawn = Vector3.zero;
            if (knight == null)
            {
                knight = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(fbx));
            }
            else
            {
                spawn = knight.transform.position;
                var oldPlayer = knight.transform.parent != null ? knight.transform.parent.GetComponent<PlayerController>() : null;
                if (oldPlayer != null) { spawn = oldPlayer.transform.position; knight.transform.SetParent(null, true); Object.DestroyImmediate(oldPlayer.gameObject); }
            }
            spawn.y = DitherEnvironmentBuilder.GroundHeight(spawn.x, spawn.z) + 0.05f;

            foreach (var tt in knight.GetComponentsInChildren<Turntable>(true)) Object.DestroyImmediate(tt);
            knight.name = "Knight";
            knight.transform.localScale = Vector3.one; // the import scale now gives 1.9 m
            if (knightMat != null)
                foreach (var r in knight.GetComponentsInChildren<Renderer>(true))
                    r.sharedMaterials = Enumerable.Repeat(knightMat, r.sharedMaterials.Length).ToArray();
            foreach (var smr in knight.GetComponentsInChildren<SkinnedMeshRenderer>(true)) smr.updateWhenOffscreen = true;

            var animator = knight.GetComponent<Animator>();
            if (animator == null) animator = knight.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            animator.applyRootMotion = false;
            var avatar = AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<Avatar>().FirstOrDefault();
            if (avatar != null) animator.avatar = avatar;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            // The sword and shield are attached to the hand and forearm in the baked FBX now; the runtime
            // re-attach component is no longer needed.
            foreach (var wa in knight.GetComponentsInChildren<WeaponAttach>(true)) Object.DestroyImmediate(wa);
            // Optional stop-motion playback (T in Play mode).
            if (knight.GetComponent<SteppedAnimator>() == null) knight.AddComponent<SteppedAnimator>();

            // Player root: movement and collision live here; the model is a child turned to face +Z.
            player = new GameObject("Player");
            player.transform.position = spawn;
            player.transform.rotation = Quaternion.Euler(0f, 180f, 0f); // face the arch, camera behind
            knight.transform.SetParent(player.transform, false);
            knight.transform.localPosition = Vector3.zero;
            knight.transform.localRotation = Quaternion.identity;
            knight.transform.localRotation = FacingCorrection(knight);

            var cc = player.AddComponent<CharacterController>();
            cc.height = KnightHeight;
            cc.center = new Vector3(0f, KnightHeight / 2f, 0f);
            cc.radius = 0.35f;
            cc.stepOffset = 0.35f;
            cc.slopeLimit = 50f;
            player.AddComponent<PlayerController>();

            // 4. Ground must be solid for the CharacterController.
            EnsureGroundCollider();

            // 5. Camera: orbit the player; LowResCamera / fog / palette components stay on it.
            var cam = Camera.main;
            if (cam != null)
            {
                var tpc = cam.GetComponent<ThirdPersonCamera>();
                if (tpc == null) tpc = cam.gameObject.AddComponent<ThirdPersonCamera>();
                tpc.target = player.transform;
                tpc.minDistance = 1.5f;
                tpc.maxDistance = 14f;
                var back = player.transform.rotation * Vector3.back;
                cam.transform.position = player.transform.position + Vector3.up * 2.4f + back * 4.5f;
                cam.transform.LookAt(player.transform.position + Vector3.up * 1.5f);
                cam.nearClipPlane = 0.05f;
            }
        }

        /// <summary>
        /// Which way does the model face? Measured from the foot -> toe bones, so it is right whatever
        /// axis convention the FBX used. Returns the local rotation that makes the model face +Z.
        /// </summary>
        static Quaternion FacingCorrection(GameObject knight)
        {
            var all = knight.GetComponentsInChildren<Transform>(true);
            var foot = all.FirstOrDefault(t => t.name == "foot.L");
            var toe = all.FirstOrDefault(t => t.name == "toe.L");
            if (foot == null || toe == null)
            {
                Debug.LogWarning("[DitherPipeline] foot.L / toe.L not found; assuming the knight faces +Z.");
                return Quaternion.identity;
            }
            var parent = knight.transform.parent;
            Vector3 fwd = parent.InverseTransformDirection(toe.position - foot.position);
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-6f) return Quaternion.identity;
            // Yaw only: a 180-degree FromToRotation could pick a sideways axis and flip the model over.
            return Quaternion.Euler(0f, Vector3.SignedAngle(fwd.normalized, Vector3.forward, Vector3.up), 0f);
        }

        static void EnsureGroundCollider()
        {
            foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
            {
                var ground = root.name == "Environment" ? root.transform.Find("Ground") : (root.name == "Ground" ? root.transform : null);
                if (ground == null) continue;
                var mf = ground.GetComponent<MeshFilter>();
                if (ground.GetComponent<Collider>() == null && mf != null)
                    ground.gameObject.AddComponent<MeshCollider>().sharedMesh = mf.sharedMesh;
            }
        }
    }
}
