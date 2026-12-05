using System.IO;
using System.Linq;
using DitherPipeline.World;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Play-mode smoke test of the Abyss (works in batch mode, no -quit):
    /// Unity.exe -batchmode -projectPath ... -executeMethod DitherPipeline.Editor.AbyssPlayCheck.Run -worldOut C:/dir
    /// Spawns on the rim, lets the octree stream in, checks the player stands on a collider, then visits
    /// a ledge half way down the shaft and the pit floor, rendering a view at each stop. Exits 0 / 1.
    /// </summary>
    [InitializeOnLoad]
    public static class AbyssPlayCheck
    {
        const string Key = "AbyssPlayCheck.Active", OutKey = "AbyssPlayCheck.Out", DoneKey = "AbyssPlayCheck.Done", FailKey = "AbyssPlayCheck.Failed";
        static double _start;
        static int _phase, _frames;
        static bool _failed;
        static float _y0, _worstFrame;
        static Vector3 _stopPos;

        static AbyssPlayCheck()
        {
            if (SessionState.GetBool(Key, false)) EditorApplication.update += Tick;
        }

        [MenuItem("Tools/Dither Pipeline/Abyss/Run Play-Mode Check")]
        public static void Run()
        {
            string outDir = GetArg("-worldOut") ?? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "WorldCheck"));
            Directory.CreateDirectory(outDir);
            SessionState.SetString(OutKey, outDir);
            SessionState.SetBool(Key, true);
            SessionState.SetBool(DoneKey, false);
            SessionState.SetBool(FailKey, false);
            if (!File.Exists(AbyssSetup.ScenePath)) AbyssSetup.CreateScene(AbyssSetup.EnsureAssets());
            else EditorSceneManager.OpenScene(AbyssSetup.ScenePath);
            // -scatterLods off: compare against full-detail scatter (in memory only, the asset is not saved).
            if (GetArg("-scatterLods") is string lodArg)
            {
                var s = AssetDatabase.LoadAssetAtPath<AbyssSettings>(AbyssSetup.SettingsPath);
                if (s != null) s.scatterLods = lodArg != "off";
            }
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            _phase = 0;
            EditorApplication.EnterPlaymode();
        }

        static void Log(string s) => Debug.Log("[AbyssPlayCheck] " + s);
        static void Fail(string s) { Debug.LogError("[AbyssPlayCheck] FAIL: " + s); _failed = true; }

        static string Stats(AbyssStreamer w)
        {
            var chunks = w.Chunks.ToList();
            int meshed = chunks.Count(c => c.mesh != null), cols = chunks.Count(c => c.HasCollider);
            var levels = string.Join(" ", Enumerable.Range(0, w.settings.rootLevel + 1).Select(l => $"L{l}:{chunks.Count(c => c.key.level == l && c.mesh != null)}"));
            return $"chunks {chunks.Count}, meshed {meshed}, colliders {cols}, pending {w.PendingCount}, [{levels}], scatter {w.ScatterInstanceCount}, scatter colliders {w.Colliders?.Active.Count() ?? 0}, grass blades {w.GrassBladeCount}";
        }

        static bool GroundUnder(Vector3 pos, out RaycastHit hit)
        {
            hit = Physics.RaycastAll(pos + Vector3.up * 3f, Vector3.down, 12f)
                .Where(h => h.collider is MeshCollider && h.collider.name.StartsWith("Chunk"))
                .OrderBy(h => h.distance).FirstOrDefault();
            return hit.collider != null;
        }

        static void Tick()
        {
            if (!EditorApplication.isPlaying)
            {
                if (SessionState.GetBool(DoneKey, false))
                {
                    SessionState.SetBool(Key, false);
                    EditorApplication.update -= Tick;
                    SessionState.SetBool(DoneKey, false);
                    if (Application.isBatchMode) EditorApplication.Exit(SessionState.GetBool(FailKey, false) ? 1 : 0);
                }
                return;
            }
            var world = Object.FindFirstObjectByType<AbyssStreamer>();
            if (world == null || !world.Initialized) return;
            var player = world.player;
            string outDir = SessionState.GetString(OutKey, ".");
            double t = EditorApplication.timeSinceStartup;
            var p = world.Params;
            _worstFrame = Mathf.Max(_worstFrame, Time.unscaledDeltaTime);

            switch (_phase)
            {
                case 0:
                    if (world.GetComponent<AbyssStats>() == null) world.gameObject.AddComponent<AbyssStats>();
                    Log($"Scatter LODs: {(world.settings.scatterLods ? "on" : "off (full detail, hard cut-off)")}, fog: {(world.settings.fogEnabled ? "on" : "off")}");
                    _start = t;
                    _y0 = player.position.y;
                    Log($"Play started. Player at {player.position}. {Stats(world)}");
                    _phase = 1;
                    break;

                case 1: // stream in around the spawn
                    if (t - _start < 8.0) break;
                    Log($"After 8 s: {Stats(world)}; worst frame {_worstFrame * 1000f:0} ms; fps ~{1f / Mathf.Max(Time.smoothDeltaTime, 1e-4f):0}");
                    if (world.Chunks.Count(c => c.mesh != null) < 20) Fail("too few chunks meshed");
                    if (!world.Chunks.Any(c => c.HasCollider)) Fail("no colliders");
                    if (world.PendingCount > 0) Log("Note: builds still pending after 8 s");
                    if (!GroundUnder(player.position, out var hit)) Fail("no terrain collider under the player at spawn");
                    else Log($"Ground under spawn at {hit.point.y:0.00}, player {player.position.y:0.00} (start {_y0:0.00})");
                    if (player.position.y < _y0 - 2f) Fail("player sank / fell at spawn");
                    if (world.ScatterInstanceCount == 0) Fail("no scatter instances");
                    if (world.GrassBladeCount == 0) Fail("no grass blades near the spawn");
                    Log($"Waterfalls {world.Features?.waterfalls.Count ?? 0}, mist layers {world.Features?.MistLayerCount ?? 0}");
                    if (world.settings.pitMist && (world.Features?.MistLayerCount ?? 0) == 0) Fail("no pit mist");
                    {
                        var nav = world.GetComponent<AbyssNavMesh>();
                        bool onNav = UnityEngine.AI.NavMesh.SamplePosition(player.position, out var navHit, 3f, UnityEngine.AI.NavMesh.AllAreas);
                        Log($"NavMesh builds {nav?.Builds ?? 0}, player on NavMesh: {onNav}");
                        if (!onNav) Fail("no NavMesh under the player at spawn");
                    }
                    DitherPreviewRenderer.Render(Path.Combine(outDir, "play_spawn.png"), 360, 3);
                    Perf(world, "spawn");
                    _worstFrame = 0f;

                    // Look across the pit from the rim (camera rig paused) so the far LODs are in view.
                    {
                        var cam = Camera.main;
                        SetRig(cam, false);
                        cam.transform.position = player.position + Vector3.up * 4f;
                        cam.transform.LookAt(new Vector3(-player.position.x, -120f, -player.position.z));
                    }
                    _start = t;
                    _phase = 10;
                    break;

                case 10:
                    if (t - _start < 2.0) break;
                    DitherPreviewRenderer.Render(Path.Combine(outDir, "play_across.png"), 360, 3);
                    Perf(world, "across the pit");
                    SetRig(Camera.main, true);
                    _worstFrame = 0f;

                    // Teleport onto a ledge half way down the shaft.
                    {
                        float depth = (p.rimY - p.pitFloorY) * 0.5f;
                        if (!AbyssRoute.FindLedge(p, depth, p.spiralStartAngle + Mathf.PI, out var ledge, out var outward))
                        {
                            Fail($"no ledge to stand on near {depth:0} m down");
                            ledge = new Vector3(0f, p.rimY - depth, 0f);
                        }
                        _stopPos = ledge + Vector3.up * 0.1f;
                        var tangent = new Vector3(-outward.z, 0f, outward.x);
                        world.TeleportPlayer(_stopPos, Quaternion.LookRotation(tangent));
                        Log($"Teleported to a ledge {depth:0} m down at {_stopPos}");
                    }
                    _start = t;
                    _phase = 2;
                    break;

                case 2:
                    if (t - _start < 5.0) break;
                    Log($"On the ledge: {Stats(world)}; worst frame {_worstFrame * 1000f:0} ms; player {player.position}");
                    if (!GroundUnder(player.position, out var hit2)) Fail("no collider under the player on the ledge");
                    if (player.position.y < _stopPos.y - 2f) Fail("player fell off / through the ledge");
                    if (!UnityEngine.AI.NavMesh.SamplePosition(player.position, out _, 3f, UnityEngine.AI.NavMesh.AllAreas)) Log("Note: NavMesh not yet rebuilt on the ledge");
                    DitherPreviewRenderer.Render(Path.Combine(outDir, "play_ledge.png"), 360, 3);
                    Perf(world, "ledge");
                    _worstFrame = 0f;
                    if (p.tierCount > 0 && AbyssTiers.FindTop(p, 0, p.wellRadius + 260f, 0.6f, out var tierTop))
                    {
                        _stopPos = tierTop + Vector3.up * 0.1f;
                        world.TeleportPlayer(_stopPos, Quaternion.LookRotation(new Vector3(tierTop.x, 0f, tierTop.z)));
                        Log($"Teleported onto tier 0 at {_stopPos}");
                        _start = t;
                        _phase = 5;
                        break;
                    }
                    goto case 6;

                case 5:
                    if (t - _start < 5.0) break;
                    Log($"On tier 0: {Stats(world)}; worst frame {_worstFrame * 1000f:0} ms; player {player.position}");
                    if (!GroundUnder(player.position, out _)) Fail("no collider under the player on tier 0");
                    if (player.position.y < _stopPos.y - 2f) Fail("player fell through tier 0");
                    DitherPreviewRenderer.Render(Path.Combine(outDir, "play_tier.png"), 360, 3);
                    Perf(world, "tier 0");
                    _worstFrame = 0f;
                    goto case 6;

                case 6:
                    {
                        float a = p.spiralStartAngle;
                        float2 xz = -new float2(Mathf.Cos(a), Mathf.Sin(a)) * 90f;
                        float below = p.tierCount > 0 ? AbyssTiers.TierY(p, p.tierCount - 1) - p.tierHills - p.tierThickness.y - 30f : p.rimY - 40f;
                        float y = AbyssField.SurfaceY(p, xz, below);
                        _stopPos = new Vector3(xz.x, y + 0.1f, xz.y);
                        world.TeleportPlayer(_stopPos, Quaternion.LookRotation(new Vector3(-xz.x, 0f, -xz.y)));
                        Log($"Teleported to the pit floor at {_stopPos}");
                    }
                    _start = t;
                    _phase = 3;
                    break;

                case 3:
                    if (t - _start < 5.0) break;
                    Log($"On the floor: {Stats(world)}; worst frame {_worstFrame * 1000f:0} ms; player {player.position}");
                    if (!GroundUnder(player.position, out _)) Fail("no collider under the player on the pit floor");
                    if (player.position.y < _stopPos.y - 2f) Fail("player fell through the pit floor");
                    DitherPreviewRenderer.Render(Path.Combine(outDir, "play_floor.png"), 360, 3);
                    Perf(world, "floor");
                    _phase = 100;
                    SessionState.SetBool(DoneKey, true);
                    SessionState.SetBool(FailKey, _failed);
                    Log(_failed ? "Finished with failures." : "All checks passed.");
                    EditorApplication.ExitPlaymode();
                    break;
            }
        }

        /// <summary>Pauses or resumes the third-person camera rig so a check can aim the camera itself.</summary>
        static void SetRig(Camera cam, bool on)
        {
            if (cam != null && cam.GetComponent("ThirdPersonCamera") is Behaviour rig) rig.enabled = on;
        }

        /// <summary>Logs the AbyssStats snapshot and the measured cost of a camera render at this spot.</summary>
        static void Perf(AbyssStreamer world, string label)
        {
            var stats = world.GetComponent<AbyssStats>();
            if (stats != null) Log($"Perf {label}:\n" + stats.Format(stats.Take()));
            Log($"Perf {label}: " + RenderTiming(20));
        }

        /// <summary>Average time of a camera render at 640x360, waited out with a pixel read (CPU submit + GPU).</summary>
        static string RenderTiming(int n)
        {
            var cam = Camera.main;
            if (cam == null) return "no camera";
            var rt = new RenderTexture(640, 360, 24, RenderTextureFormat.ARGB32) { antiAliasing = 1 };
            rt.Create();
            var prev = cam.targetTexture;
            cam.targetTexture = rt;
            var px = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            void Sync() { var a = RenderTexture.active; RenderTexture.active = rt; px.ReadPixels(new Rect(0, 0, 1, 1), 0, 0); RenderTexture.active = a; }
            cam.Render(); Sync();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < n; i++) cam.Render();
            Sync();
            double ms = sw.Elapsed.TotalMilliseconds / n;
            cam.targetTexture = prev;
            rt.Release();
            Object.DestroyImmediate(rt);
            Object.DestroyImmediate(px);
            return $"{ms:0.00} ms per camera render ({n} renders at 640x360, CPU submit + GPU)";
        }

        static string GetArg(string name)
        {
            var args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            return null;
        }
    }
}
