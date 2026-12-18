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
    /// <summary>
    /// Universal reflection tools: read/write any property and call any method on actors, scripts, assets or static classes,
    /// plus type discovery. This is what makes the server cover the whole engine API.
    /// </summary>
    public static class ObjectTools
    {
        private const string TargetDoc = "Object id (actor/script/asset GUID), actor name or hierarchy path, 'asset:Content/Path.flax' to load an asset, or 'static:Namespace.Type' for static members (e.g. 'static:FlaxEngine.Time').";

        [McpTool("object_get", "Read properties of an object. Without 'path' returns all public settable properties. With 'path' reads a single value: 'Position', 'Transform.Translation.X', 'Parameters[0].Name', 'Dict[\"key\"]'.", ReadOnly = true)]
        public static object Get(
            [McpParam(TargetDoc)] string target,
            [McpParam("Property path, e.g. 'Intensity' or 'LocalPosition.Y'. Omit to dump the object.")] string path = null,
            [McpParam("Include read-only properties when dumping")] bool include_readonly = false)
        {
            Reflect.ResolveTarget(target, out var obj, out var type);
            if (!string.IsNullOrWhiteSpace(path))
                return Conv.ToToken(Reflect.GetPath(obj, type, path));

            var res = new JObject { ["type"] = type.FullName };
            if (obj is FlaxObject fo)
                res["id"] = Conv.Id(fo.ID);
            Type stop = obj is Actor ? typeof(Actor) : obj is Script ? typeof(Script) : null;
            if (obj is Actor || obj is Script)
            {
                // Show the most-derived type's own properties first; base members are available via 'path'.
                res["properties"] = Reflect.DumpProperties(obj, stop, include_readonly);
                res["note"] = "Base Actor/Script properties (Position, Name, ...) are available via 'path' or actor_get.";
            }
            else
            {
                res["properties"] = Reflect.DumpProperties(obj, null, include_readonly);
            }
            return res;
        }

        [McpTool("object_set", "Set one or more properties of an object. 'values' maps property paths to values. Vectors as [x,y,z], colors as [r,g,b,a] or '#RRGGBB', enums by name, assets by path/id, actors by id/name. Marks the scene as modified.")]
        public static object Set(
            [McpParam(TargetDoc)] string target,
            [McpParam("Object: property path -> new value, e.g. {\"Intensity\": 5, \"Color\": \"#ff8800\", \"Model\": \"Content/Models/Box.flax\"}")] JObject values)
        {
            if (values == null || values.Count == 0)
                throw new McpException("'values' must be a non-empty object.");
            Reflect.ResolveTarget(target, out var obj, out var type);
            var done = new JObject();
            var errors = new JObject();
            foreach (var p in values.Properties())
            {
                try
                {
                    Reflect.SetPath(obj, type, p.Name, p.Value);
                    done[p.Name] = Conv.ToToken(Reflect.GetPath(obj, type, p.Name));
                }
                catch (McpException ex)
                {
                    errors[p.Name] = ex.Message;
                }
                catch (Exception ex)
                {
                    errors[p.Name] = ex.GetType().Name + ": " + ex.Message;
                }
            }
            if (obj is FlaxObject fo && !(obj is Asset))
                Util.MarkEdited(fo);
            var res = new JObject { ["set"] = done };
            if (errors.Count > 0)
                res["errors"] = errors;
            if (done.Count == 0)
                throw new McpException("Nothing was set: " + errors.ToString(Newtonsoft.Json.Formatting.None));
            return res;
        }

        [McpTool("object_invoke", "Call a public method on an object or a static method ('static:Type'). Arguments are a JSON array converted to the parameter types (overloads are matched by argument count/types). Out/ref parameters are returned under 'out'. Covers the whole engine API but can run arbitrary code.", Unsafe = true)]
        public static object Invoke(
            [McpParam(TargetDoc)] string target,
            [McpParam("Method name, e.g. 'SetParameterValue' or 'LineCast'")] string method,
            [McpParam("Positional arguments")] JArray args = null)
        {
            Reflect.ResolveTarget(target, out var obj, out var type);
            var r = Reflect.Invoke(obj, type, method, args);
            if (obj is FlaxObject fo && !(obj is Asset))
                Util.MarkEdited(fo);
            return r;
        }

        // ------------------------------------------------------------ types

        [McpTool("type_search", "Find engine/game types by name. Useful to discover actor, script, asset and settings types.", ReadOnly = true)]
        public static object TypeSearch(
            [McpParam("Name substring")] string query,
            [McpParam("Only types derived from this one (e.g. 'Actor', 'Script', 'Asset', 'Light')")] string base_type = null,
            [McpParam("Include abstract types")] bool include_abstract = false,
            int limit = 60)
        {
            Type baseT = base_type != null ? Reflect.FindType(base_type) : null;
            var list = new List<Type>();
            foreach (var t in Reflect.AllTypes())
            {
                if (t.IsGenericTypeDefinition || t.IsNested && !t.IsNestedPublic)
                    continue;
                if (!include_abstract && t.IsAbstract && !t.IsSealed)
                    continue;
                if (baseT != null && !(baseT.IsAssignableFrom(t) && t != baseT))
                    continue;
                if (!string.IsNullOrEmpty(query) && t.FullName.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                list.Add(t);
            }
            var ordered = list.OrderBy(t => string.Equals(t.Name, query, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(t => t.FullName).ToList();
            var arr = new JArray();
            foreach (var t in ordered.Take(limit))
                arr.Add(t.FullName + (t.BaseType != null && t.BaseType != typeof(object) ? " : " + t.BaseType.Name : ""));
            return new JObject { ["total"] = ordered.Count, ["returned"] = arr.Count, ["types"] = arr };
        }

        [McpTool("type_describe", "Describe a type: base types, properties/fields (with types and docs), methods (signatures) and enum values. Docs come from the engine XML documentation.", ReadOnly = true)]
        public static object TypeDescribe(
            [McpParam("Type name or full name, e.g. 'PointLight', 'FlaxEngine.Physics'")] string type,
            [McpParam("Only members whose name contains this text")] string filter = null,
            [McpParam("Include inherited members")] bool inherited = false,
            [McpParam("Include methods")] bool methods = true,
            [McpParam("Include doc summaries")] bool docs = true,
            int max_members = 150)
        {
            var t = Reflect.FindType(type);
            var res = new JObject
            {
                ["type"] = t.FullName,
                ["kind"] = t.IsEnum ? "enum" : t.IsInterface ? "interface" : t.IsValueType ? "struct" : t.IsAbstract && t.IsSealed ? "static class" : t.IsAbstract ? "abstract class" : "class",
            };
            var d0 = docs ? Reflect.Doc(t) : null;
            if (d0 != null)
                res["doc"] = d0;
            var bases = new JArray();
            for (var b = t.BaseType; b != null && b != typeof(object) && b != typeof(ValueType) && b != typeof(Enum); b = b.BaseType)
                bases.Add(b.Name);
            if (bases.Count > 0)
                res["bases"] = bases;

            if (t.IsEnum)
            {
                var vals = new JObject();
                foreach (var n in Enum.GetNames(t))
                    vals[n] = Convert.ToInt64(Enum.Parse(t, n));
                res["values"] = vals;
                if (t.IsDefined(typeof(FlagsAttribute), false))
                    res["flags"] = true;
                return res;
            }

            var flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | (inherited ? BindingFlags.FlattenHierarchy : BindingFlags.DeclaredOnly);
            int count = 0;
            var props = new JArray();
            foreach (var m in t.GetMembers(flags).OrderBy(m => m.Name))
            {
                if (count >= max_members)
                    break;
                if (filter != null && m.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                string line;
                if (m is PropertyInfo p)
                {
                    if (p.GetIndexParameters().Length > 0)
                        continue;
                    var acc = (p.CanRead && p.GetMethod.IsPublic ? "get;" : "") + (p.CanWrite && p.SetMethod.IsPublic ? "set;" : "");
                    var st = (p.GetMethod ?? p.SetMethod).IsStatic ? "static " : "";
                    line = $"{st}{Reflect.TypeName(p.PropertyType)} {p.Name} {{{acc}}}";
                }
                else if (m is FieldInfo f)
                {
                    line = $"{(f.IsStatic ? "static " : "")}{Reflect.TypeName(f.FieldType)} {f.Name}{(f.IsInitOnly || f.IsLiteral ? " (readonly)" : "")}";
                }
                else
                {
                    continue;
                }
                var doc = docs ? Reflect.Doc(m) : null;
                props.Add(doc != null ? line + "  // " + doc : line);
                count++;
            }
            res["members"] = props;

            if (methods)
            {
                var ms = new JArray();
                foreach (var m in t.GetMethods(flags).Where(x => !x.IsSpecialName).OrderBy(x => x.Name))
                {
                    if (count >= max_members * 2)
                        break;
                    if (filter != null && m.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    if (m.DeclaringType == typeof(object) || m.DeclaringType == typeof(ValueType))
                        continue;
                    var doc = docs ? Reflect.Doc(m) : null;
                    var sig = Reflect.Signature(m);
                    ms.Add(doc != null ? sig + "  // " + doc : sig);
                    count++;
                }
                res["methods"] = ms;
            }

            var ctors = t.GetConstructors().Where(c => c.GetParameters().Length > 0).Take(6).Select(c => Reflect.Signature(c)).ToArray();
            if (ctors.Length > 0)
                res["constructors"] = new JArray(ctors);
            return res;
        }
    }
}
