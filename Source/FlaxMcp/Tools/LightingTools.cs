using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FlaxEditor;
using FlaxEngine;
using Newtonsoft.Json.Linq;
using FlaxObject = FlaxEngine.Object;

namespace FlaxMcp.Tools
{
    /// <summary>Lights, sky, fog, post-process volumes (including global illumination) and a lighting overview.</summary>
    public static class LightingTools
    {
        [McpTool("light_create", "Create a light actor: Directional, Point, Spot or Sky (SkyLight). Common properties are set directly; anything else goes in 'properties' (see type_describe PointLight etc.).")]
        public static object LightCreate(
            [McpParam("Directional | Point | Spot | Sky")] string type,
            [McpParam("Actor name")] string name = null,
            [McpParam("Parent actor")] string parent = null,
            [McpParam("World position [x,y,z]")] JToken position = null,
            [McpParam("Rotation in degrees [pitch,yaw,roll] (directional/spot direction)")] JToken rotation = null,
            [McpParam("Light color: '#RRGGBB' or [r,g,b,a]")] JToken color = null,
            [McpParam("Brightness")] JToken brightness = null,
            [McpParam("Point/Spot: radius")] JToken radius = null,
            [McpParam("Spot: outer cone angle in degrees")] JToken outer_cone_angle = null,
            [McpParam("Cast shadows (Directional/Point/Spot)")] bool? cast_shadows = null,
            [McpParam("Extra properties to set")] JObject properties = null)
        {
            string actorType;
            switch (type?.ToLowerInvariant())
            {
            case "directional": case "sun": actorType = "DirectionalLight"; break;
            case "point": actorType = "PointLight"; break;
            case "spot": actorType = "SpotLight"; break;
            case "sky": case "skylight": actorType = "SkyLight"; break;
            default: throw new McpException("type must be Directional, Point, Spot or Sky.");
            }
            var props = properties != null ? (JObject)properties.DeepClone() : new JObject();
            if (color != null) props["Color"] = color;
            if (brightness != null) props["Brightness"] = brightness;
            if (radius != null && (actorType == "PointLight" || actorType == "SpotLight")) props["Radius"] = radius;
            if (outer_cone_angle != null && actorType == "SpotLight") props["OuterConeAngle"] = outer_cone_angle;
            if (cast_shadows.HasValue && actorType != "SkyLight")
                props["ShadowsMode"] = cast_shadows.Value ? "All" : "None";
            return ActorTools.Create(actorType, name ?? actorType, parent, position, rotation, null, props);
        }

        [McpTool("environment_create", "Create a standard outdoor environment in the scene: Sun (DirectionalLight), Sky (linked to the sun), SkyLight and ExponentialHeightFog. Parts that already exist in the scene are skipped.")]
        public static object EnvironmentCreate(
            [McpParam("Create the sun")] bool sun = true,
            [McpParam("Create the procedural sky")] bool sky = true,
            [McpParam("Create the sky light (ambient light from the sky)")] bool sky_light = true,
            [McpParam("Create exponential height fog")] bool fog = true,
            [McpParam("Parent actor (default: first scene)")] string parent = null,
            [McpParam("Sun rotation in degrees [pitch,yaw,roll]")] JToken sun_rotation = null)
        {
            if (Editor.IsPlayMode)
                throw new McpException("Stop play mode first.");
            var created = new JArray();
            var skipped = new JArray();
            Actor sunActor = null;
            var roots = Level.Scenes;
            Actor Find<T>() where T : Actor
            {
                foreach (var s in roots)
                    foreach (var a in ActorTools.Walk(s))
                        if (a is T)
                            return a;
                return null;
            }

            if (sun)
            {
                sunActor = Find<DirectionalLight>();
                if (sunActor != null) skipped.Add("Sun (DirectionalLight)");
                else
                {
                    var o = (JObject)ActorTools.Create("DirectionalLight", "Sun", parent, null, sun_rotation ?? new JArray(-50, -30, 0), null,
                        new JObject { ["Brightness"] = 8 });
                    created.Add(o);
                    sunActor = Util.ResolveActor((string)o["id"]);
                }
            }
            if (sky)
            {
                if (Find<Sky>() != null) skipped.Add("Sky");
                else
                {
                    var props = new JObject();
                    if (sunActor != null) props["SunLight"] = Conv.Id(sunActor.ID);
                    created.Add(ActorTools.Create("Sky", "Sky", parent, null, null, null, props));
                }
            }
            if (sky_light)
            {
                if (Find<SkyLight>() != null) skipped.Add("SkyLight");
                else created.Add(ActorTools.Create("SkyLight", "SkyLight", parent, null, null, null, new JObject { ["Mode"] = "CaptureScene" }));
            }
            if (fog)
            {
                if (Find<ExponentialHeightFog>() != null) skipped.Add("ExponentialHeightFog");
                else created.Add(ActorTools.Create("ExponentialHeightFog", "Fog", parent, null, null, null, null));
            }
            return new JObject { ["created"] = created, ["skipped"] = skipped };
        }

        [McpTool("postfx_create", "Create a PostFxVolume actor (post-process settings). Unbounded by default (affects the whole view). Configure it with postfx_set.")]
        public static object PostFxCreate(
            [McpParam("Actor name")] string name = "PostFx",
            [McpParam("Parent actor")] string parent = null,
            [McpParam("World position [x,y,z]")] JToken position = null,
            [McpParam("Make it a bounded volume of this size [x,y,z]; omit for a global (infinite) volume")] JToken size = null,
            [McpParam("Priority (higher wins)")] int priority = 0)
        {
            var props = new JObject { ["Priority"] = priority };
            if (size != null)
            {
                props["IsBounded"] = true;
                props["Size"] = size;
            }
            else
                props["IsBounded"] = false;
            return ActorTools.Create("PostFxVolume", name, parent, position, null, null, props);
        }

        [McpTool("postfx_set", "Configure post-process settings of a PostFxVolume (or Camera), enabling the override flag of each field you set. Sections: AmbientOcclusion, GlobalIllumination (Mode: None|DDGI), Bloom, ToneMapping, ColorGrading, EyeAdaptation, CameraArtifacts, LensFlares, DepthOfField, MotionBlur, ScreenSpaceReflections, AntiAliasing. " +
            "Example: {\"Bloom\":{\"Enabled\":true,\"Intensity\":0.8},\"GlobalIllumination\":{\"Mode\":\"DDGI\",\"Intensity\":1.2}}")]
        public static object PostFxSet(
            [McpParam("PostFxVolume actor id/name/path")] string actor,
            [McpParam("Object: section -> {field: value}")] JObject settings)
        {
            var a = Util.ResolveActor(actor);
            if (!(a is PostFxVolume))
                throw new McpException("The actor is not a PostFxVolume.");
            if (settings == null || settings.Count == 0)
                throw new McpException("No settings given.");
            var type = a.GetType();
            var applied = new JObject();
            foreach (var sec in settings.Properties())
            {
                var prop = type.GetProperty(sec.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                if (prop == null || !prop.PropertyType.IsValueType || !(sec.Value is JObject fields))
                    throw new McpException($"'{sec.Name}' is not a post-process section of PostFxVolume.");
                object boxed = prop.GetValue(a);
                var st = prop.PropertyType;
                var ovr = st.GetField("OverrideFlags");
                long flags = ovr != null ? Convert.ToInt64(ovr.GetValue(boxed)) : 0;
                var setFields = new JArray();
                foreach (var f in fields.Properties())
                {
                    var fi = st.GetField(f.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                    if (fi == null || fi.Name == "OverrideFlags")
                    {
                        var valid = string.Join(", ", st.GetFields(BindingFlags.Public | BindingFlags.Instance).Where(x => x.Name != "OverrideFlags").Select(x => x.Name));
                        throw new McpException($"'{f.Name}' is not a field of {sec.Name}. Valid: {valid}");
                    }
                    fi.SetValue(boxed, Conv.FromToken(f.Value, fi.FieldType));
                    if (ovr != null && Enum.IsDefined(ovr.FieldType, fi.Name))
                        flags |= Convert.ToInt64(Enum.Parse(ovr.FieldType, fi.Name));
                    setFields.Add(fi.Name);
                }
                if (ovr != null)
                    ovr.SetValue(boxed, Enum.ToObject(ovr.FieldType, flags));
                prop.SetValue(a, boxed);
                applied[prop.Name] = setFields;
            }
            Util.MarkEdited(a);
            return new JObject { ["actor"] = Util.Brief(a), ["applied"] = applied };
        }

        [McpTool("lighting_info", "Overview of the lighting setup of the loaded scenes: lights, sky, skybox, fog, environment probes, post-process volumes (with their enabled sections) and lightmap/GI notes.", ReadOnly = true)]
        public static object LightingInfo()
        {
            var lights = new JArray();
            var env = new JArray();
            var post = new JArray();
            var probes = new JArray();
            foreach (var s in Level.Scenes)
            {
                foreach (var a in ActorTools.Walk(s))
                {
                    if (a is Light l)
                    {
                        var o = Util.Brief(a);
                        o["path"] = ActorTools.PathOf(a);
                        o["color"] = Conv.ToToken(l.Color);
                        o["brightness"] = Conv.R(l.Brightness);
                        o["static"] = a.HasStaticFlag(StaticFlags.Lightmap);
                        o["position"] = Util.ToArr(a.Position);
                        if (l is PointLight pl) o["radius"] = Conv.R(pl.Radius);
                        if (l is SpotLight sl) { o["radius"] = Conv.R(sl.Radius); o["outerCone"] = Conv.R(sl.OuterConeAngle); }
                        if (l is LightWithShadow lw) o["shadows"] = lw.ShadowsMode.ToString();
                        lights.Add(o);
                    }
                    else if (a is Sky || a is Skybox || a is ExponentialHeightFog)
                    {
                        var o = Util.Brief(a);
                        o["path"] = ActorTools.PathOf(a);
                        o["properties"] = Reflect.DumpProperties(a, typeof(Actor), false, 30);
                        env.Add(o);
                    }
                    else if (a is EnvironmentProbe)
                    {
                        var o = Util.Brief(a);
                        o["path"] = ActorTools.PathOf(a);
                        probes.Add(o);
                    }
                    else if (a is PostFxVolume pv)
                    {
                        var o = Util.Brief(a);
                        o["path"] = ActorTools.PathOf(a);
                        o["priority"] = pv.Priority;
                        o["bounded"] = pv.IsBounded;
                        var secs = new JObject();
                        foreach (var pn in new[] { "AmbientOcclusion", "GlobalIllumination", "Bloom", "ToneMapping", "ColorGrading", "EyeAdaptation", "CameraArtifacts", "LensFlares", "DepthOfField", "MotionBlur", "ScreenSpaceReflections", "AntiAliasing" })
                        {
                            var p = typeof(PostFxVolume).GetProperty(pn);
                            var v = p?.GetValue(pv);
                            var of = v?.GetType().GetField("OverrideFlags")?.GetValue(v);
                            if (of != null && Convert.ToInt64(of) != 0)
                                secs[pn] = of.ToString();
                        }
                        o["overrides"] = secs;
                        post.Add(o);
                    }
                }
            }
            return new JObject { ["lights"] = lights, ["environment"] = env, ["probes"] = probes, ["postFxVolumes"] = post, ["lightsCount"] = lights.Count };
        }
    }
}
