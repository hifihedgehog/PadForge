using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Every device a piece of the configuration names: each Guid it holds
    /// and each guid written in one of its strings (a device guid field, a
    /// descriptor, a JSON blob), found by walking the object and the data
    /// objects it holds. The walk reads the members <see cref="CollectedMembers"/>
    /// names, of the configuration's own data types (<see cref="Walks"/>),
    /// and every element of a collection it meets. It names more than the engine reads, never
    /// less: a guid that is not a device's costs a read, nothing else.
    ///
    /// <para>Runs off the poll thread. A walk that meets a collection being
    /// changed under it throws, and its caller then keeps reading every
    /// device.</para>
    /// </summary>
    internal static class ConfigDeviceReferences
    {
        // A guid in its dashed form, or as 32 hex digits standing alone.
        private static readonly Regex s_guid = new(
            @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}"
            + @"|(?<![0-9a-fA-F])[0-9a-fA-F]{32}(?![0-9a-fA-F])",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly ConcurrentDictionary<Type, Func<object, object>[]> s_getters = new();

        /// <summary>Adds every guid <paramref name="root"/> holds to
        /// <paramref name="into"/>.</summary>
        internal static void Collect(object root, HashSet<Guid> into)
            => Walk(root, text => Scan(text, into), into, new HashSet<object>(ReferenceEqualityComparer.Instance));

        /// <summary>Hands every text <paramref name="root"/> holds to
        /// <paramref name="read"/>, by the same walk.</summary>
        internal static void EachText(object root, Action<string> read)
            => Walk(root, read, null, new HashSet<object>(ReferenceEqualityComparer.Instance));

        /// <summary>Whether the walk reads the members of an object of type
        /// <paramref name="type"/>: the engine's types (mapping sets, rows,
        /// sources, activators, menus, pad settings, slot settings), the
        /// macro types, and the saved forms of the profile shortcuts and the
        /// profiles with what a profile holds (its assignments, macros and
        /// slot settings).</summary>
        internal static bool Walks(Type type)
        {
            if (type == null || type.IsPrimitive || type.IsEnum || typeof(Delegate).IsAssignableFrom(type)) return false;
            string ns = type.Namespace ?? string.Empty;
            if (ns == "PadForge.Engine" || ns.StartsWith("PadForge.Engine.", StringComparison.Ordinal)) return true;
            return s_saved.Contains(type) || IsMacroViewModel(type);
        }

        // The saved forms the walk reads.
        private static readonly HashSet<Type> s_saved = new()
        {
            typeof(PadForge.Services.GlobalMacroData), typeof(PadForge.Services.TriggerButtonEntry),
            typeof(PadForge.Services.ProfileData), typeof(PadForge.Services.ProfileEntry),
            typeof(PadForge.Services.MacroData), typeof(PadForge.Services.ActionData),
            typeof(PadForge.ViewModels.DeviceSlotConfigData),
        };

        /// <summary>The members the walk reads on <paramref name="type"/>:
        /// public instance fields, and public instance properties with a
        /// public getter, no index, and either a public setter or a value of
        /// their own (an auto-property such as a macro's Actions list). A
        /// property computed from other state is left out: the editor's
        /// option lists are built from every device and name none.</summary>
        internal static IEnumerable<MemberInfo> Members(Type type)
        {
            foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                yield return f;
            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (p.GetIndexParameters().Length != 0 || p.GetGetMethod() == null) continue;
                if (p.GetSetMethod() != null || HasBackingField(p)) yield return p;
            }
        }

        /// <summary>The members <see cref="Collect"/> reads on
        /// <paramref name="type"/>: <see cref="Members"/>, except on a macro
        /// view model, which is read by every instance field of it and of
        /// each macro type it derives from, public or not, but an event's.
        /// That is what the macro holds, read with no getter run: the walk
        /// runs off the window's thread, and a macro's getters build state on
        /// first read (its trigger inputs migrate the legacy trigger fields
        /// into a list), which the window's thread does too.</summary>
        internal static IEnumerable<MemberInfo> CollectedMembers(Type type)
        {
            if (!IsMacroViewModel(type)) return Members(type);
            var fields = new List<MemberInfo>();
            for (var t = type; t != null && IsMacroViewModel(t); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    if (!typeof(Delegate).IsAssignableFrom(f.FieldType)) fields.Add(f);
            return fields;
        }

        /// <summary>A macro view model: a type of the view models whose name,
        /// or whose declaring type's, starts with Macro.</summary>
        private static bool IsMacroViewModel(Type type)
        {
            if (type == null || type.Namespace != "PadForge.ViewModels") return false;
            for (var t = type; t != null; t = t.DeclaringType)
                if (t.Name.StartsWith("Macro", StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool HasBackingField(PropertyInfo p)
        {
            for (var t = p.DeclaringType; t != null; t = t.BaseType)
                if (t.GetField("<" + p.Name + ">k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance) != null)
                    return true;
            return false;
        }

        private static void Walk(object value, Action<string> read, HashSet<Guid> into, HashSet<object> seen)
        {
            switch (value)
            {
                case null:
                    return;
                case string text:
                    read(text);
                    return;
                case Guid guid:
                    if (guid != Guid.Empty) into?.Add(guid);
                    return;
            }
            var type = value.GetType();
            if (type.IsPrimitive || type.IsEnum || value is decimal || value is DateTime || value is TimeSpan) return;
            if (!type.IsValueType && !seen.Add(value)) return;
            if (value is IDictionary map)
            {
                foreach (DictionaryEntry entry in map)
                {
                    Walk(entry.Key, read, into, seen);
                    Walk(entry.Value, read, into, seen);
                }
                return;
            }
            if (value is IEnumerable items)
            {
                foreach (var item in items) Walk(item, read, into, seen);
                return;
            }
            if (!Walks(type)) return;
            foreach (var get in s_getters.GetOrAdd(type, Build))
                Walk(get(value), read, into, seen);
        }

        private static void Scan(string text, HashSet<Guid> into)
        {
            if (text.Length < 32) return;
            for (var m = s_guid.Match(text); m.Success; m = m.NextMatch())
                if (Guid.TryParse(m.Value, out var guid) && guid != Guid.Empty) into.Add(guid);
        }

        private static Func<object, object>[] Build(Type type)
        {
            var list = new List<Func<object, object>>();
            foreach (var member in CollectedMembers(type))
            {
                var o = Expression.Parameter(typeof(object), "o");
                var typed = Expression.Convert(o, type);
                Expression read = member is FieldInfo f ? Expression.Field(typed, f) : Expression.Property(typed, (PropertyInfo)member);
                list.Add(Expression.Lambda<Func<object, object>>(Expression.Convert(read, typeof(object)), o).Compile());
            }
            return list.ToArray();
        }
    }
}
