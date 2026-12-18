using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlaxEditor;
using FlaxEditor.GUI.Timeline;
using FlaxEditor.GUI.Timeline.Tracks;
using FlaxEngine;
using Newtonsoft.Json.Linq;
using FlaxObject = FlaxEngine.Object;

namespace FlaxMcp.Tools
{
    /// <summary>Particle emitters (templates), particle systems (timeline), emitter graph summaries and effect spawning.</summary>
    public static class ParticleTools
    {
        private static readonly string[] BuiltInTemplates = { "Smoke", "Sparks", "Ribbon Spiral", "Constant Burst", "Periodic Burst" };

        private static string TemplatePath(string name)
        {
            var n = BuiltInTemplates.FirstOrDefault(t => string.Equals(t.Replace(" ", ""), name.Replace(" ", ""), StringComparison.OrdinalIgnoreCase));
            if (n == null)
                return null;
            return Globals.EngineContentFolder.TrimEnd('\\', '/') + "/Editor/Particles/" + n + ".flax";
        }

        [McpTool("particle_templates", "List the particle emitter templates available to particle_emitter_create (built-in engine emitters).", ReadOnly = true)]
        public static object Templates()
        {
            var arr = new JArray { new JObject { ["name"] = "Empty", ["description"] = "Default empty emitter (sprite particles, constant spawn)." } };
            foreach (var t in BuiltInTemplates)
            {
                var p = TemplatePath(t);
                arr.Add(new JObject { ["name"] = t, ["available"] = FlaxEngine.Content.GetAssetInfo(p, out _) });
            }
            return arr;
        }

        [McpTool("particle_emitter_create", "Create a ParticleEmitter asset, optionally from a template: Empty, Smoke, Sparks, Ribbon Spiral, Constant Burst, Periodic Burst (see particle_templates). Edit the result with graph_edit / particle_emitter_info.")]
        public static object EmitterCreate(
            [McpParam("Output path, e.g. 'Content/Particles/Fire.flax'")] string path,
            [McpParam("Template name (default Empty)")] string template = "Empty")
        {
            var full = Util.ProjectPath(path);
            if (Util.IsProtectedPath(full))
                throw new McpException("Protected folder.");
            if (File.Exists(full))
                throw new McpException($"'{path}' already exists.");

            byte[] templateData = null;
            if (!string.Equals(template, "Empty", StringComparison.OrdinalIgnoreCase))
            {
                var tp = TemplatePath(template);
                if (tp == null)
                    throw new McpException($"Unknown template '{template}'. Use one of: Empty, {string.Join(", ", BuiltInTemplates)}.");
                var src = FlaxEngine.Content.Load<ParticleEmitter>(tp, 20000);
                if (src == null)
                    throw new McpException($"Template asset '{tp}' could not be loaded.");
                templateData = src.LoadSurface(false);
                if (templateData == null || templateData.Length == 0)
                    throw new McpException("Template has no graph data.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full));
            if (Editor.CreateAsset("ParticleEmitter", full))
                throw new McpException("Emitter creation failed (see log_read).");
            return new McpDeferred
            {
                TimeoutSeconds = 20,
                IsReady = () => FlaxEngine.Content.GetAssetInfo(full, out _),
                GetResult = () =>
                {
                    FlaxEngine.Content.GetAssetInfo(full, out var info);
                    if (templateData != null)
                    {
                        var e = FlaxEngine.Content.Load<ParticleEmitter>(info.ID, 20000);
                        if (e == null || e.SaveSurface(templateData))
                            throw new McpException("Emitter created but copying the template graph failed.");
                    }
                    var o = Assets.InfoJson(info);
                    o["template"] = template;
                    return o;
                },
                OnTimeout = () => $"Emitter created at '{Conv.RelPath(full)}' but not yet registered; call content_refresh.",
            };
        }

        [McpTool("particle_emitter_info", "Summarize a ParticleEmitter graph: the emitter root node (capacity, simulation settings), the modules grouped by stage, graph parameters. Use graph_get for the raw node graph and graph_edit to change it.", ReadOnly = true)]
        public static object EmitterInfo([McpParam("ParticleEmitter or ParticleEmitterFunction path/id")] string emitter)
        {
            var g = GraphSession.Open(emitter);
            try
            {
                if (g.Kind != "ParticleEmitter" && g.Kind != "ParticleEmitterFunction")
                    throw new McpException("Not a particle emitter asset.");
                var modules = new JArray();
                var others = new JArray();
                JObject root = null;
                foreach (var n in g.Surface.Nodes)
                {
                    var j = GraphSession.NodeJson(n);
                    var grp = n.GroupArchetype?.Name ?? "";
                    if (grp == "Particle Modules")
                        modules.Add(j);
                    else if (n.Archetype.Title == "Particle Emitter")
                        root = j;
                    else
                        others.Add(j);
                }
                var d = g.Describe(false);
                return new JObject
                {
                    ["asset"] = d["asset"],
                    ["root"] = root,
                    ["modules"] = modules,
                    ["otherNodes"] = others.Count,
                    ["parameters"] = d["parameters"],
                    ["hint"] = "Module nodes are chained by the editor in position order; add modules with graph_edit add_node (group 'Particle Modules').",
                };
            }
            finally { g.Dispose(); }
        }

        [McpTool("particle_system_create", "Create a ParticleSystem asset linked to one emitter (use particle_system_set to add more emitter tracks).")]
        public static object SystemCreate(
            [McpParam("Output path, e.g. 'Content/Particles/FireSystem.flax'")] string path,
            [McpParam("Emitter asset path or id")] string emitter,
            [McpParam("Duration in seconds")] double duration = 5,
            [McpParam("Frames per second")] double fps = 60)
        {
            var full = Util.ProjectPath(path);
            if (File.Exists(full))
                throw new McpException($"'{path}' already exists.");
            var em = Assets.Load(emitter) as ParticleEmitter;
            if (em == null)
                throw new McpException($"'{emitter}' is not a ParticleEmitter.");
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            if (Editor.CreateAsset("ParticleSystem", full))
                throw new McpException("Particle system creation failed (see log_read).");
            return new McpDeferred
            {
                TimeoutSeconds = 20,
                IsReady = () => FlaxEngine.Content.GetAssetInfo(full, out _),
                GetResult = () =>
                {
                    FlaxEngine.Content.GetAssetInfo(full, out var info);
                    var ps = FlaxEngine.Content.Load<ParticleSystem>(info.ID, 20000);
                    if (ps == null)
                        throw new McpException("Created but failed to load.");
                    ApplyTimeline(ps, new JArray(new JObject { ["emitter"] = Conv.Id(em.ID), ["name"] = Path.GetFileNameWithoutExtension(full) }), duration, fps);
                    return Assets.InfoJson(info);
                },
                OnTimeout = () => $"Created '{Conv.RelPath(full)}' but not registered yet; call content_refresh.",
            };
        }


        // The editor timeline normally drives a preview viewport; headless it throws a NullReferenceException at the very end
        // of Load (OnPlay) after all tracks were already loaded, so that one is ignored.
        private static void LoadTimeline(ParticleSystemTimeline timeline, ParticleSystem ps)
        {
            var data = ps.LoadTimeline();
            if (data == null || data.Length == 0)
                return;
            try { timeline.Load(data); }
            catch (NullReferenceException) { }
        }

        private static void ApplyTimeline(ParticleSystem ps, JArray tracks, double duration, double fps)
        {
            ParticleSystemTimeline timeline = null;
            try
            {
                timeline = new ParticleSystemTimeline(null, null);
                LoadTimeline(timeline, ps);
                if (fps > 0) timeline.FramesPerSecond = (float)fps;
                if (duration > 0) timeline.Duration = (float)duration;
                foreach (var t in timeline.Tracks.ToArray())
                    timeline.Delete(t, false);
                foreach (var tt in tracks)
                {
                    var spec = tt as JObject ?? throw new McpException("Each track must be an object.");
                    var em = Assets.Load((string)spec["emitter"]) as ParticleEmitter
                             ?? throw new McpException($"'{spec["emitter"]}' is not a ParticleEmitter.");
                    var track = (ParticleEmitterTrack)timeline.NewTrack(ParticleEmitterTrack.GetArchetype());
                    track.Asset = em;
                    track.Rename((string)spec["name"] ?? Path.GetFileNameWithoutExtension(em.Path));
                    timeline.AddTrack(track, false);
                    if (track.TrackMedia != null)
                    {
                        track.TrackMedia.StartFrame = spec["start"] != null ? (int)spec["start"] : 0;
                        track.TrackMedia.DurationFrames = spec["duration"] != null ? (int)spec["duration"] : timeline.DurationFrames;
                    }
                }
                var bytes = timeline.Save();
                if (bytes == null || bytes.Length == 0 || ps.SaveTimeline(bytes))
                    throw new McpException("Saving the particle system timeline failed (see log_read).");
            }
            finally
            {
                try { timeline?.Dispose(); } catch { }
            }
            try { ps.Reload(); ps.WaitForLoaded(10000); } catch { }
        }

        [McpTool("particle_system_get", "Read a ParticleSystem: duration, frame rate and the emitter tracks of its timeline (emitter, start frame, duration frames).", ReadOnly = true)]
        public static object SystemGet([McpParam("ParticleSystem path or id")] string system)
        {
            var ps = Assets.Load(system) as ParticleSystem;
            if (ps == null)
                throw new McpException($"'{system}' is not a ParticleSystem.");
            var o = new JObject
            {
                ["asset"] = Conv.RefOf(ps),
                ["duration"] = Conv.R(ps.Duration),
                ["durationFrames"] = ps.DurationFrames,
                ["fps"] = Conv.R(ps.FramesPerSecond),
            };
            ParticleSystemTimeline timeline = null;
            try
            {
                timeline = new ParticleSystemTimeline(null, null);
                LoadTimeline(timeline, ps);
                var tracks = new JArray();
                foreach (var t in timeline.Tracks)
                {
                    if (t is ParticleEmitterTrack et)
                    {
                        var to = new JObject { ["name"] = et.Name, ["emitter"] = Conv.RefOf(et.Asset) };
                        if (et.TrackMedia != null)
                        {
                            to["startFrame"] = et.TrackMedia.StartFrame;
                            to["durationFrames"] = et.TrackMedia.DurationFrames;
                        }
                        if (et.ParametersOverrides != null && et.ParametersOverrides.Count > 0)
                        {
                            var ov = new JObject();
                            foreach (var kv in et.ParametersOverrides)
                            {
                                try { ov[Conv.Id(kv.Key)] = Conv.ToToken(kv.Value); } catch { ov[Conv.Id(kv.Key)] = kv.Value?.ToString(); }
                            }
                            to["parameterOverrides"] = ov;
                        }
                        tracks.Add(to);
                    }
                    else
                        tracks.Add(new JObject { ["name"] = t.Name, ["type"] = t.GetType().Name });
                }
                o["tracks"] = tracks;
            }
            catch (Exception ex)
            {
                o["timelineError"] = ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                try { timeline?.Dispose(); } catch { }
            }
            return o;
        }

        [McpTool("particle_system_set", "Rewrite the timeline of a ParticleSystem: duration, fps and the list of emitter tracks.")]
        public static object SystemSet(
            [McpParam("ParticleSystem path or id")] string system,
            [McpParam("Emitter tracks: [{\"emitter\":\"Content/Particles/Fire.flax\",\"name\":\"Fire\",\"start\":0,\"duration\":300}] (start/duration in frames; default 0 and the whole system)")] JArray tracks,
            [McpParam("Duration in seconds (0 keeps the current duration)")] double duration = 0,
            [McpParam("Frames per second (0 keeps the current rate)")] double fps = 0)
        {
            var ps = Assets.Load(system) as ParticleSystem;
            if (ps == null)
                throw new McpException($"'{system}' is not a ParticleSystem.");
            if (tracks == null || tracks.Count == 0)
                throw new McpException("Provide at least one emitter track.");
            ApplyTimeline(ps, tracks, duration, fps);
            return SystemGet(system);
        }

        [McpTool("particle_effect_spawn", "Spawn a ParticleEffect actor in the scene playing a ParticleSystem.")]
        public static object EffectSpawn(
            [McpParam("ParticleSystem path or id")] string system,
            [McpParam("Actor name")] string name = null,
            [McpParam("Parent actor")] string parent = null,
            [McpParam("World position [x,y,z]")] JToken position = null,
            [McpParam("Play on start")] bool play_on_start = true,
            [McpParam("Loop")] bool looping = true)
        {
            var ps = Assets.Load(system) as ParticleSystem;
            if (ps == null)
                throw new McpException($"'{system}' is not a ParticleSystem.");
            return ActorTools.Create("ParticleEffect", name ?? "ParticleEffect", parent, position, null, null, new JObject
            {
                ["ParticleSystem"] = Conv.Id(ps.ID),
                ["PlayOnStart"] = play_on_start,
                ["IsLooping"] = looping,
            });
        }
    }
}
