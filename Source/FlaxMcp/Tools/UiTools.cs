using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEditor;
using FlaxEngine;
using FlaxEngine.GUI;
using Newtonsoft.Json.Linq;
using FlaxObject = FlaxEngine.Object;

namespace FlaxMcp.Tools
{
    /// <summary>UICanvas and UIControl management.</summary>
    public static class UiTools
    {
        [McpTool("ui_canvas_create", "Create a UICanvas actor (root of an in-game UI). RenderMode: ScreenSpace, CameraSpace, WorldSpace, WorldSpaceFaceCamera, GPUTexture.")]
        public static object CanvasCreate(
            [McpParam("Actor name")] string name = "UICanvas",
            [McpParam("Parent actor")] string parent = null,
            [McpParam("Render mode")] string render_mode = "ScreenSpace",
            [McpParam("World/Camera space: canvas size [x,y]")] JToken size = null,
            [McpParam("Draw order (higher on top)")] int order = 0,
            [McpParam("World position [x,y,z] for world-space canvases")] JToken position = null,
            [McpParam("Extra UICanvas properties")] JObject properties = null)
        {
            var props = properties != null ? (JObject)properties.DeepClone() : new JObject();
            props["RenderMode"] = render_mode;
            props["Order"] = order;
            if (size != null) props["Size"] = size;
            return ActorTools.Create("UICanvas", name, parent, position, null, null, props);
        }

        [McpTool("ui_control_types", "List the UI control types that can be used with ui_control_create (Button, Label, Panel, Image, TextBox, Slider, ProgressBar...).", ReadOnly = true)]
        public static object ControlTypes([McpParam("Filter by name")] string search = null)
        {
            var list = Reflect.Derived(typeof(Control), false)
                .Where(t => t.IsPublic && t.GetConstructor(Type.EmptyTypes) != null && (search == null || t.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0))
                .OrderBy(t => t.Name)
                .Select(t => new JObject { ["type"] = t.Name, ["base"] = t.BaseType?.Name, ["container"] = typeof(ContainerControl).IsAssignableFrom(t) });
            return new JArray(list);
        }

        [McpTool("ui_control_create", "Create a UIControl actor hosting a GUI control (Button, Label, Panel, Image...). The parent must be a UICanvas or another UIControl whose control is a container. Control properties (Text, Size, Location, BackgroundColor, ...) go in 'properties'.")]
        public static object ControlCreate(
            [McpParam("Control type, e.g. Button, Label, Panel, Image, TextBox, Slider (see ui_control_types)")] string control_type,
            [McpParam("Parent UICanvas / UIControl actor")] string parent,
            [McpParam("Actor name")] string name = null,
            [McpParam("Properties set on the GUI control, e.g. {\"Text\":\"Play\",\"Size\":[200,40],\"Location\":[20,20]}")] JObject properties = null)
        {
            if (Editor.IsPlayMode)
                throw new McpException("Cannot edit the scene during play mode.");
            var ct = Reflect.FindDerived(control_type, typeof(Control));
            var par = Util.ResolveActor(parent);
            if (!(par is UICanvas) && !(par is UIControl))
                throw new McpException("The parent must be a UICanvas or UIControl actor.");
            var ctl = (Control)Activator.CreateInstance(ct);
            var actor = new UIControl { Name = name ?? control_type };
            actor.Control = ctl;
            try
            {
                if (properties != null)
                {
                    foreach (var p in properties.Properties())
                        Reflect.SetPath(ctl, ct, p.Name, p.Value);
                }
                Level.SpawnActor(actor, par);
            }
            catch
            {
                FlaxObject.Destroy(actor);
                throw;
            }
            Util.MarkEdited(actor);
            var o = Util.Brief(actor);
            o["controlType"] = ct.Name;
            o["path"] = ActorTools.PathOf(actor);
            return o;
        }

        [McpTool("ui_control_get", "Read the properties of the GUI control hosted by a UIControl actor.", ReadOnly = true)]
        public static object ControlGet([McpParam("UIControl actor id/name/path")] string actor)
        {
            var a = Util.ResolveActor(actor) as UIControl ?? throw new McpException("The actor is not a UIControl.");
            var o = Util.Brief(a);
            if (a.Control == null)
            {
                o["controlType"] = null;
                return o;
            }
            o["controlType"] = a.Control.GetType().Name;
            o["control"] = Reflect.DumpProperties(a.Control, typeof(object), false, 120);
            var kids = new JArray();
            foreach (var c in a.Children)
                if (c is UIControl) kids.Add(Util.Brief(c));
            if (kids.Count > 0) o["children"] = kids;
            return o;
        }

        [McpTool("ui_control_set", "Set properties on the GUI control hosted by a UIControl actor, e.g. {\"Text\":\"Quit\",\"BackgroundColor\":\"#222222\",\"Size\":[160,32]}. Also supports UICanvas/UIControl actor properties via the 'actor_properties' object.")]
        public static object ControlSet(
            [McpParam("UIControl actor id/name/path")] string actor,
            [McpParam("Properties of the GUI control")] JObject properties = null,
            [McpParam("Properties of the UIControl actor itself (e.g. NavTargetUp)")] JObject actor_properties = null)
        {
            var a = Util.ResolveActor(actor) as UIControl ?? throw new McpException("The actor is not a UIControl.");
            if (a.Control == null)
                throw new McpException("The UIControl has no control assigned.");
            if (properties != null)
                foreach (var p in properties.Properties())
                    Reflect.SetPath(a.Control, a.Control.GetType(), p.Name, p.Value);
            if (actor_properties != null)
                foreach (var p in actor_properties.Properties())
                    Reflect.SetPath(a, a.GetType(), p.Name, p.Value);
            Util.MarkEdited(a);
            return ControlGet(actor);
        }

        [McpTool("ui_hierarchy", "Show the UI tree of the loaded scenes: every UICanvas with its UIControl children (type and key properties).", ReadOnly = true)]
        public static object Hierarchy()
        {
            JObject Node(Actor a)
            {
                var o = Util.Brief(a);
                if (a is UICanvas c)
                {
                    o["renderMode"] = c.RenderMode.ToString();
                    o["order"] = c.Order;
                }
                else if (a is UIControl uc && uc.Control != null)
                {
                    o["control"] = uc.Control.GetType().Name;
                    o["location"] = Conv.ToToken(uc.Control.Location);
                    o["size"] = Conv.ToToken(uc.Control.Size);
                    var text = uc.Control.GetType().GetProperty("Text")?.GetValue(uc.Control) as string;
                    if (!string.IsNullOrEmpty(text)) o["text"] = text;
                }
                var kids = new JArray();
                foreach (var ch in a.Children)
                    if (ch is UIControl || ch is UICanvas)
                        kids.Add(Node(ch));
                if (kids.Count > 0) o["children"] = kids;
                return o;
            }
            var roots = new JArray();
            foreach (var s in Level.Scenes)
                foreach (var a in ActorTools.Walk(s))
                    if (a is UICanvas)
                        roots.Add(Node(a));
            return roots;
        }
    }
}
