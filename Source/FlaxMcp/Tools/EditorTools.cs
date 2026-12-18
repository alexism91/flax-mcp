using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using FlaxEditor;
using FlaxEditor.States;
using FlaxEngine;
using Newtonsoft.Json.Linq;

namespace FlaxMcp.Tools
{
    /// <summary>Editor lifecycle: state, play mode, compilation, builds, undo/redo, screenshots, logs.</summary>
    public static class EditorTools
    {
        [McpTool("editor_state", "Overall editor status: engine version, project, current editor state, play mode, script compilation, loaded scenes, selection, background jobs.", ReadOnly = true)]
        public static object State()
        {
            var ed = Editor.Instance;
            var state = ed.StateMachine.CurrentState;
            var scenes = new JArray();
            foreach (var s in Level.Scenes)
            {
                scenes.Add(new JObject
                {
                    ["id"] = Conv.Id(s.ID),
                    ["name"] = s.Name,
                    ["path"] = Conv.RelPath(s.Path),
                    ["unsavedChanges"] = ed.Scene.IsEdited(s),
                });
            }
            return new JObject
            {
                ["engineVersion"] = Globals.EngineVersion,
                ["project"] = new JObject
                {
                    ["name"] = ed.GameProject.Name,
                    ["folder"] = Globals.ProjectFolder,
                    ["version"] = ed.GameProject.Version?.ToString(),
                },
                ["editorState"] = state.GetType().Name,
                ["status"] = state.Status,
                ["isPlayMode"] = Editor.IsPlayMode,
                ["gamePaused"] = Time.GamePaused,
                ["canEditScene"] = state.CanEditScene,
                ["canEditContent"] = state.CanEditContent,
                ["canEnterPlayMode"] = state.CanEnterPlayMode,
                ["canReloadScripts"] = state.CanReloadScripts,
                ["compiling"] = ScriptsBuilder.IsCompiling,
                ["lastCompilationFailed"] = ScriptsBuilder.LastCompilationFailed,
                ["sourceChangedSinceCompile"] = ScriptsBuilder.IsSourceDirty,
                ["importing"] = ed.ContentImporting.IsImporting,
                ["cookingGame"] = GameCooker.IsRunning,
                ["buildingNavMesh"] = Navigation.IsBuildingNavMesh,
                ["scenes"] = scenes,
                ["selectionCount"] = ed.SceneEditing.SelectionCount,
                ["fps"] = Engine.FramesPerSecond,
                ["mcpTools"] = ToolRegistry.Tools.Count,
            };
        }

        // ------------------------------------------------------------------ play mode

        [McpTool("editor_play", "Enter play mode (runs the loaded scenes in the editor). Waits until play mode is active.")]
        public static object Play()
        {
            var ed = Editor.Instance;
            if (Editor.IsPlayMode)
                return "Already in play mode.";
            if (ScriptsBuilder.IsCompiling)
                throw new McpException("Scripts are compiling; wait for the compilation to finish.");
            if (!ed.StateMachine.CurrentState.CanEnterPlayMode)
                throw new McpException($"Cannot enter play mode in state {ed.StateMachine.CurrentState.GetType().Name}.");
            if (Level.ScenesCount == 0)
                throw new McpException("No scene is loaded.");
            ed.Simulation.RequestStartPlayScenes();
            return new McpDeferred { IsReady = () => Editor.IsPlayMode, GetResult = () => "Play mode started.", TimeoutSeconds = 30 };
        }

        [McpTool("editor_stop", "Leave play mode and return to editing. Waits until play mode has ended.")]
        public static object Stop()
        {
            if (!Editor.IsPlayMode)
                return "Not in play mode.";
            Editor.Instance.Simulation.RequestStopPlay();
            return new McpDeferred { IsReady = () => !Editor.IsPlayMode, GetResult = () => "Play mode stopped.", TimeoutSeconds = 30 };
        }

        [McpTool("editor_pause", "Pause the game while in play mode.", Idempotent = true)]
        public static object Pause()
        {
            RequirePlay();
            Editor.Instance.Simulation.RequestPausePlay();
            return "Paused.";
        }

        [McpTool("editor_resume", "Resume the game after a pause.", Idempotent = true)]
        public static object Resume()
        {
            RequirePlay();
            Editor.Instance.Simulation.RequestResumePlay();
            return "Resumed.";
        }

        [McpTool("editor_step_frame", "Advance the paused game by one frame.")]
        public static object StepFrame()
        {
            RequirePlay();
            Editor.Instance.Simulation.RequestPlayOneFrame();
            return "Stepped one frame.";
        }

        private static void RequirePlay()
        {
            if (!Editor.IsPlayMode)
                throw new McpException("The editor is not in play mode.");
        }

        // ------------------------------------------------------------------ compilation

        [McpTool("editor_compile", "Compile the C# game scripts (same as the editor's automatic compile). The scripts are hot-reloaded afterwards, which restarts this MCP server for a few seconds. Poll editor_compile_status and log_read for errors.")]
        public static object Compile()
        {
            if (Editor.IsPlayMode)
                throw new McpException("Stop play mode before compiling scripts.");
            if (ScriptsBuilder.IsCompiling)
                return "A compilation is already running.";
            ScriptsBuilder.Compile();
            return "Compilation started. The MCP server will restart after the scripts reload; wait ~10s, then call editor_compile_status (and log_read with min_level=error if it failed).";
        }

        [McpTool("editor_compile_status", "Whether scripts are compiling and whether the last compilation failed.", ReadOnly = true)]
        public static object CompileStatus()
        {
            return new JObject
            {
                ["compiling"] = ScriptsBuilder.IsCompiling,
                ["lastCompilationFailed"] = ScriptsBuilder.LastCompilationFailed,
                ["sourceChangedSinceCompile"] = ScriptsBuilder.IsSourceDirty,
                ["compilationsCount"] = ScriptsBuilder.CompilationsCount,
                ["scriptsReady"] = ScriptsBuilder.IsReady,
            };
        }

        // ------------------------------------------------------------------ save / undo

        [McpTool("editor_save_all", "Save all modified scenes and content.", Idempotent = true)]
        public static object SaveAll()
        {
            Editor.Instance.SaveAll();
            return "Saved scenes and content.";
        }

        [McpTool("editor_undo", "Undo the last editor action.")]
        public static object Undo()
        {
            Editor.Instance.PerformUndo();
            return "Undo performed.";
        }

        [McpTool("editor_redo", "Redo the last undone editor action.")]
        public static object Redo()
        {
            Editor.Instance.PerformRedo();
            return "Redo performed.";
        }

        // ------------------------------------------------------------------ builds

        [McpTool("editor_build_navmesh", "Build the navigation mesh for all loaded scenes.")]
        public static object BuildNavMesh()
        {
            RequireEditScene();
            Editor.Instance.BuildNavMesh();
            return new McpDeferred { IsReady = () => !Navigation.IsBuildingNavMesh, GetResult = () => "NavMesh build requested.", TimeoutSeconds = 5, OnTimeout = () => "NavMesh build is running in the background." };
        }

        [McpTool("editor_build_csg", "Rebuild the CSG brushes of all loaded scenes.")]
        public static object BuildCsg()
        {
            RequireEditScene();
            Editor.Instance.BuildCSG();
            return "CSG build requested.";
        }

        [McpTool("editor_build_sdf", "Generate signed distance fields for all models used in the loaded scenes.")]
        public static object BuildSdf()
        {
            RequireEditScene();
            Editor.Instance.BuildAllMeshesSDF();
            return "Mesh SDF build requested.";
        }

        [McpTool("editor_bake_lightmaps", "Bake static lighting (lightmaps) for the loaded scenes. Starts only when not already baking.")]
        public static object BakeLightmaps()
        {
            RequireEditScene();
            Editor.Instance.BakeLightmapsOrCancel();
            return "Lightmap baking started (state: " + Editor.Instance.StateMachine.CurrentState.GetType().Name + ").";
        }

        [McpTool("editor_cancel_lightmap_bake", "Cancel a running lightmap bake.")]
        public static object CancelLightmapBake()
        {
            if (Editor.Instance.StateMachine.CurrentState is BuildingLightingState)
            {
                Editor.Instance.BakeLightmapsOrCancel();
                return "Lightmap baking cancelled.";
            }
            return "No lightmap bake is running.";
        }

        [McpTool("editor_clear_lightmaps", "Remove baked lightmaps from the loaded scenes.", Destructive = true)]
        public static object ClearLightmaps()
        {
            RequireEditScene();
            Editor.Instance.ClearLightmaps();
            return "Lightmaps cleared.";
        }

        [McpTool("editor_bake_env_probes", "Bake all environment probes in the loaded scenes.")]
        public static object BakeEnvProbes()
        {
            RequireEditScene();
            Editor.Instance.BakeAllEnvProbes();
            return "Environment probes bake requested.";
        }

        private static void RequireEditScene()
        {
            var st = Editor.Instance.StateMachine.CurrentState;
            if (!st.CanEditScene)
                throw new McpException($"The editor cannot edit scenes right now (state {st.GetType().Name}).");
            if (Level.ScenesCount == 0)
                throw new McpException("No scene is loaded.");
        }

        // ------------------------------------------------------------------ game build

        [McpTool("editor_build_game", "Cook/build the game for a platform (long running). platform e.g. Windows64, configuration e.g. Release. Progress: editor_state.cookingGame, log_read.", Unsafe = true)]
        public static object BuildGame(
            [McpParam("BuildPlatform enum name, e.g. Windows64")] string platform,
            [McpParam("BuildConfiguration enum name: Debug, Development or Release")] string configuration = "Development",
            [McpParam("Output folder (project-relative or absolute)")] string output_path = "Cache/Builds/McpBuild",
            [McpParam("BuildOptions flags, e.g. 'None', 'ShowOutput', 'AutoRun' (comma separated)")] string options = "None")
        {
            if (GameCooker.IsRunning)
                throw new McpException("A game build is already running.");
            var m = typeof(GameCooker).GetMethod("Build");
            var ps = m.GetParameters();
            var plat = Conv.ParseEnum(ps[0].ParameterType, new JValue(platform));
            var conf = Conv.ParseEnum(ps[1].ParameterType, new JValue(configuration));
            var opts = Conv.ParseEnum(ps[3].ParameterType, new JValue(options));
            var full = Util.ProjectPath(output_path);
            Directory.CreateDirectory(full);
            var failed = (bool)m.Invoke(null, new[] { plat, conf, full, opts, null, null, null });
            if (failed)
                throw new McpException("The game build could not be started.");
            return $"Game build started → {Conv.RelPath(full)}. Watch editor_state.cookingGame and log_read.";
        }

        // ------------------------------------------------------------------ open windows

        [McpTool("editor_open_asset", "Open an asset in its editor window (material editor, prefab editor, scene...).")]
        public static object OpenAsset([McpParam("Asset path or id")] string asset)
        {
            var info = Assets.Info(asset);
            var item = Editor.Instance.ContentDatabase.Find(info.ID);
            if (item == null)
                throw new McpException("The asset is not known to the content database yet.");
            Editor.Instance.ContentEditing.Open(item, false);
            return $"Opened {Conv.RelPath(info.Path)}";
        }

        // ------------------------------------------------------------------ screenshots

        [McpTool("viewport_screenshot", "Capture the editor scene viewport (source=editor) or the Game window (source=game) as an image. The matching tab must be visible in the editor.", ReadOnly = true)]
        public static object ViewportScreenshot(
            [McpParam("editor or game")] string source = "editor",
            [McpParam("jpg (small) or png")] string format = "jpg")
        {
            format = format.ToLowerInvariant() == "png" ? "png" : "jpg";
            var path = Path.Combine(Path.GetTempPath(), $"flaxmcp_{Guid.NewGuid():N}.{format}");
            if (source.Equals("game", StringComparison.OrdinalIgnoreCase))
                Editor.Instance.Windows.GameWin.TakeScreenshot(path);
            else
                Editor.Instance.Windows.EditWin.Viewport.TakeScreenshot(path);

            long lastSize = -1;
            int stable = 0;
            return new McpDeferred
            {
                TimeoutSeconds = 15,
                IsReady = () =>
                {
                    if (!File.Exists(path))
                        return false;
                    long size = new FileInfo(path).Length;
                    stable = size == lastSize && size > 0 ? stable + 1 : 0;
                    lastSize = size;
                    return stable >= 2;
                },
                GetResult = () =>
                {
                    var bytes = File.ReadAllBytes(path);
                    try { File.Delete(path); } catch { }
                    return new McpImage { Data = bytes, MimeType = format == "png" ? "image/png" : "image/jpeg", Caption = $"{source} viewport, {bytes.Length / 1024} KB" };
                },
                OnTimeout = () => throw new McpException("The screenshot was not produced. Make sure the " + source + " tab is visible and the editor window is not minimized."),
            };
        }

        // ------------------------------------------------------------------ logs

        private static readonly Regex LogStart = new Regex(@"^\[\s*(\d\d:\d\d:\d\d\.\d{3})\s*\]:\s*\[(\w+)\]\s?(.*)$", RegexOptions.Compiled);

        [McpTool("log_read", "Read the most recent entries of the editor log file (engine, compiler, importer and script messages).", ReadOnly = true)]
        public static object LogRead(
            [McpParam("Maximum number of entries")] int count = 100,
            [McpParam("Minimum level: info, warning or error")] string min_level = "info",
            [McpParam("Only entries containing this text (case-insensitive)")] string contains = null)
        {
            var dir = Path.Combine(Globals.ProjectFolder, "Logs");
            if (!Directory.Exists(dir))
                throw new McpException("The Logs folder does not exist.");
            var file = new DirectoryInfo(dir).GetFiles("Log_*.txt").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (file == null)
                throw new McpException("No log file found.");

            string text;
            using (var fs = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var len = fs.Length;
                int total = 0;
                long start = Math.Max(0, len - 1_500_000);
                start -= start % 2;
                fs.Seek(start, SeekOrigin.Begin);
                var buf = new byte[len - start];
                while (total < buf.Length)
                {
                    int r = fs.Read(buf, total, buf.Length - total);
                    if (r <= 0)
                        break;
                    total += r;
                }
                bool utf16 = len >= 2 && IsUtf16(file.FullName);
                text = (utf16 ? Encoding.Unicode : Encoding.UTF8).GetString(buf, 0, total);
            }

            int minRank = min_level.ToLowerInvariant() switch { "error" => 2, "warning" => 1, _ => 0 };
            var entries = new System.Collections.Generic.List<(int rank, StringBuilder sb)>();
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r', '\uFEFF');
                var m = LogStart.Match(line);
                if (m.Success)
                {
                    var lvl = m.Groups[2].Value;
                    int rank = lvl == "Error" || lvl == "Fatal" ? 2 : lvl == "Warning" ? 1 : 0;
                    entries.Add((rank, new StringBuilder($"[{m.Groups[1].Value}] [{lvl}] {m.Groups[3].Value}")));
                }
                else if (entries.Count > 0 && line.Length > 0)
                {
                    entries[entries.Count - 1].sb.Append('\n').Append(line);
                }
            }

            var result = entries.Where(e => e.rank >= minRank)
                .Select(e => e.sb.ToString())
                .Where(s => string.IsNullOrEmpty(contains) || s.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            if (result.Count > count)
                result = result.Skip(result.Count - count).ToList();
            return new JObject { ["file"] = file.Name, ["count"] = result.Count, ["entries"] = new JArray(result.Cast<object>().ToArray()) };
        }

        private static bool IsUtf16(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var b = new byte[2];
                return fs.Read(b, 0, 2) == 2 && b[0] == 0xFF && b[1] == 0xFE;
            }
        }

        [McpTool("log_write", "Write a message to the editor log (visible in the Debug Log window).")]
        public static object LogWrite(string message, [McpParam("info, warning or error")] string level = "info")
        {
            switch (level.ToLowerInvariant())
            {
            case "error": Debug.LogError("[MCP] " + message); break;
            case "warning": Debug.LogWarning("[MCP] " + message); break;
            default: Debug.Log("[MCP] " + message); break;
            }
            return "Logged.";
        }

        // ------------------------------------------------------------------ viewport camera

        [McpTool("viewport_get_camera", "Get the editor viewport camera (position, direction, euler angles, field of view).", ReadOnly = true)]
        public static object GetCamera()
        {
            var vp = Editor.Instance.Windows.EditWin.Viewport;
            return new JObject
            {
                ["position"] = Util.ToArr(vp.ViewPosition),
                ["direction"] = Util.ToArr(vp.ViewDirection),
                ["eulerAngles"] = Util.ToArr(vp.EulerAngles),
                ["fieldOfView"] = vp.FieldOfView,
                ["nearPlane"] = vp.NearPlane,
                ["farPlane"] = vp.FarPlane,
                ["orthographic"] = vp.UseOrthographicProjection,
                ["movementSpeed"] = vp.MovementSpeed,
            };
        }

        [McpTool("viewport_set_camera", "Move the editor viewport camera. Give position and either look_at (world point) or euler_angles [pitch,yaw,roll].", Idempotent = true)]
        public static object SetCamera(
            [McpParam("World position [x,y,z]")] JToken position = null,
            [McpParam("World point to look at [x,y,z]")] JToken look_at = null,
            [McpParam("Euler angles in degrees [pitch,yaw,roll]")] JToken euler_angles = null,
            [McpParam("Vertical field of view in degrees")] float fov = 0)
        {
            var vp = Editor.Instance.Windows.EditWin.Viewport;
            if (position != null)
                vp.ViewPosition = Util.V3(position);
            if (look_at != null)
            {
                var from = vp.ViewPosition;
                var dir = Util.V3(look_at) - from;
                if (dir.Length < 1e-4)
                    throw new McpException("look_at equals the camera position.");
                dir.Normalize();
                vp.ViewDirection = new Float3((float)dir.X, (float)dir.Y, (float)dir.Z);
            }
            else if (euler_angles != null)
            {
                vp.EulerAngles = Util.F3(euler_angles);
            }
            if (fov > 0)
                vp.FieldOfView = fov;
            return GetCamera();
        }

        [McpTool("viewport_focus", "Select an actor and focus the editor viewport camera on it.", Idempotent = true)]
        public static object Focus([McpParam("Actor id, name or path")] string actor)
        {
            var a = Util.ResolveActor(actor);
            Editor.Instance.SceneEditing.Select(a);
            Editor.Instance.Windows.EditWin.Viewport.FocusSelection();
            return $"Focused '{a.Name}'.";
        }
    }
}
