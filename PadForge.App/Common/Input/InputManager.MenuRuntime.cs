using System;
using System.Collections.Concurrent;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        // ─────────────────────────────────────────────
        //  Radial / touch menus (#9 B-17)
        //
        //  Per-(slot, device, menu) hover-commit state, ticked from Step 2
        //  beside the gesture contexts. Menu definitions live on the
        //  slot's MappingSet (the same per-slot home ShiftActivators use);
        //  each definition's DeviceGuid filters which assigned devices
        //  drive it ("" = any device on the slot, the Workshop-import
        //  form). Fired items are read through
        //  SourceCoercion.MenuItemFiredProvider by mapping rows, shift
        //  activators, and macro descriptor triggers; items carrying a
        //  DIRECT binding (hand-authored) deliver through
        //  CollectMenuDirectOutputs in the Step 4b pass.
        // ─────────────────────────────────────────────

        /// <summary>Per-(slot, device, menu id) runtime state. Poll thread
        /// writes; the fired provider and the overlay snapshot read.</summary>
        internal readonly ConcurrentDictionary<(int Slot, Guid Device, int MenuId), MenuTickContext>
            MenuContexts = new();

        private readonly object _menuCtxSnapshotLock = new();
        private KeyValuePair<(int Slot, Guid Device, int MenuId), MenuTickContext>[] _menuCtxSnapshotCache;

        /// <summary>Cached array of the live menu contexts, rebuilt only when
        /// the SET of contexts changes.
        ///
        /// <para>The two fired-provider loops used to foreach the
        /// ConcurrentDictionary directly, which allocates a class-based
        /// enumerator on every call, once per direct-bound item per poll
        /// tick. The IsEmpty early-out those loops carried did not save it:
        /// UpdateMenuContexts re-stamps a context for every enabled menu on
        /// every assigned slot on every tick, so a single authored menu keeps
        /// the dictionary permanently non-empty and the guard never fires.</para>
        ///
        /// <para>Same shape as RestrictedSnapshot in Step1: lazily built and
        /// invalidated, both under one lock, so an invalidation cannot be
        /// overwritten by a rebuild that started before it. Entries are the
        /// live MenuTickContext references, so readers still observe per-tick
        /// LastTickMs and State mutation exactly as the direct enumeration
        /// did. Only the membership is snapshotted.</para></summary>
        private KeyValuePair<(int Slot, Guid Device, int MenuId), MenuTickContext>[] MenuContextsSnapshot()
        {
            lock (_menuCtxSnapshotLock)
            {
                var cached = _menuCtxSnapshotCache;
                if (cached != null) return cached;

                var a = new KeyValuePair<(int Slot, Guid Device, int MenuId), MenuTickContext>[MenuContexts.Count];
                int n = 0;
                foreach (var kv in MenuContexts)
                {
                    if (n >= a.Length) break;   // grew during the copy
                    a[n++] = kv;
                }
                if (n != a.Length) Array.Resize(ref a, n);
                _menuCtxSnapshotCache = a;
                return a;
            }
        }

        /// <summary>Drops the cached array. Called from every site that adds
        /// or removes a context. Missing one would strand a menu whose context
        /// exists but is invisible to the fired provider.</summary>
        private void InvalidateMenuContextsSnapshot()
        {
            lock (_menuCtxSnapshotLock) _menuCtxSnapshotCache = null;
        }

        /// <summary>A menu's tick state plus its cached host reads. The
        /// MappingSource wrappers are rebuilt only when the definition's
        /// host changes, so the poll tick never allocates.</summary>
        internal sealed class MenuTickContext
        {
            public readonly MenuRuntimeState State = new();
            public MenuDefinitionEntry Definition;
            // Last host signature the wrappers were built for. The four
            // descriptor fields are stored raw and compared individually
            // so the per-tick rebuild check allocates nothing on the
            // poll path.
            public string HostSigHost;
            public string HostSigCustomX;
            public string HostSigCustomY;
            public string HostSigClick;
            public int HostSigHalf = int.MinValue;
            /// <summary>A hotbar's own four inputs and the deadzone its host's
            /// directions take, stored raw for the same check.</summary>
            public string HostSigShow, HostSigPrevious, HostSigNext, HostSigFire;
            public int HostSigDeadzone;
            /// <summary>Authored layer gate and stay-open flag last seen
            /// (#413). An EDIT to either resets the evaluator state, so a
            /// configuration change is never mistaken for a release edge that
            /// commits an old in-flight interaction. The effective engaged
            /// layer changing is NOT an edit and must still reach the
            /// evaluator as the release it is.</summary>
            public bool LayerSigInitialized;
            public string LayerSigMask;
            public bool LayerSigHoldsOpen;
            public bool IsStick;
            /// <summary>Button-pair host (translator v25): the hover vector
            /// is composed from four direction bools (a physical D-pad or
            /// the face-button diamond) instead of an axis pair. Steam
            /// hosts radial menus on both surfaces; the four/five buttons
            /// ARE the selector (an 8-way direction with diagonals on the
            /// D-pad, 4-way on the diamond).</summary>
            public bool IsButtonPair;
            /// <summary>A hotbar: SrcDown shows or hides the bar, SrcLeft and
            /// SrcRight step it, SrcUp fires (Steam's directions). IsStick and
            /// IsButtonPair name its host as they do a ring's, and SrcX and
            /// SrcY read its stick, or SrcClick its touchpad's click, to follow
            /// the push there (#630).</summary>
            public bool IsHotbar;
            /// <summary>The hotbar's controls that read its host
            /// (<see cref="MenuHotbar.HostBits"/>), worked out when one of its
            /// inputs changes.</summary>
            public int HostBits;
            public MenuKind HostSigKind;
            public MappingSource SrcUp, SrcDown, SrcLeft, SrcRight;
            public MappingSource SrcX, SrcY, SrcEngage, SrcClick;
            /// <summary>Opens With (#603): its one or two inputs as this
            /// device reads them, built from the menu and rebuilt when one of
            /// its fields is replaced. A Radial Ring or a Touch Grid opens by
            /// the slot's press of them (<see cref="MenuOpenerShared"/>), and
            /// a hotbar's Show or Hide reads this device's press.</summary>
            public MenuOpenLeg OpenA, OpenB;
            public bool OpenSigInitialized;
            public string OpenSigDescriptor, OpenSigDevice, OpenSigAnd, OpenSigAndDevice;
            public int OpenSigThreshold;
            public KeyboardOpenPress OpenSigPress;
            /// <summary>Last tick timestamp. The fired provider treats a
            /// context nobody ticks (deleted menu, unmapped device) as
            /// expired so stale asserts can never wedge a row on.</summary>
            public long LastTickMs;

            // ── Open Menu (#630, InputManager.OpenMenu.cs) ──

            /// <summary>The menu was open on this controller at the end of
            /// its last tick, by its host, Opens With, its layer or an Open
            /// Menu.</summary>
            public bool Open;
            /// <summary>An Open Menu holds the menu open: a ring or a grid
            /// that otherwise only its host opens. The next push steers it,
            /// and the end of that push closes it.</summary>
            public bool Opened;
            /// <summary>The menu is closed though its layer holds it open:
            /// another menu opened in its place, or the layer opened one that
            /// Open Menu cells connect with it instead. It stays closed until
            /// the layer ends or an Open Menu names it.</summary>
            public bool LayerClosed;
            /// <summary>The push, touch or direction on the menu's Steer
            /// With, followed until it is let go, open menu or not.</summary>
            public MenuPush Push;
            /// <summary>Where the stick pointed when the push was last past
            /// the deadzone. In a menu an Open Menu holds open it points there
            /// until it is let go.</summary>
            public double PushX, PushY;
            /// <summary>The push that is on, the click held now and the hotbar
            /// controls held now (MenuHotbar's bits) are not this menu's: they
            /// were held when it opened in another menu's place or closed for
            /// one, or they are another menu's. Each reads as let go until it
            /// is.</summary>
            public bool PushWaits, ClickWaits;
            public int BarWaits;
            /// <summary>No input has come since an Open Menu opened this
            /// menu, so a cell that rests pressed, a center under Always,
            /// opens no other menu yet.</summary>
            public bool CellWaits;
            /// <summary>An Open Menu showed this hotbar on every controller
            /// that runs it, not knowing which one is in use. The first one
            /// used keeps it.</summary>
            public bool BarShared;
        }

        /// <summary>One input of Opens With (#603), read as the Keyboard menu
        /// reads its own (OskLeg): its source at the press point, the same
        /// source at the release point for a held press, the device it was
        /// recorded on (empty for an "(Any Device)" input), and its press.</summary>
        internal sealed class MenuOpenLeg
        {
            public MappingSource Src, HeldSrc;
            public Guid Device;
            public string DeviceString;
            public bool Was;
            /// <summary>The controller an input recorded on another controller
            /// of the slot reads, found once and again only while it is
            /// offline, so the poll takes no lock on the device list.</summary>
            public UserDevice Other;
        }

        /// <summary>How long a context stays credible without a tick
        /// (poll hiccups ride through; a deleted menu expires).</summary>
        private const int MenuContextStaleMs = 250;

        /// <summary>Opens With's press state for one Radial Ring or Touch
        /// Grid on one slot (#603), kept as the Keyboard menu keeps its own,
        /// one record per (slot, menu) (OskMenuRecord): the menu opens and
        /// closes once for the slot, whichever of its controllers presses,
        /// and each input counts as held while any controller that runs the
        /// menu holds it (OnScreenKeyboard's LegHeld). The poll thread steps
        /// it, and a device's removal marks that device's read as left. The
        /// settings it was stepped for are kept, so an edit starts the press
        /// over.</summary>
        internal sealed class MenuOpenerShared
        {
            public readonly MenuOpenerState Opener = new();
            public MenuDefinitionEntry Definition;
            public string SigDescriptor, SigDevice, SigAnd, SigAndDevice;
            public int SigThreshold;
            public KeyboardOpenPress SigPress;
            public long StampMs;
            /// <summary>The controller that makes the press by itself, or empty
            /// when two make it: one input each, one press each of a double
            /// one, or a hold that one begins and the other ends. A Hold or a
            /// Single Press acts later, on whichever tick comes first.</summary>
            public Guid Presser;
            /// <summary>Each controller's latest read of the two inputs. An
            /// array the poll thread replaces when it grows, so a device's
            /// removal on another thread reads it safely.</summary>
            public MenuOpenerRead[] Reads = Array.Empty<MenuOpenerRead>();
        }

        /// <summary>One controller's read of Opens With's two inputs. A read
        /// older than <see cref="MenuContextStaleMs"/>, or one whose device
        /// left, counts as let go. An "(Any Device)" input held when the
        /// controller is first read waits for its release, as a menu's first
        /// read does (MenuOpener.Step's Seen). An input recorded on a
        /// controller never waits: every controller reads that one, and the
        /// press state's own first read covers it.</summary>
        internal sealed class MenuOpenerRead
        {
            public Guid Device;
            public bool A, B, WaitA, WaitB;
            public volatile bool Left;
            public long StampMs;

            public bool Live(long nowMs) => !Left && nowMs - StampMs <= MenuContextStaleMs;
        }

        private readonly ConcurrentDictionary<(int Slot, int MenuId), MenuOpenerShared> _menuOpeners = new();

        /// <summary>Steps a ring's or a grid's Opens With for its slot
        /// (#603): notes this device's read of the two inputs, ORs an
        /// "(Any Device)" input across the controllers whose reads are live,
        /// and steps the slot's one press state. An input recorded on a
        /// controller reads that controller from every device's tick, so
        /// this tick's read is its press. Each device's tick steps the state
        /// with the reads known then, so a pass's later ticks see the same
        /// press or a newer one, which MenuOpener.Step takes as the next
        /// poll. <paramref name="hasB"/> is false for a single input, whose
        /// <paramref name="b"/> is true. <paramref name="anyA"/> and
        /// <paramref name="anyB"/> say an input is an "(Any Device)" one.
        /// Returns whether the menu is open.</summary>
        private bool StepSharedOpener(int slot, MenuDefinitionEntry def, Guid device, bool a, bool b, bool hasB,
            bool anyA, bool anyB, bool layerOk, long nowMs)
        {
            var key = (slot, def.MenuId);
            if (!_menuOpeners.TryGetValue(key, out var sh))
                _menuOpeners[key] = sh = new MenuOpenerShared();
            if (!ReferenceEquals(sh.Definition, def)
                || !ReferenceEquals(sh.SigDescriptor, def.OpenDescriptor)
                || !ReferenceEquals(sh.SigDevice, def.OpenDeviceGuid)
                || !ReferenceEquals(sh.SigAnd, def.OpenAndDescriptor)
                || !ReferenceEquals(sh.SigAndDevice, def.OpenAndDeviceGuid)
                || sh.SigThreshold != def.OpenThreshold
                || sh.SigPress != def.OpenPress)
            {
                sh.Definition = def;
                sh.SigDescriptor = def.OpenDescriptor;
                sh.SigDevice = def.OpenDeviceGuid;
                sh.SigAnd = def.OpenAndDescriptor;
                sh.SigAndDevice = def.OpenAndDeviceGuid;
                sh.SigThreshold = def.OpenThreshold;
                sh.SigPress = def.OpenPress;
                sh.Opener.Reset();
                sh.Reads = Array.Empty<MenuOpenerRead>();
            }
            sh.StampMs = nowMs;
            var reads = sh.Reads;
            MenuOpenerRead mine = null, free = null;
            for (int i = 0; i < reads.Length; i++)
            {
                var r = reads[i];
                if (r.Device == device) { mine = r; break; }
                if (free == null && !r.Live(nowMs)) free = r;
            }
            bool first = mine == null || mine.Left;
            if (mine == null)
            {
                mine = free;
                if (mine == null)
                {
                    var grown = new MenuOpenerRead[reads.Length + 1];
                    Array.Copy(reads, grown, reads.Length);
                    grown[reads.Length] = mine = new MenuOpenerRead();
                    sh.Reads = reads = grown;
                }
                mine.Device = device;
            }
            mine.WaitA = anyA && (first ? a : mine.WaitA && a);
            mine.WaitB = hasB && anyB && (first ? b : mine.WaitB && b);
            mine.A = a;
            mine.B = b;
            mine.StampMs = nowMs;
            mine.Left = false;
            bool heldA = a && !mine.WaitA, heldB = b && !mine.WaitB;
            bool alone = heldA && heldB;
            for (int i = 0; i < reads.Length; i++)
            {
                var r = reads[i];
                if (!r.Live(nowMs)) continue;
                heldA |= anyA && r.A && !r.WaitA;
                heldB |= anyB && r.B && !r.WaitB;
            }
            bool held = heldA && heldB;
            int ms = KeyboardMenuDefaults.OpenPressMs(def);
            if (held)
            {
                // The controller whose press begins here makes it, until it no
                // longer holds both inputs itself, or another one makes the
                // next press of a double or a triple one.
                bool began = !sh.Opener.Was;
                long last = sh.Opener.LastPressMs;
                if (began && (last == long.MinValue || nowMs - last > ms)) sh.Presser = device;
                if (sh.Presser == device ? !alone : began) sh.Presser = Guid.Empty;
            }
            return MenuOpener.Step(sh.Opener, def.OpenPress, ms, held, layerOk, nowMs);
        }

        /// <summary>Stay-open driver per (slot, menu) (#413). Every device
        /// assigned to the slot evaluates a layer-held menu, and at rest each
        /// one is active, so without arbitration the first-polled idle pad
        /// would hold the overlay and assert the resting center while another
        /// pad steers. The device with physical input takes the record, a
        /// resting device keeps it until another moves or the record goes
        /// stale (unplugged). Non-drivers still evaluate, so an interaction
        /// on a pad that just lost the record completes on its own release,
        /// but they hover nothing at rest and never publish.</summary>
        private sealed class MenuDriverRecord { public Guid Device; public long StampMs; }
        private readonly ConcurrentDictionary<(int Slot, int MenuId), MenuDriverRecord> _menuDrivers = new();

        private bool ResolveStayOpenDriver(int slot, int menuId, Guid device, bool physical, long nowMs)
        {
            var key = (slot, menuId);
            if (_menuDrivers.TryGetValue(key, out var rec))
            {
                if (rec.Device == device) { rec.StampMs = nowMs; return true; }
                if (!physical && nowMs - rec.StampMs <= MenuContextStaleMs) return false;
            }
            _menuDrivers[key] = new MenuDriverRecord { Device = device, StampMs = nowMs };
            return true;
        }

        private bool IsCurrentMenuOwner(MappingSet[] sets, int slot, int menuId,
            MenuDefinitionEntry definition = null)
        {
            var menus = slot >= 0 && slot < sets.Length ? sets[slot]?.Menus : null;
            if (menus == null) return false;
            for (int i = 0; i < menus.Count; i++)
            {
                var entry = menus[i];
                if (entry?.Enabled == true && entry.MenuId == menuId
                    && (definition == null || ReferenceEquals(definition, entry))) return true;
            }
            return false;
        }

        private void PruneMenuOwners(MappingSet[] sets, long nowMs)
        {
            bool removed = false;
            foreach (var kv in MenuContexts)
                if (!IsCurrentMenuOwner(sets, kv.Key.Slot, kv.Key.MenuId, kv.Value.Definition))
                    removed |= MenuContexts.TryRemove(kv.Key, out _);
            if (removed) InvalidateMenuContextsSnapshot();
            foreach (var kv in _menuDrivers)
                if (!IsCurrentMenuOwner(sets, kv.Key.Slot, kv.Key.MenuId)
                    || nowMs - kv.Value.StampMs > 10000)
                    _menuDrivers.TryRemove(kv.Key, out _);
            foreach (var kv in _menuOpeners)
                if (!IsCurrentMenuOwner(sets, kv.Key.Slot, kv.Key.MenuId)
                    || nowMs - kv.Value.StampMs > 10000)
                    _menuOpeners.TryRemove(kv.Key, out _);
            RemoveMenuDirectPresses(k => !IsCurrentMenuOwner(sets, k.Slot, k.MenuId));
            var overlay = _activeMenuOverlay;
            if (overlay != null && !IsCurrentMenuOwner(sets, overlay.Slot, overlay.Menu.MenuId, overlay.Menu))
                _activeMenuOverlay = null;
        }

        private long _menuCtxLastPurgeMs;

        /// <summary>Clears every menu runtime context and the overlay
        /// snapshot. Called on profile apply: contexts keyed
        /// (slot, device, menu id) would otherwise survive the switch and
        /// the NEW profile's actions could fire from the OLD profile's
        /// in-flight gesture (a Touch Release commit consuming inherited
        /// engagement, audit 2026-07-16).</summary>
        internal void ResetMenuRuntime()
        {
            MenuContexts.Clear();
            _menuDrivers.Clear();
            _menuOpeners.Clear();
            InvalidateMenuContextsSnapshot();
            RemoveMenuDirectPresses(_ => true);
            _activeMenuOverlay = null;
            ClearLayerExitCommits();
        }

        /// <summary>Drops one slot's menu contexts, driver records and
        /// overlay ownership (#413). Called beside ClearShiftRuntime when an
        /// authored change ends a layer (an activator edit or delete): the
        /// gate failing on the next tick would otherwise land in a stay-open
        /// menu as the release edge and commit an interaction the user was
        /// mid-way through, a configuration operation firing a binding.</summary>
        internal void ClearMenuRuntimeForSlot(int slot)
        {
            bool removed = false;
            foreach (var kv in MenuContexts)
                if (kv.Key.Slot == slot)
                    removed |= MenuContexts.TryRemove(kv.Key, out _);
            if (removed) InvalidateMenuContextsSnapshot();
            foreach (var kv in _menuDrivers)
                if (kv.Key.Slot == slot)
                    _menuDrivers.TryRemove(kv.Key, out _);
            foreach (var kv in _menuOpeners)
                if (kv.Key.Slot == slot)
                    _menuOpeners.TryRemove(kv.Key, out _);
            RemoveMenuDirectPresses(k => k.Slot == slot);
            var cur = _activeMenuOverlay;
            if (cur != null && cur.Slot == slot)
                _activeMenuOverlay = null;
            if ((uint)slot < (uint)s_layerExitCommits.Length)
                System.Threading.Volatile.Write(ref s_layerExitCommits[slot], null);
        }

        internal void ClearMenuRuntimeForMenu(int slot, int menuId)
        {
            bool removed = false;
            foreach (var kv in MenuContexts)
                if (kv.Key.Slot == slot && kv.Key.MenuId == menuId)
                    removed |= MenuContexts.TryRemove(kv.Key, out _);
            if (removed) InvalidateMenuContextsSnapshot();
            _menuDrivers.TryRemove((slot, menuId), out _);
            _menuOpeners.TryRemove((slot, menuId), out _);
            RemoveMenuDirectPresses(k => k.Slot == slot && k.MenuId == menuId);
            var overlay = _activeMenuOverlay;
            if (overlay != null && overlay.Slot == slot && overlay.Menu?.MenuId == menuId)
                _activeMenuOverlay = null;
            if ((uint)slot < (uint)s_layerExitCommits.Length)
            {
                var commits = System.Threading.Volatile.Read(ref s_layerExitCommits[slot]);
                if (commits != null && Array.Exists(commits, c => c.MenuId == menuId))
                {
                    var kept = Array.FindAll(commits, c => c.MenuId != menuId);
                    System.Threading.Volatile.Write(ref s_layerExitCommits[slot], kept.Length == 0 ? null : kept);
                }
            }
        }

        // ── DC20: menu commits made by leaving a layer ──

        /// <summary>One live commit a menu made when its layer ended.</summary>
        private readonly struct LayerExitCommit
        {
            public readonly int MenuId;
            public readonly int ItemIndex;
            public readonly string Layer;
            public readonly long UntilMs;

            public LayerExitCommit(int menuId, int itemIndex, string layer, long untilMs)
            {
                MenuId = menuId;
                ItemIndex = itemIndex;
                Layer = layer;
                UntilMs = untilMs;
            }
        }

        /// <summary>Per slot, the live menu commits that leaving a layer made
        /// (DC20). Such a commit lands in a frame where its layer has already
        /// ended, so the row lookup and the macro gate, which read the layer
        /// engaged now, never ran the departed layer's rows and macros for it.
        /// They read this record to evaluate that one commit on its own layer.
        /// The menu tick publishes a new array on every change, so readers,
        /// the UI's previews among them, iterate an immutable snapshot. An
        /// entry lives exactly as long as its commit pulse.</summary>
        private static readonly LayerExitCommit[][] s_layerExitCommits = new LayerExitCommit[MaxPads][];

        private static void ClearLayerExitCommits()
        {
            for (int i = 0; i < s_layerExitCommits.Length; i++)
                System.Threading.Volatile.Write(ref s_layerExitCommits[i], null);
        }

        /// <summary>Called after each menu evaluator step. A commit armed this
        /// step (the pulse count moved) while the menu's own named layer gate
        /// is closed was made by leaving that layer, Steam's mode-shift-end
        /// commit, and is recorded with that layer. Any new commit of the same
        /// cell replaces its record, and expired records drop out.</summary>
        private static void NoteMenuCommitLayer(int slot, MenuDefinitionEntry def, MenuRuntimeState st,
            string mask, bool layerOk, int pulseSeqBefore, long nowMs)
        {
            if ((uint)slot >= (uint)s_layerExitCommits.Length || def == null || st == null) return;
            var cur = System.Threading.Volatile.Read(ref s_layerExitCommits[slot]);
            bool newPulse = st.PulseSeq != pulseSeqBefore && st.PulsedIndex >= 0;
            bool expired = false;
            if (cur != null)
                for (int i = 0; i < cur.Length; i++)
                    if (nowMs >= cur[i].UntilMs) { expired = true; break; }
            if (!newPulse && !expired) return;

            bool leftTheLayer = newPulse && !layerOk && mask.Length > 0
                && !string.Equals(mask, "Base", StringComparison.Ordinal);
            var next = new System.Collections.Generic.List<LayerExitCommit>(2);
            if (cur != null)
            {
                foreach (var c in cur)
                {
                    if (nowMs >= c.UntilMs) continue;
                    if (newPulse && c.MenuId == def.MenuId && c.ItemIndex == st.PulsedIndex) continue;
                    next.Add(c);
                }
            }
            if (leftTheLayer)
                next.Add(new LayerExitCommit(def.MenuId, st.PulsedIndex, mask, st.PulseUntilMs));
            System.Threading.Volatile.Write(ref s_layerExitCommits[slot], next.Count == 0 ? null : next.ToArray());
        }

        /// <summary>The layer whose ending made the live commit of this menu
        /// cell on the slot, or null when no such commit is live (DC20).</summary>
        internal static string LayerExitCommitLayer(int slot, int menuId, int itemIndex, long nowMs)
        {
            if ((uint)slot >= (uint)s_layerExitCommits.Length) return null;
            var cur = System.Threading.Volatile.Read(ref s_layerExitCommits[slot]);
            if (cur == null) return null;
            for (int i = 0; i < cur.Length; i++)
            {
                var c = cur[i];
                if (c.MenuId == menuId && c.ItemIndex == itemIndex && nowMs < c.UntilMs)
                    return c.Layer;
            }
            return null;
        }

        /// <summary>True while a layer-exit commit is live on the slot, the
        /// cheap test every row pass makes before walking anything.</summary>
        internal static bool HasLayerExitCommit(int slot, long nowMs)
        {
            if ((uint)slot >= (uint)s_layerExitCommits.Length) return false;
            var cur = System.Threading.Volatile.Read(ref s_layerExitCommits[slot]);
            if (cur == null) return false;
            for (int i = 0; i < cur.Length; i++)
                if (nowMs < cur[i].UntilMs) return true;
            return false;
        }

        /// <summary>Writes each distinct layer whose ending made a commit still
        /// live on the slot into <paramref name="layers"/>, growing it as
        /// needed, and returns how many. <paramref name="except"/>, the layer
        /// engaged now, is left out: its rows read the cell in the ordinary
        /// pass.</summary>
        internal static int LayerExitCommitLayers(int slot, string except, long nowMs, ref string[] layers)
        {
            if ((uint)slot >= (uint)s_layerExitCommits.Length) return 0;
            var cur = System.Threading.Volatile.Read(ref s_layerExitCommits[slot]);
            if (cur == null) return 0;
            int n = 0;
            for (int i = 0; i < cur.Length; i++)
            {
                var c = cur[i];
                if (nowMs >= c.UntilMs || string.Equals(c.Layer, except, StringComparison.Ordinal)) continue;
                bool seen = false;
                for (int j = 0; j < n && !seen; j++)
                    seen = string.Equals(layers[j], c.Layer, StringComparison.Ordinal);
                if (seen) continue;
                if (layers == null || n == layers.Length)
                    Array.Resize(ref layers, Math.Max(2, n * 2));
                layers[n++] = c.Layer;
            }
            return n;
        }

        /// <summary>Drops one device's menu contexts (and its overlay
        /// ownership). Called when a device unregisters: a restricted
        /// Remote Link peer's fired context otherwise stays credible for
        /// the stale window AFTER its restriction was cleared, letting it
        /// inject one last key.</summary>
        internal void PurgeMenuContextsForDevice(Guid device)
        {
            bool removed = false;
            foreach (var kv in MenuContexts)
                if (kv.Key.Device == device)
                    removed |= MenuContexts.TryRemove(kv.Key, out _);
            if (removed) InvalidateMenuContextsSnapshot();
            foreach (var kv in _menuDrivers)
                if (kv.Value.Device == device)
                    _menuDrivers.TryRemove(kv.Key, out _);
            // Opens With lets go of the device's press, and a ring or grid no
            // controller reads any more starts over, as its contexts do.
            long nowMs = MenuClock.NowMs;
            foreach (var kv in _menuOpeners)
            {
                bool live = false;
                foreach (var r in kv.Value.Reads)
                {
                    if (r.Device == device) r.Left = true;
                    else live |= r.Live(nowMs);
                }
                if (!live) _menuOpeners.TryRemove(kv.Key, out _);
            }
            RemoveMenuDirectPresses(k => k.Device == device);
            foreach (var kv in _voidedDirectPressSeq)
                if (kv.Key.Device == device) _voidedDirectPressSeq.TryRemove(kv.Key, out _);
            var cur = _activeMenuOverlay;
            if (cur != null && cur.Device == device)
                _activeMenuOverlay = null;
        }

        /// <summary>Overlay snapshot: the currently engaged menu, or null.
        /// Published by the poll thread, consumed by the UI timer at
        /// ~30 Hz (the same pull model every preview uses).</summary>
        public sealed class MenuOverlayState
        {
            public int Slot;
            public Guid Device;
            public MenuDefinitionEntry Menu;
            public int HoveredIndex;
            public long StampMs;
        }

        private volatile MenuOverlayState _activeMenuOverlay;

        /// <summary>The engaged menu the overlay should render, or null
        /// when no menu is engaged. First-engaged wins. The owner updates
        /// its hover every tick, and on disengage hands the snapshot over or
        /// clears it (PublishMenuOverlay).</summary>
        public MenuOverlayState ActiveMenuOverlay => _activeMenuOverlay;

        /// <summary>Ticks every menu this device drives on every slot it
        /// is assigned to. Runs on the poll thread from Step 2, beside
        /// <see cref="UpdateGestureContexts"/>, and unlike that walk it is
        /// NOT gated on the device having touchpads (sticks host menus
        /// too). <paramref name="rawState"/> is the device's real state,
        /// which differs from <paramref name="newState"/> while the On-Screen
        /// Keyboard holds the device at rest (#566). Keyboard menus read it,
        /// every other menu reads the state at rest. Null: the two are one.</summary>
        internal void UpdateMenuContexts(Engine.Data.UserDevice ud, CustomInputState newState,
            CustomInputState rawState = null)
        {
            // A Web Menus phone (#471) fires cells by tap and hosts no menu.
            // Its axes rest at zero, which a stick host reads as a full push.
            if (ud?.Device is WebControllerDevice { IsMenuSurface: true }) return;
            using var publication = EnterMenuPublication();
            if (ud == null || newState == null) return;

            var sets = SettingsManager.SlotMappingSets;
            if (sets == null) return;

            int[] assignedSlots = GetAssignedSlotsSnapshot(ud.InstanceGuid);
            if (assignedSlots.Length == 0) return;

            long nowMs = MenuClock.NowMs;

            // The slow sweep also handles definition changes outside the editor.
            // Live stay-open drivers renew their timestamps on every tick.
            if (nowMs - _menuCtxLastPurgeMs > 5000)
            {
                _menuCtxLastPurgeMs = nowMs;
                PruneMenuOwners(sets, nowMs);
                bool purged = false;
                foreach (var kv in MenuContexts)
                    if (nowMs - kv.Value.LastTickMs > 10000)
                        purged |= MenuContexts.TryRemove(kv.Key, out _);
                if (purged) InvalidateMenuContextsSnapshot();
            }

            foreach (int slot in assignedSlots)
            {
                if (slot < 0 || slot >= sets.Length) continue;
                var set = sets[slot];
                var menus = set?.Menus;
                if (menus == null || menus.Count == 0) continue;

                string engagedLayer = null;
                bool engagedLayerResolved = false;

                // Defensive index walk: the UI thread edits this list.
                for (int i = 0; i < menus.Count; i++)
                {
                    MenuDefinitionEntry def;
                    try { def = menus[i]; } catch { break; }
                    // A menu can drive mapping rows and macro triggers without
                    // direct bindings or authored items. Keep evaluating its cells.
                    if (def == null) continue;
                    if (!def.Enabled)
                    {
                        if (MenuContexts.ContainsKey((slot, ud.InstanceGuid, def.MenuId))
                            || _menuDrivers.ContainsKey((slot, def.MenuId)))
                            ClearMenuRuntimeForMenu(slot, def.MenuId);
                        continue;
                    }
                    // A keyboard menu (#566) has no cells and no overlay of
                    // its own: the On-Screen Keyboard's tick reads it, from
                    // the devices noted here on their real state. A menu that
                    // turned into one drops its hover state.
                    if (def.Kind == MenuKind.Keyboard)
                    {
                        if (MenuContexts.ContainsKey((slot, ud.InstanceGuid, def.MenuId)))
                            ClearMenuRuntimeForMenu(slot, def.MenuId);
                        NoteKeyboardMenu(slot, def, ud, rawState ?? newState);
                        continue;
                    }
                    // (#431) A device-free menu runs on whichever controller
                    // is on the slot. Rows that never answer that wildcard
                    // get no context, the same as a menu pinned elsewhere.
                    if (string.IsNullOrEmpty(def.DeviceGuid)
                        && !InputDeviceType.AnswersAnyDeviceSources(ud.CapType))
                        continue;
                    if (!string.IsNullOrEmpty(def.DeviceGuid)
                        && !string.Equals(def.DeviceGuid, ud.InstanceGuidString,
                            StringComparison.OrdinalIgnoreCase))
                        continue;

                    var key = (slot, ud.InstanceGuid, def.MenuId);
                    MenuContexts.TryGetValue(key, out var ctx);
                    if (ctx != null && !ReferenceEquals(ctx.Definition, def))
                    {
                        ClearMenuRuntimeForMenu(slot, def.MenuId);
                        ctx = null;
                    }
                    if (ctx == null)
                    {
                        ctx = new MenuTickContext { Definition = def };
                        JoinOpenMenu(slot, ctx, nowMs);
                        MenuContexts[key] = ctx;
                        // New membership, so the cached array is stale. Only on
                        // the create path: the re-stamp below runs every tick
                        // and must not invalidate anything, which is the whole
                        // point of caching by SET rather than by contents.
                        InvalidateMenuContextsSnapshot();
                    }
                    EnsureMenuSources(ctx, def);
                    ctx.LastTickMs = nowMs;

                    bool deviceFree = string.IsNullOrEmpty(def.DeviceGuid);

                    // An authored change to the gate or the stay-open flag
                    // (#413) resets the state rather than playing through the
                    // evaluator as a release. First sight only initializes.
                    string authoredMask = def.LayerMask ?? "";
                    if (!ctx.LayerSigInitialized)
                    {
                        ctx.LayerSigInitialized = true;
                        ctx.LayerSigMask = authoredMask;
                        ctx.LayerSigHoldsOpen = def.LayerHoldsOpen;
                    }
                    else if (!string.Equals(ctx.LayerSigMask, authoredMask, StringComparison.Ordinal)
                             || ctx.LayerSigHoldsOpen != def.LayerHoldsOpen)
                    {
                        ctx.State.Reset();
                        ctx.LayerSigMask = authoredMask;
                        ctx.LayerSigHoldsOpen = def.LayerHoldsOpen;
                    }

                    // Layer gate. Base menus are unconditionally eligible,
                    // including under an overlaying layer (unlike Base
                    // mapping rows, which need InheritUnmapped and can be
                    // overridden per target). Layered menus need their exact
                    // layer engaged, and the layer ending lands in the
                    // evaluator as the release edge (Steam's mode-shift-end
                    // commit).
                    bool layerOk;
                    string mask = authoredMask;
                    if (mask.Length == 0 || mask == "Base")
                    {
                        layerOk = true;
                    }
                    else
                    {
                        if (!engagedLayerResolved)
                        {
                            engagedLayer = GetEngagedLayerMask(slot, set);
                            engagedLayerResolved = true;
                        }
                        layerOk = string.Equals(engagedLayer, mask, StringComparison.Ordinal);
                    }
                    // Stay-open (#413): a real layer keeps the menu open and
                    // the surface only steers.
                    bool layerHolds = MenuEvaluator.LayerHolds(def);

                    // Closed on its layer for another menu (#630), a layer-held
                    // menu runs as outside it until the layer ends, or no longer
                    // holds it.
                    if (ctx.LayerClosed)
                    {
                        if (layerOk && layerHolds) layerOk = false;
                        else ctx.LayerClosed = false;
                    }

                    // Opens With (#603). On a Radial Ring or a Touch Grid it
                    // opens and closes the menu by its press, and the menu
                    // then runs as a layer-held one does: the surface only
                    // steers. A hotbar's Show or Hide reads it below.
                    // A ring or a grid is one per slot, so its press is the
                    // slot's (StepSharedOpener). A hotbar's Show or Hide reads
                    // this device's press into this device's bar.
                    bool openerSet = EnsureMenuOpener(ctx, def);
                    bool opensByOpener = openerSet && !ctx.IsHotbar;
                    bool openerHeld = false, openerOpen = false;
                    if (openerSet)
                    {
                        // Both inputs read every poll, so each keeps its hysteresis.
                        bool legA = OpenLegHeld(ctx.OpenA, ud, newState, slot);
                        bool legB = ctx.OpenB == null || OpenLegHeld(ctx.OpenB, ud, newState, slot);
                        openerHeld = legA && legB;
                        if (opensByOpener)
                            openerOpen = StepSharedOpener(slot, def, ud.InstanceGuid, legA, legB, ctx.OpenB != null,
                                ctx.OpenA.Device == Guid.Empty, ctx.OpenB?.Device == Guid.Empty, layerOk, nowMs);
                    }
                    // An Open Menu holds a menu without Opens With open as a
                    // press of it would (#630), on a controller that can steer
                    // it, until Opens With is set or a layer holds it.
                    if (ctx.Opened) ctx.Opened = !layerHolds && !openerSet && CanSteer(ctx, ud, newState);
                    if (ctx.Opened) opensByOpener = openerOpen = true;
                    bool stayOpen = layerHolds || opensByOpener;

                    // Its layer or its Opens With opens the menu now. It takes
                    // the place of the menus that Open Menu cells connect with
                    // it, or stays closed for one of them (#630).
                    if (stayOpen && layerOk && !ctx.Open && !ctx.Opened && (layerHolds || openerOpen) && OpenMenuInUse
                        && !OpensByItsAct(slot, set, ctx, ud.InstanceGuid, layerHolds, nowMs))
                        layerOk = openerOpen = false;

                    double dz = Math.Clamp(def.EngageDeadzonePercent, 1, 95) / 100.0;
                    double dx = 0, dy = 0;
                    bool physical;
                    bool clicked = false;
                    // DC20: each evaluator step below is followed by
                    // NoteMenuCommitLayer, which records a commit the layer
                    // ending made so its rows and macros can read it.
                    int pulseSeqBefore = ctx.State.PulseSeq;
                    int assertedBefore = ctx.State.AssertedIndex;
                    if (ctx.IsHotbar)
                    {
                        // A hotbar (Steam's hotbar mode): four inputs show,
                        // step and fire, and the bar stays up between presses
                        // until Show or Hide, or a Fire with Dismiss On Fire,
                        // takes it down. A control that reads a stick on a
                        // device without one reads nothing (#431).
                        bool HotbarHeld(MappingSource src)
                            => src != null
                               && (!deviceFree || HasAxesFor(ud, src, newState))
                               && SourceCoercion.EvaluateForButtonTarget(newState, src, 50, slot, ud.InstanceGuidString);
                        // Show or Hide set in Opens With (#603) reads there,
                        // one input or two held together.
                        int held = ((openerSet ? openerHeld : HotbarHeld(ctx.SrcDown)) ? MenuHotbar.ShowBit : 0)
                            | (HotbarHeld(ctx.SrcLeft) ? MenuHotbar.PreviousBit : 0)
                            | (HotbarHeld(ctx.SrcRight) ? MenuHotbar.NextBit : 0)
                            | (HotbarHeld(ctx.SrcUp) ? MenuHotbar.FireBit : 0);
                        // The push on the bar's own Steer With (#630): the
                        // stick, a click of the touchpad, or the buttons. Open
                        // Menu alone asks for it, so a poll reads it only where
                        // something can open a menu and a control of the bar
                        // reads the host.
                        int host = OpenMenuInUse ? ctx.HostBits : 0;
                        if (host != 0)
                        {
                            bool past;
                            double travel, reach = 1;
                            if (ctx.IsStick)
                            {
                                dx = !deviceFree || HasAxesFor(ud, ctx.SrcX, newState, stickRead: true)
                                    ? SourceCoercion.EvaluateForBipolarAxisTarget(
                                        newState, ctx.SrcX, slot, false, ud.InstanceGuidString) : 0;
                                dy = !deviceFree || HasAxesFor(ud, ctx.SrcY, newState, stickRead: true)
                                    ? SourceCoercion.EvaluateForBipolarAxisTarget(
                                        newState, ctx.SrcY, slot, false, ud.InstanceGuidString) : 0;
                                travel = Math.Sqrt(dx * dx + dy * dy);
                                reach = MenuHotbar.HostReach(def);
                                past = travel >= reach;
                            }
                            else
                            {
                                past = ctx.SrcClick != null ? HotbarHeld(ctx.SrcClick) : (held & host) != 0;
                                travel = past ? 1 : 0;
                            }
                            PushWaits(ctx, slot, set, ud.InstanceGuid, past, travel, reach, false, nowMs);
                        }
                        int bar = HotbarInputs(ctx, slot, set, ud.InstanceGuid, layerOk, held, host, nowMs);
                        MenuHotbar.Step(ctx.State, def, layerOk,
                            (bar & MenuHotbar.ShowBit) != 0, (bar & MenuHotbar.PreviousBit) != 0,
                            (bar & MenuHotbar.NextBit) != 0, (bar & MenuHotbar.FireBit) != 0, nowMs);
                        if (OpensAnotherMenu(ctx, slot, set, ud.InstanceGuid, ctx.State.HotbarShown, (bar & host) != 0,
                            bar != 0, pulseSeqBefore, assertedBefore, nowMs)) continue;
                        PublishMenuOverlay(slot, ud.InstanceGuid, ctx, ctx.State.HotbarShown, nowMs, engagedLayer);
                        continue;
                    }

                    // (#431 at input grain) A device-free menu reads a stick
                    // axis this device does not have as rest. A touchpad's or
                    // keyboard's zeroed axes read as a full deflection, and a
                    // stick-hosted menu engaged on them. An authored click can
                    // read a stick too, a ring among them.
                    bool xReads = !deviceFree || HasAxesFor(ud, ctx.SrcX, newState, stickRead: true);
                    bool yReads = !deviceFree || HasAxesFor(ud, ctx.SrcY, newState, stickRead: true);
                    bool clickReads = ctx.SrcClick != null && (!deviceFree || HasAxesFor(ud, ctx.SrcClick, newState));
                    if (ctx.IsButtonPair)
                    {
                        // Button-pair host (v25): the hover vector composes
                        // from the four direction bools. Diagonal D-pad
                        // chords land between wedges (Steam's own 8-way
                        // selection on a dpad-hosted radial); the press
                        // itself is the default click, so the Click fire
                        // type commits the pressed cell immediately and
                        // Touch Release commits on release.
                        // A device-free menu reads the face buttons only on a
                        // device that has them (#431): a mouse's buttons go by
                        // the same numbers.
                        bool reads = !deviceFree || HasFaceButtons(ud) || ctx.SrcUp.Descriptor == "Gamepad DPadUp";
                        bool up = reads && SourceCoercion.EvaluateForButtonTarget(
                            newState, ctx.SrcUp, 50, slot, ud.InstanceGuidString);
                        bool down = reads && SourceCoercion.EvaluateForButtonTarget(
                            newState, ctx.SrcDown, 50, slot, ud.InstanceGuidString);
                        bool left = reads && SourceCoercion.EvaluateForButtonTarget(
                            newState, ctx.SrcLeft, 50, slot, ud.InstanceGuidString);
                        bool right = reads && SourceCoercion.EvaluateForButtonTarget(
                            newState, ctx.SrcRight, 50, slot, ud.InstanceGuidString);
                        bool pressed = up || down || left || right;
                        if (PushWaits(ctx, slot, set, ud.InstanceGuid, pressed, pressed ? 1 : 0, 1,
                            !stayOpen && layerOk, nowMs))
                            up = down = left = right = false;
                        // Button-pair GRID (a Touch Grid on a D-pad or the
                        // face buttons, v26): direction presses STEP a
                        // persistent selection, since a four-bool vector
                        // could only reach a grid's edge cells. The
                        // evaluator owns the edge detector and the
                        // step-commit pulse.
                        if (def.Kind == MenuKind.Grid)
                        {
                            // With Opens With (#603) the grid steps only while
                            // it is open.
                            bool gridLive = opensByOpener ? layerOk && (layerHolds || openerOpen) : layerOk;
                            bool pairPhysical = up || down || left || right;
                            if (PushEnds(ctx, slot, ctx.State.Engaged, pairPhysical, nowMs)) openerOpen = false;
                            MenuEvaluator.StepButtonPairGrid(ctx.State, def, gridLive,
                                up, down, left, right, nowMs);
                            NoteMenuCommitLayer(slot, def, ctx.State, mask, layerOk, pulseSeqBefore, nowMs);
                            // The grid keeps its step-and-pulse contract in
                            // every mode. Only the overlay's lifetime follows
                            // the stay-open flag (#413) and Opens With, so a
                            // held-open grid stays on screen between presses.
                            bool pairActive = MenuEvaluator.ComputeSurfaceActive(def, pairPhysical, layerOk,
                                opensByOpener, openerOpen);
                            if (OpensAnotherMenu(ctx, slot, set, ud.InstanceGuid, pairActive, pairPhysical,
                                pairPhysical, pulseSeqBefore, assertedBefore, nowMs)) continue;
                            if (stayOpen && pairActive)
                                pairActive = ResolveStayOpenDriver(slot, def.MenuId, ud.InstanceGuid, pairPhysical, nowMs);
                            PublishMenuOverlay(slot, ud.InstanceGuid, ctx, pairActive, nowMs, engagedLayer);
                            continue;
                        }
                        dx = (right ? 1 : 0) - (left ? 1 : 0);
                        dy = (down ? 1 : 0) - (up ? 1 : 0);
                        physical = up || down || left || right;
                        clicked = ctx.SrcClick != null
                            ? clickReads && SourceCoercion.EvaluateForButtonTarget(
                                newState, ctx.SrcClick, 50, slot, ud.InstanceGuidString)
                            : physical;
                    }
                    else if (ctx.IsStick)
                    {
                        // Null sources = an unconfigured Custom opener
                        // (or one with no click assigned): axes read
                        // centered, so a surface-mode menu never engages.
                        // A stay-open one (#413) can still open from its
                        // layer; it just cannot steer, and centerAtRest
                        // below refuses it a resting center.
                        dx = ctx.SrcX != null && xReads ? SourceCoercion.EvaluateForBipolarAxisTarget(
                            newState, ctx.SrcX, slot, false, ud.InstanceGuidString) : 0;
                        dy = ctx.SrcY != null && yReads ? SourceCoercion.EvaluateForBipolarAxisTarget(
                            newState, ctx.SrcY, slot, false, ud.InstanceGuidString) : 0;
                        // How far the stick itself is pushed, and how far it
                        // has to be (#630).
                        double travel = Math.Sqrt(dx * dx + dy * dy), reach = dz;
                        // In-Menu Sensitivity (v26): scales the hover
                        // vector, so engage / ring reach costs less (or
                        // more) physical deflection. Identity at 100.
                        if (def.SensitivityPercent > 0 && def.SensitivityPercent != 100)
                        {
                            double sens = def.SensitivityPercent / 100.0;
                            dx = Math.Clamp(dx * sens, -1.0, 1.0);
                            dy = Math.Clamp(dy * sens, -1.0, 1.0);
                            reach = dz / sens;
                        }
                        // Engage/release hysteresis (sc-controller's proven
                        // stick-menu shape: engage at 1/3 deflection, cancel
                        // near center at 1/8). Without it the stick surface
                        // DISENGAGED the moment it re-entered the deadzone,
                        // which made a radial CENTER cell unreachable on
                        // stick hosts: center selection requires resting
                        // inside the deadzone while the menu stays open.
                        // Scoped to radial-with-center menus on the click /
                        // hover fire modes: for Touch Release, re-centering
                        // IS the commit gesture (Steam: a stick inside the
                        // deadzone counts as untouched), so hysteresis there
                        // would break every no-click commit.
                        // Not in stay-open mode (#413, and Opens With, #603):
                        // State.Engaged stays true at rest there, so the
                        // lowered threshold would apply before any new
                        // deflection and misread it. A menu an Open Menu
                        // holds open (#630) lives as long as one push, so it
                        // takes the lowered threshold inside that push.
                        bool centerHolds = def.Kind == MenuKind.Radial
                            && def.HasCenter
                            && def.FireType != MenuFireType.TouchRelease;
                        bool centerNeedsHold = centerHolds
                            && (ctx.Opened ? ctx.State.PhysicalEngaged : !stayOpen && ctx.State.Engaged);
                        double mag = Math.Sqrt(dx * dx + dy * dy);
                        bool past = mag >= dz;
                        if (PushWaits(ctx, slot, set, ud.InstanceGuid, past, travel, reach,
                            !stayOpen && layerOk, nowMs))
                        {
                            physical = false;
                        }
                        else if (ctx.Opened && !centerHolds)
                        {
                            // The end of the push closes a menu an Open Menu
                            // holds open (#630), so noise at the deadzone must
                            // not end it. The cell pushed at last stays under
                            // the stick until it is let go.
                            physical = ctx.Push.On;
                            if (past) (ctx.PushX, ctx.PushY) = (dx, dy);
                            else if (physical) (dx, dy) = (ctx.PushX, ctx.PushY);
                        }
                        else
                        {
                            physical = centerNeedsHold ? mag >= dz * 0.4 : past;
                        }
                        clicked = clickReads && SourceCoercion.EvaluateForButtonTarget(
                            newState, ctx.SrcClick, 50, slot, ud.InstanceGuidString);
                    }
                    else
                    {
                        physical = SourceCoercion.EvaluateForButtonTarget(
                            newState, ctx.SrcEngage, 50, slot, ud.InstanceGuidString);
                        if (PushWaits(ctx, slot, set, ud.InstanceGuid, physical, physical ? 1 : 0, 1,
                            !stayOpen && layerOk, nowMs))
                            physical = false;
                        if (physical)
                        {
                            dx = SourceCoercion.EvaluateForBipolarAxisTarget(
                                newState, ctx.SrcX, slot, false, ud.InstanceGuidString);
                            dy = SourceCoercion.EvaluateForBipolarAxisTarget(
                                newState, ctx.SrcY, slot, false, ud.InstanceGuidString);
                            // In-Menu Sensitivity (v26), the stick branch's
                            // twin on the touch surface.
                            if (def.SensitivityPercent > 0 && def.SensitivityPercent != 100)
                            {
                                double sens = def.SensitivityPercent / 100.0;
                                dx = Math.Clamp(dx * sens, -1.0, 1.0);
                                dy = Math.Clamp(dy * sens, -1.0, 1.0);
                            }
                            clicked = clickReads && SourceCoercion.EvaluateForButtonTarget(
                                newState, ctx.SrcClick, 50, slot, ud.InstanceGuidString);
                        }
                        else if ((stayOpen || ctx.ClickWaits) && clickReads)
                        {
                            // Stay-open (#413, #603): the menu is open with the
                            // finger up, so a separately assigned click that
                            // is still held must read as held. Leaving it
                            // false here manufactured a click-release edge on
                            // every lift. A click that waits for its release
                            // (#630) waits with the finger up too.
                            clicked = SourceCoercion.EvaluateForButtonTarget(
                                newState, ctx.SrcClick, 50, slot, ud.InstanceGuidString);
                        }
                    }

                    if (ctx.ClickWaits)
                    {
                        if (clicked) clicked = false;
                        else ctx.ClickWaits = false;
                    }
                    if (PushEnds(ctx, slot, ctx.State.PhysicalEngaged, physical, nowMs))
                    {
                        // A lifted finger takes its click along, as on a menu
                        // the finger opened.
                        openerOpen = false;
                        if (!ctx.IsStick && !ctx.IsButtonPair) clicked = false;
                    }

                    bool surfaceActive = MenuEvaluator.ComputeSurfaceActive(def, physical, layerOk,
                        opensByOpener, openerOpen);
                    bool publishActive = surfaceActive;
                    if (stayOpen)
                    {
                        // Only the driving device (see _menuDrivers) hovers
                        // the resting center and publishes the overlay. A
                        // configured stick resting at center hovers the
                        // center cell when the menu has one. An unconfigured
                        // Custom opener reads zero axes and must not.
                        bool canHoverCenterAtRest = ctx.IsStick && ctx.SrcX != null && ctx.SrcY != null
                            && def.Kind == MenuKind.Radial && def.HasCenter;
                        bool driver = surfaceActive
                            && ResolveStayOpenDriver(slot, def.MenuId, ud.InstanceGuid,
                                physical || (clicked && canHoverCenterAtRest), nowMs);
                        bool centerAtRest = driver && canHoverCenterAtRest;
                        MenuEvaluator.UpdateLayerEngaged(ctx.State, def, surfaceActive, physical, clicked,
                            centerAtRest, dx, dy, (dx + 1.0) / 2.0, (dy + 1.0) / 2.0, nowMs);
                        publishActive = driver;
                    }
                    else
                    {
                        MenuEvaluator.Update(ctx.State, def, surfaceActive, clicked,
                            dx, dy, (dx + 1.0) / 2.0, (dy + 1.0) / 2.0, nowMs);
                    }
                    NoteMenuCommitLayer(slot, def, ctx.State, mask, layerOk, pulseSeqBefore, nowMs);
                    if (OpensAnotherMenu(ctx, slot, set, ud.InstanceGuid, surfaceActive, physical,
                        physical || clicked, pulseSeqBefore, assertedBefore, nowMs)) continue;

                    PublishMenuOverlay(slot, ud.InstanceGuid, ctx, publishActive, nowMs, engagedLayer);
                }
            }
        }

        /// <summary>First-engaged-wins overlay ownership: an engaged menu
        /// claims the snapshot when it is free (or stale), the owner
        /// refreshes hover every tick, and on disengage hands it to the
        /// controller that has the menu now, or releases it.</summary>
        private void PublishMenuOverlay(int slot, Guid device, MenuTickContext ctx, bool surfaceActive,
            long nowMs, string engagedLayer)
        {
            var def = ctx.Definition;
            var cur = _activeMenuOverlay;
            bool owner = cur != null && cur.Slot == slot && cur.Device == device
                && ReferenceEquals(cur.Menu, def);

            if (surfaceActive)
            {
                // Stay-open handoff (#413): when a cell's macro switches this
                // slot to another layer, the parent's layer has ended THIS
                // tick and it will release on its own evaluation, but if the
                // child is evaluated first it would be refused until the next
                // poll and the overlay would blank for a whole poll. An owner
                // on the SAME slot whose real layer is no longer the engaged
                // one is provably departing, so the child may take the
                // snapshot now. Another slot's owner is never evicted, and a
                // null engagedLayer (only a real-layer candidate resolves
                // it) never authorizes preemption.
                bool ownerDeparting = cur != null && cur.Slot == slot
                    && engagedLayer != null && cur.Menu != null
                    && !string.IsNullOrEmpty(cur.Menu.LayerMask) && cur.Menu.LayerMask != "Base"
                    && !string.Equals(cur.Menu.LayerMask, engagedLayer, StringComparison.Ordinal);

                // Another engaged menu owns the snapshot and is still
                // refreshing it. First-engaged keeps winning.
                if (cur != null && !owner && !ownerDeparting && nowMs - cur.StampMs <= MenuContextStaleMs)
                    return;

                // Every refresh is an allocation (ShowMenu). Republish only
                // when the hover moved or the stamp needs renewing: the
                // consumers' stale gates read 250 ms, so a 100 ms heartbeat
                // keeps an unchanged snapshot credible.
                if (owner && cur.HoveredIndex == ctx.State.HoveredIndex
                    && nowMs - cur.StampMs <= 100)
                    return;

                ShowMenu(slot, device, def, ctx.State.HoveredIndex, nowMs);
            }
            else if (owner && !HandOver(slot, device, ctx, nowMs))
            {
                _activeMenuOverlay = null;
            }
        }

        /// <summary>Puts a menu on screen and asks the UI timer for a pass.
        /// Every menu that comes on screen goes through here. The snapshot is
        /// immutable once published, since the UI timer reads it
        /// lock-free.</summary>
        private void ShowMenu(int slot, Guid device, MenuDefinitionEntry def, int hovered, long nowMs)
        {
            _activeMenuOverlay = new MenuOverlayState
            {
                Slot = slot,
                Device = device,
                Menu = def,
                HoveredIndex = hovered,
                StampMs = nowMs,
            };
            PadForge.Services.UiWake.Request();
        }

        /// <summary>Hands the overlay to another controller of the slot that
        /// has the same menu open, so it does not blank until that one's next
        /// tick. A menu that is still open here goes to the controller that
        /// drives it now (see _menuDrivers) and to no other. Returns false
        /// when none has it.</summary>
        private bool HandOver(int slot, Guid device, MenuTickContext ctx, long nowMs)
        {
            _menuDrivers.TryGetValue((slot, ctx.Definition.MenuId), out var driver);
            foreach (var kv in MenuContextsSnapshot())
            {
                if (kv.Key.Slot != slot || kv.Key.Device == device || !kv.Value.Open
                    || !ReferenceEquals(kv.Value.Definition, ctx.Definition)
                    || nowMs - kv.Value.LastTickMs > MenuContextStaleMs
                    || (ctx.Open && kv.Key.Device != driver?.Device)) continue;
                ShowMenu(slot, kv.Key.Device, ctx.Definition, kv.Value.State.HoveredIndex, nowMs);
                return true;
            }
            return false;
        }

        /// <summary>Builds (or rebuilds after a host edit) the cached
        /// MappingSource wrappers for a menu's opener. Sticks read the
        /// abstract "Gamepad {side}Stick{X|Y}" axes; touchpads read the
        /// absolute finger-0 position (half-windowed on single-pad halves,
        /// #9 B-1) and the contact bool; the Custom opener reads the two
        /// user-recorded raw axes (any device family, engage by deadzone
        /// like a stick). The Click source follows the host's DEFAULT
        /// (stick click / pad click / none for Custom) unless the user
        /// assigned ClickDescriptor, which overrides on EVERY host type:
        /// the old hard-wired under-stick click is a gamepad convention
        /// non-gamepad devices do not share.</summary>
        private static void EnsureMenuSources(MenuTickContext ctx, MenuDefinitionEntry def)
        {
            bool wasHotbar = ctx.HostSigKind == MenuKind.Hotbar;
            bool isHotbar = def.Kind == MenuKind.Hotbar;
            if (wasHotbar == isHotbar
                && string.Equals(ctx.HostSigHost, def.HostDescriptor, StringComparison.Ordinal)
                && string.Equals(ctx.HostSigCustomX, def.CustomXDescriptor, StringComparison.Ordinal)
                && string.Equals(ctx.HostSigCustomY, def.CustomYDescriptor, StringComparison.Ordinal)
                && string.Equals(ctx.HostSigClick, def.ClickDescriptor, StringComparison.Ordinal)
                && ctx.HostSigHalf == def.HostHalf
                && (!isHotbar || SameHotbarInputs(ctx, def)))
            {
                // A ring turning into a grid keeps its sources and its pending
                // press, as it always has.
                ctx.HostSigKind = def.Kind;
                return;
            }
            // A menu that turns into a hotbar, or out of one, starts over: a
            // hotbar's shown bar and stepped selection mean nothing to a ring
            // or a grid, and back.
            if (wasHotbar != isHotbar) ctx.State.Reset();
            ctx.HostSigKind = def.Kind;
            ctx.IsHotbar = false;
            if (def.Kind == MenuKind.Hotbar)
            {
                ctx.HostSigHost = def.HostDescriptor;
                ctx.HostSigCustomX = def.CustomXDescriptor;
                ctx.HostSigCustomY = def.CustomYDescriptor;
                ctx.HostSigClick = def.ClickDescriptor;
                ctx.HostSigHalf = def.HostHalf;
                ctx.HostSigShow = def.HotbarShowDescriptor;
                ctx.HostSigPrevious = def.HotbarPreviousDescriptor;
                ctx.HostSigNext = def.HotbarNextDescriptor;
                ctx.HostSigFire = def.HotbarFireDescriptor;
                ctx.HostSigDeadzone = def.EngageDeadzonePercent;
                ctx.IsHotbar = true;
                string barHost = (def.HostDescriptor ?? "").Trim();
                ctx.IsStick = barHost is "Gamepad LeftStick" or "Gamepad RightStick";
                ctx.IsButtonPair = barHost is "Gamepad DPad" or "Gamepad Diamond";
                ctx.SrcDown = HotbarSource(def, HotbarControl.Show);
                ctx.SrcLeft = HotbarSource(def, HotbarControl.Previous);
                ctx.SrcRight = HotbarSource(def, HotbarControl.Next);
                ctx.SrcUp = HotbarSource(def, HotbarControl.Fire);
                ctx.SrcX = ctx.IsStick ? new MappingSource { Descriptor = barHost + "X" } : null;
                ctx.SrcY = ctx.IsStick ? new MappingSource { Descriptor = barHost + "Y" } : null;
                ctx.SrcEngage = null;
                ctx.SrcClick = barHost.StartsWith("Touchpad ", StringComparison.Ordinal)
                    ? new MappingSource { Descriptor = $"{barHost} Click{HalfSuffix(def)}" } : null;
                ctx.HostBits = MenuHotbar.HostBits(def);
                return;
            }
            // A host / axis / click reassignment on a stay-open menu (#413),
            // or one Opens With or an Open Menu holds open (#603, #630), must
            // not complete the previous physical interaction through the new
            // sources.
            // Surface-mode menus never hold state across a host edit worth
            // preserving either, but only the stay-open case can misfire
            // from it, so the reset is scoped to it.
            if (def.LayerHoldsOpen || ctx.Opened || !string.IsNullOrWhiteSpace(def.OpenDescriptor)) ctx.State.Reset();
            ctx.HostSigHost = def.HostDescriptor;
            ctx.HostSigCustomX = def.CustomXDescriptor;
            ctx.HostSigCustomY = def.CustomYDescriptor;
            ctx.HostSigClick = def.ClickDescriptor;
            ctx.HostSigHalf = def.HostHalf;

            string clickOverride = (def.ClickDescriptor ?? "").Trim();
            string host = (def.HostDescriptor ?? "").Trim();
            ctx.IsButtonPair = false; // every branch below reasserts its own shape

            if (host.Equals("Custom", StringComparison.Ordinal))
            {
                ctx.IsStick = true; // deadzone-engaged axis pair
                string cx = (def.CustomXDescriptor ?? "").Trim();
                string cy = (def.CustomYDescriptor ?? "").Trim();
                ctx.SrcX = cx.Length > 0 ? new MappingSource { Descriptor = cx } : null;
                ctx.SrcY = cy.Length > 0 ? new MappingSource { Descriptor = cy } : null;
                ctx.SrcEngage = null;
                ctx.SrcClick = clickOverride.Length > 0
                    ? new MappingSource { Descriptor = clickOverride } : null;
                return;
            }

            // Button-pair hosts (translator v25): Steam hosts radial menus
            // on the physical D-pad and the face-button diamond, where the
            // buttons are the selector. The hover vector composes from the
            // four direction bools (SDL frame, +Y down: diamond north = Y,
            // south = A, west = X, east = B); pressing any of them engages
            // the menu, and the press itself is the default click.
            if (host.Equals("Gamepad DPad", StringComparison.Ordinal)
                || host.Equals("Gamepad Diamond", StringComparison.Ordinal))
            {
                bool dpad = host[8] == 'D' && host.Length == 12; // "Gamepad DPad"
                ctx.IsStick = false;
                ctx.IsButtonPair = true;
                ctx.SrcUp = new MappingSource { Descriptor = dpad ? "Gamepad DPadUp" : "Gamepad ButtonY" };
                ctx.SrcDown = new MappingSource { Descriptor = dpad ? "Gamepad DPadDown" : "Gamepad ButtonA" };
                ctx.SrcLeft = new MappingSource { Descriptor = dpad ? "Gamepad DPadLeft" : "Gamepad ButtonX" };
                ctx.SrcRight = new MappingSource { Descriptor = dpad ? "Gamepad DPadRight" : "Gamepad ButtonB" };
                ctx.SrcX = null;
                ctx.SrcY = null;
                ctx.SrcEngage = null;
                ctx.SrcClick = clickOverride.Length > 0
                    ? new MappingSource { Descriptor = clickOverride } : null;
                return;
            }

            if (host.StartsWith("Gamepad ", StringComparison.Ordinal))
            {
                ctx.IsStick = true;
                ctx.SrcX = new MappingSource { Descriptor = host + "X" };
                ctx.SrcY = new MappingSource { Descriptor = host + "Y" };
                ctx.SrcEngage = null;
                ctx.SrcClick = new MappingSource
                {
                    Descriptor = clickOverride.Length > 0 ? clickOverride : host,
                };
                return;
            }

            ctx.IsStick = false;
            string sfx = HalfSuffix(def);
            ctx.SrcX = new MappingSource { Descriptor = $"{host} Finger 0 X{sfx}" };
            ctx.SrcY = new MappingSource { Descriptor = $"{host} Finger 0 Y{sfx}" };
            ctx.SrcEngage = new MappingSource { Descriptor = $"{host} Finger 0 Down{sfx}" };
            ctx.SrcClick = new MappingSource
            {
                Descriptor = clickOverride.Length > 0 ? clickOverride : $"{host} Click",
            };
        }

        /// <summary>The half of a touchpad a menu is steered with, as its
        /// inputs name it.</summary>
        private static string HalfSuffix(MenuDefinitionEntry def)
            => def.HostHalf switch { 1 => " Left", 2 => " Right", _ => "" };

        /// <summary>Whether a hotbar's settings are the ones its inputs were
        /// built from. The host and its half, which every menu has, are compared
        /// beside this.</summary>
        private static bool SameHotbarInputs(MenuTickContext ctx, MenuDefinitionEntry def)
            => ctx.HostSigDeadzone == def.EngageDeadzonePercent
               && string.Equals(ctx.HostSigShow, def.HotbarShowDescriptor, StringComparison.Ordinal)
               && string.Equals(ctx.HostSigPrevious, def.HotbarPreviousDescriptor, StringComparison.Ordinal)
               && string.Equals(ctx.HostSigNext, def.HotbarNextDescriptor, StringComparison.Ordinal)
               && string.Equals(ctx.HostSigFire, def.HotbarFireDescriptor, StringComparison.Ordinal);

        private static MappingSource HotbarSource(MenuDefinitionEntry def, HotbarControl control)
        {
            string d = MenuHotbar.ControlDescriptor(def, control);
            return d.Length > 0 ? new MappingSource { Descriptor = d } : null;
        }

        /// <summary>Builds Opens With's inputs for a menu context (#603), or
        /// builds them again after an edit, and returns whether it is set.
        /// The UI thread replaces each field it edits, so reference compares
        /// find every edit and the poll allocates nothing. An edit starts the
        /// press over, an input held then waiting for its release, and resets
        /// a ring's or a grid's state, so the edit never reads as a release
        /// that fires a cell. A hotbar's bar stays as it was.</summary>
        private static bool EnsureMenuOpener(MenuTickContext ctx, MenuDefinitionEntry def)
        {
            if (ctx.OpenSigInitialized
                && ReferenceEquals(ctx.OpenSigDescriptor, def.OpenDescriptor)
                && ReferenceEquals(ctx.OpenSigDevice, def.OpenDeviceGuid)
                && ReferenceEquals(ctx.OpenSigAnd, def.OpenAndDescriptor)
                && ReferenceEquals(ctx.OpenSigAndDevice, def.OpenAndDeviceGuid)
                && ctx.OpenSigThreshold == def.OpenThreshold
                && ctx.OpenSigPress == def.OpenPress)
                return ctx.OpenA != null;
            bool edit = ctx.OpenSigInitialized;
            ctx.OpenSigInitialized = true;
            ctx.OpenSigDescriptor = def.OpenDescriptor;
            ctx.OpenSigDevice = def.OpenDeviceGuid;
            ctx.OpenSigAnd = def.OpenAndDescriptor;
            ctx.OpenSigAndDevice = def.OpenAndDeviceGuid;
            ctx.OpenSigThreshold = def.OpenThreshold;
            ctx.OpenSigPress = def.OpenPress;
            var open = KeyboardMenuDefaults.OpenInput(def);
            int press = open.ThresholdPercent;
            ctx.OpenA = open.IsEmpty ? null : OpenLeg(open.Descriptor, open.DeviceGuid, press);
            ctx.OpenB = open.IsEmpty || !open.HasAnd ? null : OpenLeg(open.AndDescriptor, open.AndDeviceGuid, press);
            if (ctx.IsHotbar) ctx.HostBits = MenuHotbar.HostBits(def);
            else if (edit) ctx.State.Reset();
            return ctx.OpenA != null;
        }

        /// <summary>One input of Opens With, as the Keyboard menu builds its
        /// own (OskSources.Leg): pressed at the press point, let go at 70
        /// percent of it.</summary>
        private static MenuOpenLeg OpenLeg(string descriptor, string device, int press)
        {
            Guid g = Guid.Empty;
            if (!string.IsNullOrWhiteSpace(device) && Guid.TryParse(device.Trim(), out var parsed))
                g = parsed;
            return new MenuOpenLeg
            {
                Src = OskSources.SourceOf(descriptor, press),
                HeldSrc = OskSources.SourceOf(descriptor, OskSources.ReleasePercent(press)),
                Device = g,
                DeviceString = g == Guid.Empty ? null : g.ToString().ToLowerInvariant(),
            };
        }

        /// <summary>One input's press, by the Keyboard menu's rules (LegReads,
        /// LegHeld): an input recorded on a controller reads that controller,
        /// this device's state or, for another controller on the slot, its
        /// latest, and an "(Any Device)" input reads this device when it has
        /// what the input reads (#431).</summary>
        private bool OpenLegHeld(MenuOpenLeg leg, UserDevice ud, CustomInputState state, int slot)
        {
            if (leg?.Src == null) return false;
            var src = leg.Was ? leg.HeldSrc : leg.Src;
            bool held;
            if (leg.Device == Guid.Empty)
                held = HasAxesFor(ud, leg.Src, state)
                       && SourceCoercion.EvaluateForButtonTarget(state, src, KeyboardInput.DefaultThreshold,
                           slot, ud.InstanceGuidString);
            else if (leg.Device == ud.InstanceGuid)
                held = SourceCoercion.EvaluateForButtonTarget(state, src, KeyboardInput.DefaultThreshold,
                    slot, ud.InstanceGuidString);
            else if (Array.IndexOf(GetAssignedSlotsSnapshot(leg.Device), slot) < 0)
                held = false;
            else
            {
                var other = leg.Other;
                if (other == null || !other.IsOnline) leg.Other = other = FindUserDevice(leg.Device);
                var otherState = other != null && other.IsOnline ? other.InputState : null;
                held = otherState != null
                       && SourceCoercion.EvaluateForButtonTarget(otherState, src, KeyboardInput.DefaultThreshold,
                           slot, other.InstanceGuidString);
            }
            leg.Was = held;
            return held;
        }

        /// <summary>The SourceCoercion.MenuItemFiredProvider body: true
        /// while menu <paramref name="menuId"/>'s item
        /// <paramref name="itemIndex"/> is asserted or commit-pulsed on
        /// <paramref name="slotIndex"/>. An empty device guid (preview
        /// contexts) matches any device driving the menu on the slot.
        /// Contexts nobody ticked recently read false, so a deleted menu
        /// can never wedge a row on.</summary>
        internal bool IsMenuItemFired(int slotIndex, string deviceGuid, int menuId, int itemIndex)
        {
            long nowMs = MenuClock.NowMs;
            if (!string.IsNullOrEmpty(deviceGuid) && Guid.TryParse(deviceGuid, out var g))
            {
                if (MenuContexts.TryGetValue((slotIndex, g, menuId), out var ctx)
                    && nowMs - ctx.LastTickMs <= MenuContextStaleMs
                    && MenuEvaluator.IsItemFired(ctx.State, itemIndex, nowMs))
                    return true;
                // A Web Menus phone's tap on a menu scoped to that phone (#471).
                if (IsMenuDirectPressHeld((slotIndex, g, menuId), itemIndex, nowMs))
                    return true;

                // The reader layer folds an empty (any-device) source guid
                // onto whichever device is being evaluated, so a
                // multi-device slot could query the WRONG device's context
                // and lose another controller's fire (audit
                // 2026-07-16). When the menu DEFINITION is any-device, any
                // driving device's context is a legitimate match; contexts
                // only ever exist for devices the definition admits, so
                // this cannot cross-match a scoped menu.
                //
                // A menu scoped to a Web Menus phone (#471) is the exception:
                // the phone reads no "(Any Device)" source while a controller
                // shares its slot, so every pass answers the phone's press. A
                // press is only ever recorded on a menu its phone may fire,
                // so a menu scoped to a controller holds none and still
                // answers that controller's pass alone.
                if (!IsMenuDefinitionAnyDevice(slotIndex, menuId))
                    return IsMenuItemPressedOnPhone(slotIndex, menuId, itemIndex, nowMs, null);
            }

            // A Web Menus phone's tap (#471), from any phone on the slot.
            if (IsMenuItemPressedOnPhone(slotIndex, menuId, itemIndex, nowMs, null)) return true;

            // No live contexts (no menus open anywhere): skip the
            // enumerator allocation. This runs per direct-bound item
            // per poll tick.
            var snap = MenuContextsSnapshot();
            if (snap.Length == 0) return false;

            for (int i = 0; i < snap.Length; i++)
            {
                ref readonly var kv = ref snap[i];
                if (kv.Key.Slot != slotIndex || kv.Key.MenuId != menuId) continue;
                var ctx = kv.Value;
                if (nowMs - ctx.LastTickMs > MenuContextStaleMs) continue;
                if (MenuEvaluator.IsItemFired(ctx.State, itemIndex, nowMs)) return true;
            }
            return false;
        }

        /// <summary>True while item is fired by at least one device that is
        /// NOT in <paramref name="restrictedDevices"/>. The key-injection
        /// lane uses this instead of the slot-wide restriction so a
        /// restricted Remote Link peer only mutes ITS OWN fires, not a
        /// local controller sharing the slot.</summary>
        private bool IsMenuItemFiredByUnrestricted(
            int slotIndex, int menuId, int itemIndex, Guid[] restrictedDevices)
        {
            long nowMs = MenuClock.NowMs;
            if (IsMenuItemPressedOnPhone(slotIndex, menuId, itemIndex, nowMs, restrictedDevices)) return true;
            var snap = MenuContextsSnapshot();
            if (snap.Length == 0) return false;
            for (int i = 0; i < snap.Length; i++)
            {
                ref readonly var kv = ref snap[i];
                if (kv.Key.Slot != slotIndex || kv.Key.MenuId != menuId) continue;
                if (restrictedDevices != null
                    && Array.IndexOf(restrictedDevices, kv.Key.Device) >= 0) continue;
                var ctx = kv.Value;
                if (nowMs - ctx.LastTickMs > MenuContextStaleMs) continue;
                if (MenuEvaluator.IsItemFired(ctx.State, itemIndex, nowMs)) return true;
            }
            return false;
        }

        // ─────────────────────────────────────────────
        //  Web Menus presses (#471)
        //
        //  A phone on the web controller's Web Menus layout fires a cell by
        //  holding its tile. Each tick Step 2 reads the phone's held tiles
        //  (UpdateMenuDirectPresses), keeps those whose menu the phone may
        //  fire, and marks them here per (slot, device, menu). The fired
        //  checks above read these beside the hover contexts, so direct keys,
        //  controller buttons, macro cells and "Menu N Cell K" sources all
        //  answer a tap. Only a tile with an Open Menu puts a menu on the PC
        //  (OpenMenusFromPhone). Any other press is no hover, so the PC overlay
        //  stays hidden for it.
        // ─────────────────────────────────────────────

        /// <summary>One phone's held cells on one menu: bits 0..63, the most
        /// cells the overlay draws, the tick they were last marked, and the
        /// number of the newest press marked here.</summary>
        internal sealed class MenuDirectPress
        {
            public ulong Held;
            public long LastTickMs;
            public long LastSeq;
        }

        internal readonly ConcurrentDictionary<(int Slot, Guid Device, int MenuId), MenuDirectPress>
            MenuDirectPresses = new();

        /// <summary>Per key, the newest press a runtime clear voided. A clear
        /// means the input it held no longer counts, as a hover needs a fresh
        /// gesture after one, so a tile held through a profile switch stays
        /// unfired until the phone presses it again. Press numbers only grow,
        /// so an entry never blocks a later press.</summary>
        private readonly ConcurrentDictionary<(int Slot, Guid Device, int MenuId), long> _voidedDirectPressSeq = new();

        private readonly object _directPressSnapshotLock = new();
        private KeyValuePair<(int Slot, Guid Device, int MenuId), MenuDirectPress>[] _directPressSnapshotCache;
        private readonly System.Collections.Generic.List<(int Slot, int MenuId, int Cell, long Seq)> _directPressScratch = new();
        private readonly System.Collections.Generic.List<((int Slot, Guid Device, int MenuId) Key, ulong Bits, long Seq)>
            _directPressMarks = new();

        /// <summary>Cached array of the press entries, rebuilt only when the
        /// SET changes, the MenuContextsSnapshot shape: the fired checks run
        /// per direct-bound item per tick and must not allocate.</summary>
        private KeyValuePair<(int Slot, Guid Device, int MenuId), MenuDirectPress>[] MenuDirectPressSnapshot()
        {
            lock (_directPressSnapshotLock)
            {
                var cached = _directPressSnapshotCache;
                if (cached != null) return cached;
                var a = new KeyValuePair<(int Slot, Guid Device, int MenuId), MenuDirectPress>[MenuDirectPresses.Count];
                int n = 0;
                foreach (var kv in MenuDirectPresses)
                {
                    if (n >= a.Length) break;
                    a[n++] = kv;
                }
                if (n != a.Length) Array.Resize(ref a, n);
                _directPressSnapshotCache = a;
                return a;
            }
        }

        private void InvalidateMenuDirectPressSnapshot()
        {
            lock (_directPressSnapshotLock) _directPressSnapshotCache = null;
        }

        private void RemoveMenuDirectPresses(Func<(int Slot, Guid Device, int MenuId), bool> match)
        {
            bool removed = false;
            foreach (var kv in MenuDirectPresses)
            {
                if (!match(kv.Key) || !MenuDirectPresses.TryRemove(kv.Key, out var press)) continue;
                removed = true;
                // The phone still reports a tile it holds, and the next tick
                // would mark it again. Void that press and every older one.
                long seq = press.LastSeq;
                if (press.Held != 0 && seq > 0)
                    _voidedDirectPressSeq.AddOrUpdate(kv.Key, seq, (_, old) => Math.Max(old, seq));
            }
            if (removed) InvalidateMenuDirectPressSnapshot();
        }

        private bool IsMenuDirectPressHeld((int Slot, Guid Device, int MenuId) key, int itemIndex, long nowMs)
            => itemIndex >= 0 && itemIndex < 64
               && MenuDirectPresses.TryGetValue(key, out var press)
               && nowMs - press.LastTickMs <= MenuContextStaleMs
               && (press.Held & (1UL << itemIndex)) != 0;

        /// <summary>True while any phone on the slot, other than one in
        /// <paramref name="excluded"/>, holds the cell.</summary>
        private bool IsMenuItemPressedOnPhone(int slotIndex, int menuId, int itemIndex, long nowMs, Guid[] excluded)
        {
            if (itemIndex < 0 || itemIndex >= 64) return false;
            // The cached array, as the context readers use, never IsEmpty:
            // ConcurrentDictionary.IsEmpty takes every internal lock when the
            // dictionary is empty, the usual state on this per-item, per-tick
            // path.
            var snap = MenuDirectPressSnapshot();
            if (snap.Length == 0) return false;
            ulong bit = 1UL << itemIndex;
            for (int i = 0; i < snap.Length; i++)
            {
                ref readonly var kv = ref snap[i];
                if (kv.Key.Slot != slotIndex || kv.Key.MenuId != menuId) continue;
                if (excluded != null && Array.IndexOf(excluded, kv.Key.Device) >= 0) continue;
                var press = kv.Value;
                if (nowMs - press.LastTickMs <= MenuContextStaleMs && (press.Held & bit) != 0) return true;
            }
            return false;
        }

        /// <summary>Whether a phone may fire this menu (#471): enabled, a
        /// Touch Grid marked Show on Web Controller, and scoped to any device
        /// or to this phone. The Web Menus snapshot offers the same set, so
        /// the page never shows a tile the engine refuses.</summary>
        internal static bool IsWebMenuFireable(MenuDefinitionEntry def, string deviceGuid)
            => def != null && def.Enabled && def.Kind == MenuKind.Grid && def.ShowOnWebController
               && (string.IsNullOrEmpty(def.DeviceGuid)
                   || string.Equals(def.DeviceGuid, deviceGuid, StringComparison.OrdinalIgnoreCase));

        /// <summary>The menu layer gate UpdateMenuContexts applies: Any Layer
        /// and Base always, a named layer only while it is the engaged one.</summary>
        internal static bool IsMenuLayerOpen(int slot, MappingSet set, MenuDefinitionEntry def)
        {
            string mask = def?.LayerMask ?? "";
            if (mask.Length == 0 || mask == "Base") return true;
            return string.Equals(GetEngagedLayerMask(slot, set), mask, StringComparison.Ordinal);
        }

        private static MenuDefinitionEntry FindMenu(MappingSet set, int menuId) => MenuLinks.Find(set?.Menus, menuId);

        /// <summary>Marks this phone's held tiles for the tick (#471). Runs on
        /// the poll thread from Step 2, beside UpdateMenuContexts. A tile
        /// counts when the phone is on the slot, the menu is fireable and its
        /// layer open, the cell is inside the grid, and no runtime clear voided
        /// its press. Each of this phone's masks is rebuilt and written once,
        /// so a release, or a menu that stopped qualifying, stops firing on
        /// this tick, and a reader on another thread never sees a mask halfway
        /// rebuilt.</summary>
        internal void UpdateMenuDirectPresses(Engine.Data.UserDevice ud, WebControllerDevice web)
        {
            if (ud == null || web == null) return;
            long nowMs = MenuClock.NowMs;
            var held = _directPressScratch;
            held.Clear();
            web.ReadMenuPresses(nowMs, MenuEvaluator.CommitPulseMs, held);

            Guid device = ud.InstanceGuid;
            var marks = _directPressMarks;
            marks.Clear();
            var sets = SettingsManager.SlotMappingSets;
            if (held.Count > 0 && sets != null)
            {
                int[] assigned = GetAssignedSlotsSnapshot(device);
                string deviceGuid = ud.InstanceGuidString;
                for (int i = 0; i < held.Count; i++)
                {
                    var (slot, menuId, cell, seq) = held[i];
                    if (slot < 0 || slot >= sets.Length || Array.IndexOf(assigned, slot) < 0) continue;
                    var set = sets[slot];
                    var def = FindMenu(set, menuId);
                    if (!IsWebMenuFireable(def, deviceGuid)) continue;
                    if (cell < 0 || cell >= Math.Min(def.CellCount, 64)) continue;
                    if (!IsMenuLayerOpen(slot, set, def)) continue;

                    var key = (slot, device, menuId);
                    if (_voidedDirectPressSeq.TryGetValue(key, out long voided) && seq <= voided) continue;
                    ulong bit = 1UL << cell;
                    int m = 0;
                    while (m < marks.Count && marks[m].Key != key) m++;
                    if (m == marks.Count) marks.Add((key, bit, seq));
                    else marks[m] = (key, marks[m].Bits | bit, Math.Max(marks[m].Seq, seq));
                }
            }

            for (int m = 0; m < marks.Count; m++)
            {
                var (key, bits, seq) = marks[m];
                if (!MenuDirectPresses.TryGetValue(key, out var press))
                {
                    press = new MenuDirectPress();
                    MenuDirectPresses[key] = press;
                    InvalidateMenuDirectPressSnapshot();
                }
                if (seq > press.LastSeq) press.LastSeq = seq;
                press.LastTickMs = nowMs;
                ulong pressed = bits & ~press.Held;
                press.Held = bits;
                if (pressed != 0) OpenMenusFromPhone(key.Slot, sets[key.Slot], key.MenuId, pressed, ud.InstanceGuidString, nowMs);
            }

            // This phone's other entries hold nothing now.
            var snap = MenuDirectPressSnapshot();
            for (int i = 0; i < snap.Length; i++)
            {
                var kv = snap[i];
                if (kv.Key.Device != device || kv.Value.Held == 0) continue;
                bool marked = false;
                for (int m = 0; m < marks.Count && !marked; m++) marked = marks[m].Key == kv.Key;
                if (!marked) kv.Value.Held = 0;
            }
        }

        /// <summary>True when slot's menu {menuId} exists with an empty
        /// DeviceGuid (the any-device form).</summary>
        private static bool IsMenuDefinitionAnyDevice(int slotIndex, int menuId)
        {
            var sets = SettingsManager.SlotMappingSets;
            if (sets == null || slotIndex < 0 || slotIndex >= sets.Length) return false;
            var menus = sets[slotIndex]?.Menus;
            if (menus == null) return false;
            for (int i = 0; i < menus.Count; i++)
            {
                MenuDefinitionEntry def;
                try { def = menus[i]; } catch { break; }
                if (def != null && def.MenuId == menuId)
                    return string.IsNullOrEmpty(def.DeviceGuid);
            }
            return false;
        }

        /// <summary>Step 4b leg: delivers the DIRECT bindings of fired menu
        /// items (hand-authored keys / VC buttons). Keys join the ToggleKey
        /// desired-set reconcile, so a Click-held item holds its key and a
        /// commit pulse taps it, with the release edge guaranteed by the
        /// same diff that releases latches. VC buttons OR into the slot's
        /// combined output exactly like a macro ButtonPress: the Xbox mask
        /// on Xbox / PlayStation slots (the Sony packer translates it), the
        /// 1-based ExtendedButton number as a raw button-word bit on
        /// Extended slots (the macro CustomButtonWords shape,
        /// ApplyMacroLatchesRaw). Called by EvaluateMacros before
        /// ReconcileLatchedKeys, after Step 4 combined both output states.
        /// Imported Workshop items carry no direct bindings (their cells
        /// ride rows / macros), so this pass is hand-author-only by
        /// construction.</summary>
        private void CollectMenuDirectOutputs()
        {
            var sets = SettingsManager.SlotMappingSets;
            if (sets == null) return;

            // Per-DEVICE restriction for the key lane: gating on
            // IsSlotRestricted suppressed a local controller's keyboard
            // cells merely because a restricted peer shared the slot,
            // breaking many-device independence (audit 2026-07-16).
            Guid[] restrictedDevices = RestrictedSnapshot();
            long nowMs = MenuClock.NowMs;

            for (int slot = 0; slot < MaxPads && slot < sets.Length; slot++)
            {
                var menus = sets[slot]?.Menus;
                if (menus == null || menus.Count == 0) continue;
                bool extended = SlotRawHidSurface[slot];
                uint[] extButtons = extended ? CombinedRawHidStates[slot].Buttons : null;
                ushort orMask = 0;

                for (int i = 0; i < menus.Count; i++)
                {
                    MenuDefinitionEntry def;
                    try { def = menus[i]; } catch { break; }
                    if (def?.Items == null || !def.Enabled) continue;

                    for (int k = 0; k < def.Items.Count; k++)
                    {
                        MenuItemDefinition item;
                        try { item = def.Items[k]; } catch { break; }
                        if (item == null) continue;

                        // #390 macro cells: stamp the named macro while
                        // this cell is fired. This walk runs BEFORE the
                        // slot evaluators, which read a CURRENT stamp as
                        // an additional trigger source, so the macro's
                        // own trigger mode governs the semantics. A name
                        // the slot's macros do not declare is an inert
                        // no-op, the #377 stale-mask convention. First
                        // name match wins, the evaluator's own order.
                        if (!string.IsNullOrEmpty(item.MacroName)
                            && IsMenuItemFired(slot, null, def.MenuId, item.Index))
                        {
                            var slotMacros = MacroSnapshots[slot];
                            if (slotMacros != null)
                            {
                                for (int m = 0; m < slotMacros.Length; m++)
                                {
                                    var mac = slotMacros[m];
                                    if (mac != null && string.Equals(
                                        mac.Name, item.MacroName, StringComparison.OrdinalIgnoreCase))
                                    {
                                        // DC20: a commit the layer ending made
                                        // carries that layer to the macro gate.
                                        // A second cell this pass keeps it.
                                        string exitLayer = LayerExitCommitLayer(slot, def.MenuId, item.Index, nowMs);
                                        if (mac.MenuTriggerTick != MacroPassTick || exitLayer != null)
                                            mac.MenuTriggerExitLayer = exitLayer;
                                        mac.MenuTriggerTick = MacroPassTick;
                                        break;
                                    }
                                }
                            }
                        }

                        if (item.VirtualKey <= 0 && item.XboxButtons == 0 && item.ExtendedButton <= 0)
                            continue;
                        if (!IsMenuItemFired(slot, null, def.MenuId, item.Index)) continue;
                        // A controller that is turned off sends nothing, so
                        // its cells hold no key. The rest of the cell goes
                        // on: the macro it starts, or one that its button
                        // triggers, may turn the controller on again.
                        if (item.VirtualKey > 0 && SettingsManager.SlotEnabled[slot]
                            && IsMenuItemFiredByUnrestricted(slot, def.MenuId, item.Index, restrictedDevices))
                            DesireLatchedKey((ushort)item.VirtualKey, SlotMacroCauses[slot]);

                        // Cross-type equivalence (MacroButtonNames.
                        // NumberedMaskOrder): a slot's output-type switch
                        // must not strand an authored binding, so a lone
                        // Xbox mask still fires on an Extended slot as its
                        // numbered equivalent and a lone raw number 1..11
                        // still fires on a mask slot as its button.
                        if (extended)
                        {
                            int number = item.ExtendedButton > 0
                                ? item.ExtendedButton
                                : ViewModels.MacroButtonNames.NumberFromMask(item.XboxButtons);
                            if (extButtons != null && number > 0)
                            {
                                int n = number - 1;
                                int w = n >> 5;
                                if (w < extButtons.Length)
                                    extButtons[w] |= 1u << (n & 31);
                            }
                        }
                        else
                        {
                            ushort mask = item.XboxButtons != 0
                                ? (ushort)item.XboxButtons
                                : ViewModels.MacroButtonNames.MaskFromNumber(item.ExtendedButton);
                            orMask |= mask;
                        }
                    }
                }

                if (orMask != 0 && !extended)
                    CombinedOutputStates[slot].Buttons |= orMask;
            }
        }
    }
}
