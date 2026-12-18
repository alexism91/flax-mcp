using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEditor;
using FlaxEngine;
using Newtonsoft.Json.Linq;

namespace FlaxMcp.Tools
{
    /// <summary>Physics queries, navigation, tags and layers.</summary>
    public static class PhysicsTools
    {
        private static JObject HitJson(RayCastHit h)
        {
            var o = new JObject
            {
                ["point"] = Util.ToArr(h.Point),
                ["normal"] = Util.ToArr(h.Normal),
                ["distance"] = Conv.R(h.Distance),
            };
            if (h.Collider != null)
            {
                o["collider"] = Conv.RefOf(h.Collider);
                if (h.Collider.Parent != null && h.Collider.Parent != h.Collider)
                    o["actor"] = Util.Brief(h.Collider.Parent);
            }
            return o;
        }

        [McpTool("physics_raycast", "Physics ray cast from an origin along a direction. Works in the editor with the loaded scene (colliders are simulated in edit mode too).", ReadOnly = true)]
        public static object RayCast(
            [McpParam("[x,y,z]")] JToken origin,
            [McpParam("[x,y,z] direction (normalized automatically)")] JToken direction,
            float max_distance = 10000f,
            [McpParam("Return every hit instead of the nearest one")] bool all = false,
            bool hit_triggers = true,
            [McpParam("Layer mask bits (default: all)")] long layer_mask = 0xFFFFFFFF)
        {
            var o = Util.V3(origin);
            var d = Util.V3(direction);
            d.Normalize();
            if (all)
            {
                if (!Physics.RayCastAll(o, d, out var hits, max_distance, (uint)layer_mask, hit_triggers))
                    return new JObject { ["hit"] = false };
                return new JObject { ["hit"] = true, ["hits"] = new JArray(hits.OrderBy(h => h.Distance).Select(HitJson)) };
            }
            if (!Physics.RayCast(o, d, out var hit, max_distance, (uint)layer_mask, hit_triggers))
                return new JObject { ["hit"] = false };
            var r = HitJson(hit);
            r["hit"] = true;
            return r;
        }

        [McpTool("physics_linecast", "Physics line cast between two points.", ReadOnly = true)]
        public static object LineCast(JToken start, JToken end, bool hit_triggers = true, long layer_mask = 0xFFFFFFFF)
        {
            if (!Physics.LineCast(Util.V3(start), Util.V3(end), out var hit, (uint)layer_mask, hit_triggers))
                return new JObject { ["hit"] = false };
            var r = HitJson(hit);
            r["hit"] = true;
            return r;
        }

        [McpTool("physics_overlap", "Find colliders overlapping a sphere or box.", ReadOnly = true)]
        public static object Overlap(
            [McpParam("Shape: 'sphere' or 'box'")] string shape,
            JToken center,
            [McpParam("Sphere: radius (number). Box: half extents [x,y,z]")] JToken size,
            [McpParam("Box rotation, euler degrees")] JToken rotation = null,
            bool hit_triggers = true,
            long layer_mask = 0xFFFFFFFF)
        {
            var c = Util.V3(center);
            PhysicsColliderActor[] res;
            bool any;
            switch (shape.ToLowerInvariant())
            {
            case "sphere":
                any = Physics.OverlapSphere(c, (float)size, out res, (uint)layer_mask, hit_triggers);
                break;
            case "box":
            {
                var rot = Quaternion.Identity;
                if (rotation != null && rotation.Type != JTokenType.Null)
                {
                    var e = Util.F3(rotation);
                    rot = Quaternion.Euler(e.X, e.Y, e.Z);
                }
                any = Physics.OverlapBox(c, Util.V3(size), out res, rot, (uint)layer_mask, hit_triggers);
                break;
            }
            default:
                throw new McpException("shape must be 'sphere' or 'box'.");
            }
            var arr = new JArray();
            if (any)
            {
                foreach (var col in res)
                {
                    var o = Conv.RefOf(col) as JObject;
                    if (col.Parent != null)
                        o["actor"] = Util.Brief(col.Parent);
                    arr.Add(o);
                }
            }
            return new JObject { ["count"] = arr.Count, ["colliders"] = arr };
        }

        [McpTool("physics_get_settings", "Gravity and main physics flags.", ReadOnly = true)]
        public static object PhysicsSettings()
        {
            return new JObject
            {
                ["gravity"] = Util.ToArr(Physics.Gravity),
                ["autoSimulation"] = Physics.AutoSimulation,
                ["enableCCD"] = Physics.EnableCCD,
            };
        }

        // ------------------------------------------------------------ navigation

        [McpTool("nav_find_path", "Find a path on the navmesh between two points (requires a baked navmesh: editor_build_navmesh).", ReadOnly = true)]
        public static object NavFindPath(JToken start, JToken end)
        {
            var s = Util.V3(start);
            var e = Util.V3(end);
            if (Navigation.IsBuildingNavMesh)
                throw new McpException("The navmesh is being built; retry later.");
            if (!Navigation.FindPath(s, e, out var path))
                return new JObject { ["found"] = false, ["note"] = "No path (is there a navmesh in the loaded scene?)." };
            var arr = new JArray();
            foreach (var p in path)
                arr.Add(Util.ToArr(p));
            return new JObject { ["found"] = true, ["points"] = arr.Count, ["path"] = arr };
        }

        [McpTool("nav_project_point", "Project a point onto the navmesh.", ReadOnly = true)]
        public static object NavProject(JToken point)
        {
            if (!Navigation.ProjectPoint(Util.V3(point), out var r))
                return new JObject { ["found"] = false };
            return new JObject { ["found"] = true, ["point"] = Util.ToArr(r) };
        }

        // ------------------------------------------------------------ tags & layers

        [McpTool("tags_list", "All tags defined in the project (Tags editor).", ReadOnly = true)]
        public static object TagsList() => new JArray(Tags.List);

        [McpTool("layers_list", "Layer names defined in the project (index -> name).", ReadOnly = true)]
        public static object LayersList()
        {
            var o = new JObject();
            for (int i = 0; i < 32; i++)
            {
                var n = Level.GetLayerName(i);
                if (!string.IsNullOrEmpty(n))
                    o[i.ToString()] = n;
            }
            return o;
        }
    }
}
