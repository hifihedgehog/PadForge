<!-- https://padforge.org/docs/guides/menus/ as PadForge's skill carries it, from padforge.org's wiki/guides/menus.md. -->
# Menus

*Turn a stick, a touchpad, the D-pad, the face buttons or any two recorded axes into an on-screen ring, grid or hotbar of commands, or open the On-Screen Keyboard.*

<!-- SCREENSHOT: pad-menus -->
![The Macros & Menus section listing three menus, Combat Wheel, Text Chat and Ability Bar, with Combat Wheel selected and its cells in the editor](https://padforge.org/docs/images/pad-menus.png)

A menu puts a set of commands on an input surface. Engage the surface and a ring or grid appears on screen. Point at a cell and it highlights. Depending on the fire mode, the cell's binding fires on click, on release, or the whole time it is hovered. Configs imported from the [Steam Workshop](https://padforge.org/docs/guides/steam-workshop-import/) bring their radial menus, touch menus and hotbars along.

Each slot has its own menu list. Open a controller, go to its **Macros & Menus** section, and click the **+** beside **Menus** (**New Menu**). The selected menu's **More** button holds **Duplicate**, **Remove Last Cell** and **Remove**, and its **Enabled** switch turns it off without deleting it.

<figure class="pf-video">
<video controls playsinline preload="none" width="1920" height="1080"
       poster="/assets/video/padforge-tutorial-shift-layers-and-menus-poster.jpg?v=3"
       aria-label="Video: a shift layer and a radial menu, recorded live in PadForge 7.0.0">
<source src="https://padforge.org/assets/video/padforge-tutorial-shift-layers-and-menus.mp4?v=3" type="video/mp4">
<track kind="captions" srclang="en" label="English" src="https://padforge.org/assets/video/padforge-tutorial-shift-layers-and-menus.vtt?v=3" default>
</video>
<figcaption>A Pit Stop shift layer held on the left shoulder that falls through to Base, then a four-cell radial menu on the right stick whose first cell, Map, presses Back, recorded live in PadForge 7.0.0 in 1 minute 28 seconds. The DualSense was simulated, and a script pressed its shoulder button and moved its stick. No game ran during the take. The narration is a generated voice, with English captions. The Sonic the Hedgehog theme's picture: Sonic on Kronos Island, a frame of the Sonic Frontiers trailer from SEGA's own YouTube channel, CC BY 3.0, found on Wikimedia Commons. The Sonic the Hedgehog logo is a trademark of SEGA. <a href="https://padforge.org/assets/video/padforge-tutorial-shift-layers-and-menus-transcript.txt?v=3">Read the transcript</a>.</figcaption>
</figure>

---

## Style

| Style | How cells are picked |
|---|---|
| **Radial Ring** | By direction. The ring splits into equal wedges, straight up is the first cell, and the wedges run clockwise. Works best on a stick. A radial menu can also carry a **Center Cell**, selected while the stick rests inside the engage deadzone. |
| **Touch Grid** | By position. Cells lay out on a near-square grid, wider than tall (4 cells make 2×2, 12 make 4×3), and your touch point picks the cell under it. Works best on a touchpad. |
| **Keyboard** | No cells. It types the keys of the Windows layout in use. See [On-Screen Keyboard](https://padforge.org/docs/features/on-screen-keyboard/). |
| **Hotbar** | By stepping. A row of cells, shown, stepped along and fired by four controls of its own. See [Hotbar](#hotbar). |

---

## Opens With

A **Radial Ring** or a **Touch Grid** opens with **Opens With**: any input on the controllers assigned to the slot, a touchpad gesture or a menu cell included, or two held together, picked from its list or recorded with its Record button. It is the row a [Keyboard](https://padforge.org/docs/features/on-screen-keyboard/) menu opens with. **Opens On** then sets the press that opens and closes the menu: **On Press** (the default), **On Release**, **While Held**, **On Long Press**, **On Short Press**, **On Double Press**, **On Triple Press** or **On Single Press**. **While Held** shows the menu while the input is held and closes it on release. Every other choice opens the menu on one press and closes it on the next. **Opens On** appears once **Opens With** is set. **On Long Press** and **On Short Press** add a **Hold Time** (500 ms unless set), and the three counted presses add a **Press Window** (442 ms unless set), each from 50 to 10,000 ms.

**Opens With** and **Opens On** are saved with the menu in every style. An input picked on **(Any Device)** is one input for the whole slot: a press on one of the slot's controllers opens the menu, and a press on another closes it.

With **Opens With** set, **Steer With** only moves the highlight, so a stick that turns the camera never opens the menu. The menu runs as one a layer holds open does (see [Menus and shift layers](#menus-and-shift-layers)): **On Touch Release** fires when the stick comes back inside the deadzone or the finger lifts, and the menu stays open. Closing the menu with the stick still pushed fires the highlighted cell. **Steer With** keeps its own mappings while the menu is open. A menu on a named layer opens only in that layer, and leaving the layer closes it.

While **Opens With** is empty, the line under the picker says what opens the menu: pushing the stick, pressing the D-pad or the face buttons, or touching the touchpad. On a menu that a layer holds open, the line reads **Layer Holds the Menu Open**.

The line can also name another menu, as in **A cell of Combat Wheel opens the menu**. That happens when an [Open Menu](#open-menu-cells) cell of Combat Wheel leads to this one, and the two have the same **Steer With** or are held open by one layer. This menu then waits for that cell. Neither its **Steer With** input nor the layer opens it.

### Steer With

The **Steer With** picker sets the input that moves the highlight. When the line under **Opens With** says so, that input opens the menu too. The picker reads the physical controllers assigned to the slot, never the virtual controller's layout. The cell bindings below are what the menu outputs. A Record button next to the picker captures the host from a live input, and a reset restores the default (**Right Stick**). On a **Hotbar** this picker reads **Opens With**, since its four directions fill the bar's empty controls.

| Host | How it engages |
|---|---|
| **Left Stick** / **Right Stick** | When the stick leaves the **Engage Deadzone** (default 25). |
| **D-Pad** / **Face Buttons** | On a press of one of the four directions. The face buttons count by position: Y up, A down, X left, B right. On a **Radial Ring** the press points at the cell in that direction, two held together point between, and the press itself is the click unless a **Click Input** is recorded. On a **Touch Grid** the presses step through the cells instead, Right or Down forward and Left or Up back, stopping at either end, and each newly selected cell fires once, without **Fire Mode** or **Click Input**. |
| **Touchpad 1** and **Touchpad 2** | On touch. A **Pad Half** picker (**Whole Pad**, **Left Half**, **Right Half**) narrows the menu to half the pad, so one pad can carry two menus. |
| **Custom Axes** | Record any two axes as **Steer X** and **Steer Y**, then push past the deadzone like a stick. This is how joysticks, wheels, and other non-gamepad devices host menus. |

### Click Input

**Click Input** sets the button the **On Click** and **On Click Release** fire modes read, recordable from any assigned device. Left empty it shows **(Host Default)**: the stick click for a stick host, the trackpad click for a touchpad. A **Custom Axes** host has no default click, so record one before using those two fire modes.

---

## Fire Mode

| Mode | When a cell fires |
|---|---|
| **On Click** (default) | The hovered cell's binding holds the whole time the host surface is clicked. |
| **On Click Release** | The hovered cell fires once when the click releases. |
| **On Touch Release** | The last hovered cell fires once when you let go: the finger lifts, or the stick returns inside the deadzone. Letting go with nothing hovered dismisses the menu without firing. |
| **While Hovered** | The hovered cell is active the entire time it is hovered. No click needed. |

---

## Hotbar

The **Hotbar** style is a single row of cells, run by four controls.

<!-- SCREENSHOT: pad-menus-hotbar -->
![The Macros & Menus section with the Ability Bar menu selected, its Style set to Hotbar](https://padforge.org/docs/images/pad-menus-hotbar.png)

| Control | What it does |
|---|---|
| **Show or Hide** | Shows the bar, and hides it on the next press. A bar hidden this way opens on its middle cell next time. It takes any input, or two held together. |
| **Previous** | Selects the cell to the left, skipping cells with nothing set. |
| **Next** | Selects the cell to the right, skipping cells with nothing set. |
| **Fire** | Fires the selected cell, as **Fire Mode** says. |

**Previous** and **Next** act only while the bar is shown. When both are pressed at the same moment, **Previous** wins. The bar opens on its middle cell: Cell 3 of a bar of six, Cell 2 of five.

**Previous**, **Next** and **Fire** each take any button on the slot's devices, picked from its list or recorded, and **Show or Hide** takes any input or two held together, the way **Opens With** does on a ring. A control left empty shows **(Host Default)** and takes the **Opens With** direction: down for **Show or Hide**, left for **Previous**, right for **Next**, up for **Fire**.

| Opens With | The four directions |
|---|---|
| **D-Pad** | D-pad down, left, right and up. |
| **Face Buttons** | A, X, B and Y, by position. |
| **Left Stick** / **Right Stick** | The stick pushed into the 90-degree span around each direction, past the **Engage Deadzone**. |
| **Touchpad 1** / **Touchpad 2** | The finger in the same spans, past the **Engage Deadzone**, only while the pad is clicked. **Pad Half** narrows it to one half. |
| **Custom Axes** | None. Empty controls show **(Not Set)** and read nothing, so record all four. When a cell of another menu opens the bar, an empty **Show or Hide** names that menu. |

Switching a menu to **Hotbar** sets its **Engage Deadzone** to 61 when it still holds the ring default of 25. A stick or touchpad direction engages 1.25 points past the deadzone and lets go 1.25 points below it.

| Switch | Default | When on |
|---|---|---|
| **Wrap Around** | Off | Stepping past the last cell goes to the first, and back. Off, the selection stops at either end. |
| **Hide After Firing** | On | **Fire** hides the bar. Off, the bar stays up and the same cell can fire again. |
| **Re-Center Each Time** | On | While the bar is hidden, the selection goes back to the middle cell. Off, a bar that **Fire** hid opens on the cell it fired. |

**Fire Mode** reads differently on a hotbar. A short tap holds the cell for 1/30 of a second.

| Mode | When a cell fires |
|---|---|
| **On Click** (default) | **Fire** presses the selected cell and holds it while **Fire** is held. With **Hide After Firing** on, the press is a short tap. |
| **On Click Release** | The selected cell fires once, as a short tap, when **Fire** is released. With **Hide After Firing** on, it fires as soon as **Fire** hides the bar. |
| **On Touch Release** | A cell fires once, as a short tap, when **Fire** hides the bar with **Hide After Firing** on. With **Re-Center Each Time** on, the middle cell is the one that fires. Hiding the bar with **Show or Hide** fires nothing. |
| **While Hovered** | The selected cell is held the whole time the bar is shown. Stepping lets go of one cell and holds the next, 1/30 of a second later. |

A hotbar has no **Click Input** or **Layer Holds the Menu Open** row. Its **Layer** still applies: while the layer is closed the bar is hidden and fires nothing, and it starts over hidden when the layer opens again. The overlay draws the bar as one row at the menu's place on screen, with the selected cell highlighted. A hotbar from a [Steam Workshop](https://padforge.org/docs/guides/steam-workshop-import/) config imports as this style, with its cells, its three switches and its place near the bottom of the screen.

---

## Cells

**Add Cell** under the cell list adds a cell, **Remove Last Cell** in the menu's **More** menu takes the last one off, and the reset beside **Add Cell** puts the count back. A menu carries 1 to 20 cells. For a radial menu that is the ring count, with the optional **Center Cell** on top. Each cell has:

- A **Name**, shown on the overlay. A cell without a name shows what it does there: the key, the controller button, the macro or the menu it opens. A cell with an icon and no name shows the icon alone.
- An **Action**: **None**, a **Keyboard Key**, a **Controller Button**, a **Macro**, or **Open Menu**.
- An optional icon, set with the icon button on the row. See [Cell icons](#cell-icons).

**Controller Button** speaks the slot's own lettering: Xbox letters on an Xbox slot, DualShock symbols on a PlayStation slot, Nintendo letters on a Nintendo slot, and the custom layout's numbered buttons on an Extended slot. Keyboard + Mouse, MIDI, and VR slots have no controller buttons to press, so the choice is not offered there, and a button binding left behind by a slot-type switch shows as **Controller Button (not on this slot type)**.

### Macro cells

**Macro** fires one of the slot's [macros](macros.md) by name. The choice appears once the slot has at least one macro, and picking it preselects the first one.

![A menu cell bound to a macro](https://padforge.org/docs/images/menu-macro-cell.png)

The cell is an extra trigger for the macro rather than a copy of it, so the macro's own fire mode decides what happens: a **While Held** macro runs for as long as an On Click cell is held, and a one-shot mode sees the cell's fire as one press. The macro's **Layer** scope and the rest of its settings apply unchanged. A macro with no trigger of its own can be driven entirely from cells.

Renaming the macro updates every cell that names it. A cell whose macro no longer exists shows as **`<name>` (no such macro)** in the picker and does nothing until you pick another. Macro names on a slot are not unique. When two share a name, the cell fires the first.

### Open Menu cells

**Open Menu** makes a cell open another menu of the slot in place of the one you are in. One ring on the right stick can lead to a ring of weapons, a ring of emotes and the [On-Screen Keyboard](https://padforge.org/docs/features/on-screen-keyboard/).

1. Make the menu to open. Click the **+** beside **Menus** (**New Menu**), give the menu a name and fill its cells.
2. In the **Menus** list, pick the menu that should lead to it, and pick one of its cells.
3. Set the cell's **Action** to **Open Menu**. The choice appears once the slot has a second menu.
4. Pick the menu to open in the box beside **Action**.
5. Give the cell a **Name** if the overlay should show another one than the menu's.

<!-- SCREENSHOT: menu-open-menu-cell -->
![A menu's editor in PadForge with one cell set to Open Menu](https://padforge.org/docs/images/menu-open-menu-cell.png)

One stick can run both menus. Give them the same **Steer With** and leave **Opens With** empty on both. A push opens the first menu, and its cell opens the second, which stays on screen with nothing held. Your next push picks a cell there, and letting go closes the menu. With **Fire Mode** on **On Touch Release** in both rings, that takes two flicks of the stick. A second menu with a different **Steer With** also opens by that input, without the cell. The first menu then stays open.

The cell acts when the **Fire Mode** of its menu fires it, once per press. On **While Hovered** that is the moment the cell is highlighted. On a Touch Grid steered with the D-pad or the face buttons it is the step onto the cell, so put such a cell last. [Mapping rows and macro triggers](#cells-as-sources) that read the cell see the press as well.

Whatever you hold when the new menu opens, a stick, a finger or a button, does nothing in that menu until you let it go.

| The menu you opened | What closes it |
|---|---|
| A ring or a grid with an empty **Opens With** | Letting go after your next push, touch or press. |
| A ring or a grid with **Opens With** set | **Opens With**, pressed the way **Opens On** says. Its cells fire and it stays open until then. For **While Held**, press that input and let it go. |
| A ring or a grid with **Layer Holds the Menu Open** on | The end of its layer, whatever its **Opens With** is. |
| A **Hotbar** | **Show or Hide**, or **Fire** while **Hide After Firing** is on. The bar shows on the controller whose cell fired. |
| A **Keyboard** | What closes the On-Screen Keyboard any other time. See [Opening and closing](https://padforge.org/docs/features/on-screen-keyboard/#opening-and-closing). |

A ring, a grid or a hotbar on a named **Layer** also closes when that layer ends. A Touch Grid steered with the D-pad or the face buttons closes after one step when **Open Menu** opened it. Set its **Opens With** to keep it open for more steps.

Menus do not stack. **Open Menu** closes every other menu that is open on the slot, and PadForge does not remember which one you came from. For a way back, give the second menu an **Open Menu** cell that opens the first. A ring, a grid or a hotbar that opens by its **Opens With**, its **Show or Hide** or its layer closes the open menus whose **Open Menu** cells lead to it, and those that its own cells lead to. When one press would open two such menus, only the one whose cells lead to the other opens. When they lead to each other, that is the one that stands first in the **Menus** list. A push on a **Steer With** that both have follows the same rule.

The cell opens nothing, and the menu you are in goes on as after any other cell, when:

- the other menu was removed. The box then reads, for example, **Menu 3 (no such menu)**.
- its **Enabled** switch is off.
- it is on a named **Layer** that is not active.
- no connected controller on the slot has the stick, touchpad or buttons it is steered with. A Keyboard needs none.
- it is a Keyboard, and a [Remote Link](remote-link.md) peer whose devices are restricted feeds the slot.

Renaming a menu updates every cell that opens it. A macro can open a menu too, with the [Open Menu](macros.md#open-menu) action.

### Cells as sources

Every cell also fires as a menu-item source, pickable in [Mappings](../features/mappings.md) rows and macro triggers as entries like **Menu 1 Cell 3**. The picker shows each cell's own number. A Radial Ring's cells count from 1, and its **Center Cell**, headed **Center** in the cell list, is **Cell 0** in a picker. A Touch Grid's and a Hotbar's cells count from 0. A cell set to **None** still fires this way, so a cell can do real work with no direct binding. A cell driven through a mapping row or macro shows **Used by a mapping or macro** in its binding picker while it has no direct binding of its own.

A menu imported from the Steam Workshop can carry richer cell behavior (key combos, layer switches, macros). Those arrive wired through the profile's mapping rows and macros automatically, so the cell fires whatever the config authored even though the cell row here shows no direct binding.

---

## Cell icons

Each cell row carries an icon button (tooltip: **Choose this cell’s icon: an emoji, an entry from an icon package, or an image file.**). It opens a picker under the button, and every choice in it is drawn as itself.

<!-- SCREENSHOT: icon-picker -->
![The icon picker on its Emoji tab. Menu cells and shift layers open the same picker.](https://padforge.org/docs/images/icon-picker.png)

- **Emoji** lists the emoji by category, the same catalog the [Shift Layer](shift-layers.md) window uses.
- **Images** shows the pictures in every added icon package, grouped by package. **Browse Files…** at its foot opens a file browser.

**No Icon** at the bottom of the picker clears the icon. The icon the cell holds now is marked, and the picker opens on its tab and its emoji category. A pick closes the picker, and so does a click anywhere else or Escape. Tab moves through the picker. The cell row shows the icon the cell carries.

The file browser accepts:

- A loose image file: `.png`, `.jpg`, `.jpeg`, `.bmp`, or `.gif`. A file kept under PadForge's own folder is stored by relative path, so the pair travels together. One directly beside `PadForge.exe` is stored as `.\name.png`.
- A `.pficons` package. Picking one adds it to the list below. A package with a single image binds it right away, and one with several opens the picker again on that package's pictures.

On the overlay the icon draws at the center of the cell, 30 pixels tall at the menu's normal size. An emoji fills the same box. WPF, which draws the overlay, has no color emoji, so on the PC an emoji draws in one color, the label's, and takes the hover color with the label. The phone's [Web Menus](web-controller.md#web-menus) page draws it in color. The **Icon Size** slider beside the cell's small icon preview scales that cell's icon on its own, from 25% to 200% of the menu's normal icon size, so one cell can read louder than its neighbors. On a Touch Grid with labels shown, an icon above about 120% makes every row of the grid taller to fit it. The slider appears only once the cell has an icon, and clearing the icon puts the size back to 100%. With **Show Labels** on, the icon sits above the label. An icon that cannot be found (a removed package, a moved file) falls back to the label alone. Menus imported from the Steam Workshop keep their Steam icon names and draw them from the local Steam client's art as before.

### Icon packages

![The Icon Packages card under the menus](https://padforge.org/docs/images/menu-icon-packs.png)

An icon package is one zip file of images with the `.pficons` extension. PadForge reads straight from the file and never unpacks it. Keep packages next to `PadForge.exe` to stay portable.

The **Icon Packages** card, folded to one line under the menu editor in the **Macros & Menus** section, manages them:

| Button | What it does |
|---|---|
| **Add Package…** | Add an existing `.pficons` file to the list. |
| **Create Package…** | Pick image files and save them as a new `.pficons` package. The new package is added at once. |
| **Remove** | Remove the selected package from the list. The file is not deleted. |

A package's name comes from a `manifest.json` inside the zip (`{"name": "..."}`) when one exists, otherwise from the file name. A second package with the same name is listed as `name (2)`. A cell remembers its icon as `package/entry`, so a profile shared with someone who has the same package finds the icon on their machine.

Exporting a profile as a `.pfprofile` bundles every icon package its menus reference, the same way it bundles sound packages. Importing lands them beside `PadForge.exe`, reuses a byte-identical copy already there, renames on a name clash, and rewrites the profile's icon references to whatever name the package registered under.

---

## The overlay

While a menu is engaged, a click-through overlay draws the ring or grid at the configured spot on the monitor of the window in front, the game's, with the hovered cell highlighted in PadForge's ember accent. It never steals focus from the game.

Per-menu appearance controls: **Show Labels**, **Screen Position X** and **Screen Position Y** (in percent, default centered), **Size** (10% to 400%), and **Opacity** (5% to 100%, default 90%). With **Show Labels** off, the cells show their icons and no text.

The overlay itself is optional. The **Overlays** page under **Extras** carries a **Menu Overlay** switch, on by default. Turn it off and menus still hover and fire, just without the picture, which suits layouts you know by muscle memory. One menu shows at a time: the first one engaged wins until it disengages. A menu that opens [in place of another](#open-menu-cells) takes over at once. A menu open on another slot keeps the screen until it closes.

---

## On a phone

A Touch Grid menu can also appear on a phone. Turn on **Show on Web Controller** (tooltip: **Shows this menu as a page of the web controller’s Web Menus layout, where a tap on a tile fires its cell.**) and the menu becomes a page of tiles on every phone that runs the web controller's [Web Menus](web-controller.md#web-menus) layout and is assigned to this slot. A tap fires the cell the way the overlay does, mapping rows, macro triggers, and shift layers that read the cell included, and the overlay stays hidden for it. A tile whose cell is set to **Open Menu** turns the phone to the other menu's page when the phone shows that menu, and opens any other menu on the PC.

The switch appears on Touch Grid menus. A menu switched to Radial Ring keeps showing it while it is on, so it can be turned off there or by its reset. The menu's **Layer** and device scope apply on the phone too: a menu scoped to another controller, or to a shift layer that is not active, stays off the phone.

---

## Menus and shift layers

Each menu carries a **Layer** picker naming the [shift layer](shift-layers.md) that permits it. **Any Layer** is the default and the menu is always available. **Base** also allows the menu under other active layers. A named layer permits the menu only while that layer is the active one.

**Layer Holds the Menu Open** changes how the menu opens. Without it, a menu opens by its [Opens With](#opens-with) input, or, while that is empty, the way the line under it says. With this on, the named layer opens it: the menu appears the moment the layer goes active and stays up for as long as it is held, and **Steer With** moves the highlight while it is open. That input is read from the controllers assigned to the slot, and what each cell fires still comes from the cell's own binding. **Any Layer** and **Base** open the menu the way its [Opens With](#opens-with) rows set, so the toggle only does something on a named layer.

An [Open Menu](#open-menu-cells) cell or macro action can put another menu in the place of the one the layer holds open. The closed menu stays closed until you enter the layer again, or until a cell or a macro opens it. Where a layer holds two menus open and a cell of one leads to the other, the layer opens only the one with the cell.

The fire modes read a little differently in this mode. **On Click** holds the highlighted cell's binding while the click input is held, and a highlighted radial center can fire with the stick at rest. **On Click Release** fires once when the click input releases, falling back to the previous selection if the surface releases in the same instant. **On Touch Release** fires when you lift off or return inside the engage deadzone while the menu stays open, and leaving the layer also commits a selection still being steered.

A menu imported from a Steam config that lived on an action layer engages only while that layer is held. Releasing the layer counts as letting go, so an On Touch Release menu commits its hovered cell right there. If that is an [Open Menu](#open-menu-cells) cell, it opens a menu on **Any Layer** or **Base**, but not one on the layer that ended.

The row reset restores **Any Layer** and turns layer-held opening off.

---

## Reset buttons

Every setting row of a menu carries a per-field reset, and the overlay settings share **Reset Menu Geometry**.

---

## Related pages

- [On-Screen Keyboard](https://padforge.org/docs/features/on-screen-keyboard/): the Keyboard style.
- [Steam Workshop Config Import](https://padforge.org/docs/guides/steam-workshop-import/): imported radial menus, touch menus and hotbars land here.
- [Shift Layers](shift-layers.md): layer-scoped menus and what layer cells become.
- [Button and Axis Mappings](../features/mappings.md): menu cells as mapping sources.
- [Macros](macros.md): a cell can name a macro directly, any cell can trigger one as a source, and a macro can open a menu.
- [Profiles](profiles.md): exported profiles carry the icon packages their menus use.
- [Touchpad](../features/touchpad.md): the other things a touchpad surface can do.
- [Web Controller](web-controller.md#web-menus): the phone page that shows marked Touch Grid menus as tiles.

---

*Last updated for PadForge 7.0.0.*
