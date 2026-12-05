using System.IO;
using DitherPipeline.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// A fast look-dev check (a couple of minutes instead of the full batch check): builds one preview on tier 1
    /// and renders a few views three ways: with the 3D mist, with the flat tier haze sheets instead, and with
    /// neither. The settings asset is restored afterwards (only changed in memory).
    /// Batch: -executeMethod DitherPipeline.Editor.AbyssQuickShots.Run -worldOut DIR
    /// </summary>
    public static class AbyssQuickShots
    {
        public static void Run()
        {
            string outDir = GetArg("-worldOut") ?? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "WorldCheck"));
            Directory.CreateDirectory(outDir);
            AbyssSettings settings = null;
            bool hazeWas = false;
            try
            {
                settings = AbyssSetup.EnsureAssets();
                hazeWas = settings.tierHaze;
                if (!File.Exists(AbyssSetup.ScenePath)) AbyssSetup.CreateScene(settings);
                else EditorSceneManager.OpenScene(AbyssSetup.ScenePath);
                var streamer = Object.FindFirstObjectByType<AbyssStreamer>();
                var p = settings.BuildParams();
                if (!AbyssTiers.FindTop(p, 1, p.wellRadius + 260f, 0.6f + 1.9f, out var tpos)) { Debug.LogError("[Abyss] No tier 1 floor"); return; }
                var outward = new Vector3(tpos.x, 0f, tpos.z).normalized;
                var tangent = new Vector3(-outward.z, 0f, outward.x);

                var cam = Camera.main;
                var vfog = cam.GetComponent<AbyssVolumetricFog>();
                float gap0 = AbyssTiers.TierY(p, 0) - p.tierSpacing * 0.7f;
                Debug.Log($"[Abyss] Quick shots: tier 1 floor at {tpos}, haze band 0 at y {gap0:0}, band 1 at y {AbyssTiers.TierY(p, 1) - p.tierSpacing * 0.7f:0}");

                // (eye, target) pairs: above the band looking down on it, inside the gap looking across, and on the floor looking up into it.
                var views = new (string name, Vector3 eye, Vector3 at)[]
                {
                    ("above", tpos - outward * 250f + tangent * 200f + Vector3.up * 160f, tpos),
                    ("across", tpos + Vector3.up * 60f - tangent * 150f, tpos + tangent * 500f + Vector3.up * 40f - outward * 150f),
                    ("floor", tpos + Vector3.up * 8f, tpos + tangent * 300f + Vector3.up * 90f),
                    ("eye", tpos + Vector3.up * 3f, tpos - outward * 400f + Vector3.up * 3f),
                };

                void Shots(string variant)
                {
                    foreach (var v in views)
                    {
                        cam.transform.position = v.eye;
                        cam.transform.LookAt(v.at);
                        DitherPreviewRenderer.Render(Path.Combine(outDir, $"q_{v.name}_{variant}.png"), 360, 3);
                    }
                }

                settings.tierHaze = false;
                streamer.BuildEditorPreview(tpos);
                if (vfog != null) vfog.enabled = true;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Shots("mist3d");
                Debug.Log($"[Abyss] 3D mist shots in {sw.ElapsedMilliseconds} ms");
                if (vfog != null) vfog.enabled = false;
                Shots("off");
                DitherLook.Off = true;
                Shots("ditheroff");
                DitherLook.Off = false;

                AbyssStreamer.ClearEditorPreview();
                settings.tierHaze = true;
                streamer.BuildEditorPreview(tpos);
                Shots("sheets");
                if (vfog != null) vfog.enabled = true;
                Debug.Log("[Abyss] Quick shots done: " + outDir);
            }
            catch (System.Exception e) { Debug.LogException(e); }
            finally
            {
                if (settings != null) settings.tierHaze = hazeWas;
                AbyssStreamer.ClearEditorPreview();
            }
        }

        static string GetArg(string name)
        {
            var args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++) if (args[i] == name) return args[i + 1];
            return null;
        }
    }
}
