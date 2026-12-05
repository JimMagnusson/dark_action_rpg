using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Renders the open scene's main camera at the low internal resolution and saves a PNG
    /// (scaled up with point filtering) next to the project folder. Also reports shader errors.
    /// Batch use: Unity.exe -batchmode -projectPath ... -executeMethod DitherPipeline.Editor.DitherPreviewRenderer.BatchBuildAndRender -previewOut C:/path/out.png -quit
    /// </summary>
    public static class DitherPreviewRenderer
    {
        [MenuItem("Tools/Dither Pipeline/Render Preview PNG")]
        public static void RenderMenu()
        {
            string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "DitherPreview.png"));
            Render(path, 360, 3);
            EditorUtility.RevealInFinder(path);
        }

        public static void BatchBuildAndRender()
        {
            string outPath = GetArg("-previewOut") ?? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "DitherPreview.png"));
            try
            {
                DitherTestSceneBuilder.BuildInternal();
                ReportShader();
                PoseAnimatedModels(1.0f);
                ApplyDefaultPattern();
                Render(outPath, 1080, 1);
                EditorSceneManager.OpenScene("Assets/DitherPipeline/DitherKnightTest.unity");
                Debug.Log("[DitherPipeline] Batch done: " + outPath);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorApplication.Exit(1);
            }
        }

        /// <summary>Edit mode shows the bind pose; sample each animator's first clip so the preview shows a real pose.</summary>
        static void PoseAnimatedModels(float time)
        {
            foreach (var animator in UnityEngine.Object.FindObjectsByType<Animator>(FindObjectsSortMode.None))
            {
                var controller = animator.runtimeAnimatorController;
                if (controller == null || controller.animationClips.Length == 0) continue;
                var clip = controller.animationClips[0];
                clip.SampleAnimation(animator.gameObject, Mathf.Min(time, clip.length));
            }
        }

        /// <summary>Use the same dither pattern PaletteSwitcher starts with in Play mode.</summary>
        static void ApplyDefaultPattern()
        {
            var set = Resources.Load<DitherPaletteSet>("DitherPaletteSet");
            var entry = set != null ? set.patterns.Find(p => p.name == PaletteSwitcher.DefaultPattern) : null;
            if (entry == null || entry.texture == null) return;
            Shader.SetGlobalTexture("_DitherPatternTex", entry.texture);
            Shader.SetGlobalVector("_DitherPatternSize", new Vector4(entry.texture.width, entry.texture.height, 0, 0));
        }

        static void ReportShader()
        {
            var shader = Shader.Find("DitherPipeline/RampLit");
            if (shader == null) { Debug.LogError("[DitherPipeline] shader missing"); return; }
            var messages = ShaderUtil.GetShaderMessages(shader);
            Debug.Log($"[DitherPipeline] Shader messages: {messages.Length}, hasError={ShaderUtil.ShaderHasError(shader)}");
            foreach (var m in messages)
                Debug.Log($"[DitherPipeline] Shader {m.severity}: {m.message} (line {m.line}) {m.messageDetails}");
        }

        public static void Render(string outPath, int height, int upscale)
        {
            var cam = Camera.main;
            if (cam == null) { Debug.LogError("[DitherPipeline] No main camera in the open scene."); return; }

            int width = Mathf.RoundToInt(height * 16f / 9f);
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32) { filterMode = FilterMode.Point, antiAliasing = 1 };
            rt.Create();
            var prev = cam.targetTexture;
            cam.targetTexture = rt;
            cam.Render();
            cam.targetTexture = prev;

            var active = RenderTexture.active;
            RenderTexture.active = rt;
            var small = new Texture2D(width, height, TextureFormat.RGBA32, false);
            small.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            small.Apply();
            RenderTexture.active = active;
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);

            var big = new Texture2D(width * upscale, height * upscale, TextureFormat.RGBA32, false);
            var src = small.GetPixels32();
            var dst = new Color32[big.width * big.height];
            for (int y = 0; y < big.height; y++)
                for (int x = 0; x < big.width; x++)
                    dst[y * big.width + x] = src[(y / upscale) * width + (x / upscale)];
            big.SetPixels32(dst);
            big.Apply();
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllBytes(outPath, big.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(small);
            UnityEngine.Object.DestroyImmediate(big);
            Debug.Log("[DitherPipeline] Preview saved: " + outPath);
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
