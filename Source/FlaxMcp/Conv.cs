using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using FlaxEngine;
using FlaxEngine.Json;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using FlaxObject = FlaxEngine.Object;

namespace FlaxMcp
{
    /// <summary>Converts between Flax values and JSON tokens (ids, vectors, assets, enums, ...).</summary>
    internal static class Conv
    {
        public const int MaxArrayItems = 200;
        public const int MaxStringLength = 4000;

        /// <summary>Id in the engine's own text form (as in scene files and logs; differs from Guid.ToString("N")).</summary>
        public static string Id(Guid id) => FlaxEngine.Json.JsonSerializer.GetStringID(id);

        public static bool TryParseId(string s, out Guid id)
        {
            id = Guid.Empty;
            if (string.IsNullOrWhiteSpace(s))
                return false;
            s = s.Trim();
            if (s.Length == 32 && IsHex(s))
            {
                // ParseID's return convention (true = failure) is not documented; trust the round trip instead.
                FlaxEngine.Json.JsonSerializer.ParseID(s, out var parsed);
                if (parsed != Guid.Empty && string.Equals(FlaxEngine.Json.JsonSerializer.GetStringID(parsed), s, StringComparison.OrdinalIgnoreCase))
                {
                    id = parsed;
                    return true;
                }
                return s.All(c => c == '0') ? false : Guid.TryParse(s, out id);
            }
            return Guid.TryParse(s, out id);
        }

        private static bool IsHex(string s)
        {
            foreach (var c in s)
            {
                if (!Uri.IsHexDigit(c))
                    return false;
            }
            return true;
        }

        public static JArray A3(double x, double y, double z) => new JArray(R(x), R(y), R(z));

        public static JArray A4(double x, double y, double z, double w) => new JArray(R(x), R(y), R(z), R(w));

        public static double R(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v))
                return 0;
            return Math.Round(v, 5);
        }

        // ---------------------------------------------------------------- value -> JSON

        public static JToken ToToken(object v, int depth = 0)
        {
            if (v == null)
                return JValue.CreateNull();
            if (depth > 6)
                return v.ToString();

            switch (v)
            {
            case JToken jt: return jt;
            case string s: return s.Length > MaxStringLength ? s.Substring(0, MaxStringLength) + "…(truncated)" : s;
            case bool b: return b;
            case int i: return i;
            case uint ui: return ui;
            case long l: return l;
            case ulong ul: return ul;
            case short sh: return sh;
            case ushort us: return us;
            case byte by: return by;
            case sbyte sb: return sb;
            case float f: return float.IsNaN(f) || float.IsInfinity(f) ? (JToken)f.ToString(CultureInfo.InvariantCulture) : (JToken)Math.Round(f, 5);
            case double d: return double.IsNaN(d) || double.IsInfinity(d) ? (JToken)d.ToString(CultureInfo.InvariantCulture) : (JToken)Math.Round(d, 6);
            case decimal m: return m;
            case char c: return c.ToString();
            case Enum e: return e.ToString();
            case Guid g: return Id(g);
            case DateTime dt: return dt.ToString("o");
            case TimeSpan ts: return ts.ToString();
            case Type t: return t.FullName;
            case byte[] bytes: return $"<{bytes.Length} bytes>";
            case FlaxObject fo: return RefOf(fo);
            }

            if (v is IDictionary dict)
            {
                var o = new JObject();
                int n = 0;
                foreach (DictionaryEntry kv in dict)
                {
                    if (n++ >= MaxArrayItems)
                    {
                        o["_truncated"] = true;
                        break;
                    }
                    var key = kv.Key is Enum ke ? ke.ToString() : kv.Key is Guid kg ? Id(kg) : kv.Key?.ToString() ?? "null";
                    o[key] = ToToken(kv.Value, depth + 1);
                }
                return o;
            }

            if (v is IEnumerable en)
            {
                var arr = new JArray();
                int n = 0;
                foreach (var item in en)
                {
                    if (n++ >= MaxArrayItems)
                    {
                        arr.Add($"…(truncated, more than {MaxArrayItems} items)");
                        break;
                    }
                    arr.Add(ToToken(item, depth + 1));
                }
                return arr;
            }

            // Flax structs & classes: use the engine serializer so the output matches the scene file format
            try
            {
                var json = FlaxEngine.Json.JsonSerializer.Serialize(v, false);
                var tok = JToken.Parse(json);
                return Trim(tok, 0);
            }
            catch
            {
                return v.ToString();
            }
        }

        /// <summary>Reference to an engine object: { "$ref": id, "type": ..., "name"/"path": ... }.</summary>
        public static JToken RefOf(FlaxObject o)
        {
            if (o == null)
                return JValue.CreateNull();
            var r = new JObject();
            try
            {
                r["$ref"] = Id(o.ID);
                r["type"] = o.GetType().Name;
                if (o is Actor a)
                    r["name"] = a.Name;
                else if (o is Script sc)
                    r["actor"] = sc.Actor != null ? sc.Actor.Name : null;
                else if (o is Asset asset)
                    r["path"] = RelPath(asset.Path);
            }
            catch (Exception)
            {
                r["destroyed"] = true;
            }
            return r;
        }

        /// <summary>Project-relative path with forward slashes (or the original path when outside the project).</summary>
        public static string RelPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return path;
            try
            {
                var root = Globals.ProjectFolder.TrimEnd('\\', '/');
                var full = path.Replace('\\', '/');
                var r = root.Replace('\\', '/');
                if (full.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase))
                    return full.Substring(r.Length + 1);
                return full;
            }
            catch
            {
                return path;
            }
        }

        private static JToken Trim(JToken t, int depth)
        {
            if (depth > 8)
                return "…";
            if (t is JArray a && a.Count > MaxArrayItems)
            {
                var n = new JArray();
                for (int i = 0; i < MaxArrayItems; i++)
                    n.Add(Trim(a[i], depth + 1));
                n.Add($"…(truncated, {a.Count} items)");
                return n;
            }
            if (t is JObject o)
            {
                foreach (var p in o.Properties())
                    p.Value = Trim(p.Value, depth + 1);
            }
            else if (t is JArray arr)
            {
                for (int i = 0; i < arr.Count; i++)
                    arr[i] = Trim(arr[i], depth + 1);
            }
            else if (t.Type == JTokenType.String)
            {
                var s = (string)t;
                if (s.Length > MaxStringLength)
                    return s.Substring(0, MaxStringLength) + "…(truncated)";
            }
            return t;
        }

        // ---------------------------------------------------------------- JSON -> value

        public static object FromToken(JToken tok, Type type)
        {
            var u = Nullable.GetUnderlyingType(type) ?? type;

            if (tok == null || tok.Type == JTokenType.Null || tok.Type == JTokenType.Undefined)
            {
                if (type.IsValueType && Nullable.GetUnderlyingType(type) == null)
                    return Activator.CreateInstance(type);
                return null;
            }

            if (typeof(JToken).IsAssignableFrom(u))
                return tok;
            if (u == typeof(object))
                return ToPlain(tok);
            if (u == typeof(string))
                return tok.Type == JTokenType.String ? (string)tok : tok.ToString(Formatting.None);
            if (u == typeof(bool))
            {
                if (tok.Type == JTokenType.String)
                    return bool.Parse((string)tok);
                return (bool)tok;
            }
            if (u.IsEnum)
                return ParseEnum(u, tok);
            if (u == typeof(Guid))
            {
                if (tok is JObject go)
                    tok = go["$ref"] ?? go["id"] ?? go["ID"];
                if (!TryParseId(tok?.ToString(), out var g))
                    throw new McpException($"'{tok}' is not a valid id (expected a 32-hex GUID).");
                return g;
            }
            if (u.IsPrimitive || u == typeof(decimal))
                return Convert.ChangeType(ToPlain(tok), u, CultureInfo.InvariantCulture);
            if (typeof(Asset).IsAssignableFrom(u))
                return ResolveAsset(tok, u);
            if (typeof(FlaxObject).IsAssignableFrom(u))
                return ResolveObject(tok, u);
            if (u == typeof(Type))
                return Reflect.FindType(tok.ToString());
            // JsonAssetReference<T> (e.g. Collider.Material): accepts the id or path of the json asset
            if (u.IsGenericType && u.Name.StartsWith("JsonAssetReference", StringComparison.Ordinal))
            {
                var resolved = ResolveAsset(tok, typeof(JsonAssetBase));
                var jsonAsset = resolved as JsonAsset;
                if (resolved != null && jsonAsset == null)
                    throw new McpException($"'{tok}' is a {resolved.GetType().Name}, expected a JsonAsset.");
                return jsonAsset == null ? Activator.CreateInstance(u) : u.GetConstructor(new[] { typeof(JsonAsset) }).Invoke(new object[] { jsonAsset });
            }

            // arrays / lists of convertible items
            if (u.IsArray && tok is JArray ja && NeedsPerItemConversion(u.GetElementType()))
            {
                var elem = u.GetElementType();
                var arr = Array.CreateInstance(elem, ja.Count);
                for (int i = 0; i < ja.Count; i++)
                    arr.SetValue(FromToken(ja[i], elem), i);
                return arr;
            }

            tok = NormalizeFlaxValue(tok, u);
            try
            {
                var json = tok.ToString(Formatting.None);
                var result = FlaxEngine.Json.JsonSerializer.Deserialize(json, u);
                if (result == null && u.IsValueType)
                    throw new McpException($"Could not convert {json} to {u.Name}.");
                return result;
            }
            catch (McpException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new McpException($"Could not convert {Short(tok)} to {u.Name}: {ex.Message}");
            }
        }

        private static bool NeedsPerItemConversion(Type elem)
        {
            return typeof(FlaxObject).IsAssignableFrom(elem) || elem.IsEnum;
        }

        private static string Short(JToken t)
        {
            var s = t.ToString(Formatting.None);
            return s.Length > 120 ? s.Substring(0, 120) + "…" : s;
        }

        /// <summary>Converts a token to a CLR primitive/string/list/dictionary.</summary>
        public static object ToPlain(JToken t)
        {
            switch (t.Type)
            {
            case JTokenType.Integer: return (long)t;
            case JTokenType.Float: return (double)t;
            case JTokenType.Boolean: return (bool)t;
            case JTokenType.String: return (string)t;
            case JTokenType.Null: return null;
            case JTokenType.Array:
            {
                var l = new List<object>();
                foreach (var i in (JArray)t)
                    l.Add(ToPlain(i));
                return l.ToArray();
            }
            case JTokenType.Object:
            {
                var d = new Dictionary<string, object>();
                foreach (var p in ((JObject)t).Properties())
                    d[p.Name] = ToPlain(p.Value);
                return d;
            }
            default: return t.ToString();
            }
        }

        public static object ParseEnum(Type enumType, JToken tok)
        {
            if (tok.Type == JTokenType.Integer)
                return Enum.ToObject(enumType, (long)tok);
            var s = tok.ToString().Trim().Replace('|', ',');
            try
            {
                return Enum.Parse(enumType, s, true);
            }
            catch (ArgumentException)
            {
                throw new McpException($"'{tok}' is not a valid {enumType.Name}. Valid values: {string.Join(", ", Enum.GetNames(enumType))}");
            }
        }

        // Accepts convenient shapes: [x,y,z] arrays for vectors, "#RRGGBB" colors, {Translation,Orientation,Scale} aliases.
        private static JToken NormalizeFlaxValue(JToken tok, Type u)
        {
            string n = u.Name;
            if (tok is JArray a)
            {
                switch (n)
                {
                case "Vector2":
                case "Float2":
                case "Int2":
                    if (a.Count == 2)
                        return new JObject { ["X"] = a[0], ["Y"] = a[1] };
                    break;
                case "Vector3":
                case "Float3":
                case "Int3":
                    if (a.Count == 3)
                        return new JObject { ["X"] = a[0], ["Y"] = a[1], ["Z"] = a[2] };
                    break;
                case "Vector4":
                case "Float4":
                case "Int4":
                case "Quaternion":
                    if (a.Count == 4)
                        return new JObject { ["X"] = a[0], ["Y"] = a[1], ["Z"] = a[2], ["W"] = a[3] };
                    break;
                case "Color":
                    if (a.Count == 3 || a.Count == 4)
                        return new JObject { ["R"] = a[0], ["G"] = a[1], ["B"] = a[2], ["A"] = a.Count == 4 ? a[3] : 1 };
                    break;
                case "Color32":
                    if (a.Count == 3 || a.Count == 4)
                        return new JObject { ["R"] = a[0], ["G"] = a[1], ["B"] = a[2], ["A"] = a.Count == 4 ? a[3] : 255 };
                    break;
                }
            }
            else if (tok.Type == JTokenType.String && (n == "Color" || n == "Color32"))
            {
                var s = ((string)tok).Trim().TrimStart('#');
                if ((s.Length == 6 || s.Length == 8) && int.TryParse(s.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
                {
                    double r = Convert.ToInt32(s.Substring(0, 2), 16);
                    double g = Convert.ToInt32(s.Substring(2, 2), 16);
                    double b = Convert.ToInt32(s.Substring(4, 2), 16);
                    double al = s.Length == 8 ? Convert.ToInt32(s.Substring(6, 2), 16) : 255;
                    if (n == "Color")
                        return new JObject { ["R"] = r / 255.0, ["G"] = g / 255.0, ["B"] = b / 255.0, ["A"] = al / 255.0 };
                    return new JObject { ["R"] = r, ["G"] = g, ["B"] = b, ["A"] = al };
                }
            }
            else if (tok is JObject o && n == "Transform")
            {
                var t = new JObject();
                foreach (var p in o.Properties())
                {
                    var key = p.Name.ToLowerInvariant();
                    switch (key)
                    {
                    case "position":
                    case "translation":
                        t["Translation"] = NormalizeFlaxValue(p.Value, FindFlaxType("Vector3"));
                        break;
                    case "orientation":
                    case "rotation":
                        t["Orientation"] = p.Value is JArray ra && ra.Count == 3
                            ? EulerToQuaternion(ra)
                            : NormalizeFlaxValue(p.Value, FindFlaxType("Quaternion"));
                        break;
                    case "scale":
                        t["Scale"] = NormalizeFlaxValue(p.Value, FindFlaxType("Float3"));
                        break;
                    default:
                        t[p.Name] = p.Value;
                        break;
                    }
                }
                return t;
            }
            return tok;
        }

        private static Type FindFlaxType(string name) => typeof(Actor).Assembly.GetType("FlaxEngine." + name);

        private static JToken EulerToQuaternion(JArray euler)
        {
            var q = Quaternion.Euler((float)euler[0], (float)euler[1], (float)euler[2]);
            return new JObject { ["X"] = (double)q.X, ["Y"] = (double)q.Y, ["Z"] = (double)q.Z, ["W"] = (double)q.W };
        }

        // ---------------------------------------------------------------- object / asset references

        public static Asset ResolveAsset(JToken tok, Type assetType)
        {
            if (tok is JObject o)
                tok = o["$ref"] ?? o["id"] ?? o["ID"] ?? o["path"] ?? o["Path"];
            var s = tok?.ToString();
            if (string.IsNullOrWhiteSpace(s))
                return null;
            var asset = Assets.Load(s);
            if (asset != null && !assetType.IsInstanceOfType(asset))
                throw new McpException($"Asset '{s}' is a {asset.GetType().Name}, expected {assetType.Name}.");
            return asset;
        }

        public static FlaxObject ResolveObject(JToken tok, Type type)
        {
            if (tok is JObject o)
                tok = o["$ref"] ?? o["id"] ?? o["ID"];
            var s = tok?.ToString();
            if (string.IsNullOrWhiteSpace(s))
                return null;
            if (TryParseId(s, out var id))
            {
                var obj = FlaxObject.TryFind(ref id, type);
                if (obj == null)
                    throw new McpException($"No {type.Name} with id {s}.");
                return obj;
            }
            if (typeof(Actor).IsAssignableFrom(type))
            {
                var a = Util.ResolveActor(s);
                if (!type.IsInstanceOfType(a))
                    throw new McpException($"Actor '{s}' is a {a.GetType().Name}, expected {type.Name}.");
                return a;
            }
            throw new McpException($"Cannot resolve '{s}' to a {type.Name}; pass its id.");
        }
    }
}
