using System;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        // ─────────────────────────────────────────────
        //  Open Menu (#630)
        //
        //  A menu cell, a cell's tile on a phone or a macro step opens a menu
        //  of its slot in place of the one that is open. A menu that its Opens
        //  With, its Show or Hide or its layer opens takes the place of the
        //  open ones whose cells lead to it or to which its own lead. One that
        //  a push on its own Steer With opens stays beside them. All of it runs
        //  on the poll thread, inside the frame's menu publication: a cell and
        //  a tile in Step 2, a macro step in Step 4b.
        // ─────────────────────────────────────────────

        /// <summary>A test's answer in place of <see cref="MenuLinks.InUse"/>,
        /// which the whole process shares.</summary>
        internal bool? OpenMenuInUseForTest { get; set; }

        /// <summary>Whether anything can open a menu at all: the one check a poll
        /// makes for Open Menu where nobody uses it.</summary>
        private bool OpenMenuInUse => OpenMenuInUseForTest ?? MenuLinks.InUse;

        /// <summary>Opens a menu as a press of its own Opens With would, and
        /// closes whatever else is open on the slot: one menu at a time, with
        /// no stack and no way back. The menu then closes by its own rules. A
        /// menu that is open already stays as it is. Returns false, with
        /// nothing changed, for a menu that is gone, off, outside its layer,
        /// or the one that asks, and for one no controller on the slot can
        /// steer. <paramref name="device"/> is the controller in use, or empty
        /// when a macro or a phone asks. <paramref name="holder"/> and
        /// <paramref name="cell"/> are the menu and the cell that ask.</summary>
        private bool OpenMenu(int slot, MappingSet set, int menuId, Guid device, long nowMs,
            MenuTickContext holder = null, int cell = -1)
        {
            var target = FindMenu(set, menuId);
            if (target?.Enabled != true || ReferenceEquals(target, holder?.Definition)
                || !IsMenuLayerOpen(slot, set, target)) return false;

            // The controller that shows it, of those that can steer it: the
            // one in use, else one it is open on, else the first. A keyboard
            // needs none, but a slot a restricted Remote Link peer feeds
            // cannot open one.
            bool keyboard = target.Kind == MenuKind.Keyboard, open = false;
            Guid on = Guid.Empty;
            var contexts = MenuContextsSnapshot();
            foreach (var kv in contexts)
            {
                if (kv.Key.Slot != slot || kv.Key.MenuId != menuId
                    || nowMs - kv.Value.LastTickMs > MenuContextStaleMs) continue;
                bool inUse = kv.Key.Device == device;
                if (!inUse && on != Guid.Empty && (open || !kv.Value.Open)) continue;
                if (!CanSteer(kv.Value, kv.Key.Device)) continue;
                on = kv.Key.Device;
                open = kv.Value.Open;
                if (inUse) break;
            }
            if (keyboard ? IsSlotRestricted(slot) : on == Guid.Empty) return false;

            // A menu that its layer holds counts as open before its first poll
            // in that layer, where a macro's Switch Layer step came just before.
            foreach (var kv in contexts)
                if (kv.Key.Slot == slot && kv.Key.MenuId != menuId
                    && (kv.Value.Open || (MenuEvaluator.LayerHolds(kv.Value.Definition)
                                          && IsMenuLayerOpen(slot, set, kv.Value.Definition))))
                    CloseMenu(slot, kv.Value, ReferenceEquals(kv.Value, holder) ? cell : -1, nowMs);

            if (keyboard) RequestKeyboardOpen(slot, menuId);
            else
            {
                RequestKeyboardClose(slot);
                if (!open) HoldOpen(slot, target, contexts, on, on == device);
            }

            // The overlay goes over at once, so it never blanks between two
            // menus. Another slot's menu keeps it while that one is open.
            var shown = _activeMenuOverlay;
            if (shown != null && shown.Slot != slot && nowMs - shown.StampMs <= MenuContextStaleMs) return true;
            if (keyboard) _activeMenuOverlay = null;
            else if (!open || shown?.Slot != slot || !ReferenceEquals(shown.Menu, target))
                ShowOpened(slot, on, target, nowMs);
            return true;
        }

        /// <summary>Puts a menu that opens now on screen with nothing picked,
        /// and lets this controller drive it.</summary>
        private void ShowOpened(int slot, Guid device, MenuDefinitionEntry def, long nowMs)
        {
            _menuDrivers[(slot, def.MenuId)] = new MenuDriverRecord { Device = device, StampMs = nowMs };
            ShowMenu(slot, device, def, -1, nowMs);
        }

        /// <summary>Holds a ring, a grid or a hotbar open on the slot's
        /// controllers, by what holds that menu: its layer, Opens With, a
        /// hotbar's shown bar, or, with none of them, the Open Menu itself. A
        /// hotbar is one bar per controller, so it shows on the one in use, or
        /// on each until one is used. A controller that has the menu open
        /// already goes on with it.</summary>
        private void HoldOpen(int slot, MenuDefinitionEntry target,
            KeyValuePair<(int Slot, Guid Device, int MenuId), MenuTickContext>[] contexts, Guid on, bool inUse)
        {
            bool byLayer = MenuEvaluator.LayerHolds(target);
            foreach (var kv in contexts)
            {
                var ctx = kv.Value;
                if (kv.Key.Slot != slot || kv.Key.MenuId != target.MenuId || ctx.Open) continue;
                if (target.Kind == MenuKind.Hotbar)
                {
                    if (inUse ? kv.Key.Device != on : !CanSteer(ctx, kv.Key.Device)) continue;
                    ctx.State.HotbarShown = true;
                    ctx.BarShared = !inUse;
                }
                else if (byLayer) ctx.LayerClosed = false;
                else if (ctx.OpenA == null) ctx.Opened = true;
                // Open as of now, so another Open Menu of the same poll finds
                // it and closes it.
                ctx.Open = ctx.CellWaits = true;
                BringPush(contexts, slot, kv.Key.Device, ctx);
                WaitForRelease(ctx);
            }
            if (!byLayer && target.Kind != MenuKind.Hotbar
                && _menuOpeners.TryGetValue((slot, target.MenuId), out var opener)) opener.Opener.Set(true);
        }

        /// <summary>A push that steers another menu with the same Steer With
        /// comes along into a menu that opens, so it is let go here by the
        /// lower of the two deadzones and steers nothing, however far it goes
        /// on. <paramref name="from"/> says which menus it may come from, every
        /// one without it. Returns whether one came.</summary>
        private static bool BringPush(KeyValuePair<(int Slot, Guid Device, int MenuId), MenuTickContext>[] contexts,
            int slot, Guid device, MenuTickContext ctx, Func<MenuDefinitionEntry, bool> from = null)
        {
            foreach (var kv in contexts)
            {
                var other = kv.Value;
                if (kv.Key.Slot != slot || kv.Key.Device != device || !other.Push.Taken
                    || !MenuLinks.SteerAlike(other.Definition, ctx.Definition)
                    || (from != null && !from(other.Definition))) continue;
                ctx.Push = other.Push;
                ctx.Push.Taken = false;
                return true;
            }
            return false;
        }

        /// <summary>Whether a ring or a grid opens now that its layer or its
        /// Opens With opens it. It stays closed when that belongs to a menu
        /// connected with it (<see cref="ActIsAnothers"/>), else it takes the
        /// place of those that are open. It opens once for the slot, so the
        /// other controllers that run it follow the first.</summary>
        private bool OpensByItsAct(int slot, MappingSet set, MenuTickContext ctx, Guid device, bool byLayer, long nowMs)
        {
            foreach (var kv in MenuContextsSnapshot())
                if (kv.Key.Slot == slot && kv.Value.Open && ReferenceEquals(kv.Value.Definition, ctx.Definition)
                    && nowMs - kv.Value.LastTickMs <= MenuContextStaleMs) return true;
            MenuOpenerShared opener = null;
            if (!byLayer) _menuOpeners.TryGetValue((slot, ctx.Definition.MenuId), out opener);
            if (!ActIsAnothers(slot, set, ctx.Definition, opener?.Presser ?? device, byLayer, nowMs))
            {
                TakePlace(slot, set, ctx, device, nowMs);
                return true;
            }
            if (byLayer) ctx.LayerClosed = true;
            else opener?.Opener.Set(false);
            return false;
        }

        /// <summary>Whether what opens a menu now, a press of its Opens With or
        /// its layer, opens another menu too whose cell opens this one
        /// (<see cref="MenuLinks.WaitsFor"/>). That one opens alone, as a push
        /// they share is its push. A press opens the menus that run on the
        /// controller that makes it, <paramref name="device"/>. One that two
        /// controllers make, where that is empty, opens the rings and grids of
        /// any controller, since a hotbar and a menu set to one controller hear
        /// no other. A layer opens those of every controller.</summary>
        private bool ActIsAnothers(int slot, MappingSet set, MenuDefinitionEntry def, Guid device, bool byLayer, long nowMs)
        {
            foreach (var kv in MenuContextsSnapshot())
            {
                var other = kv.Value.Definition;
                if (kv.Key.Slot != slot || ReferenceEquals(other, def) || !other.Enabled
                    || nowMs - kv.Value.LastTickMs > MenuContextStaleMs) continue;
                bool hears = kv.Key.Device == device
                    || (device == Guid.Empty && other.Kind != MenuKind.Hotbar && string.IsNullOrEmpty(other.DeviceGuid));
                bool same = byLayer
                    ? MenuEvaluator.LayerHolds(other) && string.Equals(other.LayerMask, def.LayerMask, StringComparison.Ordinal)
                    : hears && !MenuEvaluator.LayerHolds(other) && MenuLinks.OpenAlike(def, other)
                      && IsMenuLayerOpen(slot, set, other);
                if (same && MenuLinks.WaitsFor(set.Menus, def, other, between => IsMenuLayerOpen(slot, set, between)))
                    return true;
            }
            return false;
        }

        /// <summary>Closes the open menus that Open Menu cells connect with one
        /// that its Opens With, its Show or Hide or its layer opens. The push
        /// that steered them and the click held now count in it once they are
        /// let go. A menu whose layer has ended closes by itself and still
        /// fires its cell, and a bar another controller showed for itself
        /// stays, one bar for each controller. Returns whether it came in the
        /// place of another.</summary>
        private bool TakePlace(int slot, MappingSet set, MenuTickContext ctx, Guid device, long nowMs)
        {
            var def = ctx.Definition;
            bool Linked(MenuDefinitionEntry other) => !ReferenceEquals(other, def)
                && (MenuLinks.Leads(set.Menus, other, def) || MenuLinks.Leads(set.Menus, def, other));
            var contexts = MenuContextsSnapshot();
            var shown = _activeMenuOverlay;
            bool closed = false, came = false, showed = false;
            foreach (var kv in contexts)
            {
                var other = kv.Value;
                if (kv.Key.Slot != slot || !other.Open || !Linked(other.Definition)
                    || !IsMenuLayerOpen(slot, set, other.Definition)
                    || (ctx.IsHotbar && other.IsHotbar && !other.BarShared && kv.Key.Device != device)) continue;
                CloseMenu(slot, other, -1, nowMs);
                closed = true;
                showed |= shown?.Slot == slot && shown.Device == kv.Key.Device && ReferenceEquals(shown.Menu, other.Definition);
            }
            foreach (var kv in contexts)
            {
                var mine = kv.Value;
                if (kv.Key.Slot != slot || !ReferenceEquals(mine.Definition, def)
                    || (ctx.IsHotbar && !ReferenceEquals(mine, ctx))) continue;
                bool push = BringPush(contexts, slot, kv.Key.Device, mine, Linked);
                if (push) mine.PushWaits = came = true;
                if (push || closed) mine.ClickWaits = true;
            }
            // On screen at once, as in OpenMenu.
            if (showed) ShowOpened(slot, device, def, nowMs);
            return closed || came;
        }

        /// <summary>Whether a controller has what the menu is steered with: a
        /// stick or an axis, a touchpad, the D-pad or the face buttons, and
        /// for a hotbar any one of its controls. Without it nobody could pick
        /// a cell there, or close a menu that only an Open Menu holds
        /// open.</summary>
        private static bool CanSteer(MenuTickContext ctx, Guid device)
        {
            var ud = FindUserDevice(device);
            return CanSteer(ctx, ud, ud?.InputState);
        }

        private static bool CanSteer(MenuTickContext ctx, UserDevice ud, CustomInputState state)
        {
            if (ud == null) return true;
            bool deviceFree = string.IsNullOrEmpty(ctx.Definition.DeviceGuid);
            if (ctx.IsButtonPair && !ctx.IsHotbar)
                return !deviceFree || (ctx.SrcUp.Descriptor == "Gamepad DPadUp" ? ud.CapPovCount > 0 : HasFaceButtons(ud));
            int pads = ud.HasTouchpad ? Math.Max(1, ud.CapTouchpadCount) : 0;
            bool Has(MappingSource src, bool stick)
                => src != null && TouchpadOf(src.Descriptor) < pads
                   && (!deviceFree || HasAxesFor(ud, src, state, stick));
            return ctx.IsHotbar
                ? Has(ctx.SrcDown, false) || Has(ctx.SrcUp, false) || Has(ctx.SrcLeft, false) || Has(ctx.SrcRight, false)
                : Has(ctx.SrcX, true) || Has(ctx.SrcY, true);
        }

        /// <summary>Whether a device has face buttons. A keyboard and a mouse
        /// have buttons of these numbers too, which are none.</summary>
        private static bool HasFaceButtons(UserDevice ud)
            => ud.CapType is InputDeviceType.Joystick or InputDeviceType.Gamepad or InputDeviceType.Driving
                or InputDeviceType.Flight or InputDeviceType.FirstPerson or InputDeviceType.Supplemental;

        /// <summary>Closes a menu on one controller, from outside its own
        /// input. Nothing commits. A menu its layer holds stays closed until
        /// the layer ends, one its host opens until the push ends, and one
        /// Opens With opens until the next press of it.</summary>
        private void CloseMenu(int slot, MenuTickContext ctx, int fired, long nowMs)
        {
            MenuEvaluator.Close(ctx.State, fired, nowMs);
            ctx.Open = ctx.Opened = ctx.BarShared = false;
            ctx.LayerClosed = MenuEvaluator.LayerHolds(ctx.Definition);
            if (_menuOpeners.TryGetValue((slot, ctx.Definition.MenuId), out var opener)) opener.Opener.Set(false);
            WaitForRelease(ctx);
        }

        /// <summary>What the controller holds now reads as let go in this menu
        /// until it is. The menu's next tick settles which clicks and hotbar
        /// controls are held.</summary>
        private static void WaitForRelease(MenuTickContext ctx)
        {
            ctx.PushWaits = ctx.Push.On;
            ctx.ClickWaits = true;
            ctx.BarWaits = MenuHotbar.FireBit | MenuHotbar.ShowBit | MenuHotbar.NextBit | MenuHotbar.PreviousBit;
        }

        /// <summary>Closes a menu on the slot's other controllers that an Open
        /// Menu opened it on. One that opened it by a push or a press of its
        /// own goes on with it.</summary>
        private void CloseOnOthers(int slot, MenuTickContext ctx, long nowMs)
        {
            foreach (var kv in MenuContextsSnapshot())
                if (kv.Key.Slot == slot && ReferenceEquals(kv.Value.Definition, ctx.Definition)
                    && !ReferenceEquals(kv.Value, ctx) && (kv.Value.Opened || kv.Value.BarShared))
                    CloseMenu(slot, kv.Value, -1, nowMs);
        }

        /// <summary>A controller that joins a menu finds it as the slot's other
        /// controllers have it: held open by an Open Menu, or closed on its
        /// layer for another menu.</summary>
        private void JoinOpenMenu(int slot, MenuTickContext ctx, long nowMs)
        {
            foreach (var kv in MenuContextsSnapshot())
            {
                if (kv.Key.Slot != slot || !ReferenceEquals(kv.Value.Definition, ctx.Definition)
                    || nowMs - kv.Value.LastTickMs > MenuContextStaleMs) continue;
                ctx.Opened |= kv.Value.Opened;
                ctx.LayerClosed |= kv.Value.LayerClosed;
                ctx.CellWaits |= kv.Value.CellWaits;
            }
        }

        /// <summary>Ends a menu's tick: notes whether it is open, whether the
        /// push steers it and whether an input came, and lets the cell that
        /// fired on this tick, pressed anew or committed, open the menu it
        /// names. Returns whether one opened. This menu is then closed, and
        /// the overlay is the other one's.</summary>
        private bool OpensAnotherMenu(MenuTickContext ctx, int slot, MappingSet set, Guid device, bool open, bool steers,
            bool input, int pulseSeqBefore, int assertedBefore, long nowMs)
        {
            // A menu that closes on the push it takes keeps it: a menu later
            // in the list finds it closed in this very poll.
            if (steers && (open || ctx.Open)) ctx.Push.Taken = ctx.Push.On;
            ctx.Open = open;
            if (!open) ctx.Opened = ctx.BarShared = false;
            if (input || !open) ctx.CellWaits = false;
            var st = ctx.State;
            int cell = st.PulseSeq != pulseSeqBefore ? st.PulsedIndex
                : st.AssertedIndex != assertedBefore ? st.AssertedIndex : -1;
            if (cell < 0 || ctx.CellWaits) return false;
            int target = MenuLinks.TargetOf(ctx.Definition, cell);
            return target > 0 && OpenMenu(slot, set, target, device, nowMs, ctx, cell);
        }

        /// <summary>Whether the first push since an Open Menu opened a menu
        /// that otherwise only its host opens has ended. The menu closes with
        /// it, by its own fire mode, and on every controller of the
        /// slot.</summary>
        private bool PushEnds(MenuTickContext ctx, int slot, bool wasPushed, bool pushed, long nowMs)
        {
            if (!ctx.Opened || !wasPushed || pushed) return false;
            CloseOnOthers(slot, ctx, nowMs);
            return true;
        }

        /// <summary>Follows the push on the menu's Steer With for one poll
        /// (<see cref="MenuPush.Step"/>) and returns whether it is not this
        /// menu's and reads as let go. <paramref name="opens"/> says a push
        /// opens the menu here and now, so it asks whose push it is.</summary>
        private bool PushWaits(MenuTickContext ctx, int slot, MappingSet set, Guid device, bool past, double travel,
            double deadzone, bool opens, long nowMs)
        {
            if (ctx.Push.Step(past, travel, deadzone, nowMs) || !ctx.Push.On) ctx.PushWaits = false;
            if (past && opens && !ctx.Open && !ctx.PushWaits)
                ctx.PushWaits = PushIsAnothers(slot, set, ctx.Definition, device, nowMs);
            return ctx.PushWaits;
        }

        /// <summary>Whether the push that would open a menu now belongs to
        /// another menu with the same Steer With that the controller runs too:
        /// one whose cell opens this menu, straight or through menus that are
        /// in their layer (<see cref="MenuLinks.WaitsFor"/>), or one that this
        /// menu's own cells lead to and that is open, or was when it took the
        /// push.</summary>
        private bool PushIsAnothers(int slot, MappingSet set, MenuDefinitionEntry def, Guid device, long nowMs)
        {
            var menus = set.Menus;
            for (int i = 0; i < menus.Count; i++)
            {
                MenuDefinitionEntry other;
                try { other = menus[i]; } catch { break; }
                if (other?.Enabled != true || ReferenceEquals(other, def) || !MenuLinks.SteerAlike(other, def)
                    || !MenuContexts.TryGetValue((slot, device, other.MenuId), out var ctx)
                    || nowMs - ctx.LastTickMs > MenuContextStaleMs
                    || (!ctx.Push.Taken && !IsMenuLayerOpen(slot, set, other))) continue;
                if (MenuLinks.WaitsFor(menus, def, other, between => IsMenuLayerOpen(slot, set, between))
                    || ((ctx.Open || ctx.Push.Taken) && MenuLinks.Leads(menus, def, other)))
                    return true;
            }
            return false;
        }

        /// <summary>The held controls of a hotbar that count this tick, without
        /// those that wait for their release. A push of a stick or a click of
        /// a touchpad waits as a whole, wherever it goes on to, and a button
        /// by itself, so the next one counts while it is still down. A press of
        /// Show or Hide that opens the bar first asks whose it is, as a push
        /// when it is the host's own direction and as a press otherwise. The
        /// bar then takes the place of the menus connected with it, and what is
        /// held beside Show or Hide waits. <paramref name="host"/> holds the
        /// controls that read the host.</summary>
        private int HotbarInputs(MenuTickContext ctx, int slot, MappingSet set, Guid device, bool layerOk, int held,
            int host, long nowMs)
        {
            ctx.BarWaits &= held;
            if (ctx.PushWaits && !ctx.IsButtonPair) held &= ~host;
            int show = held & ~ctx.BarWaits & ~ctx.State.PrevStepMask & MenuHotbar.ShowBit;
            bool opens = show != 0 && layerOk && !ctx.Open && OpenMenuInUse;
            if (opens && ((show & host) != 0
                    ? PushIsAnothers(slot, set, ctx.Definition, device, nowMs)
                    : ActIsAnothers(slot, set, ctx.Definition, device, false, nowMs)))
            {
                ctx.BarWaits |= show;
                opens = false;
            }
            if (opens && TakePlace(slot, set, ctx, device, nowMs)) ctx.BarWaits |= held & ~show;
            held &= ~ctx.BarWaits;
            if (held != 0 && ctx.BarShared)
            {
                ctx.BarShared = false;
                CloseOnOthers(slot, ctx, nowMs);
            }
            return held;
        }

        /// <summary>Open Menu on a phone's tiles (#471), as they are pressed.
        /// The page itself turns to a menu the phone shows, and the PC changes
        /// nothing. Any other menu opens on the PC, for the slot's
        /// controllers.</summary>
        private void OpenMenusFromPhone(int slot, MappingSet set, int menuId, ulong pressed, string deviceGuid, long nowMs)
        {
            var def = FindMenu(set, menuId);
            for (int cell = 0; pressed != 0; cell++, pressed >>= 1)
            {
                int target = (pressed & 1) != 0 ? MenuLinks.TargetOf(def, cell) : 0;
                if (target > 0 && target != menuId && !IsWebMenuShown(slot, set, FindMenu(set, target), deviceGuid))
                    OpenMenu(slot, set, target, Guid.Empty, nowMs);
            }
        }

        /// <summary>Whether a phone shows this menu as a page now (#471).</summary>
        internal static bool IsWebMenuShown(int slot, MappingSet set, MenuDefinitionEntry def, string deviceGuid)
            => IsWebMenuFireable(def, deviceGuid) && IsMenuLayerOpen(slot, set, def);

        /// <summary>The Open Menu macro step, on the macro's own slot.</summary>
        private void OpenMenuFromMacro(int slot, int menuId)
        {
            var sets = SettingsManager.SlotMappingSets;
            if (menuId > 0 && slot >= 0 && slot < MaxPads && sets != null && slot < sets.Length)
                OpenMenu(slot, sets[slot], menuId, Guid.Empty, MenuClock.NowMs);
        }
    }
}
