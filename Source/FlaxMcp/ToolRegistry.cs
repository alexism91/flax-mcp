using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FlaxMcp
{
    internal sealed class ToolInfo
    {
        public string Name;
        public string Description;
        public MethodInfo Method;
        public ParameterInfo[] Params;
        public McpToolAttribute Attr;
        public JObject Schema;
    }

    /// <summary>Discovers [McpTool] methods and turns them into MCP tool definitions.</summary>
    internal static class ToolRegistry
    {
        private static Dictionary<string, ToolInfo> _tools;

        public static bool SafeMode => Environment.GetEnvironmentVariable("FLAX_MCP_SAFE") == "1";

        public static IReadOnlyCollection<ToolInfo> Tools
        {
            get
            {
                Build();
                return _tools.Values;
            }
        }

        public static void Build()
        {
            if (_tools != null)
                return;
            var tools = new Dictionary<string, ToolInfo>(StringComparer.Ordinal);
            foreach (var type in typeof(ToolRegistry).Assembly.GetTypes())
            {
                foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    var attr = m.GetCustomAttribute<McpToolAttribute>();
                    if (attr == null)
                        continue;
                    var info = new ToolInfo { Name = attr.Name, Description = attr.Description, Method = m, Params = m.GetParameters(), Attr = attr };
                    info.Schema = BuildSchema(info);
                    if (tools.ContainsKey(info.Name))
                        throw new InvalidOperationException($"Duplicate MCP tool name '{info.Name}'.");
                    tools[info.Name] = info;
                }
            }
            _tools = tools;
        }

        private static JObject BuildSchema(ToolInfo tool)
        {
            var props = new JObject();
            var required = new JArray();
            foreach (var p in tool.Params)
            {
                var s = SchemaFor(p.ParameterType);
                var d = p.GetCustomAttribute<McpParamAttribute>()?.Description;
                if (string.IsNullOrEmpty(d))
                {
                    var words = p.Name.Replace('_', ' ');
                    d = char.ToUpperInvariant(words[0]) + words.Substring(1) + ".";
                }
                if (p.HasDefaultValue && p.DefaultValue != null && p.DefaultValue != DBNull.Value && !(p.DefaultValue is Missing))
                {
                    var dv = p.DefaultValue;
                    if (dv is Enum en)
                        dv = en.ToString();
                    d = (d == null ? "" : d + " ") + $"(default: {dv})";
                }
                if (d != null)
                    s["description"] = d;
                props[p.Name] = s;
                if (!p.HasDefaultValue)
                    required.Add(p.Name);
            }
            var schema = new JObject { ["type"] = "object", ["properties"] = props };
            if (required.Count > 0)
                schema["required"] = required;
            return schema;
        }

        private static JObject SchemaFor(Type t)
        {
            var s = new JObject();
            var u = Nullable.GetUnderlyingType(t) ?? t;
            if (u == typeof(string))
                s["type"] = "string";
            else if (u == typeof(bool))
                s["type"] = "boolean";
            else if (u == typeof(int) || u == typeof(long) || u == typeof(short) || u == typeof(byte) || u == typeof(uint))
                s["type"] = "integer";
            else if (u == typeof(float) || u == typeof(double) || u == typeof(decimal))
                s["type"] = "number";
            else if (u.IsEnum)
            {
                s["type"] = "string";
                s["enum"] = new JArray(Enum.GetNames(u));
            }
            else if (u.IsArray)
            {
                s["type"] = "array";
                s["items"] = SchemaFor(u.GetElementType());
            }
            else if (u == typeof(JArray))
                s["type"] = "array";
            else if (u == typeof(JObject))
                s["type"] = "object";
            // JToken / object: any JSON value
            return s;
        }

        public static JArray ListJson()
        {
            Build();
            var arr = new JArray();
            foreach (var t in _tools.Values.OrderBy(t => t.Name, StringComparer.Ordinal))
            {
                if (SafeMode && t.Attr.Unsafe)
                    continue;
                var o = new JObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["inputSchema"] = t.Schema,
                    ["annotations"] = new JObject
                    {
                        ["readOnlyHint"] = t.Attr.ReadOnly,
                        ["destructiveHint"] = t.Attr.Destructive,
                        ["idempotentHint"] = t.Attr.Idempotent,
                        ["openWorldHint"] = false,
                    },
                };
                arr.Add(o);
            }
            return arr;
        }

        /// <summary>Invokes the tool on the calling (main) thread. Returns the raw tool result.</summary>
        public static object Invoke(string name, JObject args)
        {
            Build();
            if (!_tools.TryGetValue(name, out var tool) || (SafeMode && tool.Attr.Unsafe))
                throw new McpException($"Unknown tool '{name}'.");
            var values = new object[tool.Params.Length];
            for (int i = 0; i < values.Length; i++)
                values[i] = Bind(tool.Params[i], args);
            try
            {
                return tool.Method.Invoke(null, values);
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                throw;
            }
        }

        private static object Bind(ParameterInfo p, JObject args)
        {
            var t = p.ParameterType;
            if (args != null && args.TryGetValue(p.Name, StringComparison.Ordinal, out var tok) && tok.Type != JTokenType.Null && tok.Type != JTokenType.Undefined)
            {
                try
                {
                    if (t == typeof(JToken))
                        return tok;
                    if (t == typeof(JObject))
                        return tok is JObject ? tok : tok.Type == JTokenType.String ? JObject.Parse((string)tok) : throw new McpException($"'{p.Name}' must be an object.");
                    if (t == typeof(JArray))
                        return tok is JArray ? tok : tok.Type == JTokenType.String ? JArray.Parse((string)tok) : throw new McpException($"'{p.Name}' must be an array.");
                    if (t == typeof(string))
                        return tok.Type == JTokenType.String ? (string)tok : tok.ToString(Formatting.None);
                    if (t.IsEnum)
                        return Conv.ParseEnum(t, tok);
                    if (t == typeof(string[]) && tok.Type == JTokenType.String)
                        return new[] { (string)tok };
                    return tok.ToObject(t);
                }
                catch (McpException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new McpException($"Invalid value for parameter '{p.Name}': {ex.Message}");
                }
            }
            if (p.HasDefaultValue)
            {
                var dv = p.DefaultValue;
                if (dv == null || dv is DBNull || dv is Missing)
                    return t.IsValueType ? Activator.CreateInstance(t) : null;
                if (t.IsEnum && !(dv is Enum))
                    return Enum.ToObject(t, dv);
                return dv;
            }
            throw new McpException($"Missing required parameter '{p.Name}'.");
        }
    }
}
