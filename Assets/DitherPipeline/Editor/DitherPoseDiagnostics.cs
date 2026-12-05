using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Tools > Dither Pipeline > Diagnostics > Knight Pose Sheet
    /// Poses a temporary copy of the knight in each Mixamo clip (plain grey material, floating far above
    /// the scene), renders front and side views into KnightPoseSheet.png next to the project folder,
    /// and writes KnightPoseReport.txt comparing foot direction and knee bend of the knight with the
    /// original Mixamo skeleton at the same frames.
    /// </summary>
    public static class DitherPoseDiagnostics
    {
        const int CellW = 300, CellH = 400;
        static readonly (string clip, float t)[] Samples =
        {
            ("Idle", 0.25f), ("Idle", 0.65f), ("Walk", 0.25f), ("Walk", 0.75f),
            ("Run", 0.25f), ("Run", 0.75f), ("Attack", 0.4f), ("AttackAlt", 0.4f),
        };

        [MenuItem("Tools/Dither Pipeline/Diagnostics/Knight Pose Sheet")]
        public static void Run()
        {
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string sheetPath = Path.Combine(root, "KnightPoseSheet.png");
            string reportPath = Path.Combine(root, "KnightPoseReport.txt");

            var knightPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(DitherTestSceneBuilder.KnightFbx);
            var clips = new Dictionary<string, AnimationClip>();
            var sources = new Dictionary<string, GameObject>();
            foreach (var file in Directory.GetFiles(DitherMixamoSetup.MixamoFolder, "*.fbx"))
            {
                string path = file.Replace('\\', '/');
                string name = Path.GetFileNameWithoutExtension(path);
                var clip = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().FirstOrDefault(c => !c.name.StartsWith("__preview__"));
                if (clip != null) { clips[name] = clip; sources[name] = AssetDatabase.LoadAssetAtPath<GameObject>(path); }
            }

            var report = new StringBuilder();
            var knightAvatar = AssetDatabase.LoadAllAssetsAtPath(DitherTestSceneBuilder.KnightFbx).OfType<Avatar>().FirstOrDefault();
            report.AppendLine($"Knight avatar: {(knightAvatar == null ? "none" : $"valid={knightAvatar.isValid} human={knightAvatar.isHuman}")}");

            var offset = new Vector3(0f, 300f, 0f); // far above the scene: only sky behind
            var knight = Object.Instantiate(knightPrefab, offset, Quaternion.identity);
            var grey = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = new Color(0.7f, 0.7f, 0.7f) };
            foreach (var r in knight.GetComponentsInChildren<Renderer>())
                r.sharedMaterials = Enumerable.Repeat(grey, r.sharedMaterials.Length).ToArray();

            var camGo = new GameObject("PoseCam");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.15f, 0.15f, 0.18f);
            cam.orthographic = true;
            cam.orthographicSize = 1.15f;
            cam.nearClipPlane = 0.1f; cam.farClipPlane = 20f;
            var lightGo = new GameObject("PoseLight");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.3f;

            var rt = new RenderTexture(CellW, CellH, 24, RenderTextureFormat.ARGB32);
            int cols = Samples.Length, rows = 2;
            var sheet = new Texture2D(CellW * cols, CellH * rows, TextureFormat.RGB24, false);
            var cell = new Texture2D(CellW, CellH, TextureFormat.RGB24, false);

            // Facing of the knight model, from its own foot -> toe bones.
            Transform KB(GameObject go, string n) => go.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == n);

            AnimationMode.StartAnimationMode();
            try
            {
                for (int i = 0; i < Samples.Length; i++)
                {
                    var (clipName, tNorm) = Samples[i];
                    report.AppendLine($"\n== {clipName} @ {tNorm:0.00}");
                    if (!clips.TryGetValue(clipName, out var clip)) { report.AppendLine("  (clip missing)"); continue; }
                    float time = tNorm * clip.length;

                    AnimationMode.BeginSampling();
                    AnimationMode.SampleAnimationClip(knight, clip, time);
                    AnimationMode.EndSampling();

                    Vector3 fwd = Flat(KB(knight, "toe.L").position - KB(knight, "foot.L").position + KB(knight, "toe.R").position - KB(knight, "foot.R").position);
                    Measure(report, "knight", KB(knight, "spine"), KB(knight, "thigh.L"), KB(knight, "shin.L"), KB(knight, "foot.L"), KB(knight, "toe.L"),
                        KB(knight, "thigh.R"), KB(knight, "shin.R"), KB(knight, "foot.R"), KB(knight, "toe.R"));

                    // Same frame on the original Mixamo skeleton.
                    if (sources.TryGetValue(clipName, out var srcPrefab))
                    {
                        var src = Object.Instantiate(srcPrefab, offset + Vector3.right * 50f, Quaternion.identity);
                        AnimationMode.BeginSampling();
                        AnimationMode.SampleAnimationClip(src, clip, time);
                        AnimationMode.EndSampling();
                        Transform MB(string n) => src.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "mixamorig:" + n);
                        Measure(report, "mixamo", MB("Hips"), MB("LeftUpLeg"), MB("LeftLeg"), MB("LeftFoot"), MB("LeftToeBase"),
                            MB("RightUpLeg"), MB("RightLeg"), MB("RightFoot"), MB("RightToeBase"));
                        Object.DestroyImmediate(src);
                    }

                    // Front and side renders around the hips.
                    Vector3 center = KB(knight, "spine").position + Vector3.up * 0.0f;
                    Vector3 face = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
                    for (int v = 0; v < rows; v++)
                    {
                        Vector3 dir = v == 0 ? face : Vector3.Cross(Vector3.up, face); // front, then the knight's right side
                        cam.transform.position = center + dir * 6f;
                        cam.transform.LookAt(center);
                        lightGo.transform.rotation = Quaternion.LookRotation(-dir + Vector3.down * 0.6f + Vector3.Cross(Vector3.up, dir) * 0.4f);
                        cam.targetTexture = rt;
                        cam.Render();
                        RenderTexture.active = rt;
                        cell.ReadPixels(new Rect(0, 0, CellW, CellH), 0, 0);
                        cell.Apply();
                        RenderTexture.active = null;
                        sheet.SetPixels(i * CellW, (rows - 1 - v) * CellH, CellW, CellH, cell.GetPixels());
                    }
                }
            }
            finally
            {
                AnimationMode.StopAnimationMode();
                cam.targetTexture = null;
                Object.DestroyImmediate(knight);
                Object.DestroyImmediate(camGo);
                Object.DestroyImmediate(lightGo);
                Object.DestroyImmediate(grey);
                rt.Release();
            }

            File.WriteAllBytes(sheetPath, sheet.EncodeToPNG());
            File.WriteAllText(reportPath, report.ToString());
            Debug.Log("[DitherPipeline] Pose sheet: " + sheetPath + "  report: " + reportPath +
                      "\nColumns: " + string.Join(" | ", Samples.Select(s => $"{s.clip} {s.t:0.00}")) + ". Top row front, bottom row side.");
        }

        static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        /// <summary>Knee bend and foot yaw (relative to the hips' facing) per leg.</summary>
        static void Measure(StringBuilder sb, string who, Transform hips, Transform thL, Transform shL, Transform ftL, Transform toL,
            Transform thR, Transform shR, Transform ftR, Transform toR)
        {
            if (hips == null || thL == null || shL == null || ftL == null || toL == null || thR == null || shR == null || ftR == null || toR == null)
            {
                sb.AppendLine($"  {who}: bones missing");
                return;
            }
            Vector3 facing = Flat((toL.position - ftL.position).normalized + (toR.position - ftR.position).normalized);
            float Knee(Transform th, Transform sh, Transform ft) => Vector3.Angle(sh.position - th.position, ft.position - sh.position);
            float FootYaw(Transform ft, Transform to) => Vector3.SignedAngle(facing, Flat(to.position - ft.position), Vector3.up);
            float FootPitch(Transform ft, Transform to)
            {
                var d = to.position - ft.position;
                return Mathf.Atan2(d.y, Flat(d).magnitude) * Mathf.Rad2Deg;
            }
            sb.AppendLine($"  {who,-7} L knee {Knee(thL, shL, ftL),6:0.0}  foot yaw {FootYaw(ftL, toL),6:0.0}  pitch {FootPitch(ftL, toL),6:0.0} | " +
                          $"R knee {Knee(thR, shR, ftR),6:0.0}  foot yaw {FootYaw(ftR, toR),6:0.0}  pitch {FootPitch(ftR, toR),6:0.0}");
        }
    }
}
