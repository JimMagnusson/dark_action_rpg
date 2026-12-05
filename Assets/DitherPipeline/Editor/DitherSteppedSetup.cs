using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Tools > Dither Pipeline > Stepped Animation On All Animators
    /// Gives every Animator in the open scene (knight, demon, ...) the same stepped playback,
    /// so all characters move at the same limited frame rate. T toggles them together in Play mode.
    /// </summary>
    public static class DitherSteppedSetup
    {
        public const float DefaultFps = 12f;

        [MenuItem("Tools/Dither Pipeline/Stepped Animation On All Animators")]
        public static void Menu()
        {
            int n = ApplyToScene();
            EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            Debug.Log($"[DitherPipeline] Stepped {DefaultFps} fps playback on {n} animator(s). T toggles stepped / smooth in Play mode.");
        }

        public static int ApplyToScene(float fps = DefaultFps)
        {
            int count = 0;
            foreach (var animator in Object.FindObjectsByType<Animator>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var stepped = animator.GetComponent<SteppedAnimator>();
                if (stepped == null) stepped = animator.gameObject.AddComponent<SteppedAnimator>();
                stepped.stepped = true;            // same starting state everywhere, so T keeps them in sync
                stepped.framesPerSecond = fps;
                EditorUtility.SetDirty(stepped);
                count++;
            }
            return count;
        }
    }
}
