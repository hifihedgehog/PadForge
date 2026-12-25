using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The walk that finds every device the configuration names, which
    /// decides whose reads may pause and which rows of the device list may
    /// go. Every member of the configuration's types whose name speaks of a
    /// device or a guid is either read by the walk or listed here with the
    /// reason it names no device. A member added to any of the types fails
    /// <see cref="EveryDeviceMemberIsReadOrExplained"/> until it is one or the
    /// other.
    /// </summary>
    public class ConfigDeviceReferencesTests
    {
        private static readonly Type[] s_roots =
        {
            typeof(MappingSet), typeof(PadSetting), typeof(MacroItem), typeof(GlobalMacroData), typeof(ProfileData),
        };

        // Members the walk does not read, and why none of them names a device
        // the walk would otherwise miss.
        private static readonly Dictionary<string, string> s_explained = new()
        {
            ["MacroAction.DisconnectDeviceOptions"] = "the editor's choices, built from every device on the PC. The chosen one is DisconnectDeviceGuid",
            ["MacroExpressionVariable.ConnectionDeviceOptions"] = "the editor's choices, built from every device on the PC. The chosen one is DeviceGuid",
            ["MacroAction.IsDeviceAxisSource"] = "a flag computed from the axis source, no device",
            ["MacroAction.IsDisconnectSpecificDevice"] = "a flag computed from the disconnect target, no device",
            ["MacroAction.IsGuideLedBrightnessType"] = "the Guide button LED action, no device",
        };

        private static bool SpeaksOfADevice(MemberInfo m)
            => m.Name.Contains("Guid", StringComparison.OrdinalIgnoreCase)
               || m.Name.Contains("Device", StringComparison.OrdinalIgnoreCase);

        private static Type ValueType(MemberInfo m) => m is FieldInfo f ? f.FieldType : ((PropertyInfo)m).PropertyType;

        /// <summary>The types a walk from the roots can reach: the walked
        /// types among the members' types, their elements and arguments.</summary>
        private static HashSet<Type> Reachable()
        {
            var found = new HashSet<Type>();
            var queue = new Queue<Type>(s_roots);
            while (queue.Count > 0)
            {
                var t = queue.Dequeue();
                if (!ConfigDeviceReferences.Walks(t) || !found.Add(t)) continue;
                foreach (var m in ConfigDeviceReferences.Members(t))
                    foreach (var inner in Inside(ValueType(m))) queue.Enqueue(inner);
            }
            return found;
        }

        private static IEnumerable<Type> Inside(Type t)
        {
            yield return t;
            if (t.IsArray) foreach (var e in Inside(t.GetElementType())) yield return e;
            if (t.IsGenericType) foreach (var a in t.GetGenericArguments()) foreach (var e in Inside(a)) yield return e;
        }

        [Fact]
        public void EveryDeviceMemberIsReadOrExplained()
        {
            var unexplained = new List<string>();
            var seen = new HashSet<string>();
            foreach (var t in Reachable())
            {
                var read = new HashSet<MemberInfo>(ConfigDeviceReferences.Members(t));
                var all = t.GetFields(BindingFlags.Public | BindingFlags.Instance).Cast<MemberInfo>()
                    .Concat(t.GetProperties(BindingFlags.Public | BindingFlags.Instance));
                foreach (var m in all)
                {
                    if (!SpeaksOfADevice(m)) continue;
                    string key = t.Name + "." + m.Name;
                    seen.Add(key);
                    if (read.Contains(m) || s_explained.ContainsKey(key)) continue;
                    unexplained.Add(key);
                }
            }
            Assert.True(unexplained.Count == 0, "not read by the walk and not explained: " + string.Join(", ", unexplained.OrderBy(k => k)));
            foreach (var key in s_explained.Keys)
                Assert.True(seen.Contains(key), key + " is explained here but no longer exists.");
        }

        public static IEnumerable<object[]> ReadDeviceMembers()
        {
            foreach (var t in Reachable().OrderBy(t => t.FullName))
            {
                if (t.IsAbstract || t.GetConstructor(Type.EmptyTypes) == null) continue;
                foreach (var m in ConfigDeviceReferences.Members(t))
                {
                    if (!SpeaksOfADevice(m)) continue;
                    var vt = ValueType(m);
                    if (vt != typeof(string) && vt != typeof(Guid) && vt != typeof(Guid?)) continue;
                    if (m is PropertyInfo p && p.GetSetMethod() == null) continue;
                    if (m is FieldInfo f && f.IsInitOnly) continue;
                    yield return new object[] { t.AssemblyQualifiedName, m.Name };
                }
            }
        }

        /// <summary>A guid set in any device member alone, on a fresh object of
        /// its type, is found.</summary>
        [Theory]
        [MemberData(nameof(ReadDeviceMembers))]
        public void ADeviceInAnyReadMemberIsFound(string typeName, string member)
        {
            var t = Type.GetType(typeName, throwOnError: true);
            var o = Activator.CreateInstance(t);
            var guid = Guid.NewGuid();
            var m = (MemberInfo)t.GetProperty(member) ?? t.GetField(member);
            var vt = ValueType(m);
            object value = vt == typeof(string) ? guid.ToString() : guid;
            if (m is PropertyInfo p) p.SetValue(o, value);
            else ((FieldInfo)m).SetValue(o, value);
            var found = new HashSet<Guid>();
            ConfigDeviceReferences.Collect(o, found);
            Assert.Contains(guid, found);
        }

        [Fact]
        public void DevicesNestedInAMappingSetAreFound()
        {
            Guid source = Guid.NewGuid(), activator = Guid.NewGuid(), menu = Guid.NewGuid();
            var set = new MappingSet();
            set.Rows.Add(new MappingRow { Target = "ButtonA", Sources = { new MappingSource { DeviceGuid = source.ToString() } } });
            set.ShiftActivators.Add(new ShiftActivator { DeviceGuid = activator.ToString() });
            set.Menus.Add(new MenuDefinitionEntry { DeviceGuid = menu.ToString() });
            var found = new HashSet<Guid>();
            ConfigDeviceReferences.Collect(set, found);
            Assert.Contains(source, found);
            Assert.Contains(activator, found);
            Assert.Contains(menu, found);
        }

        [Fact]
        public void DevicesInAMacrosActionsAndTriggerInputsAreFound()
        {
            Guid action = Guid.NewGuid(), trigger = Guid.NewGuid();
            var macro = new MacroItem();
            macro.Actions.Add(new MacroAction { SourceDeviceGuid = action });
            macro.TriggerDeviceGuid = trigger;
            var entry = Guid.NewGuid();
            var combo = new MacroItem { TriggerInputs = "in:" + entry + ":btn:3" };
            var found = new HashSet<Guid>();
            ConfigDeviceReferences.Collect(new[] { new[] { macro, combo } }, found);
            Assert.Contains(action, found);
            Assert.Contains(trigger, found);
            Assert.Contains(entry, found);
        }

        /// <summary>A macro in the legacy form, its trigger in the single
        /// device fields, is walked with no getter run: its trigger device
        /// is found, and the list its trigger inputs build on first read is
        /// still unbuilt after the walk, for the window's thread to build.</summary>
        [Fact]
        public void ALegacyMacrosTriggerIsFound_AndItsTriggerInputsAreLeftUnbuilt()
        {
            Guid trigger = Guid.NewGuid(), pov = Guid.NewGuid(), action = Guid.NewGuid(), variable = Guid.NewGuid();
            var legacy = new MacroItem { TriggerDeviceGuid = trigger, TriggerRawButtons = new[] { 3, 4 } };
            var hat = new MacroItem { TriggerDeviceGuid = pov, TriggerPovs = new[] { "0:9000" } };
            legacy.Actions.Add(new MacroAction { SourceDeviceGuid = action });
            legacy.TriggerExpressionVariables.Add(new MacroExpressionVariable { DeviceGuid = variable });
            // A compiled trigger expression is held in a field of an engine
            // type, which the walk enters.
            legacy.TriggerExpression = "a + b";
            Assert.True(legacy.TriggerExpressionCompiled.IsValid);
            // The editor's option lists, read as the window does, leave
            // nothing behind for the walk.
            _ = legacy.Actions[0].DisconnectDeviceOptions;
            _ = legacy.TriggerExpressionVariables[0].ConnectionDeviceOptions;
            var lazy = typeof(MacroItem).GetField("_triggerInputEntries", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.Null(lazy.GetValue(legacy));
            var found = new HashSet<Guid>();
            ConfigDeviceReferences.Collect(new[] { new[] { legacy, hat } }, found);
            // Exactly what the macros name: a field the walk reads that held
            // more (a cache of every device) would keep every read alive.
            Assert.Equal(new HashSet<Guid> { trigger, pov, action, variable }, found);
            Assert.Null(lazy.GetValue(legacy));
            Assert.Null(lazy.GetValue(hat));
            // The window's thread builds it as before, with both entries.
            Assert.Equal(2, legacy.GetTriggerInputEntries().Count);
        }

        [Fact]
        public void AGuidWrittenInAStringIsFound_InEitherForm()
        {
            Guid dashed = Guid.NewGuid(), bare = Guid.NewGuid();
            var ps = new PadSetting
            {
                SlotPerDeviceSettingsJson = "[{\"DeviceGuid\":\"" + dashed + "\"}]",
                SlotDeviceConfigsJson = "{\"" + bare.ToString("N") + "\":1}",
            };
            var found = new HashSet<Guid>();
            ConfigDeviceReferences.Collect(ps, found);
            Assert.Contains(dashed, found);
            Assert.Contains(bare, found);
        }

        [Fact]
        public void TheEditorsOptionListsAreNotWalked()
        {
            // Computed from the devices on the PC, they name every device
            // and would keep every read alive.
            var members = ConfigDeviceReferences.Members(typeof(MacroAction)).Select(m => m.Name).ToHashSet();
            Assert.DoesNotContain("DisconnectDeviceOptions", members);
        }
    }
}
