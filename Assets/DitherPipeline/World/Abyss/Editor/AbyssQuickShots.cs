using System.IO;
using DitherPipeline.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// A fast look-dev check (a minute instead of the full batch check): builds one preview on tier 1 and
    /// renders the same view with different render options, to see what causes what.
    /// Batch: -executeMethod DitherPipeline.Editor.AbyssQuickShots.Run -worldOut DIR
    /// </summary>
    public static class AbyssQuickShots
    {
        public static void Run()
        {
            string outDir = GetArg("-worldOut") ?? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "WorldCheck"));
            Directory.CreateDirectory(outDir);
            try
            {
                var settings = AbyssSetup.EnsureAssets();
                if (!File.Exists(AbyssSetup.ScenePath)) AbyssSetup.CreateScene(settings);
                else EditorSceneManager.OpenScene(AbyssSetup.ScenePath);
                var streamer = Object.FindFirstObjectByType<AbyssStreamer>();
                var p = settings.BuildParams();
                if (!AbyssTiers.FindTop(p, 1, p.wellRadius + 260f, 0.6f + 1.9f, out var tpos)) { Debug.LogError("[Abyss] No tier 1 floor"); return; }
                var outward = new Vector3(tpos.x, 0f, tpos.z).normalized;
                var tangent = new Vector3(-outward.z, 0f, outward.x);
                var root = streamer.BuildEditorPreview(tpos);

                var cam = Camera.main;
                var vfog = cam.GetComponent<AbyssVolumetricFog>();
                var fade = cam.GetComponent<DitherDistanceFade>();
                var light = Object.FindFirstObjectByType<Light>();
                var scatter = root.transform.Find("Scatter");
                Vector3 eye = tpos - outward * 250f + tangent * 200f + Vector3.up * 160f;

                void Shot(string name)
                {
                    cam.transform.position = eye;
                    cam.transform.LookAt(tpos);
                    DitherPreviewRenderer.Render(Path.Combine(outDir, name + ".png"), 360, 3);
                    Debug.Log($"[Abyss] Shot {name}: _DitherDistanceFade = {Shader.GetGlobalVector("_DitherDistanceFade")}, cam at {cam.transform.position}, looking at {tpos}");
                }

                {
                    var ray = new Ray(eye, (tpos - eye).normalized);
                    var hits = new System.Collections.Generic.List<string>();
                    foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                        if (r.enabled && r.bounds.IntersectRay(ray, out float d) && d < 400f)
                            hits.Add($"{d:0}m {r.name} [{(r.sharedMaterial != null ? r.sharedMaterial.name + " / " + r.sharedMaterial.shader.name : "none")}] bounds {r.bounds.size}");
                    hits.Sort((a, b) => float.Parse(a.Split('m')[0]).CompareTo(float.Parse(b.Split('m')[0])));
                    Debug.Log("[Abyss] Along the view ray:\n" + string.Join("\n", hits.GetRange(0, Mathf.Min(15, hits.Count))));
                }
                Shot("q_base");
                if (vfog != null) vfog.enabled = false;
                Shot("q_nofog");
                if (fade != null) { fade.farStrength = 0f; fade.start = 1f; fade.end = 2f; fade.SendMessage("OnValidate"); }
                Shot("q_nofog_nodither");
                if (scatter != null) scatter.gameObject.SetActive(false);
                Shot("q_nofog_nodither_noscatter");
                if (light != null) light.shadows = LightShadows.None;
                Shot("q_nofog_nodither_noscatter_noshadow");
                var rd = AssetDatabase.LoadAssetAtPath<UnityEngine.Rendering.Universal.UniversalRendererData>("Assets/Settings/PC_Renderer.asset");
                var ssao = rd != null ? rd.rendererFeatures.Find(f => f != null && f.name == "ScreenSpaceAmbientOcclusion") : null;
                if (ssao != null)
                {
                    ssao.SetActive(false);
                    Shot("q_nofog_nodither_noscatter_noshadow_nossao");
                    if (fade != null) { fade.farStrength = 0.1f; fade.start = 40f; fade.end = 300f; fade.SendMessage("OnValidate"); }
                    if (vfog != null) vfog.enabled = true;
                    if (scatter != null) scatter.gameObject.SetActive(true);
                    if (light != null) light.shadows = LightShadows.Soft;
                    Shot("q_nossao_everything_else_on");
                    ssao.SetActive(true);
                }
                else Debug.LogWarning("[Abyss] SSAO feature not found");
                Debug.Log("[Abyss] Quick shots done: " + outDir);
            }
            catch (System.Exception e) { Debug.LogException(e); }
            finally { AbyssStreamer.ClearEditorPreview(); }
        }

        static string GetArg(string name)
        {
            var args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++) if (args[i] == name) return args[i + 1];
            return null;
        }
    }
}
