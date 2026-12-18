using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using FlaxEditor.Surface;
using FlaxEngine;

namespace FlaxMcp
{
    /// <summary>
    /// Reflection access to the animation state machine editor nodes (Animation.StateMachineStateBase / StateMachineTransition),
    /// which are internal to the editor assembly.
    /// </summary>
    internal static class AnimStateReflect
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly Assembly Asm = typeof(VisjectSurface).Assembly;
        private static readonly Type StateBase = Asm.GetType("FlaxEditor.Surface.Archetypes.Animation+StateMachineStateBase");
        private static readonly Type Transition = Asm.GetType("FlaxEditor.Surface.Archetypes.Animation+StateMachineTransition");
        private static readonly Type TransitionData = Asm.GetType("FlaxEditor.Surface.Archetypes.Animation+StateMachineTransition+Data");

        public static bool IsState(object node) => StateBase != null && StateBase.IsInstanceOfType(node);

        public static IList Transitions(object state)
        {
            var f = StateBase.GetField("Transitions", All);
            if (f != null)
                return (IList)f.GetValue(state);
            return (IList)StateBase.GetProperty("Transitions", All).GetValue(state);
        }

        public static ISurfaceContext TransitionContext(object state, int index) => (ISurfaceContext)Transitions(state)[index];

        public static object Get(object o, string name)
        {
            var t = o.GetType();
            var p = FindProp(t, name);
            if (p != null) return p.GetValue(o);
            var f = FindField(t, name);
            return f?.GetValue(o);
        }

        public static void Set(object o, string name, object value)
        {
            var p = FindProp(o.GetType(), name) ?? throw new McpException($"No property '{name}' on {o.GetType().Name}.");
            if (p.PropertyType.IsEnum && value is string s)
                value = Enum.Parse(p.PropertyType, s, true);
            else
                value = Convert.ChangeType(value, p.PropertyType);
            p.SetValue(o, value);
        }

        private static PropertyInfo FindProp(Type t, string n)
        {
            for (; t != null; t = t.BaseType)
            {
                var p = t.GetProperty(n, All | BindingFlags.DeclaredOnly);
                if (p != null) return p;
            }
            return null;
        }

        private static FieldInfo FindField(Type t, string n)
        {
            for (; t != null; t = t.BaseType)
            {
                var f = t.GetField(n, All | BindingFlags.DeclaredOnly);
                if (f != null) return f;
            }
            return null;
        }

        public static void Call(object o, string method, params object[] args)
        {
            for (var t = o.GetType(); t != null; t = t.BaseType)
            {
                foreach (var m in t.GetMethods(All | BindingFlags.DeclaredOnly))
                {
                    if (m.Name == method && m.GetParameters().Length == args.Length)
                    {
                        m.Invoke(o, args);
                        return;
                    }
                }
            }
            throw new McpException($"No method '{method}' on {o.GetType().Name}.");
        }

        /// <summary>
        /// Creates a transition from <paramref name="src"/> to <paramref name="dst"/> and appends it to the source state.
        /// Everything is stored in the packed Data struct: the property setters of the editor node would go through the undo stack.
        /// </summary>
        public static int AddTransition(object src, object dst, uint dstId, float blend, int order, string[] flags)
        {
            object data = Activator.CreateInstance(TransitionData);
            void SetField(string name, object value)
            {
                var f = TransitionData.GetField(name, All) ?? throw new McpException($"Transition data has no field '{name}'.");
                if (f.FieldType.IsEnum)
                {
                    long bits = 0;
                    foreach (var n in (string[])value)
                    {
                        try { bits |= Convert.ToInt64(Enum.Parse(f.FieldType, n, true)); }
                        catch { throw new McpException($"Unknown flag '{n}'. Valid: {string.Join(", ", Enum.GetNames(f.FieldType))}"); }
                    }
                    f.SetValue(data, Enum.ToObject(f.FieldType, bits));
                }
                else
                    f.SetValue(data, Convert.ChangeType(value, f.FieldType));
            }
            SetField("Destination", dstId);
            SetField("BlendDuration", blend);
            SetField("Order", order);
            SetField("Flags", flags);
            var ctor = Transition.GetConstructors(All)[0];
            var args = new object[] { src, dst, data, null };
            var t = ctor.Invoke(args);
            var list = Transitions(src);
            list.Add(t);
            return list.Count - 1;
        }

        /// <summary>Changes the blend duration of an existing transition (stored in its packed Data struct).</summary>
        public static void SetTransitionBlend(object state, int index, float blend)
        {
            var list = Transitions(state);
            if (index < 0 || index >= list.Count) throw new McpException($"Transition index {index} out of range (0..{list.Count - 1}).");
            var t = list[index];
            var tt = t.GetType();
            MemberInfo m = null;
            for (var ty = tt; ty != null && m == null; ty = ty.BaseType)
            {
                foreach (var f in ty.GetFields(All | BindingFlags.DeclaredOnly))
                    if (f.FieldType == TransitionData) { m = f; break; }
                if (m != null) break;
                foreach (var p in ty.GetProperties(All | BindingFlags.DeclaredOnly))
                    if (p.PropertyType == TransitionData && p.CanRead && p.CanWrite) { m = p; break; }
            }
            if (m == null)
            {
                var names = new System.Collections.Generic.List<string>();
                for (var ty = tt; ty != null; ty = ty.BaseType)
                {
                    foreach (var f in ty.GetFields(All | BindingFlags.DeclaredOnly)) names.Add("F " + f.FieldType.Name + " " + f.Name);
                    foreach (var p in ty.GetProperties(All | BindingFlags.DeclaredOnly)) names.Add("P " + p.PropertyType.Name + " " + p.Name);
                }
                throw new McpException("Transition has no Data member. Members: " + string.Join("; ", names));
            }
            object data = m is FieldInfo fi ? fi.GetValue(t) : ((PropertyInfo)m).GetValue(t);
            var bf = TransitionData.GetField("BlendDuration", All) ?? throw new McpException("Transition data has no BlendDuration.");
            bf.SetValue(data, blend);
            if (m is FieldInfo fi2) fi2.SetValue(t, data); else ((PropertyInfo)m).SetValue(t, data);
        }

        public static void Refresh(object state)
        {
            Call(state, "UpdateTransitions");
            Call(state, "SaveTransitions", false);
        }
    }
}
