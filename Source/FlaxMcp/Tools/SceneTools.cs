using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlaxEditor;
using FlaxEditor.States;
using FlaxEngine;
using Newtonsoft.Json.Linq;

namespace FlaxMcp.Tools
{
    /// <summary>Scene management and hierarchy inspection.</summary>
    public static class SceneTools
    {
        [McpTool("scene_list", "List the loaded scenes with their ids, asset paths and unsaved state.", ReadOnly = true)]
        public static object List()
        {
            var arr = new JArray();
            foreach (var s in Level.Scenes)
            {
                arr.Add(new JObject
                {
                    ["id"] = Conv.Id(s.ID),
                    ["name"] = s.Name,
                    ["path"] = Conv.RelPath(s.Path),
                    ["unsavedChanges"] = Editor.Instance.Scene.IsEdited(s),
                    ["rootActors"] = s.ChildrenCount,
                });
            }
            return new JObject { ["count"] = arr.Count, ["scenes"] = arr };
        }

        [McpTool("scene_hierarchy", "Actor tree of the loaded scenes (or of a given actor). Compact: id, name, type, children.", ReadOnly = true)]
        public static object Hierarchy(
            [McpParam("Root actor id/name/path; omit for all scenes")] string root = null,
            [McpParam("How many levels to expand")] int max_depth = 3,
            [McpParam("Include the script types attached to each actor")] bool include_scripts = false,
            [McpParam("Maximum number of nodes returned")] int max_nodes = 400)
        {
            int budget = Math.Max(1, max_nodes);
            if (root != null)
            {
                var a = Util.ResolveActor(root);
                return Node(a, 0, max_depth, ref budget, include_scripts);
            }
            var scenes = new JArray();
            foreach (var s in Level.Scenes)
                scenes.Add(Node(s, 0, max_depth, ref budget, include_scripts));
            var res = new JObject { ["scenes"] = scenes };
            if (budget <= 0)
                res["truncated"] = true;
            return res;
        }

        private static JObject Node(Actor a, int depth, int maxDepth, ref int budget, bool scripts)
        {
            budget--;
            var o = Util.Brief(a);
            if (a is Scene)
                o["type"] = "Scene";
            if (scripts && a.ScriptsCount > 0)
                o["scripts"] = new JArray(a.Scripts.Select(s => (object)s.GetType().Name).ToArray());
            if (a.ChildrenCount > 0)
            {
                if (depth >= maxDepth || budget <= 0)
                {
                    o["childCount"] = a.ChildrenCount;
                }
                else
                {
                    var kids = new JArray();
                    foreach (var c in a.Children)
                    {
                        if (budget <= 0)
                        {
                            o["childCount"] = a.ChildrenCount;
                            o["truncated"] = true;
                            break;
                        }
                        kids.Add(Node(c, depth + 1, maxDepth, ref budget, scripts));
                    }
                    o["children"] = kids;
                }
            }
            return o;
        }

        [McpTool("scene_open", "Open a scene asset. By default replaces the loaded scenes; with additive=true it is added. Refuses to discard unsaved changes unless discard_changes=true.")]
        public static object Open(
            [McpParam("Scene asset path or id")] string scene,
            bool additive = false,
            [McpParam("Discard unsaved changes of the scenes being replaced")] bool discard_changes = false)
        {
            var ed = Editor.Instance;
            if (Editor.IsPlayMode)
                throw new McpException("Stop play mode before changing scenes.");
            var info = Assets.Info(scene);
            if (!info.TypeName.Contains("Scene"))
                throw new McpException($"'{scene}' is not a scene asset ({info.TypeName}).");
            if (!additive && !discard_changes && ed.Scene.IsEdited())
                throw new McpException("The loaded scene(s) have unsaved changes. Call scene_save / editor_save_all first, or pass discard_changes=true.");
            if (Level.Scenes.Any(s => s.ID == info.ID))
                return $"Scene '{Conv.RelPath(info.Path)}' is already loaded.";

            if (additive)
                ed.StateMachine.ChangingScenesState.LoadScene(info.ID, true);
            else
                ed.StateMachine.ChangingScenesState.ChangeScenes(new[] { info.ID }, Level.Scenes.ToArray());

            return new McpDeferred
            {
                IsReady = () => ed.StateMachine.CurrentState is EditingSceneState && Level.Scenes.Any(s => s.ID == info.ID),
                GetResult = () => new JObject { ["opened"] = Conv.RelPath(info.Path), ["scenes"] = (JToken)List().ToJson() },
                TimeoutSeconds = 60,
            };
        }

        [McpTool("scene_close", "Unload a scene. Refuses to discard unsaved changes unless discard_changes=true.", Destructive = true)]
        public static object Close(string scene, bool discard_changes = false)
        {
            var ed = Editor.Instance;
            var s = FindScene(scene);
            if (!discard_changes && ed.Scene.IsEdited(s))
                throw new McpException("The scene has unsaved changes. Save it first or pass discard_changes=true.");
            ed.StateMachine.ChangingScenesState.UnloadScene(s);
            return new McpDeferred { IsReady = () => ed.StateMachine.CurrentState is EditingSceneState, GetResult = () => "Scene closed.", TimeoutSeconds = 30 };
        }

        [McpTool("scene_save", "Save a scene (or all modified scenes when no scene is given).", Idempotent = true)]
        public static object Save([McpParam("Scene id, name or path; omit to save all")] string scene = null)
        {
            var ed = Editor.Instance;
            if (scene == null)
            {
                ed.Scene.SaveScenes();
                return "Saved all scenes.";
            }
            var s = FindScene(scene);
            ed.Scene.SaveScene(s);
            return $"Saved scene '{s.Name}'.";
        }

        [McpTool("scene_create", "Create a new empty scene asset file (e.g. 'Content/Scenes/Level2.scene'). Optionally open it.")]
        public static object Create(string path, bool open = false)
        {
            if (!path.EndsWith(".scene", StringComparison.OrdinalIgnoreCase))
                path += ".scene";
            var full = Util.ProjectPath(path);
            if (File.Exists(full))
                throw new McpException($"'{path}' already exists.");
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            Editor.Instance.Scene.CreateSceneFile(full);
            return new McpDeferred
            {
                TimeoutSeconds = 15,
                IsReady = () => FlaxEngine.Content.GetAssetInfo(full, out _),
                GetResult = () =>
                {
                    FlaxEngine.Content.GetAssetInfo(full, out var info);
                    var r = Assets.InfoJson(info);
                    if (open)
                        r["note"] = "Call scene_open to load it.";
                    return r;
                },
                OnTimeout = () => $"Scene file created at {Conv.RelPath(full)}, but it is not registered yet; retry content_info in a moment.",
            };
        }

        [McpTool("scene_reload", "Reload the loaded scenes from disk (discards unsaved changes).", Destructive = true)]
        public static object Reload()
        {
            if (Editor.IsPlayMode)
                throw new McpException("Stop play mode first.");
            Editor.Instance.Scene.ReloadScenes();
            return new McpDeferred { IsReady = () => Editor.Instance.StateMachine.CurrentState is EditingSceneState, GetResult = () => "Scenes reloaded.", TimeoutSeconds = 60 };
        }

        [McpTool("scene_raycast", "Ray cast against visible scene geometry (models, terrain), independent of physics and ignoring lights/probes. Returns the nearest actor hit.", ReadOnly = true)]
        public static object Raycast(JToken origin, JToken direction, float max_distance = 100000f)
        {
            var o = Util.V3(origin);
            var d = Util.V3(direction);
            d.Normalize();
            var ray = new Ray(o, d);
            Actor best = null;
            float bestDist = max_distance;
            Vector3 bestNormal = Vector3.Up;
            foreach (var scene in Level.Scenes)
            {
                foreach (var a in ActorTools.Walk(scene))
                {
                    if (!(a is ModelInstanceActor) && !(a is Terrain) && !(a is Collider))
                        continue;
                    if (!a.IsActiveInHierarchy)
                        continue;
                    if (a.IntersectsItself(ray, out var dist, out var normal) && dist >= 0 && dist < bestDist)
                    {
                        best = a;
                        bestDist = dist;
                        bestNormal = normal;
                    }
                }
            }
            if (best == null)
                return new JObject { ["hit"] = false };
            return new JObject
            {
                ["hit"] = true,
                ["actor"] = Util.Brief(best),
                ["distance"] = Conv.R(bestDist),
                ["point"] = Util.ToArr(o + d * bestDist),
                ["normal"] = Util.ToArr(bestNormal),
            };
        }

        internal static Scene FindScene(string s)
        {
            if (string.IsNullOrWhiteSpace(s))
                throw new McpException("A scene id, name or path is required.");
            if (Conv.TryParseId(s, out var id))
            {
                var sc = Level.Scenes.FirstOrDefault(x => x.ID == id);
                if (sc != null)
                    return sc;
            }
            var named = Level.Scenes.Where(x => x.Name.Equals(s, StringComparison.OrdinalIgnoreCase)).ToList();
            if (named.Count > 1)
                throw new McpException($"Scene name '{s}' is ambiguous; use the id or the path: {string.Join(", ", named.Select(x => Conv.RelPath(x.Path)))}.");
            if (named.Count == 1)
                return named[0];
            var byPath = Level.Scenes.FirstOrDefault(x => Conv.RelPath(x.Path).Equals(s.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase));
            if (byPath != null)
                return byPath;
            throw new McpException($"Scene '{s}' is not loaded. Loaded: {string.Join(", ", Level.Scenes.Select(x => Conv.RelPath(x.Path)))}.");
        }
    }

    internal static class JsonExt
    {
        public static JToken ToJson(this object o) => o as JToken ?? Conv.ToToken(o);
    }
}
