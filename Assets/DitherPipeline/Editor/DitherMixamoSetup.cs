using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Mixamo animations on the knight through Unity's Humanoid retargeting:
    ///  - the knight's own rig (Blender metarig names) gets a hand-written Humanoid bone map and a
    ///    corrected T-pose reference (it is modelled in a combat stance);
    ///  - the Mixamo clips (Knight/Mixamo/*.fbx, "Without Skin") import as Humanoid, in place;
    ///  - an Animator controller: Idle/Walk/Run blend on Speed, Attack and AttackAlt triggers.
    /// Used by DitherPlayerSetup when the Mixamo folder exists.
    /// </summary>
    public static class DitherMixamoSetup
    {
        public const string MixamoFolder = "Assets/DitherPipeline/Knight/Mixamo";
        const string ControllerPath = "Assets/DitherPipeline/Knight/Knight_Mixamo.controller";

        // Unity humanoid bone -> knight bone (Blender metarig names).
        static readonly Dictionary<string, string> KnightMap = new Dictionary<string, string>
        {
            { "Hips", "spine" }, { "Spine", "stomach" }, { "Chest", "chest" }, { "Head", "head" },
            { "LeftShoulder", "shoulder.L" }, { "LeftUpperArm", "upper_arm.L" }, { "LeftLowerArm", "forearm.L" }, { "LeftHand", "hand.L" },
            { "RightShoulder", "shoulder.R" }, { "RightUpperArm", "upper_arm.R" }, { "RightLowerArm", "forearm.R" }, { "RightHand", "hand.R" },
            { "LeftUpperLeg", "thigh.L" }, { "LeftLowerLeg", "shin.L" }, { "LeftFoot", "foot.L" }, { "LeftToes", "toe.L" },
            { "RightUpperLeg", "thigh.R" }, { "RightLowerLeg", "shin.R" }, { "RightFoot", "foot.R" }, { "RightToes", "toe.R" },
        };

        public static bool HasMixamoClips => Directory.Exists(MixamoFolder) &&
                                            Directory.GetFiles(MixamoFolder, "*.fbx").Length > 0;

        [MenuItem("Tools/Dither Pipeline/Set Up Knight Mixamo Clips")]
        public static void Menu()
        {
            var c = TrySetUp(DitherTestSceneBuilder.KnightFbx);
            Debug.Log(c != null ? "[DitherPipeline] Knight controller ready: " + ControllerPath
                                : "[DitherPipeline] Knight clip setup failed, see the messages above.");
        }

        /// <summary>
        /// The Mixamo clips are retargeted onto the knight's own rig in Blender (Blender/scripts/knight_retarget.py)
        /// and baked into the knight FBX as takes "metarig|Idle", "metarig|Run", ... This imports the knight as a
        /// Generic rig, loops the locomotion clips and builds the controller. Returns null if the clips are missing.
        /// (Unity Humanoid retargeting is not used: it bent this rig's legs wrongly.)
        /// </summary>
        public static AnimatorController TrySetUp(string knightFbx)
        {
            var importer = (ModelImporter)AssetImporter.GetAtPath(knightFbx);
            if (importer == null) return null;
            if (importer.animationType != ModelImporterAnimationType.Generic)
            {
                importer.animationType = ModelImporterAnimationType.Generic;
                importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                importer.optimizeGameObjects = false;
                importer.SaveAndReimport();
            }

            var settings = importer.clipAnimations.Length > 0 ? importer.clipAnimations : importer.defaultClipAnimations;
            bool changed = importer.clipAnimations.Length == 0;
            foreach (var c in settings)
            {
                string shortName = c.takeName.Contains("|") ? c.takeName.Substring(c.takeName.LastIndexOf('|') + 1) : c.takeName;
                bool loop = shortName == "Idle" || shortName == "Walk" || shortName == "Run";
                if (c.name != shortName || c.loopTime != loop) { c.name = shortName; c.loopTime = loop; changed = true; }
            }
            if (changed && settings.Length > 0)
            {
                importer.clipAnimations = settings;
                importer.SaveAndReimport();
            }

            var clips = AssetDatabase.LoadAllAssetsAtPath(knightFbx).OfType<AnimationClip>()
                .Where(c => !c.name.StartsWith("__preview__"))
                .GroupBy(c => c.name).ToDictionary(g => g.Key, g => g.First());
            if (!clips.ContainsKey("Idle") || !clips.ContainsKey("Run"))
            {
                Debug.LogError("[DitherPipeline] The knight FBX needs Idle and Run takes (run Blender/scripts/knight_retarget.py). Found: " +
                               string.Join(", ", clips.Keys));
                return null;
            }
            Debug.Log("[DitherPipeline] Knight clips: " + string.Join(", ", clips.Keys));
            return BuildController(clips);
        }

        // ------------------------------------------------------------------ knight avatar
        static bool SetUpKnightHumanoid(string fbx)
        {
            var importer = (ModelImporter)AssetImporter.GetAtPath(fbx);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(fbx);
            if (importer == null || prefab == null) return false;

            var inst = Object.Instantiate(prefab);
            inst.name = prefab.name; // skeleton root name must match the model root
            try
            {
                var bones = inst.GetComponentsInChildren<Transform>(true);
                Transform B(string n) => bones.FirstOrDefault(t => t.name == n);
                var missing = KnightMap.Values.Where(n => B(n) == null).ToArray();
                if (missing.Length > 0)
                {
                    Debug.LogError("[DitherPipeline] Knight bones not found: " + string.Join(", ", missing));
                    return false;
                }

                // Model axes from the skeleton itself: forward = heel -> toe, right = up x forward.
                Vector3 fwd = B("toe.L").position - B("foot.L").position;
                fwd.y = 0f;
                fwd.Normalize();
                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

                // Reference T-pose: spine and legs straight, arms straight out to the sides.
                Align(B("stomach"), B("chest"), Vector3.up);
                Align(B("chest"), B("head"), Vector3.up);
                foreach (var (side, dir) in new[] { ("L", -right), ("R", right) })
                {
                    Align(B("thigh." + side), B("shin." + side), Vector3.down);
                    Align(B("shin." + side), B("foot." + side), Vector3.down);
                    Align(B("upper_arm." + side), B("forearm." + side), dir);
                    Align(B("forearm." + side), B("hand." + side), dir);
                    var fingers = B("fingers.start." + side);
                    if (fingers != null) Align(B("hand." + side), fingers, dir);
                }

                var hd = new HumanDescription
                {
                    human = KnightMap.Select(kv => new HumanBone
                    {
                        humanName = kv.Key, boneName = kv.Value, limit = new HumanLimit { useDefaultValues = true },
                    }).ToArray(),
                    skeleton = bones.Select(t => new SkeletonBone
                    {
                        name = t.name, position = t.localPosition, rotation = t.localRotation, scale = t.localScale,
                    }).ToArray(),
                    upperArmTwist = 0.5f, lowerArmTwist = 0.5f, upperLegTwist = 0.5f, lowerLegTwist = 0.5f,
                    armStretch = 0.05f, legStretch = 0.05f, feetSpacing = 0f, hasTranslationDoF = false,
                };

                importer.animationType = ModelImporterAnimationType.Human;
                importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                importer.optimizeGameObjects = false; // the sword and shield are re-attached to hand bones at runtime
                importer.humanDescription = hd;
                importer.SaveAndReimport();
            }
            finally
            {
                Object.DestroyImmediate(inst);
            }

            var avatar = AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<Avatar>().FirstOrDefault();
            bool ok = avatar != null && avatar.isValid && avatar.isHuman;
            if (ok) Debug.Log("[DitherPipeline] Knight Humanoid avatar is valid.");
            else Debug.LogError("[DitherPipeline] Knight Humanoid avatar is not valid. Open the knight FBX > Rig > Configure to inspect.");
            return ok;
        }

        /// <summary>Rotate a bone so the direction to its child points along dir (children follow).</summary>
        static void Align(Transform bone, Transform child, Vector3 dir)
        {
            if (bone == null || child == null) return;
            Vector3 cur = child.position - bone.position;
            if (cur.sqrMagnitude < 1e-8f) return;
            bone.rotation = Quaternion.FromToRotation(cur.normalized, dir.normalized) * bone.rotation;
        }

        // ------------------------------------------------------------------ Mixamo clips
        static Dictionary<string, AnimationClip> ImportMixamoClips()
        {
            var result = new Dictionary<string, AnimationClip>();
            foreach (var file in Directory.GetFiles(MixamoFolder, "*.fbx"))
            {
                string path = file.Replace('\\', '/');
                string clipName = Path.GetFileNameWithoutExtension(path); // Idle, Walk, Run, Attack, AttackAlt
                bool loop = clipName == "Idle" || clipName == "Walk" || clipName == "Run";
                var importer = (ModelImporter)AssetImporter.GetAtPath(path);
                if (importer == null) continue;

                if (importer.animationType != ModelImporterAnimationType.Human || importer.materialImportMode != ModelImporterMaterialImportMode.None)
                {
                    importer.animationType = ModelImporterAnimationType.Human;
                    importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel; // Mixamo names map automatically
                    importer.materialImportMode = ModelImporterMaterialImportMode.None;
                    importer.SaveAndReimport();
                }

                var clips = importer.clipAnimations.Length > 0 ? importer.clipAnimations : importer.defaultClipAnimations;
                foreach (var c in clips)
                {
                    c.name = clipName;
                    c.loopTime = loop;
                    // In place: root motion is baked into the pose; the PlayerController does the moving.
                    c.lockRootRotation = true;
                    c.lockRootHeightY = true;
                    c.lockRootPositionXZ = true;
                    c.keepOriginalOrientation = true;
                    c.keepOriginalPositionY = true;
                    c.keepOriginalPositionXZ = true;
                }
                importer.clipAnimations = clips;
                importer.SaveAndReimport();

                var avatar = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Avatar>().FirstOrDefault();
                if (avatar == null || !avatar.isValid) Debug.LogWarning("[DitherPipeline] Mixamo avatar not valid for " + path);
                var clip = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().FirstOrDefault(c => !c.name.StartsWith("__preview__"));
                if (clip != null) result[clipName] = clip;
            }
            Debug.Log("[DitherPipeline] Mixamo clips: " + string.Join(", ", result.Keys));
            return result;
        }

        // ------------------------------------------------------------------ controller
        static AnimatorController BuildController(Dictionary<string, AnimationClip> clips)
        {
            AssetDatabase.DeleteAsset(ControllerPath);
            var controller = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
            controller.AddParameter("Speed", AnimatorControllerParameterType.Float);
            var sm = controller.layers[0].stateMachine;

            // Locomotion blend tree: 0 = Idle, 0.5 = Walk, 1 = Run.
            var locomotion = controller.CreateBlendTreeInController("Locomotion", out var tree, 0);
            tree.blendType = BlendTreeType.Simple1D;
            tree.blendParameter = "Speed";
            tree.useAutomaticThresholds = false;
            tree.AddChild(clips["Idle"], 0f);
            if (clips.TryGetValue("Walk", out var walk)) tree.AddChild(walk, 0.5f);
            tree.AddChild(clips["Run"], 1f);
            sm.defaultState = locomotion;

            foreach (var name in new[] { "Attack", "AttackAlt" })
            {
                if (!clips.TryGetValue(name, out var clip)) continue;
                controller.AddParameter(name, AnimatorControllerParameterType.Trigger);
                var state = sm.AddState(name);
                state.motion = clip;
                state.tag = "Attack"; // PlayerController stops moving while this plays
                var enter = sm.AddAnyStateTransition(state);
                enter.AddCondition(AnimatorConditionMode.If, 0f, name);
                enter.duration = 0.08f;
                enter.canTransitionToSelf = false;
                var back = state.AddTransition(locomotion);
                back.hasExitTime = true;
                back.exitTime = 0.92f;
                back.duration = 0.12f;
            }
            AssetDatabase.SaveAssets();
            return controller;
        }
    }
}
