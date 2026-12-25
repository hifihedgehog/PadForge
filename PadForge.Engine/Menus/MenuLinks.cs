using System;
using System.Collections.Generic;

namespace PadForge.Engine.Menus
{
    /// <summary>The links Open Menu cells make between the menus of one slot
    /// (#630). The menu runtime reads them when a cell fires, when a push
    /// starts and when Opens With, Show or Hide or a layer opens a menu, and
    /// the editor reads them for the line under Opens With.</summary>
    public static class MenuLinks
    {
        private static volatile bool s_inUse;

        /// <summary>Whether a cell or a macro step has named a menu to open
        /// since PadForge started. Until one does, no menu can open another,
        /// so the menu runtime follows no push for that.</summary>
        public static bool InUse => s_inUse;

        /// <summary>Notes a menu that a cell or a macro step names. Both call it
        /// before they keep the number, so <see cref="InUse"/> is never
        /// late.</summary>
        public static void Named(int menuId)
        {
            if (menuId > 0) s_inUse = true;
        }

        /// <summary>The menu of this number, or null.</summary>
        public static MenuDefinitionEntry Find(IReadOnlyList<MenuDefinitionEntry> menus, int menuId)
        {
            if (menus == null) return null;
            // Defensive index walk: the UI thread edits this list.
            for (int i = 0; i < menus.Count; i++)
            {
                MenuDefinitionEntry def;
                try { def = menus[i]; } catch { break; }
                if (def != null && def.MenuId == menuId) return def;
            }
            return null;
        }

        /// <summary>The number of the menu a cell opens, or 0.</summary>
        public static int TargetOf(MenuDefinitionEntry def, int index)
        {
            var items = def?.Items;
            if (items == null || index < 0) return 0;
            for (int i = 0; i < items.Count; i++)
            {
                MenuItemDefinition item;
                try { item = items[i]; } catch { break; }
                if (item != null && item.Index == index) return item.OpenMenuId;
            }
            return 0;
        }

        /// <summary>Whether a cell of <paramref name="from"/> opens the menu
        /// of this number. A cell past the menu's shape keeps its data and
        /// opens nothing, since nothing can fire it.</summary>
        public static bool Opens(MenuDefinitionEntry from, int menuId)
        {
            var items = from?.Items;
            if (items == null || menuId <= 0 || from.Kind == MenuKind.Keyboard) return false;
            int first = from.Kind == MenuKind.Radial && !from.HasCenter ? 1 : 0;
            int last = from.Kind == MenuKind.Radial ? from.CellCount : from.CellCount - 1;
            for (int i = 0; i < items.Count; i++)
            {
                MenuItemDefinition item;
                try { item = items[i]; } catch { break; }
                if (item != null && item.OpenMenuId == menuId && item.Index >= first && item.Index <= last)
                    return true;
            }
            return false;
        }

        /// <summary>Whether Open Menu cells lead from one menu to another,
        /// straight or through other enabled menus of the slot. With
        /// <paramref name="runs"/>, a menu in between that it refuses leads
        /// nowhere.</summary>
        public static bool Leads(IReadOnlyList<MenuDefinitionEntry> menus, MenuDefinitionEntry from,
            MenuDefinitionEntry to, Func<MenuDefinitionEntry, bool> runs = null)
        {
            if (menus == null || from == null || to == null) return false;
            var reached = new List<MenuDefinitionEntry> { from };
            for (int r = 0; r < reached.Count; r++)
            {
                if (Opens(reached[r], to.MenuId)) return true;
                for (int i = 0; i < menus.Count; i++)
                {
                    MenuDefinitionEntry next;
                    try { next = menus[i]; } catch { break; }
                    if (next?.Enabled == true && !reached.Contains(next) && Opens(reached[r], next.MenuId)
                        && (runs == null || runs(next)))
                        reached.Add(next);
                }
            }
            return false;
        }

        /// <summary>Whether a push that would open <paramref name="def"/>
        /// belongs to <paramref name="other"/>, an enabled menu with the same
        /// Steer With: a menu that another one leads to by Open Menu cells
        /// waits for its cell. In a circle of menus the one that stands first
        /// in the slot's list keeps its push. <paramref name="runs"/> says
        /// which menus in between are in their layer, since a push would
        /// otherwise wait for a cell that nobody can reach.</summary>
        public static bool WaitsFor(IReadOnlyList<MenuDefinitionEntry> menus, MenuDefinitionEntry def,
            MenuDefinitionEntry other, Func<MenuDefinitionEntry, bool> runs = null)
            => Leads(menus, other, def, runs) && !(StandsBefore(menus, def, other) && Leads(menus, def, other, runs));

        private static bool StandsBefore(IReadOnlyList<MenuDefinitionEntry> menus, MenuDefinitionEntry def,
            MenuDefinitionEntry other)
        {
            for (int i = 0; i < menus.Count; i++)
            {
                MenuDefinitionEntry entry;
                try { entry = menus[i]; } catch { break; }
                if (ReferenceEquals(entry, def)) return true;
                if (ReferenceEquals(entry, other)) return false;
            }
            return false;
        }

        /// <summary>Whether one push steers both menus: the same stick, pad,
        /// buttons or pair of axes. The two halves of a pad are two
        /// surfaces. A keyboard reads its own controls, and a hotbar steers
        /// with its host only while a control of it reads the host.</summary>
        public static bool SteerAlike(MenuDefinitionEntry a, MenuDefinitionEntry b)
        {
            if (!ReadsHost(a) || !ReadsHost(b)) return false;
            string host = (a.HostDescriptor ?? "").Trim();
            if (!string.Equals(host, (b.HostDescriptor ?? "").Trim(), StringComparison.Ordinal)) return false;
            if (host == "Custom")
                return Same(a.CustomXDescriptor, b.CustomXDescriptor) && Same(a.CustomYDescriptor, b.CustomYDescriptor);
            return a.HostHalf == 0 || b.HostHalf == 0 || a.HostHalf == b.HostHalf;
        }

        private static bool Same(string a, string b)
            => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.Ordinal);

        /// <summary>Whether one press of Opens With opens both menus: the same
        /// input, or two held together, at the same moment. While Held opens as
        /// it is pressed, and so does a hotbar, whose Show or Hide knows no
        /// other press. A keyboard opens by its own tick.</summary>
        public static bool OpenAlike(MenuDefinitionEntry a, MenuDefinitionEntry b)
        {
            if (a == null || b == null || a.Kind == MenuKind.Keyboard || b.Kind == MenuKind.Keyboard) return false;
            var input = OpenerOf(a);
            return !input.IsEmpty && input.SameAs(OpenerOf(b)) && MomentOf(a) == MomentOf(b);
        }

        private static KeyboardInput OpenerOf(MenuDefinitionEntry def)
            => def.Kind == MenuKind.Hotbar ? MenuHotbar.ShowInput(def) : KeyboardMenuDefaults.OpenInput(def);

        /// <summary>The press that acts, and its hold time or press window where
        /// it has one.</summary>
        private static (KeyboardOpenPress Press, int Ms) MomentOf(MenuDefinitionEntry def)
            => def.Kind == MenuKind.Hotbar || def.OpenPress == KeyboardOpenPress.WhileHeld
                ? (KeyboardOpenPress.Press, 0) : (def.OpenPress, KeyboardMenuDefaults.OpenPressMs(def));

        private static bool ReadsHost(MenuDefinitionEntry def)
            => def != null && def.Kind != MenuKind.Keyboard
               && (def.Kind != MenuKind.Hotbar || MenuHotbar.HostBits(def) != 0);
    }
}
