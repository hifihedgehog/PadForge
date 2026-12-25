<!-- https://padforge.org/docs/features/connection-overlays/ as PadForge's skill carries it, from padforge.org's wiki/features/connection-overlays.md. -->
# Connection Overlays

*A line over the game when a device disconnects or connects, the virtual controllers it drives, a line for a device no virtual controller uses, where the overlays show, RivaTuner Statistics Server for games in exclusive fullscreen, and a device's connection as a value for macros and screens.*

<!-- SCREENSHOT: extras-overlays-what-shows (the Overlays page's What Shows card, every row, Device Kinds under Unmapped Device Overlay) -->
![The What Shows card on the Overlays page, down to Device Kinds under Unmapped Device Overlay](https://padforge.org/docs/images/extras-overlays-what-shows.png)

<!-- SCREENSHOT: extras-overlays-duration-output (the Duration and Output card) -->
![The Duration and Output card on the Overlays page, down to the note under Output](https://padforge.org/docs/images/extras-overlays-duration-output.png)

---

## Turn them on

Open **Extras**, then **Overlays**. The **What Shows** card has a row for each overlay, each with its own switch and reset:

| Row | What it shows | Default |
|---|---|---|
| **Menu Overlay** | The ring, grid or bar of a menu while it is open. | On |
| **Shift Layer Flyout** | The layer’s name when a shift layer turns on, for the time that layer sets. | On |
| **Profile Switch Overlay** | The profile’s name when the profile changes. | On |
| **Controllers On or Off** | Whether the virtual controllers just turned on or off, from the shortcut or a macro. | On |
| **Device Disconnected Overlay** | A mapped device’s name when it disconnects. | Off |
| **Device Connected Overlay** | A mapped device’s name and the virtual controllers it drives, when it connects. | Off |
| **Unmapped Device Overlay** | A device’s name when it connects and no virtual controller uses it. | Off |

A device is mapped when it is assigned to a virtual controller that exists and is on. A device assigned only to a controller that is off is unmapped.

Under **Unmapped Device Overlay**, **Device Kinds** picks the kinds it names, by the Devices page's groups: **Gamepad**, **Joystick**, **Wheel**, **Keyboard**, **Mouse** and **Other**. A new settings file starts with Gamepad, Joystick and Wheel. With no kind picked, it names no device.

One note has no row here: **Watching this PC: Sam (iPhone)**, when a device starts to watch through [Remote Play](remote-play.md). No switch turns it off.

Every setting on the page is saved in the profile, so each game's profile keeps its own. A settings file from before the **Controllers On or Off** row turns it on only if one of the other overlays was on.

## Duration and Output

| Setting | What it does | Default |
|---|---|---|
| **Duration** | How long the profile, controller and device overlays stay, 1 to 10 seconds. A disconnect stays twice as long, and so does Remote Play's note. The Shift Layer Flyout stays as long as its layer sets. | 2 seconds |
| **Output** | Where the overlays show: **PadForge’s Window**, **RivaTuner** or **Both**. | PadForge’s Window |

The Menu Overlay always shows in PadForge's window, whatever **Output** says. **Reset All** on the card puts both back to their defaults. A change of PadForge's language keeps the **Output** choice.

## The lines

| Case | The line |
|---|---|
| A mapped device drops | **{device} disconnected**, with an amber mark, for twice the Duration |
| It was a controller's last device | **{device} disconnected. {controller} has no device left.** |
| A mapped device connects | **{device} connected. It drives {controllers}.**, or **{device} connected, battery 80%. It drives {controllers}.** when the level is known, with a green check, for the Duration |
| A device no virtual controller uses connects | **{device} connected. No virtual controller uses it.**, with the battery level when it is known, under the icon of its kind in amber, for the Duration |
| Several within half a second | **{n} devices disconnected: {names}** or **{n} devices connected: {names}**. A connect names each device with what it drives: **{device} ({controllers})** or **{device} (no virtual controller)** |
| It comes back while its overlay shows | The same overlay turns to **{device} is back**, or **{n} devices are back: {names}** |
| A device that drops three times in a minute | **{device} dropped 3 times in a minute**, once, the count growing in the same overlay while it shows |

A connect names each virtual controller as the interface does, such as **Virtual Controller 2**, several joined as the language joins a list. Unused devices of different kinds that connect together show the plain controller icon. The **Controllers On or Off** overlay reads **Virtual Controllers Enabled** or **Virtual Controllers Disabled** for the Duration.

A device is named as the Devices page names it. The overlays count each device that a person plugs in or that a plugin, a script, an assistant, the Test Controller or a replay adds. The Unmapped Device Overlay leaves out a device hidden with **Hide from List**. Other rows PadForge or an extra feeds, such as Twitch Chat, voice phrases, Game Telemetry, the Web Controller, Remote Play and Remote Link, raise no overlay, and neither do PadForge's own virtual controllers.

### When an overlay shows

- A drop is said at once, a short one too, and every drop counts toward the three in a minute.
- A device plugged in for the first time, or one a plugin, a script or the Test Controller adds, is said to connect when its row appears on the Devices page.
- A device no virtual controller uses says only that it connected. Its drops count too, so one that keeps dropping goes quiet like a mapped one.
- Whether a device is mapped is read when its line shows. A pad assigned a moment after it connects is named with its controllers, and a drop is said only of a device a controller still uses.
- While a device's overlay shows, the overlay follows the device in place: back, away again, and the count. It does not slide in again.
- Otherwise one overlay per device every ten seconds. A change inside that time is said when the time ends, if it still stands.
- After the count, that device's overlays rest for five minutes.
- A drop PadForge causes itself says nothing and counts toward nothing: adding a virtual controller, cycling a USB port or a Bluetooth radio, reopening a controller driver, restarting a touchpad, changing a device's driver, or switching off the feature that reads a device.
- Nothing is said at startup, at engine start or stop, during a profile switch or across sleep. After the engine starts, overlays wait until the devices have settled.
- While the flyout shows a profile switch or the controllers overlay, a device overlay waits for it.

## Where they show

In PadForge's window, every flyout (the profile name, the shift layer, the controllers overlay and the device overlays) shows at the bottom center of the monitor of the window in front, in that monitor's own scale, and lets every click through to the game. A line too long for the monitor ends in an ellipsis.

A game in exclusive fullscreen takes the screen for itself, and no other program's window shows over it. For such a game, set **Output** to **RivaTuner** or **Both**.

### Through RivaTuner Statistics Server

With **RivaTuner** or **Both**, PadForge hands its lines to RivaTuner Statistics Server, which draws them inside the game, exclusive fullscreen included, where its On-Screen Display sits. RivaTuner has to be running, with its On-Screen Display on for the game. PadForge does not start it or change its settings. While **Output** names RivaTuner and RivaTuner isn't running, the card says so under the list. It asks when the Overlays page opens, when you come back to PadForge's window and when the choice changes.

- The profile line reads **Profile: {name}** and the shift layer's line **Layer: {name}**, since RivaTuner draws no icon. The layer's line sits under the other.
- A device line takes its mark's color: green for a connect, amber for a drop and for a device no virtual controller uses. The controllers overlay is green or red. The colors need RivaTuner's shared memory at version 2.11 or later. RivaTuner 7.3.7's is at 2.21.
- A line leaves RivaTuner when its time ends. Every PadForge line leaves when the engine stops, when **Output** goes back to **PadForge’s Window**, and when PadForge closes.
- A shift layer set to stay is read back from RivaTuner once a second and written again when RivaTuner lacks it, so the line shows once RivaTuner starts and again after RivaTuner restarts.
- RivaTuner takes text in the PC's system code page. A letter outside it, such as a Japanese name on a PC set to English, shows as a question mark.

With **RivaTuner** alone, PadForge's window stays hidden, and each overlay keeps its time, so the device overlays still take turns. Remote Play's note is the one exception. It shows in PadForge's window too, except over a game in exclusive fullscreen.

The RivaTuner output was checked live with RivaTuner 7.3.7 drawing over the desktop. No game in exclusive fullscreen was run with it, and no RivaTuner whose shared memory is older than 2.21.

---

## A device's connection as a value

In a macro with a **Custom Expression** trigger, a variable row's **Source** can be **Device Connection**. Pick the device, connected or not. The variable reads 1 while that device is connected and 0 while it is not, on any controller or none. Its letter is the row's own, as for every variable, so with the connection on the first row, `!a` fires when the device drops.

An expression that reads a connection stays false until PadForge has listed the devices once, so `!a` does not fire at engine start. With no device connected, the macros that read a connection still run, so a "last device dropped" macro works. See [Macros](../guides/macros.md).

## Offline devices on a screen

[Keyboard screens](https://padforge.org/docs/features/keyboard-screens/) and the [Screen Overlay](screen-overlay.md) have **Offline Devices** in their **Show** list, and so does the **Show Keyboard Screen** macro action. It lists the mapped devices that are not connected, by the names the Devices page shows, and says **All connected** when none is missing.

---

*Last updated for PadForge 7.0.0.*
