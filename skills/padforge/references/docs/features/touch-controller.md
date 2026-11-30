<!-- https://padforge.org/docs/features/touch-controller/ as PadForge's skill carries it, from padforge.org's wiki/features/touch-controller.md. -->
# Touch Controller

*A pad you build, shown over the game on a touch screen: buttons, sticks, a D-pad, triggers and touch areas, each where you put it.*

The Touch Controller shows a pad over whatever is on the screen, at the opacity you set. A touch on one of its controls goes to PadForge, and a touch anywhere else goes to the window below. The pad never takes the focus from the game.

PadForge reads the pad as one more device, **Touch Controller** on the [Devices](devices.md) page. Assign it to a controller slot as you would a physical pad and map it there, so each control sends anything PadForge sends: any virtual controller's buttons and sticks, keys, mouse moves, macros, layers and menus.

You build each pad on the screen it plays on. PadForge keeps the pads in its settings file, once, for every profile to choose from.

<!-- SCREENSHOT: extras-touch-controller (the Touch Controller page, from the switch down to Pads) -->

---

## The page

Open **Extras** in the sidebar and click the **Touch Controller** tile, in the **On Screen** group beside **Touchpad Overlay**. **Show Touch Controller** in the first card shows the pad, and it is off by default. The pad shows while that switch is on, a pad is chosen and the input engine runs.

| Card | What it holds |
|---|---|
| **Status** | Which pad shows and on which display, or why nothing does: no pad is chosen, the chosen pad is gone, the engine is stopped, the pad is hidden behind its grip, or a game in exclusive full screen hides it. |
| **Pads** | **Pad Shown**, then a row for each pad. |
| **Look** | Opacity, fading, size and labels. |
| **Feel** | What new sticks and D-pads start as, and how a press feels. |
| **Display** | Where the pad shows, whether recordings see it, and Windows' touch gestures. |

**Look**, **Feel** and **Display** each have **Reset All**, and every setting has its own reset button.

---

## Pads

**Pad Shown** picks the pad that shows: **None** or a pad by name. Each profile keeps its own choice, and a pad made with **New Pad** becomes the pad shown. Its reset sets **None**.

Each pad's row has a picture of the pad, drawn by the code that draws it on the screen, and its name, which you can type over in place. The pad that shows is marked **Pad Shown**. Under the picture:

- **Arrange** opens the pad on its screen to change it.
- **Duplicate** makes a copy named after it, such as *Racing Pad Copy*.
- **Remove** deletes the pad. When profiles show it, PadForge names them and asks first, and those profiles then show no pad.

**New Pad** starts a pad from one of four starters and opens Arrange: **Full Gamepad**, **Racing Pad**, **Handheld Pad** for a handheld's own touch screen, and **Touch Area**, a single touch area. Each starter keeps its controls off the screen's left and right edges, where Windows takes edge swipes.

A pad is made of controls:

| Control | Choices |
|---|---|
| **Button** | Round or pill, with a label. |
| **Stick** | **Floating**: its base appears where the thumb lands and goes back when the thumb lifts. **Fixed**: it stays where it was put. |
| **D-pad** | Eight-way, or four-way, which sends one direction at a time. |
| **Trigger** | **Slide**: the farther the thumb moves up from where it landed, the farther the trigger pulls, all the way at the trigger's full height. **Press**: a touch pulls it all the way, and lifting the thumb lets it go. |
| **Touch area** | Up to five fingers, read as a touchpad, so finger positions and PadForge's touch gestures map as on any touchpad. A double tap clicks it. |

A pad holds up to 64 controls. A name and a label each take up to 40 characters.

Each pad keeps two arrangements, one for a screen held sideways and one for a screen held upright, and a tablet turned the other way shows the other one. A pad keeps its shape on any screen:

- Sizes are kept against the screen's shorter side, so a stick and a D-pad stay square and a button stays a circle or a pill.
- Controls that sit together move as one group. A group on the left keeps its distance from the left edge, one on the right from the right edge, and one at the middle stays at the middle. Every group keeps its distance from the bottom.
- Where groups would meet or leave the screen, the whole pad is drawn smaller.

---

## Arrange

**Arrange** builds and changes a pad on the screen it plays on. It opens from a pad's **Arrange** button, from **New Pad** and from the grip's menu, and it covers the whole display, the one time the pad does. It shows the pad at its own size. **Size** applies in play. A mouse works as well as a finger.

- A tap selects a control, a drag moves it, and its round handle resizes it. A tap on an empty place lets go of the selection.
- **Grid** snaps moves and sizes to a grid that runs through the screen's middle.
- A stick and a D-pad stay square, and a button drawn nearly round becomes round.
- Controls stay whole on the screen.

The panel opens where it covers the least of the pad, and its grip drags it out of the way. It fades and lets touches through while you drag a control. It holds:

| Command | What it does |
|---|---|
| **Add** | Adds a button, a stick, a trigger, a D-pad or a touch area, each with the slot it maps to. A new stick starts as **New Sticks** says, and a new D-pad as **D-Pad** says. |
| **Remove** | Removes the selected control. |
| The choices | Change the selected control: round or pill, floating or fixed, eight-way or four-way, slide or press. |
| **Label** | The selected control's label. |
| **Grid** | Snaps moves and sizes. |
| **Pad Name** | The pad's name. |
| **Auto-Fit** | Drops this screen's own arrangement and fits the pad here from the one made for the other way of holding the screen. |
| **Done** | Saves the pad. |
| **Cancel** | Leaves the pad as it was. |

The way the screen is held decides which arrangement changes. The first edit on a screen held the other way makes that arrangement. The grip shows in Arrange and moves with a drag. It cannot be removed.

---

## Playing

- Each control takes a touch a little past its drawing, and a press holds while the thumb drifts within a wider range.
- An eight-way D-pad reads diagonals.
- With **Slide Between Buttons** on, a thumb that slides off a button onto another lets go of the first and presses the second.
- A pressed control lights.
- Ten fingers can press at the same time, and a mouse's left button plays as one more.
- A contact Windows marks as a palm presses nothing.
- Nothing stays held. Every control lets go when the pad hides, when the engine stops, when a display changes and when PadForge closes.

Windows' press-and-hold, its tap feedback and its touch circles are off for the pad, and no touch on the pad becomes a mouse click. A touch reaches the engine before the pad draws it.

### The grip

A small mark at the top middle of the screen, or where Arrange put it, shows while the pad does. A tap on it opens **Hide**, **Arrange** and **Switch Pad**. Holding it hides the pad until you let go. A hidden pad leaves the grip dimmed, and one tap brings the pad back.

---

## Look

| Row | What it does | Default |
|---|---|---|
| **Opacity** | How solid the controls are at rest, from 10% to 100%. A pressed control lights at full strength. | 70% |
| **Fade When Idle** | Off, or a number of seconds after the last touch, up to 600, when the pad fades out over half a second. The first touch brings it back, and a faded pad still takes touches. | Off |
| **Fade While Another Device Plays** | The pad fades while another device on the same virtual controller sends input, such as a handheld's built-in pad. | Off |
| **Size** | From 50% to 200% of the pad's own size. | 100% |
| **Labels** | **As Written**: each control's own label. **Follow Mapping**: what each control does on the controller it is mapped to, in that controller's own glyphs, so on a DualShock 4 slot a control mapped to Cross reads ✕. A control the mapping sends nothing from keeps its own label, and sticks and D-pads carry no words. **None**: no labels. | **As Written** |

A label is drawn at the largest size that fits its control, never smaller than PadForge's smallest type, and a label that still does not fit is cut at its last whole character.

---

## Feel

| Row | What it does | Default |
|---|---|---|
| **New Sticks** | **Floating** or **Fixed**, for the sticks the starters and **Add** make. A placed stick keeps its own, which Arrange changes. | **Floating** |
| **D-Pad** | **Eight-Way** or **Four-Way**, for the D-pads the starters and **Add** make. A placed D-pad keeps its own. | **Eight-Way** |
| **Slide Between Buttons** | A thumb that slides off a button onto another lets go of the first and presses the second. | On |
| **Press Sound** | A short click on each press. | Off |
| **Press Rumble** | A short pulse on each press, on the rumble devices assigned to the same virtual controller, such as a handheld's built-in pad. | Off |

---

## Display

| Row | What it does | Default |
|---|---|---|
| **Display** | The display the pad shows on. | The primary display |
| **Hide From Recordings** | The pad stays on the screen and is left out of screenshots, recordings and streams. | Off |
| **Windows Gestures** | Windows' three- and four-finger gestures act over every window, the pad's too. **Open Touch Settings** opens the Windows page that turns them off. | |

A display plugged in, removed, turned or rescaled places the pad again, and a turned screen shows the pad's other arrangement.

---

## Limits

- A game in exclusive full screen hides the pad. Drawing over it would mean hooking the game's rendering, which PadForge does not do. Windowed and borderless games work, and so do most games set to full screen, which Windows runs borderless under its full-screen optimizations. The **Status** card says when a game in exclusive full screen hides the pad.
- Windows' edge swipes and its three- and four-finger gestures cannot be turned off for one window. The starters keep controls off the left and right edges, and the **Display** card opens the settings that turn the gestures off.
- The pad shows on one display.
- [Touchpad Overlay](dashboard.md#touchpad-overlay) stays as it is. A pad of one touch area covers the same ground inside a full pad.

---

## Macros

Under **Layers & Overlays** in a macro's action list:

| Action | What it does |
|---|---|
| **Toggle Touch Controller** | Turns the Touch Controller on or off in the profile in use. |
| **Show Touch Controller Pad** | Shows a pad and turns the Touch Controller on: **Pad by Name**, **Next Pad** or **Previous Pad**. Next and previous step through the pads in name order and wrap at the ends. |
| **Touch Controller (While Held)** | Shows the pad while the macro is held. |

A macro on any slot reaches the Touch Controller. See [Macros](../guides/macros.md).

---

## Profiles

Each [profile](../guides/profiles.md) keeps whether the Touch Controller is on and which pad shows, so a profile that a game's program switches to brings that game's pad. The **Look**, **Feel** and **Display** rows are the same in every profile, and the pads are kept once, for every profile to choose from.

---

## Programs

Scripts, plugins and assistants ([Automation](automation.md)) see the Touch Controller in the device list with its controls, as they see every device. A program held to its own devices drives it only when you pick it on the program's row. Keys and mouse moves the pad sends are your own input, never a program's.
