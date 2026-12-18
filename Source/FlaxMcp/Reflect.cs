using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using FlaxEngine;
using Newtonsoft.Json.Linq;
using FlaxObject = FlaxEngine.Object;

namespace FlaxMcp
{
    /// <summary>Reflection-based access to any scripting object: types, members, property paths, method calls.</summary>
    internal static class Reflect
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;

        // ------------------------------------------------------------ types

        private static Dictionary<string, List<Type>> _byShortName;
        private static List<Type> _all;

        private static void BuildIndex()
        {
            if (_all != null)
                return;
            var all = new List<Type>();
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.IsDynamic)
                    continue;
                var name = asm.GetName().Name ?? "";
                if (name.StartsWith("System.") || name.StartsWith("Microsoft.") || name == "System" || name == "mscorlib" || name == "netstandard" || name.StartsWith("Newtonsoft"))
                    continue;
                try
                {
                    all.AddRange(asm.GetExportedTypes());
                }
                catch (ReflectionTypeLoadException ex)
                {
                    all.AddRange(ex.Types.Where(t => t != null && t.IsPublic));
                }
                catch
                {
                    // ignored
                }
            }
            _all = all;
            _byShortName = new Dictionary<string, List<Type>>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in all)
            {
                if (!_byShortName.TryGetValue(t.Name, out var list))
                    _byShortName[t.Name] = list = new List<Type>();
                list.Add(t);
            }
        }

        public static IReadOnlyList<Type> AllTypes()
        {
            BuildIndex();
            return _all;
        }

        public static Type FindType(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new McpException("A type name is required.");
            name = name.Trim();
            var t = FindTypeOrNull(name, out var ambiguous);
            if (t != null)
                return t;
            if (ambiguous != null)
                throw new McpException($"Type name '{name}' is ambiguous: {string.Join(", ", ambiguous.Select(x => x.FullName))}. Use the full name.");
            throw new McpException($"Type '{name}' not found. Use type_search to look it up.");
        }

        public static Type FindTypeOrNull(string name, out List<Type> ambiguous)
        {
            ambiguous = null;
            BuildIndex();
            var direct = Type.GetType(name, false, true);
            if (direct != null)
                return direct;
            foreach (var t in _all)
            {
                if (string.Equals(t.FullName, name, StringComparison.OrdinalIgnoreCase))
                    return t;
            }
            if (_byShortName.TryGetValue(name, out var list))
            {
                if (list.Count == 1)
                    return list[0];
                // prefer engine / game types over anything else
                var pref = list.Where(x => x.Namespace != null && (x.Namespace == "FlaxEngine" || x.Namespace == "FlaxEditor")).ToList();
                if (pref.Count == 1)
                    return pref[0];
                var game = list.Where(x => x.Namespace == null || !x.Namespace.StartsWith("FlaxEngine") && !x.Namespace.StartsWith("FlaxEditor")).ToList();
                if (game.Count == 1)
                    return game[0];
                ambiguous = list;
            }
            return null;
        }

        public static Type FindDerived(string name, Type baseType)
        {
            var t = FindType(name);
            if (!baseType.IsAssignableFrom(t))
                throw new McpException($"{t.FullName} is not a {baseType.Name}.");
            if (t.IsAbstract)
                throw new McpException($"{t.FullName} is abstract and cannot be instantiated.");
            return t;
        }

        public static IEnumerable<Type> Derived(Type baseType, bool includeAbstract = false)
        {
            BuildIndex();
            return _all.Where(t => baseType.IsAssignableFrom(t) && t != baseType && (includeAbstract || !t.IsAbstract) && !t.IsGenericTypeDefinition);
        }

        // ------------------------------------------------------------ targets

        /// <summary>
        /// Resolves "target": an object id, an actor name/path, "static:Type" or "asset:path".
        /// </summary>
        public static void ResolveTarget(string target, out object obj, out Type type)
        {
            if (string.IsNullOrWhiteSpace(target))
                throw new McpException("'target' is required: an object id, actor name/path, 'static:Namespace.Type' or 'asset:path'.");
            target = target.Trim();
            if (target.StartsWith("static:", StringComparison.OrdinalIgnoreCase))
            {
                obj = null;
                type = FindType(target.Substring(7));
                return;
            }
            if (target.StartsWith("asset:", StringComparison.OrdinalIgnoreCase))
            {
                var a = Assets.Load(target.Substring(6));
                obj = a;
                type = a.GetType();
                return;
            }
            var o = Util.ResolveObject(target);
            obj = o;
            type = o.GetType();
        }

        // ------------------------------------------------------------ members

        public sealed class MemberRef
        {
            public string Name;
            public Type Type;
            public bool CanRead;
            public bool CanWrite;
            public bool IsStatic;
            public MemberInfo Info;

            public object Get(object target)
            {
                if (Info is PropertyInfo p)
                    return p.GetValue(IsStatic ? null : target);
                return ((FieldInfo)Info).GetValue(IsStatic ? null : target);
            }

            public void Set(object target, object value)
            {
                if (Info is PropertyInfo p)
                    p.SetValue(IsStatic ? null : target, value);
                else
                    ((FieldInfo)Info).SetValue(IsStatic ? null : target, value);
            }
        }

        public static MemberRef FindMember(Type type, string name, bool throwIfMissing = true)
        {
            foreach (var cmp in new[] { StringComparison.Ordinal, StringComparison.OrdinalIgnoreCase })
            {
                foreach (var p in type.GetProperties(Flags))
                {
                    if (p.GetIndexParameters().Length == 0 && string.Equals(p.Name, name, cmp))
                        return new MemberRef { Name = p.Name, Type = p.PropertyType, CanRead = p.CanRead && p.GetMethod.IsPublic, CanWrite = p.CanWrite && p.SetMethod.IsPublic, IsStatic = (p.GetMethod ?? p.SetMethod).IsStatic, Info = p };
                }
                foreach (var f in type.GetFields(Flags))
                {
                    if (string.Equals(f.Name, name, cmp))
                        return new MemberRef { Name = f.Name, Type = f.FieldType, CanRead = true, CanWrite = !f.IsInitOnly && !f.IsLiteral, IsStatic = f.IsStatic, Info = f };
                }
            }
            if (throwIfMissing)
            {
                var near = type.GetMembers(Flags).Where(m => m is PropertyInfo || m is FieldInfo)
                    .Select(m => m.Name).Where(n => n.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).Distinct().Take(8).ToList();
                throw new McpException($"{type.Name} has no public property or field '{name}'." + (near.Count > 0 ? $" Similar: {string.Join(", ", near)}." : " Use type_describe to list members."));
            }
            return null;
        }

        // ------------------------------------------------------------ property paths

        private struct Step
        {
            public string Name;
            public string Key;
            public bool IsIndex;
        }

        private static List<Step> ParsePath(string path)
        {
            var steps = new List<Step>();
            if (string.IsNullOrWhiteSpace(path))
                return steps;
            int i = 0;
            var sb = new StringBuilder();
            while (i < path.Length)
            {
                char c = path[i];
                if (c == '.')
                {
                    if (sb.Length > 0)
                        steps.Add(new Step { Name = sb.ToString() });
                    sb.Clear();
                    i++;
                }
                else if (c == '[')
                {
                    if (sb.Length > 0)
                        steps.Add(new Step { Name = sb.ToString() });
                    sb.Clear();
                    int end = path.IndexOf(']', i);
                    if (end < 0)
                        throw new McpException($"Unclosed '[' in path '{path}'.");
                    var key = path.Substring(i + 1, end - i - 1).Trim().Trim('"', '\'');
                    steps.Add(new Step { Key = key, IsIndex = true });
                    i = end + 1;
                }
                else
                {
                    sb.Append(c);
                    i++;
                }
            }
            if (sb.Length > 0)
                steps.Add(new Step { Name = sb.ToString() });
            return steps;
        }

        public static object GetPath(object target, Type type, string path)
        {
            var steps = ParsePath(path);
            object cur = target;
            Type curType = type;
            foreach (var step in steps)
            {
                if (step.IsIndex)
                {
                    cur = GetIndexed(cur, step.Key);
                    curType = cur?.GetType();
                }
                else
                {
                    if (curType == null)
                        throw new McpException($"Cannot read '{step.Name}' of null.");
                    var m = FindMember(curType, step.Name);
                    if (!m.CanRead)
                        throw new McpException($"'{step.Name}' is write-only.");
                    cur = m.Get(cur);
                    curType = cur?.GetType() ?? m.Type;
                }
            }
            return cur;
        }

        public static void SetPath(object target, Type type, string path, JToken value)
        {
            var steps = ParsePath(path);
            if (steps.Count == 0)
                throw new McpException("A property path is required.");
            SetRec(target, type, steps, 0, value);
        }

        private static object SetRec(object cur, Type curType, List<Step> steps, int i, JToken value)
        {
            var step = steps[i];
            bool last = i == steps.Count - 1;

            if (step.IsIndex)
            {
                if (last)
                {
                    SetIndexed(cur, step.Key, value);
                    return cur;
                }
                var child = GetIndexed(cur, step.Key);
                var newChild = SetRec(child, child?.GetType(), steps, i + 1, value);
                if (child is ValueType)
                    SetIndexedRaw(cur, step.Key, newChild);
                return cur;
            }

            var m = FindMember(curType, step.Name);
            if (last)
            {
                if (!m.CanWrite)
                    throw new McpException($"'{curType.Name}.{m.Name}' is read-only.");
                m.Set(cur, Conv.FromToken(value, m.Type));
                return cur;
            }

            if (!m.CanRead)
                throw new McpException($"'{m.Name}' cannot be read.");
            var inner = m.Get(cur);
            if (inner == null)
                throw new McpException($"'{m.Name}' is null; cannot set '{steps[i + 1].Name ?? steps[i + 1].Key}' inside it.");
            var updated = SetRec(inner, inner.GetType(), steps, i + 1, value);
            if ((inner is ValueType || inner is Array) && m.CanWrite)
                m.Set(cur, updated);
            return cur;
        }

        private static object GetIndexed(object cur, string key)
        {
            if (cur == null)
                throw new McpException($"Cannot index null with [{key}].");
            if (cur is IDictionary d)
            {
                var keyType = DictionaryKeyType(d.GetType());
                var k = ConvertKey(key, keyType);
                if (!d.Contains(k))
                    throw new McpException($"Key '{key}' not found.");
                return d[k];
            }
            if (!int.TryParse(key, out var idx))
                throw new McpException($"'{key}' is not a valid index.");
            if (cur is Array arr)
            {
                if (idx < 0 || idx >= arr.Length)
                    throw new McpException($"Index {idx} out of range (length {arr.Length}).");
                return arr.GetValue(idx);
            }
            if (cur is IList l)
            {
                if (idx < 0 || idx >= l.Count)
                    throw new McpException($"Index {idx} out of range (count {l.Count}).");
                return l[idx];
            }
            if (cur is IEnumerable en)
                return en.Cast<object>().ElementAt(idx);
            throw new McpException($"{cur.GetType().Name} is not indexable.");
        }

        private static void SetIndexed(object cur, string key, JToken value)
        {
            if (cur is IDictionary d)
            {
                var gen = d.GetType().IsGenericType ? d.GetType().GetGenericArguments() : new[] { typeof(object), typeof(object) };
                d[ConvertKey(key, gen[0])] = Conv.FromToken(value, gen[1]);
                return;
            }
            if (!int.TryParse(key, out var idx))
                throw new McpException($"'{key}' is not a valid index.");
            if (cur is Array arr)
            {
                if (idx < 0 || idx >= arr.Length)
                    throw new McpException($"Index {idx} out of range (length {arr.Length}).");
                arr.SetValue(Conv.FromToken(value, arr.GetType().GetElementType()), idx);
                return;
            }
            if (cur is IList l)
            {
                var elem = l.GetType().IsGenericType ? l.GetType().GetGenericArguments()[0] : typeof(object);
                var v = Conv.FromToken(value, elem);
                if (idx == l.Count)
                    l.Add(v);
                else if (idx >= 0 && idx < l.Count)
                    l[idx] = v;
                else
                    throw new McpException($"Index {idx} out of range (count {l.Count}).");
                return;
            }
            throw new McpException($"{cur?.GetType().Name} is not indexable.");
        }

        private static void SetIndexedRaw(object cur, string key, object value)
        {
            if (cur is IDictionary d)
                d[ConvertKey(key, DictionaryKeyType(d.GetType()))] = value;
            else if (cur is Array arr && int.TryParse(key, out var ai))
                arr.SetValue(value, ai);
            else if (cur is IList l && int.TryParse(key, out var li))
                l[li] = value;
        }

        private static Type DictionaryKeyType(Type t) => t.IsGenericType ? t.GetGenericArguments()[0] : typeof(string);

        private static object ConvertKey(string key, Type keyType)
        {
            if (keyType == typeof(string) || keyType == typeof(object))
                return key;
            return Conv.FromToken(new JValue(key), keyType);
        }

        // ------------------------------------------------------------ members listing

        /// <summary>Public, serializable-looking settings of an object (declared between its type and <paramref name="stopAt"/>).</summary>
        public static JObject DumpProperties(object obj, Type stopAt, bool includeReadOnly, int maxMembers = 120)
        {
            var result = new JObject();
            if (obj == null)
                return result;
            var type = obj.GetType();
            var seen = new HashSet<string>();
            int count = 0;
            for (var t = type; t != null && t != stopAt && t != typeof(object) && t != typeof(FlaxObject); t = t.BaseType)
            {
                foreach (var m in t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (count >= maxMembers)
                        break;
                    Type mt;
                    bool writable;
                    if (m is PropertyInfo p)
                    {
                        if (p.GetIndexParameters().Length > 0 || !p.CanRead || p.GetMethod == null || !p.GetMethod.IsPublic)
                            continue;
                        mt = p.PropertyType;
                        writable = p.CanWrite && p.SetMethod.IsPublic;
                    }
                    else if (m is FieldInfo f)
                    {
                        mt = f.FieldType;
                        writable = !f.IsInitOnly && !f.IsLiteral;
                    }
                    else
                    {
                        continue;
                    }

                    if (!writable && !includeReadOnly)
                        continue;
                    if (m.IsDefined(typeof(NoSerializeAttribute), true) && !includeReadOnly)
                        continue;
                    if (m.IsDefined(typeof(HideInEditorAttribute), true) && !includeReadOnly)
                        continue;
                    if (m.IsDefined(typeof(ObsoleteAttribute), true))
                        continue;
                    if (!seen.Add(m.Name))
                        continue;
                    if (mt.IsPointer || typeof(Delegate).IsAssignableFrom(mt))
                        continue;

                    try
                    {
                        object val = m is PropertyInfo pi ? pi.GetValue(obj) : ((FieldInfo)m).GetValue(obj);
                        result[m.Name] = Conv.ToToken(val);
                        count++;
                    }
                    catch (Exception)
                    {
                        // property getters can throw when the object is in an invalid state
                    }
                }
            }
            return result;
        }

        // ------------------------------------------------------------ method invocation

        public static JToken Invoke(object target, Type type, string methodName, JArray args)
        {
            args = args ?? new JArray();
            var candidates = type.GetMethods(Flags)
                .Where(m => string.Equals(m.Name, methodName, StringComparison.OrdinalIgnoreCase) && !m.IsGenericMethodDefinition && !m.IsSpecialName)
                .ToList();
            if (candidates.Count == 0)
            {
                var near = type.GetMethods(Flags).Select(m => m.Name).Where(n => n.IndexOf(methodName, StringComparison.OrdinalIgnoreCase) >= 0).Distinct().Take(8);
                throw new McpException($"{type.Name} has no public method '{methodName}'. Similar: {string.Join(", ", near)}");
            }

            string lastError = null;
            foreach (var m in candidates.OrderBy(m => m.GetParameters().Length))
            {
                var ps = m.GetParameters();
                var inParams = ps.Where(p => !p.IsOut).ToList();
                int required = inParams.Count(p => !p.IsOptional);
                if (args.Count < required || args.Count > inParams.Count)
                    continue;
                if (!m.IsStatic && target == null)
                {
                    lastError = $"{type.Name}.{m.Name} is an instance method; pass a 'target' object.";
                    continue;
                }

                var values = new object[ps.Length];
                int ai = 0;
                bool ok = true;
                for (int i = 0; i < ps.Length; i++)
                {
                    var p = ps[i];
                    var pt = p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType;
                    if (p.IsOut)
                    {
                        values[i] = pt.IsValueType ? Activator.CreateInstance(pt) : null;
                        continue;
                    }
                    if (ai < args.Count)
                    {
                        try
                        {
                            values[i] = Conv.FromToken(args[ai++], pt);
                        }
                        catch (Exception ex)
                        {
                            lastError = $"argument {ai} ('{p.Name}'): {ex.Message}";
                            ok = false;
                            break;
                        }
                    }
                    else
                    {
                        values[i] = p.HasDefaultValue ? p.DefaultValue : null;
                    }
                }
                if (!ok)
                    continue;

                object ret;
                try
                {
                    ret = m.Invoke(m.IsStatic ? null : target, values);
                }
                catch (TargetInvocationException tie)
                {
                    throw new McpException($"{type.Name}.{m.Name} threw {tie.InnerException?.GetType().Name}: {tie.InnerException?.Message}");
                }

                var outs = new JObject();
                for (int i = 0; i < ps.Length; i++)
                {
                    if (ps[i].ParameterType.IsByRef)
                        outs[ps[i].Name] = Conv.ToToken(values[i]);
                }
                if (outs.Count == 0)
                    return m.ReturnType == typeof(void) ? JValue.CreateString("OK") : Conv.ToToken(ret);
                var res = new JObject { ["out"] = outs };
                if (m.ReturnType != typeof(void))
                    res["return"] = Conv.ToToken(ret);
                return res;
            }
            throw new McpException(lastError ?? $"No overload of {type.Name}.{methodName} accepts {args.Count} argument(s). Overloads: " +
                string.Join("; ", candidates.Select(c => Signature(c))));
        }

        public static string Signature(MethodBase m)
        {
            var ps = string.Join(", ", m.GetParameters().Select(p => (p.IsOut ? "out " : p.ParameterType.IsByRef ? "ref " : "") + TypeName(p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType) + " " + p.Name + (p.HasDefaultValue ? " = " + (p.DefaultValue ?? "null") : "")));
            var ret = m is MethodInfo mi ? TypeName(mi.ReturnType) + " " : "";
            return $"{(m.IsStatic ? "static " : "")}{ret}{m.Name}({ps})";
        }

        public static string TypeName(Type t)
        {
            if (t == typeof(void)) return "void";
            if (t == typeof(string)) return "string";
            if (t == typeof(int)) return "int";
            if (t == typeof(float)) return "float";
            if (t == typeof(double)) return "double";
            if (t == typeof(bool)) return "bool";
            if (t == typeof(long)) return "long";
            if (t == typeof(object)) return "object";
            if (t.IsArray) return TypeName(t.GetElementType()) + "[]";
            if (t.IsGenericType)
                return t.Name.Split('`')[0] + "<" + string.Join(", ", t.GetGenericArguments().Select(TypeName)) + ">";
            return t.Name;
        }

        // ------------------------------------------------------------ XML documentation

        private static readonly Dictionary<Assembly, Dictionary<string, string>> DocCache = new Dictionary<Assembly, Dictionary<string, string>>();

        private static Dictionary<string, string> DocsFor(Assembly asm)
        {
            if (DocCache.TryGetValue(asm, out var d))
                return d;
            d = new Dictionary<string, string>();
            DocCache[asm] = d;
            try
            {
                var candidates = new List<string>();
                var loc = asm.Location;
                if (!string.IsNullOrEmpty(loc))
                    candidates.Add(Path.ChangeExtension(loc, ".xml"));
                var name = asm.GetName().Name;
                candidates.Add(Path.Combine(Globals.StartupFolder, name + ".xml"));
                var xmlPath = candidates.FirstOrDefault(File.Exists);
                if (xmlPath == null)
                    return d;
                var doc = XDocument.Load(xmlPath);
                foreach (var m in doc.Descendants("member"))
                {
                    var n = (string)m.Attribute("name");
                    var s = m.Element("summary");
                    if (n == null || s == null)
                        continue;
                    d[n] = Clean(s);
                }
            }
            catch
            {
                // docs are optional
            }
            return d;
        }

        private static string Clean(XElement el)
        {
            var sb = new StringBuilder();
            foreach (var node in el.Nodes())
            {
                if (node is XText t)
                    sb.Append(t.Value);
                else if (node is XElement e)
                {
                    var cref = (string)e.Attribute("cref");
                    var pname = (string)e.Attribute("name");
                    if (cref != null)
                        sb.Append(cref.Substring(cref.IndexOf(':') + 1).Split('.').Last());
                    else if (pname != null)
                        sb.Append(pname);
                    else
                        sb.Append(e.Value);
                }
            }
            return string.Join(" ", sb.ToString().Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries));
        }

        public static string Doc(MemberInfo m)
        {
            try
            {
                var asm = (m as Type ?? m.DeclaringType)?.Assembly;
                if (asm == null)
                    return null;
                var docs = DocsFor(asm);
                if (docs.Count == 0)
                    return null;
                var id = DocId(m);
                return id != null && docs.TryGetValue(id, out var s) ? s : null;
            }
            catch
            {
                return null;
            }
        }

        private static string DocId(MemberInfo m)
        {
            switch (m)
            {
            case Type t: return "T:" + DocTypeName(t);
            case FieldInfo f: return "F:" + DocTypeName(f.DeclaringType) + "." + f.Name;
            case PropertyInfo p: return "P:" + DocTypeName(p.DeclaringType) + "." + p.Name;
            case EventInfo e: return "E:" + DocTypeName(e.DeclaringType) + "." + e.Name;
            case ConstructorInfo c:
                return "M:" + DocTypeName(c.DeclaringType) + ".#ctor" + DocParams(c.GetParameters());
            case MethodInfo mi:
                return "M:" + DocTypeName(mi.DeclaringType) + "." + mi.Name + (mi.IsGenericMethod ? "``" + mi.GetGenericArguments().Length : "") + DocParams(mi.GetParameters());
            }
            return null;
        }

        private static string DocParams(ParameterInfo[] ps) => ps.Length == 0 ? "" : "(" + string.Join(",", ps.Select(p => DocTypeName(p.ParameterType))) + ")";

        private static string DocTypeName(Type t)
        {
            if (t.IsByRef)
                return DocTypeName(t.GetElementType()) + "@";
            if (t.IsPointer)
                return DocTypeName(t.GetElementType()) + "*";
            if (t.IsArray)
                return DocTypeName(t.GetElementType()) + "[]";
            if (t.IsGenericParameter)
                return (t.DeclaringMethod != null ? "``" : "`") + t.GenericParameterPosition;
            if (t.IsGenericType && !t.IsGenericTypeDefinition)
            {
                var def = t.GetGenericTypeDefinition();
                var name = DocTypeName(def);
                name = name.Substring(0, name.IndexOf('`'));
                return name + "{" + string.Join(",", t.GetGenericArguments().Select(DocTypeName)) + "}";
            }
            return (t.FullName ?? t.Name).Replace('+', '.');
        }
    }
}
