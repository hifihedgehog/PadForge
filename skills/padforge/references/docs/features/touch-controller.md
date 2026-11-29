<!-- https://padforge.org/docs/features/touch-controller/ as PadForge's skill carries it, from padforge.org's wiki/features/touch-controller.md. -->
# Touch Controller

*A pad you build, shown over the game on a touch screen: buttons, sticks, a D-pad, triggers and touch areas, each where you put it.*

The Touch Controller shows a pad over whatever is on the screen, at the opacity you set. A touch on one of its controls goes to PadForge, and a touch anywhere else goes to the window below. The pad never takes the focus from the game.

PadForge reads the pad as one more device, **Touch Controller** on the [Devices](devices.md) page. Assign it to a controller slot as you would a physical pad and map it there, so each control sends anything PadForge sends: any virtual controller's buttons and sticks, keys, mouse moves, macros, layers and menus.

You build each pad on the screen it plays on. PadForge keeps the pads in its settings file, once, for every profile to choose from.

<!-- SCREENSHOT: extras-touch-controller (the Touch Controller page, from the switch down to Pads) -->

---

## The page

Open **Extras** in the sidebar and click the **Touch Controller** tile, in the **On Screen** group beside **Touchpad Overlay**. The switch in the first card shows the pad, and it is off by default. The pad shows while the switch is on, a pad is chosen and the input engine runs.

| Card | What it holds |
|---|---|
| **Status** | Which pad shows and on which display, or why nothing does: no pad chosen, the engine stopped, or a game in exclusive full screen. |
| **Pads** | A picture of each pad, drawn by the code that draws it on the screen, with its name and which one shows. **Arrange**, **Duplicate** and **Remove** act on a pad. **New Pad** starts one from a starter. |
| **Look** | Opacity, fading, size and labels. |
| **Feel** | What new sticks and D-pads start as, and how a press feels. |
| **Display** | Where the pad shows, and whether recordings see it. |

Every row of **Look**, **Feel** and **Display** has its own reset button.

---

## Pads

A pad is made of controls:

| Control | Choices |
|---|---|
| **Button** | Round or pill, with a label. |
| **Stick** | **Floating**: its base appears where the thumb lands and goes back when the thumb lifts. **Fixed**: it stays where it was put. |
| **D-pad** | Eight-way, or four-way, which sends one direction at a time. |
| **Trigger** | **Slide**: how far the thumb travels is how far the trigger pulls. **Press**: a touch pulls it all the way, and lifting the thumb lets it go. |
| **Touch area** | Up to five fingers and a click, read as a touchpad, so finger positions, the click and PadForge's touch gestures map as on any touchpad. |

**New Pad** starts from one of four starters: **Full Gamepad**, **Racing Pad**, **Handheld Pad** for a handheld's own touch screen, and **Touch Area**, a single touch area. Each keeps its controls off the screen's left and right edges, where Windows takes edge swipes. **Duplicate** makes a copy to change. **Remove** deletes a pad, and asks first when a profile shows it.

Each pad keeps two arrangements, one for a screen held sideways and one for a screen held upright, and a tablet turned the other way shows the other one. A pad keeps its shape on any screen:

- Sizes are kept against the screen's shorter side, so a stick and a D-pad stay square and a button stays a circle or a pill.
- Controls that sit together move as one group. A group on the left keeps its distance from the left edge, one on the right from the right edge, and one at the middle stays at the middle. Every group keeps its distance from the bottom.
- Where groups would meet or leave the screen, the whole pad is drawn smaller.

---

## Arrange

**Arrange** builds and changes a pad on the screen it plays on. It opens from a pad's **Arrange** button in the **Pads** card or from the grip's menu, and it covers the whole display, the one time the pad does. A mouse works as well as a finger.

- A tap selects a control, a drag moves it, and its round handle resizes it.
- **Grid** snaps moves and sizes to a grid.
- A stick and a D-pad stay square, and a button drawn nearly round becomes round.
- The panel holds **Add**, **Remove**, **Grid**, the pad's name, **Auto-fit**, **Done** and **Cancel**, and drags out of the way. **Done** saves the pad. **Cancel** leaves it as it was.
- **Add** offers each control with its choices and the slot it maps to. A new stick starts as **New Sticks** says, and a new D-pad as **D-Pad** says.
- The way the screen is held decides which arrangement changes. The first edit on a screen held the other way makes that arrangement, and **Auto-fit** gives it up and fits it again from the other.
- The grip shows in Arrange and moves with a drag. It cannot be removed.

A pad's name takes up to 40 characters.

---

## Playing

- Each control takes a touch a little past its drawing, and a press holds while the thumb drifts within a wider range.
- An eight-way D-pad reads diagonals.
- With **Slide Between Buttons** on, a thumb that slides from one button onto another presses the second and lets the first go.
- A pressed control lights.
- Ten fingers can press at the same time.
- A contact Windows marks as a palm presses nothing.
- Nothing stays held. Every control lets go when the pad hides, when the engine stops, when a display changes and when PadForge closes.

Windows' press-and-hold, its tap feedback and its touch circles are off for the pad, and no touch on the pad becomes a mouse click, so a press reaches the game at once.

### The grip

A small mark at the top middle of the screen, or where Arrange put it, shows while the pad does. A tap on it opens **Hide**, **Arrange** and **Switch Pad**. Holding it hides the pad until you let go. A hidden pad leaves the grip dimmed, and one tap brings the pad back.

---

## Look

| Row | What it does | Default |
|---|---|---|
| **Opacity** | How solid the controls are at rest, from 10% to 100%. A pressed control draws at full opacity. | 70% |
| **Fade When Idle** | Off, or a number of seconds after the last touch, up to 600, when the pad fades out. The first touch brings it back, and a faded pad still takes touches. | Off |
| **Fade While Another Device Plays** | The pad fades while another device assigned to the same controller slot sends input. | Off |
| **Size** | From 50% to 200% of the pad's own size. | 100% |
| **Labels** | **As Written**: each control's own label. **Follow Mapping**: what each control does on the slot it is mapped to, in that controller's own glyphs, so on a DualShock 4 slot a control mapped to Cross reads ✕. A control the mapping sends nothing from keeps its own label, and sticks and D-pads carry no words. **None**: no labels. | **As Written** |

---

## Feel

| Row | What it does | Default |
|---|---|---|
| **New Sticks** | **Floating** or **Fixed**, for the sticks the starters and **Add** make. | **Floating** |
| **D-Pad** | **Eight-Way** or **Four-Way**, for the D-pads the starters and **Add** make. | **Eight-Way** |
| **Slide Between Buttons** | A thumb that slides from one button onto another presses the second. | On |
| **Press Sound** | A short click on each press. | Off |
| **Press Rumble** | A short pulse on each press, on the rumble devices assigned to the same controller slot, such as a handheld's built-in pad. | Off |

---

## Display

| Row | What it does | Default |
|---|---|---|
| **Display** | The display the pad shows on. | **Primary Display** |
| **Hide From Recordings** | The pad stays on the screen and is left out of screenshots, recordings and streams. | Off |

The card ends with a line on Windows' touch gestures and a button that opens Windows' touch settings, where the three- and four-finger gestures turn off.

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
