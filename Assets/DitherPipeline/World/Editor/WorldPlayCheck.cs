using System.IO;
using System.Linq;
using DitherPipeline.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DitherPipeline.Editor
{
    /// <summary>
    /// Automated play-mode smoke test of the streaming world (works in batch mode):
    /// Unity.exe -batchmode -projectPath ... -executeMethod DitherPipeline.Editor.WorldPlayCheck.Run -worldOut C:/dir
    /// (no -quit: the editor exits by itself). Enters Play in the procedural scene, waits for streaming,
    /// renders a view, walks the player several hundred metres (forcing floating-origin shifts),
    /// removes a scatter instance and checks it was saved, then exits with 0 (ok) or 1 (failure).
    /// </summary>
    [InitializeOnLoad]
    public static class WorldPlayCheck
    {
        const string Key = "WorldPlayCheck.Active", OutKey = "WorldPlayCheck.Out", DoneKey = "WorldPlayCheck.Done", FailKey = "WorldPlayCheck.Failed";
        static double _start;
        static int _phase;
        static float _oldThreshold;
        static bool _failed;
        static int _shifts;

        static WorldPlayCheck()
        {
            if (SessionState.GetBool(Key, false)) EditorApplication.update += Tick;
        }

        [MenuItem("Tools/Dither Pipeline/World/Run Play-Mode Check")]
        public static void Run()
        {
            string outDir = GetArg("-worldOut") ?? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "WorldCheck"));
            Directory.CreateDirectory(outDir);
            SessionState.SetString(OutKey, outDir);
            SessionState.SetBool(Key, true);
            SessionState.SetBool(DoneKey, false);
            SessionState.SetBool(FailKey, false);
            if (!File.Exists(WorldSetup.ScenePath)) WorldSetup.CreateScene(WorldSetup.EnsureAssets());
            else EditorSceneManager.OpenScene(WorldSetup.ScenePath);
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            _phase = 0;
            EditorApplication.EnterPlaymode();
        }

        static void Log(string s) => Debug.Log("[WorldPlayCheck] " + s);

        static void Fail(string s)
        {
            Debug.LogError("[WorldPlayCheck] FAIL: " + s);
            _failed = true;
        }

        static void Tick()
        {
            if (!EditorApplication.isPlaying)
            {
                // Finished (or never started) play mode after the test ran: exit.
                if (SessionState.GetBool(DoneKey, false))
                {
                    SessionState.SetBool(Key, false);
                    EditorApplication.update -= Tick;
                    SessionState.SetBool(DoneKey, false);
                    if (Application.isBatchMode) EditorApplication.Exit(SessionState.GetBool(FailKey, false) ? 1 : 0);
                }
                return;
            }
            var world = Object.FindFirstObjectByType<WorldStreamer>();
            if (world == null || !world.Initialized) return;
            var player = world.player;
            string outDir = SessionState.GetString(OutKey, ".");
            double t = EditorApplication.timeSinceStartup;

            switch (_phase)
            {
                case 0:
                    _start = t;
                    _oldThreshold = world.settings.floatingOriginThreshold;
                    FloatingOrigin.Shifted += _ => _shifts++;
                    Log($"Play started. Player at {player.position}, chunks {world.Chunks.Count()}");
                    _phase = 1;
                    break;

                case 1: // let streaming settle
                    if (t - _start < 6.0) break;
                    int chunks = world.Chunks.Count();
                    int withMesh = world.Chunks.Count(c => c.mesh != null);
                    int withCollider = world.Chunks.Count(c => c.HasCollider);
                    int instances = world.Chunks.Sum(c => c.instances?.Count ?? 0);
                    int grass = world.Chunks.Count(c => c.grassTexture != null);
                    int structures = world.Chunks.Sum(c => c.structures.Count);
                    Log($"After 6 s: chunks {chunks}, meshed {withMesh}, colliders {withCollider}, scatter {instances}, " +
                        $"grass fields {grass}, structures {structures}, fps ~{1f / Mathf.Max(Time.smoothDeltaTime, 1e-4f):0}");
                    if (withMesh < 9) Fail("too few chunks meshed");
                    if (withCollider < 1) Fail("no ground colliders");
                    if (instances == 0) Fail("no scatter instances");
                    if (structures == 0) Fail("spawn structure missing");
                    float ground = world.GroundHeightLocal(player.position);
                    Log($"Player y {player.position.y:0.00}, ground {ground:0.00}");
                    if (player.position.y < ground - 1f) Fail("player fell through the ground");
                    DitherPreviewRenderer.Render(Path.Combine(outDir, "play_spawn.png"), 360, 3);
                    int blades = world.DebugGrassBladeCount();
                    Log($"Grass blades drawn: {blades}");
                    if (blades == 0) Fail("no grass blades generated");
                    world.settings.floatingOriginThreshold = 160f; // force shifts during the walk
                    _start = t;
                    _phase = 2;
                    break;

                case 2: // walk ~420 m along the player's facing, glued to the ground
                {
                    var cc = player.GetComponent<CharacterController>();
                    if (cc != null) cc.enabled = false;
                    var p = player.position + player.forward * (35f * Time.deltaTime);
                    p.y = world.GroundHeightLocal(p) + 0.1f;
                    player.position = p;
                    if (t - _start < 12.0) break;
                    if (cc != null) cc.enabled = true;
                    Log($"Walk done. Origin {world.Origin}, shifts {_shifts}, player local {player.position}, chunks {world.Chunks.Count()}");
                    if (_shifts == 0) Fail("no floating-origin shift happened");
                    _start = t;
                    _phase = 3;
                    break;
                }

                case 3: // settle again, check ground and render
                    if (t - _start < 4.0) break;
                    {
                        int withCollider2 = world.Chunks.Count(c => c.HasCollider);
                        Log($"Colliders after walk: {withCollider2}");
                        if (withCollider2 < 1) Fail("no ground colliders after walking");
                        float groundY = world.GroundHeightLocal(player.position);
                        var terrainHit = Physics.RaycastAll(player.position + Vector3.up * 50f, Vector3.down, 200f)
                            .Where(h => h.collider is MeshCollider && h.collider.name.StartsWith("Chunk"))
                            .OrderBy(h => h.distance).FirstOrDefault();
                        if (terrainHit.collider == null) Fail("ground raycast under the player hit no terrain collider");
                        else
                        {
                            Log($"Terrain collider {terrainHit.collider.name} at {terrainHit.point.y:0.00}, field height {groundY:0.00}");
                            if (Mathf.Abs(terrainHit.point.y - groundY) > 0.6f) Fail("terrain collider disagrees with the height field");
                        }
                        Log($"Grass blades drawn: {world.DebugGrassBladeCount()}");
                        DitherPreviewRenderer.Render(Path.Combine(outDir, "play_after_walk.png"), 360, 3);

                        if (world.TryFindNearestInstance(player.position, 60f, out var inst, collidableOnly: false))
                        {
                            world.RemoveInstance(inst.id);
                            world.SaveNow();
                            string json = File.Exists(world.Save.Path) ? File.ReadAllText(world.Save.Path) : "";
                            Log($"Removed {world.settings.layers[inst.layer].name} {inst.id}; save {world.Save.Path}: {json.Length} bytes");
                            if (!json.Contains(((long)inst.id).ToString())) Fail("removed id not in save file");
                            if (world.TryFindNearestInstance((Vector3)inst.position - world.Origin, 0.01f, out _, false)) Fail("instance still present");
                            // Clean up so the check doesn't leave a modified world behind.
                            world.Save.Restore(inst.id);
                            world.SaveNow();
                        }
                        else Fail("no scatter instance near the player to remove");
                    }
                    world.settings.floatingOriginThreshold = _oldThreshold;
                    _phase = 100;
                    SessionState.SetBool(DoneKey, true);
                    SessionState.SetBool(FailKey, _failed);
                    Log(_failed ? "Finished with failures." : "All checks passed.");
                    EditorApplication.ExitPlaymode();
                    break;
            }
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
