<p align="center">
  <img src="screenshots/header.png" alt="PadForge. Any input. Any controller. Free for Windows, with no paywall, no subscription and no telemetry, and its source available." width="100%">
</p>

*"And we talk of Christ, we rejoice in Christ, we preach of Christ, we prophesy of Christ, and we write according to our prophecies, that our children may know to what source they may look for a remission of their sins."* — 2 Nephi 25:26

*Glory, honor, and praise to the Lord Jesus Christ, the source of all truth and salvation, forever and ever.*

*You are warmly invited to visit [ComeUntoChrist.org](https://www.comeuntochrist.org) and learn more about The Church of Jesus Christ of Latter-day Saints.*

---

<p align="center">
  <a href="https://github.com/hifihedgehog/PadForge/actions/workflows/build.yml"><img src="https://img.shields.io/github/actions/workflow/status/hifihedgehog/PadForge/build.yml?branch=v7-dev&label=build" alt="Build status"></a>
  <a href="https://somsubhra.github.io/github-release-stats/?username=hifihedgehog&repository=PadForge"><img src="https://img.shields.io/github/downloads/hifihedgehog/PadForge/total" alt="Total downloads"></a>
  <a href="https://discord.gg/qawTZHVhNH"><img src="https://img.shields.io/discord/1507059039844962425?label=Discord&logo=discord&logoColor=white&color=5865F2" alt="Discord"></a>
  <a href="https://padforge.org/"><img src="https://img.shields.io/badge/website-padforge.org-blue" alt="Website"></a>
  <a href="https://padforge.org/docs/"><img src="https://img.shields.io/badge/docs-padforge.org%2Fdocs-blue" alt="Documentation"></a>
  <a href="https://github.com/hifihedgehog"><img src="https://img.shields.io/github/followers/hifihedgehog?style=social&label=Follow" alt="GitHub followers"></a>
  <a href="https://x.com/hifihedgehog"><img src="https://img.shields.io/badge/X-@hifihedgehog-black?logo=x&logoColor=white" alt="Follow on X"></a>
</p>

**PadForge makes any input look like any controller.** Plug in a steering wheel. The game sees a PlayStation pad. Use a DualSense. The game sees an Xbox 360. Map your keyboard. The game sees a flight stick. Open a tab on your phone. That tab becomes a gamepad your PC games can use.

Free Windows app for x64 and ARM64 PCs. No subscription. No paywall. No nag screens. Built on HelixToolkit, HidHide, [HIDMaestro](https://github.com/hifihedgehog/HIDMaestro), .NET 10, [OpenXInput](https://github.com/hifihedgehog/OpenXinput), SDL3, Windows MIDI Services, and WPF UI.

PadForge is for sim racers running wheels in games that only understand Xbox controllers. For DualSense owners who want adaptive triggers and lightbar effects in Steam games that ignore them. For accessibility users mapping whatever hardware they can use. For anyone whose controller doesn't match what their game expects.

<p align="center"><b>16</b> virtual controllers at once · <b>2,721</b> devices known by USB identity · <b>344</b> device profiles · polling up to <b>10,000 Hz</b> · <b>$0</b> forever</p>

<p align="center">Something not working, on Windows on ARM or anywhere else? Tell us right away: <a href="https://github.com/hifihedgehog/PadForge/discussions/new?category=q-a">start a Q&amp;A discussion</a> with a snapshot from <b>Save a Snapshot</b> on the Diagnostics card in Settings, or ask on <a href="https://discord.gg/qawTZHVhNH">Discord</a>.</p>

![Home, with the engine's card and a card for each virtual controller](screenshots/dashboard.jpg)

<p align="center">
  <a href="https://www.softpedia.com/get/Gaming-Related/PadForge.shtml">
    <img src="screenshots/softpedia-excellent-editors-review-award.png" alt="Softpedia Editor's Pick: rated 5 out of 5, Excellent" height="120">
  </a>
</p>

<p align="center"><b>Softpedia Editor's Pick: rated 5/5, Excellent.</b><br>
<i>"[PadForge] shines best in its incredibly vast range of supported controller types. […] A masterclass in terms of input customization."</i> (<a href="https://www.softpedia.com/get/Gaming-Related/PadForge.shtml">Softpedia's editor review</a>)</p>

<p align="center">
  <a href="https://github.com/hifihedgehog/HIDMaestro">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="screenshots/hidmaestro-logo-dark.png">
      <img src="screenshots/hidmaestro-logo-light.png" alt="HIDMaestro" width="96">
    </picture>
  </a>
  <br>
  <em>Powered by HIDMaestro. One driver, 344 device profiles.</em>
</p>

<details>
<summary><b>New in 6.1.4:</b> Start at Login starts PadForge on battery too, keeps it running, and brings its tray icon back after sign-in</summary>

- Start at Login now starts PadForge when the PC runs on battery. Windows no longer stops it when the PC goes on battery or after 72 hours, and it runs at normal priority in its own folder.
- The tray icon now comes back when the taskbar appears after PadForge has started, at sign-in or after Explorer restarts. Before, a PadForge started to the tray at sign-in could run with no icon.
- With Start at Login already on, the first start of 6.1.4 updates the sign-in task.

</details>

<details>
<summary><b>New in 6.1.3:</b> changing a lighting palette while Color Cycle runs, and loading saved MIDI mappings while a controller reconnects, no longer hang PadForge</summary>

- Pressing Reset Palette, or adding or removing a color, while Color Cycle ran could hang PadForge. The palette change and the lighting pass each waited for the other. The Input Reactive palette had the same fault.
- Loading saved MIDI mappings could hang PadForge the same way when a controller reconnected under a new ID at that moment.

</details>

<details>
<summary><b>New in 6.1.2:</b> a profile switch no longer drops mappings from a controller it makes Nintendo or Extended, and a renamed shift layer keeps its Gyro On settings and key colors</summary>

- Switching to a profile that makes the controller last shown on the Pad page a Nintendo or Extended controller no longer drops some of its mappings. A Switch 2 Pro set lost Minus, LS, Home, Capture, GR, GL and C, and the mappings of a device the profile had not assigned yet were lost too.
- Renaming a shift layer keeps its Gyro On settings and its Key Colors. Before, the renamed layer fell back to Base's. Deleting a layer removes them, so a layer later added, pasted or copied onto the same controller under that name starts with none, including the ones 6.1.1 and earlier left behind.

</details>

<details>
<summary><b>New in 6.1.1:</b> a macro's Switch Layer step no longer turns into a jump to Base when its layer is deleted or renamed</summary>

- Deleting a layer no longer turns the Switch Layer step selected in Macros & Menus into Switch to layer Base. The step keeps the deleted layer as its target and does nothing, like every other step aimed at it. Renaming a layer no longer leaves that step on Base. It follows the new name.

</details>

<details>
<summary><b>New in 6.1.0:</b> a controller you build on a touch screen, assistants, scripts and plugins at a level you set, a problem recorder, overlays inside full screen games through RivaTuner, menus that open with any input, several devices picked at once, touchpad clicks you can feel, and a polling rate picked for your PC</summary>

- The Touch Controller is a new extra: a pad you build, drawn over the game on a touch screen. It is the Touch Controller row on the Devices page, mapped like any controller. New Pad starts one from Full Gamepad, Racing Pad, Handheld Pad or Touch Area and opens Arrange on that screen, where buttons, sticks, triggers, D-pads and a touch area are placed with a finger or the mouse. Each profile keeps its own pad, and macros show and hide it. A game in exclusive full screen hides it ([#599](https://github.com/hifihedgehog/PadForge/issues/599)).
- Automation, under Extras, lets other programs work with PadForge at one level you set: Commands, Read, Send Inputs or Change Settings. An assistant that speaks MCP reads and changes PadForge at that level, scripts in AutoHotkey, Python and PowerShell read and drive devices as objects, and plugins add devices of their own. Activity lists every call a program made, with Undo for its latest changes. Every switch also works on the command line ([#600](https://github.com/hifihedgehog/PadForge/issues/600)).
- Record a Problem, in Settings, keeps what a developer needs in one zip, with names, serials and addresses replaced, and opens it inside PadForge for you to read before you save it. Mouse Travel steers a wheel from how far the mouse moved, and Wheel Travel does it with the scroll wheel. Update Now downloads newer rows of the community controller database, and a device's panel shows how SDL reads it ([#600](https://github.com/hifihedgehog/PadForge/issues/600)).
- Overlays: a device that connects names the virtual controllers it drives, and the Unmapped Device Overlay names one that no virtual controller uses, for the kinds you pick. Output sends the overlays to RivaTuner Statistics Server, which draws them inside a game, exclusive full screen included, while it runs ([#623](https://github.com/hifihedgehog/PadForge/issues/623)).
- A radial or grid menu opens with any input on the slot's devices, a touchpad gesture or a menu cell included, or with two held together. Opens On sets the press that opens it, and Steer With then only moves the highlight. A hotbar's Show or Hide takes two held together too ([#603](https://github.com/hifihedgehog/PadForge/issues/603)).
- Ctrl+click and Shift+click pick several devices on the Devices page. They drag onto a controller together and share one panel with Used By, Hide from List, Copy Details and Remove Devices. Hide from List moves a device to a Hidden fold at the end of the list, and it keeps working for its controllers, macros, scripts and recordings ([#611](https://github.com/hifihedgehog/PadForge/issues/611)).
- Click Haptics plays a click when a touchpad is pressed in and again when it is let go, on the Steam Controller from either year, the Steam Deck, SInput pads, the DualSense and the DualShock 4 ([#622](https://github.com/hifihedgehog/PadForge/issues/622)).
- The polling rate comes in eight levels, from Power saver at 125 Hz to Maximum at 10,000 Hz, with a custom rate from 60 to 10,000 Hz. A settings file with no rate has the PC timed when the engine first starts, and PadForge picks the fastest level up to Responsive, 1,000 Hz, at which its passes take at most 0.5% of the whole processor. Pick again times it again.
- The engine does less while PadForge's window is hidden. A keyboard, mouse, touchpad or microphone that nothing uses is not read, and the mice are not listened to while none is read. A plain Xbox controller whose devices have not moved keeps its last pass's mapping, which is what the pass would have written. PadForge also asks Windows not to slow it while its window is in the background.
- On a PC that enforces Code Integrity, such as an ARM64 Surface with Memory integrity on, Windows refuses the driver packages PadForge signs for the DualShock 3 and the vendor USB controllers its SDL build reads. PadForge now binds those to Windows' own WinUSB driver instead. For a vendor controller, Restore the Windows Driver on its row undoes that, and for a DualShock 3, uninstalling BthPS3 in Settings does. Clone Xbox 360 receivers, the Guitar Hero Live dongle, and keyboards and mice taken with Use Only in PadForge have no such route.
- A Bluetooth radio that is not on USB, such as a Surface Pro's, is restarted the way BthPS3's own installer restarts it, so a DualShock 3 pairs and connects over Bluetooth there with no restart of Windows. When Windows' audio services hold a Bluetooth audio device that is gone and keep Bluetooth's enumerator from loading, PadForge restarts them and has Windows find the devices again.
- A Flydigi Vader 3 in D-Input mode reports its gyro and accelerometer, so a virtual DualSense Edge gives Steam its motion, and the Apex 4 editions and the Vader 3 Pro get their model's name and motion ([#620](https://github.com/hifihedgehog/PadForge/issues/620)). The 2015 Steam Controller's D-pad reports diagonals.
- Fixes. A DualShock 3 paired over Bluetooth connects again after a DualShock 4 or a DualSense has connected, with no restart of PadForge (discussion [#602](https://github.com/hifihedgehog/PadForge/discussions/602)). Pairing no longer installs the PlayStation Bluetooth drivers again each time on a PC whose driver database keeps them in its second half. The 2015 Steam Controller's rumble, and PadForge's haptics on it, carry the pad's full gain (discussion [#601](https://github.com/hifihedgehog/PadForge/discussions/601), [#621](https://github.com/hifihedgehog/PadForge/issues/621)). The Vader 3 Pro's accelerometer reads 1 g at rest, where it read 16 g. A profile file dragged from Explorer onto the Profiles page imports, where nothing arrived. A controller page opened from the keyboard takes the focus, and Ctrl+Tab keeps it inside the section it opens.
- Bundled: HIDMaestro 2.4.2, and BthPS3 3.2.1.

</details>

<details>
<summary><b>New in 6.0.1:</b> USB DualSense and DualShock 4 virtual controllers work again, DSX profile import, three new languages, and themes of your own</summary>

- USB DualSense, DualSense Edge and DualShock 4 virtual controllers send input again. In 6.0.0 they showed as active, but Windows got nothing from them. Xbox controllers were not affected ([#595](https://github.com/hifihedgehog/PadForge/issues/595)).
- DSX profiles import beside reWASD configs and DS4Windows profiles: the controller DSX emulated, its dead zones, adaptive trigger modes, stick, motion and touchpad modes, lights and D-pad bindings. Files from DSX 3.1 or later only ([#589](https://github.com/hifihedgehog/PadForge/issues/589)).
- Three new languages: Klingon, Sindarin, and Galactic Basic, which draws the interface in the Aurebesh alphabet. That makes 112. Windows draws PadForge's name on the taskbar, in Alt+Tab and in the tray in its own font, so those show Latin letters under Galactic Basic. The Klingon and Sindarin words were checked against boQwI' and Eldamo, not by a speaker ([#590](https://github.com/hifihedgehog/PadForge/issues/590)).
- Themes: ten starters, a builder with four colors and a picture, `.pftheme` files to keep or share, and a Steam profile that wears its game's look while it is active. Windows high contrast stands over every theme ([#591](https://github.com/hifihedgehog/PadForge/issues/591)).
- Fixes. The tray icon's menu and every right-click menu follow the theme, where 6.0.0 drew Windows' light menu on every look, Dark included. A Home card's controller no longer shows a gray copy of itself behind a held trigger or a tilted stick. Engine errors show in the status bar in the interface language. An imported controller preset keeps its device's own name.

</details>

<details>
<summary><b>New in 6.0.0:</b> a rebuilt interface with Home, Extras and search, virtual controllers that work on Windows on ARM, a wheel that centers the way a car's steering does, crosshairs and a magnifier over your game, Flydigi Apex triggers, lights and screens, SInput pads, and polling up to 10,000 Hz</summary>

- PadForge 6 rebuilds the interface around what most people do first, and removes no setting. Home replaces the Dashboard. One switch starts the engine, and each virtual controller has a card with a picture of its controller that lights as you press. On a first run, one click makes the first controller for the connected device, mapped 1:1, and from then on Home offers a virtual controller to each new game controller it meets. The services that stood on the Dashboard are tiles on the new Extras page, and each opens a page of its own. A controller's page trades up to fourteen tabs for six sections: Mappings, Sticks & Triggers, Rumble & Haptics, Motion & Touch, Lights & Sound, and Macros & Menus. Ctrl+K finds pages, controllers, devices, profiles, settings and actions, and Settings has five groups and a search box of its own. The interface was checked in page renders and with the NVDA screen reader, and no controller was put through every page by hand ([#574](https://github.com/hifihedgehog/PadForge/issues/574)).
- Windows on ARM works now. The ARM64 build has been native since 4.5.1, but its virtual controllers did not work with HIDMaestro, so anyone who downloaded it for an ARM64 PC got no working controller. HIDMaestro 2.3.0 runs every one of its profiles on Windows 11 on ARM64, so every Xbox, PlayStation, Nintendo and Extended virtual controller works there, and HidHide hides your controller from games there too. It was tested on a Surface Pro with a Snapdragon X2 Plus: a DualSense over Bluetooth drove an Xbox controller. Razer Sensa HD haptics, Logitech G-keys and SteamVR input still wait on their vendors' ARM64 libraries. If anything does not work on your ARM64 PC, tell us right away ([Community](#community)).
- A force feedback wheel can center the way a car's steering does. The new Centering card keeps the plain spring as Spring mode and adds Vehicle mode: the torque a car's steering puts on the rim at its speed and grip, for a Sedan, a Compact, a Van, a Race Car or the Stanford X1, with the speed read from your game's telemetry. Release Test measures the wheel with your hands off it and sets the damping that brings it back without swinging past center. No wheel has run it yet, and every stability and Release Test result comes from a simulated wheel ([#588](https://github.com/hifihedgehog/PadForge/issues/588)).
- Crosshair and Magnifier are two new extras. Crosshair shows up to ten crosshairs over your game, each a cross, a circle, a dot or a picture of your own. Magnifier is a lens like a sniper scope, the whole display zoomed in, or a spotlight that darkens the rest, at 1.25 to 16 times. Macros show and hide either one, and one shows the magnifier only while a button is held. A game in exclusive full screen hides them ([#585](https://github.com/hifihedgehog/PadForge/issues/585)).
- A Flydigi Apex 4, Apex 5 or Apex 6 Pro gets what a DualSense or an Xbox pad gets on a virtual controller: adaptive trigger effects, impulse triggers, its own lights on the Lighting card, and Controller Screen…, which sends a picture or a GIF to the pad's screen by cable. The Apex 4 and Apex 5 triggers resist, and the Apex 6 Pro's trigger coils vibrate while its grip coils play the DualSense haptic track. No Flydigi pad has run against PadForge yet ([#586](https://github.com/hifihedgehog/PadForge/issues/586)).
- SInput pads work as input devices. SInput is Hand Held Legend's HID gamepad protocol, and a pad that speaks it arrives with its buttons, sticks, triggers, motion, touchpads, battery and rumble, and plays PadForge's sounds on its haptics. An Extended virtual controller can be an SInput Gamepad too. No SInput pad has run against PadForge yet, and no game has run on the virtual one ([#584](https://github.com/hifihedgehog/PadForge/issues/584)).
- The polling rate is set in Hz, from 60 to 10000, in Settings and in each profile. It was a whole number of milliseconds, and a saved interval becomes its rate as it loads. Windows wakes the engine at most 2000 times a second on a PC whose timer ticks every 0.5 ms, so a higher rate runs several passes at each wake.
- HIDMaestro 2.3.0 adds six virtual controller profiles: Xbox One S Controller (Model 1708): Full, a wired Xbox One S pad that Windows' own Xbox drivers bind, the USB forms of the Nintendo Switch Online Genesis, N64 and SNES pads, and the Joy-Con Charging Grip with the left or the right Joy-Con. No PadForge build has driven the six new profiles yet.
- PadForge lights more RGB devices by itself, 1,572 in all: the ROG Falchion Ace 75 HE key by key, Cooler Master's MK721 and CK721 LINE, the Roccat Kone XTD, and the light bars of the Corsair K70 PRO MINI WIRELESS. None of these has run against PadForge yet. PadForge now knows 2,687 devices by USB identity.
- Also new. The Logitech RS50 is a wheel, and rumble plays on top of a wheel's centering spring, where turning centering on silenced it ([#572](https://github.com/hifihedgehog/PadForge/issues/572)). Audio Rumble's Sensitivity runs to 60 and its Bass Cutoff to 2000 Hz, for engine notes above the bass range ([#571](https://github.com/hifihedgehog/PadForge/issues/571)). Each shift layer sets how long its flyout stays ([#581](https://github.com/hifihedgehog/PadForge/issues/581)). A Bluetooth Switch 2 controller keeps its place through a lost link for up to 12 seconds, not yet run on a Joy-Con 2 clone ([#568](https://github.com/hifihedgehog/PadForge/issues/568)).
- Fixes. Hiding a controller works when HidHide was installed while PadForge was already running. With two XInput pads of one ID, rumble and Hide from Games reach the pad on each card's number ([#583](https://github.com/hifihedgehog/PadForge/issues/583)). A steady rumble no longer stops after 65.5 seconds, and forces meant to last now last on a DirectInput wheel. FPS Mouse moves at the same speed at every polling rate, so a speed tuned at a rate other than 1000 Hz needs tuning again. PadForge no longer lists its own Xbox One or Xbox Series virtual controller as an input device.
- Bundled: HIDMaestro 2.3.0 with 344 device profiles, and BthPS3 3.2.1.

</details>

<details>
<summary><b>New in 5.3.0:</b> reWASD and DS4Windows profiles imported whole, key-by-key lighting on 1,563 RGB devices, lights that follow your screen, a keyboard you type on with the controller, and Twitch chat at the controls</summary>

- reWASD configs and DS4Windows profiles import as ordinary PadForge profiles. Before anything changes, the preview lists every binding as Clean, Partial or Skipped with its reason, and names every program the profile would run. reWASD's shifts become shift layers, and its single, double, triple and long presses become macros that keep the file's wait times. A DS4Windows profile brings its shift modifiers, special actions, gyro and touchpad modes, lightbar, adaptive trigger effects and two-stage triggers ([#561](https://github.com/hifihedgehog/PadForge/issues/561)).
- PadForge lights 1,563 RGB keyboards, mice, headsets and other devices by itself, in the protocols OpenRGB, OpenRazer, SignalRGB's plugins and QMK document. The Supported Devices page lists each by name, and they join the count of devices PadForge knows by USB identity, now 2,667. Where a device's lights are known one by one, the Key Colors card paints them key by key on each shift layer, Set Key Colors and Clear Key Colors macros color chosen keys, and Map Key Lights names a light by the key you press under it. The ASUS Aura, MSI Mystic Light and Corsair iCUE rows light through those makers' SDKs. Most of these devices have not run against PadForge yet ([#557](https://github.com/hifihedgehog/PadForge/issues/557)).
- Screen Color lights a device with the colors on one display, and a keyboard whose lights are known one by one spreads the screen across its keys ([#559](https://github.com/hifihedgehog/PadForge/issues/559)). The Screen Overlay shows what a keyboard screen shows, a picture, a timer, the time or a lightbar's color, in windows above your game on any PC ([#560](https://github.com/hifihedgehog/PadForge/issues/560)).
- Keyboard is a new menu style: the controller types into any Windows program on a Grid, a Split keyboard or a daisy Wheel, opened by any input you pick or by a text box taking focus, with word suggestions from Windows ([#566](https://github.com/hifihedgehog/PadForge/issues/566)). Hotbar is another, Steam Input's hotbar, and a Steam config's Show Keyboard and hotbars import as these two.
- Twitch Chat lets your stream's viewers play a slot by typing commands such as !a, !a+b or !a500ms in chat, taking turns with !claim, while the controller shows on stream as an OBS browser source. It has not run against a live channel yet ([#555](https://github.com/hifihedgehog/PadForge/issues/555)).
- Use Only in PadForge takes a USB keyboard or mouse away from Windows, so its keys and buttons reach only your mappings and macros, and takes a precision touchpad the same way while PadForge runs. The switch and its restore have run on one keyboard and one mouse, and no key or button read through PadForge has been confirmed yet ([#549](https://github.com/hifihedgehog/PadForge/issues/549)).
- A second-model DualShock 4 on a cable, or on Sony's USB wireless adapter, plays PadForge's sound through its speaker as well as its headphone jack, not yet run on such a pad ([#546](https://github.com/hifihedgehog/PadForge/issues/546)). Sony pads get their headset route back when PadForge lets them go. A DualSense can show its battery charge on its player lights, Battery Alerts can repeat the low notice and announce a full charge, and the Device Dossier shows a pad's firmware version. Slot cards show a type chip and the Preset name in place of the seven type tiles ([#545](https://github.com/hifihedgehog/PadForge/issues/545)).
- Fixes. A Mayflash DolphinBar's empty slots no longer become Wii Remotes, and a remote keeps its slot assignment in any bar slot. No DolphinBar has run the fix yet ([#562](https://github.com/hifihedgehog/PadForge/issues/562)). A keyboard key or mouse button that alone triggers a macro no longer reaches other programs when its device has Consume Mapped Inputs on. A device event while PadForge exits no longer hangs it.
- Bundled: HIDMaestro 2.1.0 with 337 device profiles, and BthPS3 3.2.1.

</details>

<details>
<summary><b>New in 5.2.0:</b> driving games' telemetry as controller inputs, DSX game mods with no DSX installed, the Novint Falcon as a force-feedback stick, keyboard screens, and DualSense haptics on every rumble pad</summary>

- Driving games send PadForge their speed, RPM, gear, pedals and steering: Forza, F1, the Codemasters rally games, EA SPORTS WRC, BeamNG.drive, Live for Speed, Project CARS 2, Automobilista 2 and the truck simulators over the network, and Assetto Corsa and Assetto Corsa Competizione through shared memory. Turn on Listen for Game Telemetry on the Dashboard, and the values appear as a Game Telemetry row on the Devices page, ready to map like any controller's inputs, start macros, or play adaptive trigger effects on a DualSense. Custom Formats describes a game PadForge does not know, field by field, and Forward to Port passes every packet on to a program such as SimHub.
- Game mods made for DSX now send to PadForge, with no DSX installed. These fan mods give the Grand Theft Auto games, Red Dead Redemption 2, Skyrim, Fallout 4 and others adaptive triggers. Turn on Accept DSX Game Mods, and their trigger effects, lightbar, player lights and mute light play on the PlayStation controllers on your virtual controllers.
- A Novint Falcon runs through Force Dimension's SDK. Its handle is a stick and its grip's four buttons are buttons, and a game's rumble and force feedback push back on the handle, with a self-centering Joystick feel or an Aim feel that moves like a mouse. No Falcon has run against PadForge yet.
- The screens on Logitech's GamePanel devices, among them the G15, G19, G510 and G13, on the Mad Catz S.T.R.I.K.E. 7 and on a phone running Logitech Arx Control show the profile, a clock, play time, a stopwatch, a picture or a PlayStation controller's lightbar color. The keys beside each screen map as buttons. None of these screens has run against PadForge yet.
- A game that plays a DualSense's haptics as audio now rumbles every rumble pad on that virtual controller, and Bass Shakers follow the haptics too ([#522](https://github.com/hifihedgehog/PadForge/discussions/522)).
- A Bluetooth DualShock 4 plays sound through its headphone jack, and its headset microphone works ([#528](https://github.com/hifihedgehog/PadForge/issues/528)). A second-model DualShock 4 (CUH-ZCT2) on a cable now plays PadForge's sound through its headphone jack. On a cable or on Sony's USB wireless adapter, a DualShock 4 takes the slot's macro sounds only while headphones are plugged in. Steering Angle Rumble can play on one motor ([#510](https://github.com/hifihedgehog/PadForge/issues/510)), and axis macros set a virtual DualShock 3's button pressure ([#530](https://github.com/hifihedgehog/PadForge/issues/530)).
- HIDMaestro 2.1.0 keeps virtual Xbox 360 controllers working through sleep, delivers every frame once and in order, and holds up when every processor is busy. In HIDMaestro's own test under that load, a virtual DualShock 4's slowest frame took 1.4 ms instead of 360.
- Fixes. Fanatec wheel commands go out on report 0x01, the report Fanatec bases read. They went out on report 0x00, so a CSL DD felt no force feedback, and no Fanatec base has run the fix yet. PadForge no longer rewrites PadForge.xml every 30 seconds while nothing changes. The web controller starts once another program frees its port, and a wheel's RPM shift lights follow F1 22 and F1 25. A DualShock 4 on Sony's USB wireless adapter plays in stereo, where it played a mono mix in the right ear only, and Master Volume sets the level of a DualShock 4's and a Wii Remote's macro sounds.
- Bundled: HIDMaestro 2.1.0 with 337 device profiles, and BthPS3 3.2.1.

</details>

<details>
<summary><b>New in 5.1.0:</b> HIDMaestro 2.0 with faster virtual controllers, an interface in 109 languages that works with screen readers such as NVDA, mice and keyboards that light up with the game, and haptic mice that rumble with it</summary>

- HIDMaestro 2.0, the driver behind PadForge's virtual controllers, is rebuilt around data. Each of its 337 device profiles now carries everything specific to its device, from the layout of its input to a PlayStation pad's calibration replies and a Switch Pro's handshake, and the driver holds no code written for any single device. A new controller of a known kind needs only a new file. It is faster too. HIDMaestro timed 2.0 against its last 1.x release: a virtual DualShock 4 appears in 217 ms instead of 467, an Xbox 360 controller in 358 ms instead of 674, and a DualSense's input reaches the game in 48 microseconds instead of 66. A PlayStation controller that Steam holds open no longer stays broken until a reboot after PadForge removes it.
- PadForge now works with screen readers, so blind and low-vision players can use it. The screen reader speaks a name for every control the Tab key reaches, in PadForge's language, says which tile is picked and whether a switch is on, and reads status messages as they happen while PadForge is in front, so nothing talks over a game. Tiles, chips, curve points and dialogs all work from the keyboard. Tested with NVDA. Mouse users see no change.
- The interface comes in 109 languages, up from 10. Of those, 42 are complete, British English among them, and the rest show English wherever a string is missing. Arabic, Persian, Urdu and Central Kurdish lay the interface out right to left, and Chinese, Japanese and Korean draw in their own fonts. Until you pick a language, PadForge uses your Windows display language.
- Mice and keyboards now light up with the game, and haptic mice rumble with it. Assign one to a virtual controller, turn on Control This Device’s Lighting, and it takes that controller's lighting in any mode a DualSense lightbar has. On a PlayStation controller it glows the color the game picks. The haptic mice are the Logitech MX Master 4, the SteelSeries Rival 500, 700 and 710, and Logitech's iFeel mice once they run on PadForge's driver. PadForge lights Logitech, Razer, SteelSeries and Windows Dynamic Lighting devices itself while their own app is closed, and through G HUB, Logitech Gaming Software, Synapse or GG while it runs. Headsets, mousepads and Razer Sensa HD gear follow through their vendor rows on the Devices page, which replace the Dashboard's Lightbar Mirrors and Sensa switches. A switch that was on carries over.
- A Keyboard + Mouse slot can now type and point through a virtual keyboard and mouse: pick one of 51 keyboard and 52 mouse models, and programs see that model. Windows input still works as before. The preview draws the keyboard you picked, key for key, with the mouse's buttons, wheel and tilt, and a click on any of them maps it.
- Settings can now remove HIDMaestro, and the PlayStation Bluetooth drivers, from the PC. Each removal shows what it takes and what it keeps before it starts.
- MIDI works without Windows MIDI Services, whose installers Microsoft removed on October 1. On Windows 11 24H2 and later, Settings installs PadForge's own build of that runtime. Everywhere else, each MIDI slot sends to a MIDI port you pick on its page. Once Windows has its built-in MIDI API, PadForge uses that.
- The PS VR Aim Controller maps as a gamepad, and the NYXI Hyperion 3 and other Joy-Con 2 clones that speak the console protocol connect over Bluetooth. PadForge now knows 1,110 devices by USB identity. A wheel's rotation slider stops at that wheel's own limits, and clearing Set Rotation Range leaves the range to the wheel's own software ([#512](https://github.com/hifihedgehog/PadForge/discussions/512)).
- Fixes. A number box saves every change, arrow clicks included ([#511](https://github.com/hifihedgehog/PadForge/discussions/511)). Hide from Games hides a vJoy joystick ([#515](https://github.com/hifihedgehog/PadForge/discussions/515)). A Wii Remote that reconnects with its IR camera off gets the camera back, so aiming works again ([#484](https://github.com/hifihedgehog/PadForge/discussions/484)). A USB controller PadForge hides is taken away from a game or launcher that opened it first. A Switch 2 Pro slot presses the control each row names, and Paste and Copy From carry the mappings between slots of different layouts.
- Bundled: HIDMaestro 2.0.3 with 337 device profiles, and BthPS3 3.2.1.

</details>

<details>
<summary><b>New in 5.0.0:</b> analog keyboards with Rapid Trigger, Bliss-Box adapters, a Wii Remote light gun, motion from a stick, and 350 more devices known by USB identity</summary>

- **Analog keyboards.** Turn on Read Analog Keyboards in Settings and a Hall effect or analog keyboard reports how far each key is pressed, as its own row on the Devices page: more than 370 models from 101 brands, Wooting, Razer, Keychron and NuPhy among them. A key maps to a button, a trigger or a stick axis, and two macros on one key, each with its own depth, make a soft press and a full press. Your typing is untouched. A Set Chroma Color macro action paints every Razer Chroma device while it runs.
- **Rapid Trigger and Toggle.** Two new Primary Modes on a mapping row. Rapid Trigger releases and presses again on short moves of any input with depth: analog keys, triggers, sticks, MIDI controls. Toggle latches: one press holds the output, the next lets go.
- **Bliss-Box adapters.** Read Bliss-Box Adapters names each port for the retro controller plugged in and maps it the way SDL maps that console's pad, or the way RetroArch's Bliss-Box files do where SDL has no mapping. It reads a DualShock 2's pressure-sensitive buttons, drives rumble, shows pictures on a Dreamcast pad's VMU, and backs up and restores an N64 Controller Pak.
- **Motion from a stick or buttons.** Motion Pitch, Yaw and Roll rows give a PlayStation, Nintendo or Valve virtual controller motion from any input. Speed turns the controller while the stick is held. Angle leans it and levels it when you let go.
- **A Wii Remote is a light gun.** Calibrate it to your screen from its Light Gun section on the Devices page, four targets and a press of B each, and the crosshair lands where the remote points. The aim corrects for twist. A Namco GunCon 2 calibrates the same way.
- **DualShock 3.** Its gyro measures yaw only, so Pitch and Roll Simulation fills pitch and roll from the accelerometer. The pad gets its own 3D model and 2D art, and the DualShock 3 (SIXAXIS): Full preset presents it the way PCSX2 and RPCS3 read it, pressure on ten buttons included. An original Xbox controller with one of the 63 listed IDs fills its pressure rows on its own.
- **Controllers Windows leaves unusable.** Bluetooth LE pads, the iCade, serial I-Force wheels with their force feedback, DJI RC remotes over the network, clone Xbox 360 receivers, the Xbox 360 chatpad and uDraw, the Ring-Con, the PS Move Sharp Shooter and Racing Wheel, Namco USIO boards and more. PadForge now knows 1,108 devices by USB identity, up from 758, 289 of them pads the community SDL_GameControllerDB maps.
- **The web controller on plain HTTP, and menus on the phone.** Also Serve Plain HTTP adds a second address behind a ten-character access code, for browsers that refuse a self-signed certificate and for tunnels. Web Menus shows a slot's Touch Grid menus on the phone as pages of tiles, and menu cells and layers take emoji and pictures as icons.
- **Fixes.** A new profile's macros survive a restart ([#487](https://github.com/hifihedgehog/PadForge/discussions/487)). A mapped Numpad Enter is consumed ([#486](https://github.com/hifihedgehog/PadForge/discussions/486)). Player and World gyro space turn the same way as Local. The abstract Gamepad names appear only under (Any Device).
- **Bundled:** HIDMaestro 1.10.1 with 232 device profiles, and BthPS3 3.2.1, which carries the fix for the Windows stop error a DualShock 3 could cause when it disconnected over Bluetooth. PadForge updates an older BthPS3 at launch.

</details>

<details>
<summary><b>New in 4.5.3:</b> updates from inside PadForge, motion that survives an early save or a copy, and 2D labels on the first click</summary>

- **PadForge updates itself.** Settings has a new Updates card. It checks GitHub 20 seconds after launch and every 12 hours, downloads the build for your processor, checks it against the SHA-256 checksum GitHub publishes, and installs it when you click Install and Restart, or at the next launch with Install Updates Automatically on. Include Pre-Releases adds the latest dev build. Diagnostics now shows the build beside the version. 4.5.2 and older have no updater, so reaching 4.5.3 takes this one manual download.
- **Motion stays on after an early save or a copy.** A PlayStation slot saved before its DualSense arrived, or a slot filled by Copy and Paste or Copy From from a slot whose pad it lacks, came up with Motion Gyro and Motion Accelerometer empty. An empty motion row switches motion off, so the virtual DS4 had no gyro. Both paths now leave those rows for the auto-map to fill. A slot made before this fix keeps its empty rows: map them by hand, or delete the slot and add it again.
- **The 2D annotation labels draw when you turn them on.** They used to appear only after the window was resized.

</details>

<details>
<summary><b>New in 4.5.2:</b> HidHide, Vosk voice recognition and Xbox Elite paddles on Windows on ARM, and USB Elite paddles that stay on across Windows updates</summary>

- **Windows on ARM gains HidHide, Vosk voice recognition and Xbox Elite paddles.** They work there as they do on x64. 4.5.1 said HidHide had no ARM64 driver. It has one.
- **Elite paddles over USB and the Xbox Wireless Adapter stay on across Windows updates.** That route reads an undocumented Windows format, so the input library checks the Windows files behind it before switching it on. The check was five exact file hashes, which a Windows update broke. It now accepts a family of versions: Windows 11 24H2 or 25H2 at build 26100.8973 or 26200.8973 (July 28, 2026) or later, with version 3 of the GameInput redistributable, or with none. On Windows 10 and older Windows 11 that route stays off, and paddles are read over Bluetooth only.
- **A voice macro no longer crashes PadForge after a temp cleanup.** A cleaner that removed the cached speech model's files and left its folders made the speech engine hand back an empty model, and the first recognizer built on it took the app down. PadForge now checks the model and unpacks it again.

None of the ARM64 work has run on ARM64 hardware yet. [Requirements](#windows-on-arm) lists what the ARM64 build still lacks.

</details>

<details>
<summary><b>New in 4.5.0:</b> a VR headset and its controllers as input, Logitech G-keys, a phone's controller through the browser, and an install 30% smaller</summary>

- **A VR headset, without a VR game.** Enable OpenXR Headset Input on the Dashboard and the headset's pose arrives on the Head Tracker device as the same six axes OpenTrack uses. A Quest on Link or Air Link has to go through SteamVR's runtime, since Meta's cannot run the background session PadForge needs. So far the input has run only against SteamVR's runtime, with no headset attached. PadForge talks to the runtime directly instead of through the Khronos loader, so it can pick a runtime for itself without touching the machine's default and no other program's API layers enter its process. The session draws nothing, so no VR game has to be running.
- **Your VR controllers become gamepads.** Each hand is its own device row: six pose axes in the same order as the head's, named Controller rather than Head, plus the thumbstick, trigger, grip, and four buttons. Oculus Touch, Valve Index, and the Khronos simple profile are all suggested and the runtime picks the match. Left and right are separate devices, and a controller that goes to sleep returns its axes to rest after a second.
- **Per-axis head tracking ranges.** Any one of the six axes can pin its own range while the rest follow the shared pair, for when neck rotation and leaning cover very different distances.
- **Logitech G-keys, without burning a keycode.** Tick Read Logitech G-Keys in Settings and the G-keys arrive through Logitech's own SDK as their own device row: 29 keys in each of M1, M2 and M3, plus a Logitech mouse's buttons 6 through 20. No programming a G-key to type some real key that then fires in every other program.
- **A controller paired to your phone, through the browser.** The Browser Gamepad page forwards a pad the phone or handheld can see over the Gamepad API, with rumble where the browser offers it. iPhone Safari offers none. Controls past a slot's shape are dropped, and the page says how many.
- **Pens and drawing tablets are input devices.** A Windows pen reports its barrel buttons, its eraser, inversion and in-range as named buttons, and its contact rides the touchpad lane. There is no tilt or twist, and the row is excluded from (Any Device) sources, so bind it by name.
- **Keyboard and mouse surfaces.** A Preset chip, a preview that follows it, and a per-slot surface mode that persists.
- **Menus gained a Layer picker, a stay-open mode, and per-cell icon size.**
- **The install is 30% smaller and starts faster.** 412.3 MB down to 289.2 MB, and startup from 6.26 s to 5.58 s. Each controller atlas now ships in the format that suits it, opaque ones as JPEG, and 352 duplicate meshes were dropped for a shared geometry table. The transparent atlases and the speech model are stored uncompressed inside a Brotli stream instead of being deflated and then compressed again, and the meshes are Brotli-packed rather than deflated.
- **Eight new Xbox Series skins**: Sonic the Hedgehog, Razer, Captain America, Boba Fett, The Mandalorian, Stormtrooper, Darth Vader, and Star Wars: Squadrons.
- **Always Show in System Tray** is its own setting, so the tray icon no longer depends on Close to System Tray.
- **A virtual pad reports a real battery level.** Two off-by-one defects, one in the DualShock 4 packer and one in HIDMaestro's XInput reply, had every virtual pad reading flat.
- **A game's DualSense trigger feedback reaches the pad.** The virtual pad carries the physical DualSense's trigger feedback bytes instead of zeroing them, so a game that reads them back sees the truth.
- **Rumble on Padix PlayStation converters**, written directly as the 9-byte motor report.
- **Proportional steering-angle rumble** on wheels.
- **Signed BthPS3 2.12.0** is bundled, and an older install is upgraded in place.
- **Elite paddles heal themselves** across every transport and focus change.

</details>

<details>
<summary><b>New in 4.4.0:</b> Valve hardware from an Extended slot, head tracking from OpenTrack, your desk lighting up with the pad, and the buttons a handheld PC hides</summary>

- **Valve hardware from an Extended slot.** A Steam Deck Controller, a Steam Controller (Wired), a Steam Controller (2026), and Composite variants of the first two, each with Valve's own vendor and product IDs. The Composite and 2026 profiles pack Valve's native input frame with both trackpads and the rear buttons, and a one-to-one automap lands a real Valve pad's controls straight across. The two Steam Controller bodies in the 3D preview are meshed from Valve's published CAD.
- **Handheld PCs give up their hidden buttons.** Rear paddles, menu keys, wheels, and vendor hotkeys on the Legion Go, ROG Ally, GPD Win, OneXPlayer, AYANEO, AYN, Zotac Zone, and MSI Claw become named buttons by watching you press each one, through a typed key combination, a vendor HID report bit, or a vendor WMI event. No per-model table ships. The machine's own gyroscope joins as a System Motion device.
- **Head tracking from OpenTrack.** OpenTrack's UDP output, port 4242 by default, and the FreeTrack 2.0 shared memory both arrive as one Head Tracker device with six axes: yaw, pitch, roll, and the three translations. Turn it on in the Dashboard's Head Tracking section.
- **The desk lights up with the pad.** Razer Chroma and Logitech LIGHTSYNC devices take the virtual pad's lightbar color, and Razer Sensa HD hardware plays its rumble. Three Dashboard toggles, each one a profile can carry. Chroma and Sensa need Razer Synapse installed and LIGHTSYNC needs G HUB, since each runs on the vendor's own engine.
- **The Steam Controller 2026 plays a DualSense persona's haptics as PCM.** Wired or on the dongle, the persona's authored haptic track streams to the pad's own actuators instead of collapsing to a tone, with sound macros, the system-audio mirror, and swipe ticks riding the same stream. Over Bluetooth the pad stays on the tone lane.
- **A macro can change the shift layer.** A Switch Layer action jumps the slot to Base or to any layer you authored, and it holds until another switch, a Latch or Cycle activator, or a profile change. A shift activator can carry an Only While in Layer condition, checked when the input goes down and held for the whole press, so one button can mean something different on every layer.
- **Menu cells fire macros, and the icons are yours.** A radial or grid cell can run a macro instead of pressing a button. An icon package is one zip of images with a .pficons extension, added from the Menus tab and read straight from the file without unpacking.
- **Launchers and scripts switch profiles.** Turn on Allow External Control by Launchers and Scripts and PadForge serves a local named pipe that Playnite, LaunchBox, or a one-line script can activate a profile through. The profile is held until the script releases it or you switch one yourself.
- **A profile can carry its own polling rate**, 1000 Hz down to 62.5 Hz, overriding the Settings interval while that profile is active.
- **Quick Charge drops the Bluetooth link when the pad plugs in.** A controller that reports it is charging over USB has its radio link dropped, so it charges without powering the radio. Any USB power source counts, wall chargers included.
- **The Wii Remote learns how it is held.** A Grip card on the Gyro tab rotates the gyro, the accelerometer, gravity, and the D-pad into the game's frame for Pointing, Sideways (Face Up), Wii Wheel (Face Toward You), or Upright.
- **Motion Shake is a mapping source**, and on a Wii Remote the aux entry names itself Nunchuk Shake.
- **Assignment prompts.** When a device connects while a virtual controller's page is open, PadForge offers to assign it there, with two opt-outs in Settings. Keyboards, mice, touchpads, and media keys are never offered.
- **Hide from Games reaches an XInput interface buried inside a composite pad**, the shape a handheld's built-in controller and a pad on an Xbox 360 wireless receiver both have. A device row you deliberately left visible keeps its own nodes.
- **The Dashboard and Settings pages run in the order they mean**, and the driver status strip left the Dashboard for Settings, where the drivers are installed.
- **Fixes:** pressure-scaled turbo takes its direction from the trigger instead of reading a stick's lower half backward, a dual-connected Sony pad drops its stale radio link when the wired audio sink builds, switching an Extended slot's profile carries the bindings across and maps the new ones, phantom adaptive triggers no longer appear on Virtual Xbox 360 slots, and unassigning a device drops its per-slot config instead of leaving it behind.

</details>

<details>
<summary><b>New in 4.3.2:</b> crossfeed, a graphic EQ, and a limiter for the DualSense headset jack, and Copy / Paste that really carries the whole slot</summary>

- **A processing chain for the DualSense headset jack.** Under Output Path on the Audio tab, three stages run on everything the slot plays before the pad encodes it. **Crossfeed** mixes a little of each channel into the other the way a room does, with bs2b's six classic presets, Jan Meier, the bs2b default, and a Custom level with its own cutoff and feed sliders. A **graphic parametric EQ**: a log-frequency curve with one draggable handle per band, drag for frequency and gain, wheel for width, with typed rows underneath and six band types. A **limiter**, on by default, so a boosted band never clips the pad's encoder.
- **AutoEq import.** Download the Custom Parametric Eq for your headphones from autoeq.app and click Import from File. The bands, the preamp, and the enable all land, and a status line says what it did. The clipboard import stays for profiles that arrive as text.
- **Follow Headphone Jack works without a virtual DualSense.** The jack was only ever read by the virtual-pad lane, so with none on the slot it never switched and Mirror System Audio played into a muted path. PadForge reads the jack from the pad itself now, USB or Bluetooth.
- **Slot Copy and Paste carry everything.** The Bass Shakers, SOCD, and Keep Awake settings and the slot's macros ride the clipboard along with the mappings, shift layers, menus, and per-device tuning they already did. Paste replaces the target's macros rather than adding to them.
- **The band-type picker is localized**, and the EQ editor's frequency ceiling matches the engine's.
- **The DualShock 3 shows its pressure axes** without Raw Joystick Mode again, after the 4.3.1 sparse-axis change computed the list too early.
- **Fixes from the audits:** a Move Navigation hand-mapped "Axis 15" no longer reads as foreign and strips the slot, the EQ grid rebuilds on every device-config swap rather than only on a device switch, an engine restart no longer leaves the firmware speaker path unasserted, a failed headphone-jack open no longer respawns a reader every five seconds, and the Mappings-tab paste stops the slot's macro sounds before replacing its macros.

</details>

<details>
<summary><b>New in 4.3.1:</b> the Navigation controller over Bluetooth, idle disconnect for the DualShock 3 family, and only the inputs a pad actually has</summary>

- **The PlayStation Move Navigation controller works over Bluetooth.** It pairs over WinUSB, takes its address from its own device node, pairs itself on the dock like the Move, and follows DsHidMini's connect-time order exactly: output report first, then the input stream, then one enable packet and never a repeat.
- **Idle Disconnect for the DualShock 3, PlayStation Move, and Navigation controller**, off by default, set in minutes on the device's Power section.
- **Only the inputs a pad actually has.** A Navigation controller listed every DualShock 3 button and axis it shares a report layout with. PadForge asks the pad which standardized buttons and axes it declares and shows only those, numbering preserved. The PlayStation Move and the VR controllers had the same defect and the same fix.
- **Button numbering stays SDL's positional numbering while a device is offline**, so a button keeps one number either side of the boundary (discussion #344).
- **A Switch 2 Pro Controller entry survives a restart**, and PadForge stops rewriting its settings file while idle.
- **Full Screen works from a maximized window** (discussion #342), and the sidebar keeps one active bar (discussion #340).
- **The DualSense sends its connect-time LED release over Bluetooth**, so the lightbar comes up under PadForge's control on a fresh connection.
- **The offline voice model ships inside the executable**, repacked with spec-correct separators.

</details>

<details>
<summary><b>New in 4.3.0:</b> a rebuilt web controller, voice macros, PlayStation Move, VR devices as sources, and Remote Link over the internet</summary>

- **The web controller, rebuilt.** Ten controller layouts instead of two: Xbox 360, Xbox One, Xbox Series X|S, DualShock 4, DualSense, DualSense Edge, Switch Pro, Switch 2 Pro, Steam Deck, and Steam Controller. The DualShock 4, DualSense, and Xbox Series cards carry color finishes you pick before opening them. The DualShock 4 and DualSense layouts draw the slot's LED color on the pad's own lightbar, and the DualSense adds its player indicator row, both configurable from the Lighting tab like the physical pads. Triggers get analog sliders, and the Steam layouts carry both trackpads and the rear buttons.
- **Your phone's motion, as a source.** The page reads the handset's gyroscope and accelerometer and streams them to the slot. Browsers only hand out sensor data over a secure connection, so PadForge binds a self-signed certificate and serves over HTTPS, with a QR code on the Dashboard to get the phone there.
- **Build your own pad.** A builder that starts from a blank surface and lets you drag sticks, buttons, triggers and touch areas to where your thumbs actually are, saved with your settings.
- **Voice macros.** Registered phrases spoken into a microphone fire macros, recognized offline by Vosk with no account and no cloud. The model ships inside PadForge, so it works on a machine that has never been online.
- **PlayStation Move and Navigation controllers** over USB and Bluetooth, including the Move's sphere and motion.
- **Real VR devices as input sources.** A headset's pose and its motion controllers become mapping sources, so what you are holding in VR can drive a flat game.
- **3Dconnexion SpaceMouse.** The 6DoF puck reports as a mapping source, all six axes.
- **Remote Link over the internet.** Dial another PadForge PC by code with no VPN and no port forwarding.
- **Pressure-sensitive turbo.** The repeat rate follows how hard the button or trigger is pressed.
- **Trackball momentum** on sticks, plus clamp and gain knobs for the touchpad's existing momentum.
- **Gyro Tilt.** A degree-ranged tilt mode alongside the existing rate mode, with Gyro Lean documented and its Sensitivity dial fixed, plus a Recenter action and independent yaw and roll inversion.
- **Low-battery notifications**, plus an identify buzz that rumbles any device so you can tell which one it is.
- **A Diagnostics section in Settings.** Versions to paste into a report, a log you can switch on without a launch flag, and a Save Snapshot button that writes out the last few minutes of engine events even when logging was off.
- **Mapping picker** gains find-as-you-type and device filtering, and the search filters the table.
- **Moza wheels** recognized, and **DualSense effect passthrough** for games that drive the triggers themselves.
- **Anti-deadzone floors the stick pair** rather than each axis, which closes the gaps that showed at the cardinals.
- **Mirror System Audio** no longer cracks over Bluetooth when the loopback ring runs dry under bursty capture.

</details>

<details>
<summary><b>New in 4.2.0:</b> VR controllers, headset head tracking, controller audio and microphone, and starter profiles</summary>

- **Virtual VR controllers.** A VR slot presents a full SteamVR left and right hand pair, driven by any controller, keyboard, or motion source you map to it. One slot serves both hands, every stick, trigger, grip and button is a mapping target, and the game's haptics come back out through the device you are actually holding. PadForge installs the SteamVR runtime itself if you do not have it, with no Steam account and no Steam client, to a folder you choose.
- **Headset head tracking.** Sony headphones that carry a head tracker, confirmed on the WH-1000XM5 family, become a motion source. Turn your head to aim, lean, or drive anything that takes gyro. Discovery is by capability rather than a model list, so any headset exposing the same sensor collection works.
- **Controller audio and microphone.** An opt-in virtual USB persona carries the DualSense's voice-coil haptics, its speaker, and its microphone, so authored haptics and controller audio reach the pad the way a PS5 does it.
- **Bundled starter profiles.** Thirteen general-purpose archetypes, from twin-stick to racing to space sim, ready to apply to any controller instead of starting from an empty grid.
- **Keep Controller Awake.** Holds a small idle deflection so games stop cutting vibration the moment you touch the mouse or keyboard.
- **Sony calibration reports.** Virtual DualSense and DS4 controllers now answer the calibration feature report that games with native PlayStation support demand, so those titles stop rejecting them.
- **DualShock 3 first-run pairing.** Seven stacked defects in the driver install are fixed, so a clean machine pairs instead of flashing forever.
- **Steam Controller 2015 rumble** emulated on the touchpad haptics, plus a fix for the Bluetooth swipe-haptic stall that made the touchpad mouse teleport.
- **Left Joy-Con gyro** gains the Horizontal (Yaw + Roll) blend, and **IR Brightness** works on a combined Joy-Con pair.
- **Controller finishes in the preview.** Ten DualSense colorways including Spider-Man 2 and Final Fantasy XVI, thirteen Xbox Series finishes, and the DualSense Edge as its own model family.

</details>

<details>
<summary><b>New in 4.1.0:</b> Steam Workshop config import, DualShock 3, Wii pointer modes, and a new look</summary>

- **Steam Workshop config import.** Browse the community controller configs on the Steam Workshop and translate the one you pick into a PadForge profile, over an anonymous Steam connection with no account.
- **DualShock 3 controllers.** Plug one in over USB and PadForge binds it with WinUSB on the spot, or pair it over Bluetooth from the Devices page, which installs a signed BthPS3 driver on demand. Sixaxis motion, ten pressure axes, rumble, the player LED, and battery all report.
- **Wii pointer modes.** The Wii Remote's IR camera becomes an on-screen pointer, with an FPS-mouse mode, aspect-corrected border modes, and a freeze that holds position when the sensor bar leaves view instead of snapping to a corner.
- **Mouse gestures.** Hold a mouse button and flick up, down, left, or right to fire an action.
- **Stick Trim.** A stick ramps a held digital trigger into a smooth analog press.
- **SOCD cleaning.** Opposite key presses on the Keyboard & Mouse controller resolve with last-wins (Snap Tap), first-wins, or neutral.
- **Guide button LED brightness.** Dim the Xbox button on Xbox One, Elite, and Series pads over USB, and the 2015 Steam Controller's home LED, fixed or following the battery.
- **Shift layers** gain a long-press activation delay and an inactivity auto-cancel.
- **Text Block macro action** types text a character at a time.
- **Clone Device 1:1** copies a device's controls onto an Extended slot in one click.
- **Raw Axis N sources** up to 24 axes.
- **Nintendo virtual controller.** A virtual Switch Pro Controller through HIDMaestro, with gyro passthrough and HOME LED control.
- **Bass Shakers.** Game rumble and force feedback route to any audio output as low-frequency tones, four voices with per-voice frequency and gain.
- **Flick Stick.** Flick sources on either stick or a touchpad, with a rotation offset card.
- **Twelve macro fire modes.** On Single / Double / Triple Press, On Long Press, On Short Press, Toggle, and Turbo join the original five.
- **Axis macro actions.** Latch a virtual axis to a value, release it, or scale it from a macro.
- **Macro layer scope.** A macro can limit itself to chosen shift layers.
- **SOCD on controller buttons.** Opposing-pair cleaning beyond the Keyboard & Mouse controller, per slot.
- **Pressure-sensitive touchpads.** Per-finger pressure as mapping sources.
- **Touchpad swipe haptics** tick the pad as a finger travels, and a **custom activation button** arms mouse gestures from any recorded input.
- **HOME LED on Switch controllers.** Fifteen brightness steps on Switch Pro and right Joy-Con, joining the Xbox Guide LED control.
- **Joy-Con pair audio follows the motor.** Haptic tones play through the coil the game drives.
- **Left Joy-Con aux motion.** A paired Joy-Con exposes the left half's gyro and accelerometer as separate sources.
- **Per-source Acceleration, Invert Output, and Fire on Release.** New per-row tuning, plus activators that fire when released.
- **Trackpad pointer response.** A libinput-derived acceleration curve makes touchpad-as-mouse feel like a laptop trackpad.
- **Trackball momentum.** Flick the touchpad or the mouse stick and the cursor coasts to a stop on real constant-friction physics (a port of the Steam Controller driver's own trackball), with glide, fling boost, threshold, speed cap, and a stacking mode that builds speed across swipes.
- **Time-based cursor rates.** Keyboard + Mouse cursor and scroll speeds are real rates, independent of polling rate.
- **Clear All clears everything.** The Mappings tab's Clear All resets sources, options, and tuning in one confirmed step.
- Carrying forward from 3.5 and 3.6: Wii Bluetooth pairing, Remote Link across PCs, native wheel force feedback, MIDI in and out, and controller-speaker audio.

Full documentation at [padforge.org/docs](https://padforge.org/docs/). Every device PadForge recognizes by USB identity is on the [supported devices list](https://padforge.org/docs/devices/supported/).

</details>

---

## Quick start

1. Download the `win-x64` zip from the [latest release](https://github.com/hifihedgehog/PadForge/releases/latest) and extract `PadForge.exe`. On Windows on ARM, take the `win-arm64` zip.
2. Run it. PadForge always runs elevated, so Windows shows the UAC prompt at startup. The first Xbox, PlayStation, Nintendo, or Extended virtual controller it starts installs HIDMaestro inside that same elevated session.
3. On a first run, Home asks **What should games see?** Click Xbox, PlayStation, or Keyboard + Mouse. PadForge makes that virtual controller for the controller you have connected, with its buttons, sticks and triggers mapped 1:1.
4. For each controller after that, click **Add Controller** on Home or in the sidebar. Under **Driven By** pick the device, then click a type: Xbox, PlayStation, Nintendo, Keyboard + Mouse, Extended, MIDI, or VR.
5. To put another device on a controller, open the Devices page and drag the device onto that controller in the sidebar, or turn the controller on under **Used By** in the device's panel. Most controllers auto-map on assign. For the rest, click **Map All** to walk every button in one pass, or click a control on the picture in the **Mappings** section and press the input that should drive it.
6. Launch your game. The game sees the virtual controller as real hardware.

Most games "just work" after step 5. If a game sees both your physical and virtual controller at once, install HidHide from the **Drivers** group in Settings to hide the physical one.

From 4.5.3 on, the **Updates** card in Settings keeps PadForge current. It checks GitHub on its own and installs a new version in place, settings untouched.

Everything has a place in the sidebar: **Home**, **Devices**, **Profiles**, **Extras**, then one entry for each virtual controller, with **Settings** and **About** at its foot. Press Ctrl+K anywhere, or click the box in the title bar, to find a page, a controller, a device, a profile, a setting or an action. A result opens its page and shows the control.

![Search, opened with Ctrl+K](screenshots/search.jpg)

---

## Remap: that game that won't read your wheel? It will now.

PadForge translates a PS5 DualSense into the Xbox pad a Steam game expects. A Logitech G29 wheel into the gamepad a racing game accepts. A Saitek HOTAS into the gamepad a flight game stubbornly insists on. The game never knows the difference.

A virtual controller's page has a header and six sections: **Mappings**, **Sticks & Triggers**, **Rumble & Haptics**, **Motion & Touch**, **Lights & Sound**, and **Macros & Menus**. The first is named Keys & Mouse, Notes & Controls or Hands on a Keyboard + Mouse, MIDI or VR controller, and a section shows only when the controller and its devices have something for it. The header holds the type chip, the **Preset**, the power switch and **More**, with Copy, Paste, Copy From and Clear All, and under it **Driven by** names each device on the controller.

Mappings has two views. **Picture** shows the controller in 3D or 2D: click a control, then press the input that should drive it. **List** shows every mapping in one table, with a column for each device that drives the controller, and a click on a cell records from that device alone.

![The Mappings section in its List view](screenshots/mappings.jpg)

### Pedals, wheel, and HOTAS throttle. One virtual stick.

One mapping row can read from any number of physical inputs across any number of physical devices. Six combine modes (Strongest, Combined, Average, Either, Both, Only One) plus a drag-and-drop custom formula editor. Cross-device chords so a button on the wheel and a button on the shifter trigger one virtual press. Each source has a Mode picker that sets how it reads: Direct, Incremental, Ramp, Toggle, Rapid Trigger, or Invert On Hold. Ramp builds a stick axis from two keyboard keys. The Up key drives toward +1 and the Down key toward -1, each over an Attack time. Release ramps back to center over a Release time when Autocenter is on, or holds where you left it when off. A Reverse multiplier sets how fast it returns when you press the opposite key.

### Your racing game's speed, RPM and pedals, as inputs.

Driving games send PadForge their telemetry: Forza, F1, the Codemasters rally games, EA SPORTS WRC, BeamNG.drive, Live for Speed, Project CARS 2, Automobilista 2 and the truck simulators over the network, and Assetto Corsa and Assetto Corsa Competizione through shared memory. Turn on Listen for Game Telemetry on the Game Telemetry page, under Extras, and a Game Telemetry row on the Devices page carries speed, RPM, throttle, brake, clutch, handbrake and steering as axes, and the gear as buttons. Map them like any controller's inputs, start a macro when the RPM passes a mark, or play an adaptive trigger effect on a DualSense near the limiter. Custom Formats describes a game PadForge does not know, field by field, and Forward to Port hands every packet on to a program such as SimHub.

![The Game Telemetry page, under Extras](screenshots/game-telemetry.jpg)

### Squeeze a digital trigger like it's analog.

Stick Trim is a combine mode on the mapping row. Hold a digital trigger to arm it, then a stick sets how hard it presses, from a feather to full. Each row gets its own deadzone and ramp rate, and you choose whether that level snaps back to full the moment you let go. A keyboard bumper becomes a trigger you can modulate.

### Every key on an analog keyboard is an axis.

Turn on Read Analog Keyboards in Settings and a Hall effect or analog keyboard gets its own row on the Devices page, with a bar for how far each key is down: more than 370 models from 101 brands, Wooting, Razer, Keychron and NuPhy among them. A key maps to a button, a trigger or a stick axis, at whatever depth it is pressed, and Windows keeps receiving your typing as usual.

![An analog keyboard on the Devices page](screenshots/devices-analog-keyboard.jpg)

### Rapid Trigger, and a Toggle that latches.

Rapid Trigger presses and releases on movement instead of at one fixed point: lift a key a little and it lets go, push it a little and it presses again, the way analog keyboards do it in their firmware. PadForge offers it as a Primary Mode on any input with depth, analog keys, triggers, sticks and MIDI controls among them. Toggle turns any button into a latch: one press holds the output, the next lets go.

![A trigger row in Rapid Trigger mode](screenshots/mapping-rapid-trigger.jpg)

### Copy a controller onto a slot, one to one.

Assign a device to an Extended slot and click Clone Device 1:1 on its Extended Controller card. Every button and axis lands on the matching virtual output, straight through, with no per-input mapping. It works even when the device is assigned but unplugged, so you can set the profile up before the controller is plugged in.

![Clone Device on an Extended slot](screenshots/extended.jpg)

### A virtual Switch Pro Controller.

The Nintendo slot type creates a virtual Switch Pro Controller through HIDMaestro. Games and emulators that speak Switch see the real thing: sticks, triggers, the full button set, gyro passed through from your physical pad, and the HOME button LED under your control. It sits in Add a Controller under Common, beside Xbox and PlayStation.

The **Preset** picker in the controller's header also holds the Switch 2 Pro Controller, in two forms. **Nintendo Switch 2 Pro Controller** is a HID gamepad any program reads, with no motion in its report. **Nintendo Switch 2 Pro Controller: Full** is the pad as it appears over USB, with the gyro, the accelerometer and rumble. Steam reads it, and so does a program whose SDL is built with libusb. Every other program sees a gamepad that never reports, as it does with the real pad on Windows.

HIDMaestro 2.3.0 adds six presets. An Extended slot gains the USB forms of the Nintendo Switch Online Genesis, N64 and SNES pads, and the Joy-Con Charging Grip with a left or a right Joy-Con. They answer the Switch protocol, so SDL opens them as it opens the real ones. An Xbox slot gains **Xbox One S Controller (Model 1708): Full**, a wired Xbox One S pad that Windows' own Xbox drivers bind. No PadForge build has driven any of the six yet.

![Nintendo virtual controller with the Switch Pro preset](screenshots/nintendo.jpg)

### A Steam Deck, or a Steam Controller from either year.

An Extended slot can present a Steam Deck Controller, a Steam Controller (Wired), which is the 2015 pad, or a Steam Controller (2026), plus Composite variants of the first two. Each carries Valve's own vendor and product IDs rather than a stand-in. The Composite and 2026 profiles pack Valve's native input frame, both trackpads and the rear buttons included, and a one-to-one automap lands a real Valve pad's controls straight across. The plain Steam Deck Controller profile carries the identity with a standard gamepad frame. In the 3D preview, the two Steam Controller bodies are meshed from Valve's own published CAD. The Deck's body comes from Handheld Companion.

### A SteamVR hand pair, driven by whatever you already own.

The VR slot type presents a left and a right hand to SteamVR, so a gamepad, a flight stick, a keyboard, or a phone over Wi-Fi can drive them. One slot serves both hands, so there is no left slot and right slot to keep in sync. Every stick, trigger, grip and button is a mapping target, and triggers and grips stay genuinely analog rather than collapsing to on and off. When a game buzzes a hand, that pulse comes back out through the physical device driving the slot.

PadForge installs the SteamVR runtime itself if you do not have it, with no Steam account and no Steam client, to a folder you pick.

Stated plainly, because it decides whether this is useful to you: PadForge does not fabricate positional tracking. The driver parks both hands a fixed distance in front of the headset, so they follow where you look. What you get is the controls. One VR slot is the ceiling, and SteamVR's own Test Controller is not a reliable way to check one.

![The VR slot preview showing both hands](screenshots/vr-preview.jpg)

### Thirteen profiles that work on whatever pad you plug in.

Pick a starter profile from **Get Profiles** on the Profiles page, assign any controller, and play. They cover a kind of game rather than a single title: Desktop, WASD and Mouse, Point and Click, Strategy, Isometric RPG, Twin-Stick, Media Remote, Hotbar, Fighting Games, Emulation, Racing, Space Sim, and Gyro Aim. Nothing is locked, so saving one adds an ordinary profile you can edit.

They never name hardware, which is why one profile drives a DualSense, an Xbox pad, and a Switch Pro Controller the same way. Every profile that moves a cursor offers the touchpad and the stick at once: the stick moves it as a rate, and the moment a finger lands on the pad the cursor goes where the finger is. Hotbar puts thirty-two abilities behind two triggers, eight per trigger with sixteen more on a double tap. Fighting Games ships SOCD cleaning set to Neutral on both axes and binds exactly one directional surface, which is what tournament rules require. Emulation puts save states, rewind, and fast-forward behind a held Back, the way RetroArch's own hotkey modifier works, and mirrors the left stick onto the D-pad for cores that have no analog sticks at all.

![The starter profile gallery](screenshots/starter-profiles.jpg)

### Borrow a controller layout from the Steam Workshop.

Search for a game under **Community** in Get Profiles and PadForge browses the community controller configs published on the Steam Workshop, then translates the one you pick into a PadForge profile: buttons, sticks, triggers, keyboard and mouse bindings, shift layers, and macros. The connection to Steam is anonymous, so no account and no login. It stays off until you turn on Enable Community Configs in Settings, and an import report shows what came across cleanly and what needed a substitute.

![Steam Workshop config browser](screenshots/workshop-configs.jpg)

### Bring your reWASD, DS4Windows or DSX profile.

Open a reWASD config, a DS4Windows profile or a DSX profile under **Import a File** in Get Profiles, or drop the file on the Profiles page. Before anything changes, the preview lists every binding as Clean, Partial or Skipped, each with its reason, and names any program the profile would run. One click makes it an ordinary PadForge profile. reWASD's shifts become shift layers, its single, double, triple and long presses become macros that keep the file's wait times, and turbo, toggles, radial menus and the lightbar on each layer come across. A DS4Windows profile brings its shift modifiers, the special actions in its Actions.xml, its gyro and touchpad output modes, its lightbar, its adaptive trigger effects and its two-stage triggers. A DSX profile brings the controller DSX emulated, its dead zones, its adaptive trigger modes, its stick, motion and touchpad modes, its lightbar, player LEDs and mic LED, and its D-pad bindings. Keyboard and mouse inputs read the merged keyboard and mouse rows, so they work the moment the profile loads.

![The import preview for a reWASD config](screenshots/import-preview.jpg)

### Caps Lock for your controller.

Each slot can carry extra mapping tables that turn on while a button, chord, or axis fires. Six activation modes: Hold, Toggle, Latch, Cycle, Sticky, and No Button. Latch presses a layer on and leaves it on. Press it again for Base, or press a different Latch button to switch. Cycle puts a queue of layers under one control. The activator steps forward, a second Previous button steps back through the same list, and that Previous button can sit on another device. Wrap Around loops past the last layer to the first. Include Base folds the resting layer into the rotation or leaves it out. A No Button layer has no activator of its own and exists only to ride a Cycle queue. Each layer carries its own color and emoji icon, and a Win11-style flyout confirms the active layer the moment it engages. Each layer sets how long its flyout stays: While the Layer Is On, For 2 Seconds, or Never.

### Tap for one thing, hold for another.

A shift-layer button can wait for a long press. Set a hold-to-fire delay on a Toggle, Latch, or Sticky activator, and a quick tap does its normal job while a hold flips the layer. An activator can also fire on release instead of on press, so the layer flips when you let go. A Toggle layer can also cancel itself: leave it untouched for the time you set and it drops back to Base on its own, so you never get stranded on the wrong layer.

### A macro that changes the layer.

A Switch Layer action jumps the slot to Base or to any layer you have authored, and the layer holds until another switch, a Latch or Cycle activator, or a profile change. A shift activator can carry an Only While in Layer condition of its own, so the input counts only while the layer you name is engaged. The check happens when the input goes down and holds for the whole press, so an activator that changes the layer cannot cut its own press short. Scope a Switch Layer macro to a layer and the same button jumps somewhere different from each one.

### Move the mouse, move the stick.

Two new mapping sources, Mouse Position X and Mouse Position Y, read where the desktop cursor sits on screen. Center reads zero, and distance from center pushes the stick toward its edge. (That differs from the Mouse Speed X/Y sources, which read how fast the mouse moves.) Each row using a Mouse Position source gets its own Sensitivity, from 0.1 to 5.0. At 1.0 the stick reaches full deflection when the cursor sits 10% of its monitor's width from center. Raise it for less cursor travel, lower it for more. A Mouse Position source can drive a stick axis, a trigger, or a button. It measures on the monitor the pointer is on, and can start from where the pointer was when steering began.

### Steer with the mouse, the scroll wheel or a trackball.

Mouse Travel holds a wheel where the hand leaves it, from how far the mouse moved. Wheel Travel and Wheel Travel Sideways do the same with the scroll wheel, at a fine-scrolling wheel's full precision, and so does a trackball or spinner axis with Moves Relatively on. Every mouse source can steer Always, While Held and Center, While Held and Stay, or by Toggle, so one mouse can steer and look around. Centering comes back by Spring, From Telemetry (shaped like a car's steering, firmer with speed) or From the Game's Force, and with the mouse's DPI set, travel reads in centimeters. In the Source picker each mouse family says what it does, and Preview shows how it follows your own mouse before anything is mapped. The [Mouse Steering](https://padforge.org/docs/features/mouse-steering/) page lists every setting.

### Flick the mouse. Fire an action.

Hold any mouse button and flick. Up, down, left, and right each fire their own action, and a click while you hold fires a fifth. Bind a flick to a button press, a macro, or a shift layer. A three-button mouse turns into a small command pad. A recorded Custom button can arm the gestures too, so a keyboard key or a pad button holds the gesture state instead of a mouse button.

![Mouse gesture bindings](screenshots/mouse-gestures.jpg)

### Left and right at once? Pick a winner.

Press two opposite keys together and SOCD cleaning decides what the Keyboard & Mouse controller reports. Last-wins (Snap Tap) takes the key you pressed most recently, first-wins holds the one you pressed first, and neutral cancels both. It runs across every key you've mapped, so left/right and up/down both stay clean. The same cleaning also runs on virtual controller buttons: any slot can define opposing button pairs and resolve them with the same three rules.

![SOCD cleaning modes on the Keyboard & Mouse controller](screenshots/kbm-socd.jpg)

### Turn the DualSense pad into a mouse, a stick, or a D-pad.

A Touchpad card in the Motion & Touch section of every slot whose source carries a touchpad surface (DualSense, DualSense Edge, DS4, Steam Controller, Steam Deck, Steam Controller 2026, Web Controller, on-screen Touchpad Overlay, Windows Precision Touchpad). Map a finger to mouse X/Y with per-axis sensitivity and invert, and pick a Response: Simple, or a Trackpad curve that moves the cursor the way a laptop touchpad does. Anchor a virtual analog stick where your finger lands. Drop a wedge-thresholded D-pad on top. The gesture stack covers 4-way and 8-way swipes, taps, longpress, pinch, rotate, two- to five-finger gestures, and shape templates (Square, Triangle, Z, Checkmark, and Circle in either direction). Pressure-sensitive pads expose per-finger pressure as mapping sources, and swipe haptics tick the pad as your finger travels. Click Haptics plays a click when the pad is pressed in and another when it is let go, on a Steam Controller of either year, a Steam Deck, an SInput pad, a DualSense or a DualShock 4. Every toggle saves per pad per slot.

![The Touchpad card](screenshots/touchpad.jpg)

### A macro that types for you.

Drop a Text Block into a macro's action sequence and it types out plain text, one character at a time, at a delay you set. Bind it to a button and a chat line, a spawn command, or a wall of config drops in without touching the keyboard.

![Text Block macro action](screenshots/macros.jpg)

### A menu cell that runs a macro, drawn with your icons.

A slot's radial and grid menus put a page of actions under one button, and a cell can run a macro instead of pressing a button. **Opens With** takes any input on the slot's devices, a touchpad gesture or a menu cell included, or two held together. **Opens On** sets the press that opens and closes the menu: as it goes down, as it is let go, while it is held, a long or short press, or one, two or three presses. **Steer With** then moves the highlight, and with Opens With empty it opens the menu too. The icons are yours to supply: an icon package is one zip of PNG, JPG, BMP, or GIF images with a `.pficons` extension, added from the Icon Packages card in the Macros & Menus section. PadForge reads straight from the file and never unpacks it, so keeping a package next to `PadForge.exe` keeps the setup portable. SVG is not read.

A menu can also be a hotbar, Steam Input's: one row of cells that one input, or two held together, shows and hides, two step through and a fourth fires, with Steam's fire modes and its Wrap Around, Hide After Firing and Re-Center Each Time switches.

### Type with the controller.

Set a menu's style to Keyboard and the controller types into any Windows program, in the keyboard layout of the window you type into. Grid moves one highlight, Split gives each thumb its own half of the keyboard, and Wheel is a daisy wheel of eight letter groups. Any input on the slot's devices opens it, and Open for Text Boxes opens it when a text box takes focus. Word suggestions come from Windows' own text prediction, and the keys can type through a HIDMaestro keyboard that programs take for hardware. While the keyboard is open, the rest of the controller rests. The Desktop starter profile opens one on X, and a Steam config's Show Keyboard imports as one.

![A Keyboard menu in the Macros & Menus section](screenshots/menus-keyboard.jpg)

---

## Feel: your wheel fights back.

Plug a Logitech, Fanatec, or Thrustmaster wheel into a slot and PadForge drives its force feedback in the wheel's own native protocol: constant force plus spring, damper, and friction straight from the game. In the Rumble & Haptics section, the Wheel card sets the rotation range in degrees and the RPM shift LEDs, and the Centering card under it sets how the wheel comes back to center. A racing game that only knows how to talk to an Xbox pad now loads your wheel up with real road feel. The Logitech RS50 is a wheel in its PC, PlayStation and Xbox modes, though no RS50 has run against PadForge yet.

![The Wheel card and the Centering card](screenshots/wheel.jpg)

### Steering that centers like a car's.

The Centering card has two modes. **Spring** is the plain centering spring, one strength, as before. **Vehicle** works out the torque a car's steering puts on the rim at its speed and grip, from the steering feel model of Balachandran and Gerdes. Pick the car, a Sedan, a Compact, a Van, a Race Car or the Stanford X1, each built from its published figures. **Speed** comes **From the Game** or is **Fixed**, and **Steering Weight** sets how heavy the wheel feels. From the Game reads the telemetry that feeds the RPM shift LEDs: Forza, the F1 and Codemasters games, Assetto Corsa and Assetto Corsa Competizione, iRacing, rFactor 2, RaceRoom, Project CARS 2, Automobilista 2, BeamNG.drive, Live for Speed and the truck simulators, and whatever the Game Telemetry extra hears. The card draws the torque at the rim against the steering angle in N·m. Under **More** are On-Center Feel, Power Assist, Damping, Friction, Grip, Fixed Speed and Wheel Torque.

**Release Test** measures the wheel with your hands off it. PadForge turns the wheel, lets it go and records how it comes back, then sets the damping that returns it without swinging past center.

The wheel's own firmware runs the spring, the damper and the friction, and PadForge sets the steering curve from the PC on each pass. Rumble, Audio Rumble and haptics play on top of a wheel's centering spring. A game's own force feedback and Constant Force still take the wheel from the spring, and a wheel that runs one effect at a time keeps the spring and drops rumble.

The limits, stated plainly. No wheel has run Vehicle mode or the Release Test: every stability and Release Test result comes from a simulated wheel. A game that sends no telemetry uses Fixed Speed, and Codemasters' flat telemetry, BeamNG.drive and Live for Speed send no road surface, so Grip is the one you chose. Torque is in N·m from the figures Logitech and Fanatec publish, and a wheel whose maker publishes none, Thrustmaster's among them, starts from a high figure, so its forces are weak until you enter its own Wheel Torque. Over Remote Link, centering reaches a Logitech, Fanatec or Thrustmaster wheel only. The [Wheel Centering](https://padforge.org/docs/features/wheel-centering/) page has every setting and the rest of the limits.

### Forza, Gears, and Halo on your real Xbox pad.

PadForge passes Xbox impulse trigger data straight to the assigned physical Xbox One, Elite, or Series pad. The same data routes to DualSense as Adaptive Trigger Vibration so a DualSense playing Forza buzzes the triggers in step with an Xbox One pad doing the same. Plus audio-bass-driven trigger rumble and a constant trigger force that resumes when the game stops.

![The Impulse Triggers card](screenshots/impulse-triggers.jpg)

### Rumble you can sit on.

The Bass Shakers card routes the game rumble and force feedback a virtual controller receives to any audio output as low-frequency tones, for bass shakers and subwoofers. Four voices (low motor, high motor, left and right trigger) each carry their own frequency from 20 to 120 Hz and gain, with a mono or controller-stereo channel split and a frequency sweep to find where your shaker responds strongest. Game feedback and test rumble play through the shaker. Macro rumble stays on the controller.

### Adaptive triggers and lightbar that don't need the game's blessing.

Seven adaptive trigger modes with a live preview that draws the resistance curve as you drag. Fifteen lightbar modes, six of them tied to your system audio (three Audio Pulse variants, three Audio Bands variants), and one that follows your screen. The lightbar and adaptive triggers work in games that have never heard of a DualSense.

| ![The Adaptive Triggers card](screenshots/adaptive-triggers.jpg) | ![The Lighting card](screenshots/lighting.jpg) |
|:---:|:---:|

### Game mods made for DSX, with no DSX.

Fan mods give the Grand Theft Auto games, Red Dead Redemption 2, Skyrim, Fallout 4 and others adaptive triggers, and they send their effects to a program named DSX. PadForge takes DSX's place. Turn on Accept DSX Game Mods on the Game Mods page, under Extras, and a mod's trigger effects, lightbar, player lights and mute light play on the PlayStation controllers on your virtual controllers, with no DSX installed. Mods written for DualSenseY, DSZ or the DS4Windows fork that speaks the same protocol work too.

![The Game Mods page, under Extras](screenshots/game-mods.jpg)

### A Novint Falcon that pushes back.

The Novint Falcon's handle moves in three dimensions and pushes back with three motors. Through Force Dimension's SDK, PadForge reads the handle as a stick and the grip's four buttons as buttons, and puts a game's rumble and force feedback on the handle as force, about a thousand times a second. Pick the Joystick feel for a self-centering stick or the Aim feel to aim like a mouse, on the Novint Falcon card in the Rumble & Haptics section.

![The Novint Falcon card in the Rumble & Haptics section](screenshots/novint-falcon.jpg)

### Turn the glowing Xbox button up or down.

PadForge sets the Guide button LED brightness on an Xbox One, Elite, or Series pad over USB, the home LED on the 2015 Steam Controller, and the HOME button LED on a Switch Pro Controller or right Joy-Con on any connection. Pick a fixed level or let it track the battery, so the button dims as the charge drops. A macro action changes it mid-game.

![Guide button LED brightness](screenshots/guide-led.jpg)

### The desk lights up with the pad.

Mice and keyboards light the way a DualSense does. Assign one to a virtual controller, turn on Control This Device’s Lighting on its Lighting Control card, and it takes that controller's lighting with the same modes a lightbar has: Player Number, Static, Breathing, Strobe, Rainbow, Color Cycle, Battery, the six audio modes, the input-reactive overlay and the lightbar macros. On a PlayStation virtual controller, a game that writes the lightbar takes over as it does on a DualSense. While its vendor's software is closed, PadForge lights a device on its own, and each device shows its own virtual controller's color. Logitech mice and keyboards light straight over HID++ where they report lighting feature 0x8070 or 0x8071, per-key keyboards included, and Battery mode reads their charge. A Logitech device that can be held more firmly gets a Lighting Hold picker, for one that dims its lights or shows its saved profile over the color. Razer mice, keyboards and keypads light through their own feature reports, 221 product IDs in all, and SteelSeries mice and keyboards through their control collection, 102 product IDs. A device Windows Dynamic Lighting drives lights through HID LampArray once Dynamic Lighting is turned off for it in Windows Settings. While G HUB, Logitech Gaming Software, Razer Synapse or SteelSeries GG runs, that program has its brand's devices, and they light through it: Logitech's LED engine, which PadForge loads rather than ships, the REST server Razer Synapse hosts, and GameSense in SteelSeries GG. Those three light every device of a kind at once, so when two virtual controllers light the same kind, the one with the smaller player number sets it. The Razer Chroma, Logitech LIGHTSYNC and SteelSeries GG rows appear on the Devices page once that software is installed. They light what PadForge does not read: Razer headsets, mousepads and Chroma Link strips, Logitech headsets, mousepads and speakers, and SteelSeries headsets. They also light any mouse or keyboard of their brand that no virtual controller lights on its own, and a device lit from its own Lighting card outranks them whatever the player numbers. Turning off Control This Device’s Lighting stops that virtual controller from lighting the device, though a vendor row or another device of its kind can still set its color, and a Set Chroma Color macro on that virtual controller still paints a Razer device. Earlier versions mirrored the lightbar to Chroma and LIGHTSYNC from two Dashboard toggles, and a toggle that was on now assigns its row to the first DualSense or DualShock 4 virtual controller, if there is one.

Haptic mice rumble the way a gamepad does. Assign a Logitech MX Master 4, or a SteelSeries Rival 500, 700 or 710, to a virtual controller, and it takes that controller's rumble through its own Force Feedback card, the card a gamepad gets. The MX Master 4 plays Logitech's own haptic waveforms over HID++ and needs no Logitech software. The Rivals vibrate through the tactile handler in SteelSeries GG, which drives every Rival at once, so the one on the virtual controller with the lowest player number sets their rumble. A Logitech iFeel Mouse or iFeel MouseMan rumbles as well, once Play Rumble on This Mouse on the Devices page has moved it to Windows' WinUSB driver. Windows then stops using it as a pointer until Restore the Windows Driver brings its own driver back, and PadForge moves the pointer from it while it is assigned to a Keyboard + Mouse virtual controller. Razer Sensa HD hardware works the same way through the Razer Sensa row, which appears on the Devices page once Razer Synapse is installed and plays through the Interhaptics engine bundled inside the executable.

Beyond those three brands, PadForge lights 1,575 RGB keyboards, mice, headsets and other devices by USB identity, in the protocols OpenRGB, OpenRazer, SignalRGB's plugins and QMK document: Corsair, ASUS, Keychron, Wooting, MSI, HyperX, Roccat and many more, each listed by name on the [Supported Devices](https://padforge.org/docs/devices/supported/#rgb-keyboards-mice-and-other-lit-devices) page. Where a device's lights are known one by one, the Key Colors card paints them key by key on each shift layer, Set Key Colors and Clear Key Colors macros color chosen keys for as long as you set, and Map Key Lights names a light by the key you press under it, once for every device of that model. The ASUS Aura, MSI Mystic Light and Corsair iCUE rows join the vendor rows and light through those makers' SDKs while Armoury Crate, MSI Center or iCUE runs. PadForge 6 brought the tables up to their references and added the ROG Falchion Ace 75 HE key by key, as G-Helper drives it, Cooler Master's MK721 and CK721 LINE, the Roccat Kone XTD, and the light bars of the Corsair K70 PRO MINI WIRELESS. Most of these devices have not run against PadForge yet, those four among them: their frames follow the references' own code, checked by running those references against PadForge's tables.

![Map Key Lights](screenshots/map-key-lights.jpg)

### Lights that follow your screen.

Screen Color is a lighting mode that follows one display: the whole screen, an edge, a corner, the center or an area you set, read as its most common color or its average, with saturation, brightness and smoothing of your own. A keyboard or mouse whose lights are known one by one spreads the screen across them, so each key takes the color of the screen at its own place. On an HDR display PadForge reads the desktop against the white level Windows draws SDR content at. It reads the finished picture Windows composes, keeps none of it, and changes nothing in any game.

![Screen Color on the Lighting card](screenshots/screen-color.jpg)

### Sound from the speaker in your hands.

The DualSense and DualShock 4 have a speaker built into the pad, and PadForge can drive it. Mirror a Windows audio output to the pad, or send a slot's macro sounds straight to it. The DualSense plays over USB or Bluetooth. The DualShock 4 plays over Bluetooth, through its speaker or its headphone jack, with its headset microphone, and the second model (CUH-ZCT2) plays through its headphone jack on a cable too. Each speaker-capable pad gets its own per-slot Audio card in the Lights & Sound section, with a source picker and a master volume. Controllers with haptic actuators instead of a speaker (Joy-Con, Switch Pro, the Steam Controller, the Steam Deck, and the Steam Controller 2026) play the same macro sounds as a vibrating tone, so beeps and short cues come through the grip. On a combined Joy-Con pair the tone follows the motor the game drives, left motor through the left coil and right through the right. A Wii Remote plays them through its own speaker.

The DualSense headset jack gets a processing chain of its own: bs2b crossfeed with the classic presets, Jan Meier, and a custom cutoff and feed, a graphic parametric EQ you drag into shape or load from an AutoEq profile for your exact headphones, and a limiter so a boosted band never clips the pad's encoder. Follow Headphone Jack switches the pad's output the moment you plug in, with or without a virtual DualSense on the slot.

![The Crossfeed, Parametric EQ and Limiter cards under the Audio card](screenshots/audio-dsp.jpg)

![The Audio card](screenshots/audio.jpg)

### Native haptics on the 2026 Steam Controller.

With a DualSense persona on the slot, a Steam Controller 2026 on USB or its dongle plays the persona's authored haptic track as PCM on its own actuators, instead of reducing it to a single tone. Sound macros, the system-audio mirror, and touchpad swipe ticks ride the same stream. An actuator low-pass cutoff, 250 Hz by default, keeps the pads vibrating rather than audibly playing the sound. Over Bluetooth the pad stays on the tone lane.

### DualSense haptics on every rumble pad.

Some games play a DualSense's haptics as audio, which a plain rumble pad never felt. PadForge now turns that haptic track into rumble for every rumble pad on the virtual controller, and Bass Shakers follow it too. A DualSense that plays the track itself keeps it.

### Flydigi Apex triggers, lights and screens.

A Flydigi Apex 4 (in DInput mode), Apex 5 or Apex 6 Pro gets what a DualSense or an Xbox pad gets on a slot. Adaptive Triggers, Impulse Triggers, a game's trigger effects, macros and game mods reach its triggers: resistance on the Apex 4 and Apex 5, and vibration on the Apex 6 Pro's trigger coils. The Apex 6 Pro's grip coils play the DualSense haptic track itself. The Lighting card paints the Apex 4's four groups, the Apex 5's twelve lights and the Apex 6 Pro's one color, and gives each pad its own lighting back afterward. **Controller Screen…** on the Devices page sends a picture, a GIF, or the active profile's picture, name or number to the pad's screen.

No Flydigi pad has run against PadForge yet. The frames, lighting blocks and screen packets match the test vectors and captures of the projects they follow. The screen takes a picture by cable only. An Apex 4 send moves the pad to Xbox mode and WinUSB for the send, and needs every other Xbox 360 pad unplugged. The Apex 6 Pro stores each light write, so its color changes at most once every 1.5 seconds and 300 times a run. The plain Apex 6 is refused, and while Flydigi Space Station runs, it holds the pad's replies. [Flydigi Apex Controllers](https://padforge.org/docs/features/flydigi-apex/) has each model in full.

---

## Motion: aim with the controller, not the stick.

Reference frames (Local, Player, World). Dual-threshold smoothing. Real-world calibration. A cross-device Aim Engage button, plus a stick gate that wakes the gyro from any stick and any direction, read before the stick's own deadzone so a nudge the game ignores still arms it. Tuning saves per pad per slot, so the same pad on two slots can feel two different ways. Gyro Pitch / Yaw / Roll bind as first-class sources in the mapping table, and a paired Joy-Con exposes the LEFT Joy-Con's motion as separate aux sources beside the pair's own. Motion Shake binds like any other source on anything with an accelerometer, and on a Wii Remote the aux entry names itself Nunchuk Shake.

![The Gyro card in the Motion & Touch section](screenshots/gyro.jpg)

### Flick Stick, for aiming with a twist.

Flick the right stick to its edge and the camera snaps to that direction, then rotates as you sweep the stick around the rim, while the gyro handles fine aim. PadForge reads flick sources from the right stick, the left stick, or a touchpad, and a Dots per 360° setting corrects games whose camera turns more or less than the flick angle.

### Point at the screen like a Wii menu.

The Wii Remote's IR camera drives an on-screen pointer, mapped to the mouse or a stick. FPS Mouse mode turns it into relative mouse-look for shooters. Border modes correct for your screen's aspect ratio so the edges line up. When the sensor bar leaves the camera's view the pointer freezes where it was instead of snapping to a corner, and you can cycle modes on the fly or bind Set Pointer Mode to a macro.

![Wii pointer modes](screenshots/pointer.jpg)

### Hold the Wii Remote any way you like.

A Grip card under the Gyro card says how the controller is held: "Pointing", "Sideways, Face Up", "Wii Wheel, Face Toward You", or "Upright". The gyro, the accelerometer, and gravity rotate into the game's frame together, for mappings and for the motion the virtual controller reports, and the D-pad follows the same frame, so Up is up in the hold you are using. Mario Kart in an emulator gets a wheel.

### Turn your head to aim.

Sony headphones that carry a head tracker become a motion source, confirmed on the WH-1000XM5 family. The whole gyro pipeline takes it: gyro-to-stick, gyro-to-mouse, aim engage, calibration, and the DSU motion server. Discovery is by capability rather than a model list, so any headset exposing the same sensor collection is a candidate, whatever its name.

Worth knowing because it explains the behavior: on these headsets the raw gyro channel streams zeros while the rotation vector carries the real motion, so PadForge synthesizes an ordinary gyro rate from consecutive rotation samples. It reports rotation, never position, so leaning closer to the screen changes nothing. Pair it with Aim Engage, because head tracking that is always live is disorienting in most games.

### Or let OpenTrack turn it.

PadForge reads OpenTrack's UDP output, on port 4242 by default, and the FreeTrack 2.0 shared memory at the same time. Either one arrives as a single Head Tracker device with six axes, yaw, pitch and roll plus the three translations, which bind in the mapping table like any other axis. Turn it on from the Head Tracking page, under Extras, where the port, the rotation range in degrees, and the translation range in centimeters are set.

### Gyro into Cemu, Dolphin, Yuzu, and Ryujinx.

The built-in DSU / Cemuhook server broadcasts gyroscope and accelerometer on UDP port 26760 so emulators can use real motion for Splatoon, Wii titles, 3DS games, and anything else that asks for it. DualSense, DualShock 4, Switch Pro, and 2026 Steam Controller sources all work out of the box.

DSU serves slots 1 through 4 independently of their virtual output type. A sensor-equipped controller assigned to an Xbox slot can provide Xbox buttons and sticks alongside DSU motion, with no motion mapping required.

All sources on a motion row participate in its combine mode, using the same axis combiner as other mappings: Strongest by default, or Combined, Average, or Custom. Gyroscope and accelerometer channels are reconciled independently after each source's calibration, grip, and optional tuning. Native motion output and DSU receive the same reconciled result.

When neither motion row exists, DSU applies the default Strongest combine to every enabled, assigned device with the relevant sensor. For example, a Steam Controller and DualSense assigned to the same virtual Xbox controller can both contribute motion. Each virtual controller still has one DSU stream. An explicit Gyro or Accelerometer motion row remains authoritative, including empty or offline sources. Virtual HID motion continues to follow its mappings.

### The Joy-Con 2 is a mouse. So use it like one.

A Nintendo Switch 2 Joy-Con has an optical sensor on its face. Set it on a desk and slide it. Two new sources, Mouse Motion X and Mouse Motion Y, drive a stick for mouse-look, a button, or the scroll wheel, each with its own Sensitivity from 0.1 to 5.0. The first-generation right Joy-Con's IR camera reports a brightness value you can map, so covering the sensor works like a button.

### Motion from a stick, a trigger or a key.

Motion Pitch, Motion Yaw and Motion Roll rows give a PlayStation, Nintendo or Valve virtual controller motion from any input. Push a stick and the game sees the controller turn or lean. Speed turns it for as long as the stick is held. Angle, on pitch and roll, leans it as far as the stick is pushed and levels it when you let go.

![The Motion Roll row in the mapping grid](screenshots/mapping-motion-rows.jpg)

### A Wii Remote becomes a light gun.

Calibrate a Wii Remote to your screen from Gun Calibration on its Settings card on the Devices page: point at four targets in turn and press B on each. The crosshair then lands where the remote points, corrected for twist, and holds through a moment out of the sensor bar's sight. A Namco GunCon 2 calibrates the same way.

![Gun Calibration on a Wii Remote's Settings card, on the Devices page](screenshots/devices-light-gun.jpg)

---

## Anywhere: open a browser. Press buttons.

PadForge runs a tiny web server. Any device with a browser on your Wi-Fi can load it, pick a layout, and play. Ten controller layouts (Xbox 360, Xbox One, Xbox Series X|S, DualShock 4, DualSense, DualSense Edge, Switch Pro, Switch 2 Pro, Steam Deck, Steam Controller), a multi-touch touchpad, and a builder that starts from a blank surface. Up to 16 phones at once, each a separate virtual pad. Touch buttons, dual analog sticks, an 8-way D-pad, analog trigger sliders. Rumble feedback through the Vibration API, and on the DualShock 4 and DualSense layouts the slot's LED color lights the pad's own lightbar, with the DualSense's player indicator row beneath it. The server also binds a self-signed certificate and serves over HTTPS, which is what lets the browser hand over the handset's gyroscope and accelerometer. Scan the QR code on the Web Controller page, under Extras, to get there. No app to install on the phone. The phone's home page shows your last layout as one button and four common layouts, with the rest under More Layouts.

No phone handy? Turn on **Touchpad Overlay** from Extras. A transparent on-screen touch surface pins to any monitor and drives the DS4 or DualSense touchpad directly.

![Web controller](screenshots/web-controller.jpg)

### Extras: every optional feature, one tile each.

The web controller is one of sixteen extras. The Extras page lists them as tiles in four groups. **More Ways to Play** holds Web Controller, Remote Play, Head Tracking, Game Telemetry and Twitch Chat. **Send It Elsewhere** holds Remote Link, Motion Server and Game Mods. **On Screen** holds Overlays, Touchpad Overlay, Touch Controller, Screen Overlay, Crosshair and Magnifier. **With Other Programs** holds Automation and Plugins. A tile has the extra's name, one line on what it does, its switch and its state, and a click opens the extra's own page. Each stays out of the way until you turn it on, and the ones that are on show on Home under **Extras in Use**.

![The Extras page](screenshots/extras-catalog.jpg)

### A controller on your touch screen.

The Touch Controller draws a pad you build over the game on a touch screen. A tablet, a handheld or a touch monitor becomes a controller, and the pad is the Touch Controller row on the Devices page, mapped like any controller. **New Pad** starts from Full Gamepad, Racing Pad, Handheld Pad or Touch Area and opens **Arrange** on the screen the pad plays on. Place buttons, sticks, triggers, D-pads and a touch area with a finger or the mouse, round or pill-shaped, on a grid if you like. **Auto-Fit** fits the pad to the screen from the arrangement made for the other way of holding it. Sticks float or stay fixed, a D-pad reads eight ways or four, and **Labels** can follow the mapping, in the glyphs of the controller each control is mapped to.

A thumb that slides from one button onto another presses the second. **Press Sound** and **Press Rumble** answer each press, the rumble on the rumble devices of the same virtual controller, such as a handheld's built-in pad. The pad can fade after a while untouched, and while another device on the same virtual controller sends input. **Hide From Recordings** keeps it on the screen and out of screenshots, recordings and streams. Each profile keeps its own pad, and Toggle Touch Controller, Show Touch Controller Pad and Touch Controller (While Held) are macro steps. The pad shows over windowed and borderless games. A game in exclusive full screen hides it. See [Touch Controller](https://padforge.org/docs/features/touch-controller/).

### The controller is on the other PC. The game doesn't care.

Remote Link shares devices across the PadForge PCs on your network. A controller, wheel, or HOTAS plugged into one PC shows up in another's PadForge as an ordinary mapping source, takes a slot, and drives a virtual controller the game reads as real hardware. Connect as many PCs as you like, and one shared controller can drive games on several of them at once. It runs both directions at once, and the feedback comes home: rumble, force feedback, adaptive triggers, lightbar, player LEDs, and the controller speaker all play on the physical device wherever it lives. Pair once by matching a six-digit code on both screens, then trusted PCs reconnect on their own the moment they see each other. A gamepad-only switch keeps a paired PC from ever reaching your keyboard, mouse, or macros. It finds PCs on your home network on its own, and reaches across the internet on an eight-character single-use code: one PC shows the code, the other types it, and the two meet through a relay. No VPN, no port forwarding.

![Remote Link](screenshots/remote-link.jpg)

### A 16-channel MIDI controller, no extra hardware.

Map sticks to Control Change messages. Map buttons to Note On / Note Off. Set velocity per slot. Through Windows MIDI Services, PadForge creates a real Windows MIDI endpoint that DAWs (Ableton Live, FL Studio, Reaper), VJ tools, and stage lighting apps can subscribe to. No loopMIDI bridge. Where Windows MIDI Services does not run, PadForge uses the legacy MIDI API, which cannot create a port, so each slot sends to an existing port you pick on its page.

![MIDI virtual controller](screenshots/midi.jpg)

### A MIDI keyboard as a controller.

PadForge reads MIDI input devices as mapping sources too. Notes, Control Change knobs, pitch bend, and encoder dials from a MIDI keyboard or pad controller bind in the mapping table like any button or axis, so a piano key can press A and a mod wheel can pull a trigger. It rides the same MIDI API the virtual output uses. No bridge software.

![MIDI input](screenshots/midi-input.jpg)

### Tap a tag. Fire a macro.

Plug in an NFC reader (any PC/SC contactless reader, like an ACR122U) and a tag tap runs a macro. Register a tag from the Devices page: hold it on the reader, give it a name, and it is saved for good. Each tag becomes its own trigger, next to an Any NFC Tag trigger that any tag fires. Map an amiibo, a sticker, or a card to a button combo, a profile switch, or a whole action sequence.

![NFC reader and registered tags on the Devices page](screenshots/devices.jpg)

### The buttons your handheld hides.

Handheld gaming PCs (Legion Go, ROG Ally, GPD Win, OneXPlayer, AYANEO, AYN, Zotac Zone, MSI Claw) and gaming laptops carry rear paddles, menu keys, wheels, and vendor hotkeys that never show up as part of a controller. The firmware types a key combination for each one, sets a bit in a vendor HID report, or raises a vendor WMI event (a Legion laptop's Vantage key). Turn on Handheld PC Buttons in Settings, press each button once in Learn / Manage Hidden Buttons, and it becomes a named button on a Hidden Buttons device row: mappings, macros, shift layers, everything. Learned combinations are swallowed before the shell sees them, so Win+D stops minimizing your desktop. No per-model table ships in the app, so a handheld released tomorrow learns the same way. The machine's own gyroscope joins as a System Motion device for handhelds whose sensor sits in the tablet.

### The launcher picks the profile.

Turn on Automation under Extras and PadForge serves a local named pipe. Playnite, LaunchBox, or a one-line script activates a profile by name, and that profile is held, so the foreground-window watcher stands down until the script releases it or you switch profiles yourself. Local machine only, and the pipe stays closed until you open it. A profile can also carry its own polling rate, from 60 Hz to 10000 Hz, overriding the Settings polling rate while it is active.

### Launchers, scripts and assistants, at the level you set.

Automation is one switch under Extras, off until you turn it on, and one level that caps every program: Commands, Read, Send Inputs or Change Settings. A program that wants to read devices or more asks once, on a card that names its path and its signer and takes no focus from the game. Activity lists every call a program made this session, with Undo for its latest changes, and a mark in the title bar shows who is connected. No program needs administrator rights. The [Automation](https://padforge.org/docs/features/automation/) page has the levels and the rules.

An assistant that speaks MCP reads PadForge's settings and devices, changes them at your level, and points at the place on the page in its own words while you do the clicking. The Assistants card finds the assistant programs on this PC and adds PadForge to one with a click, and Reach PadForge From the Web lets an assistant on a website in, through a tunnel program you already have, after a sign-in whose six-digit code you check on PadForge's own card. See [Assistants](https://padforge.org/docs/features/assistants/).

### Plugins that add devices.

A plugin is a program in any language that adds devices. PadForge starts it with its own rights, runs it only for the exact file you approved, restarts it when it stops, and draws the settings it declares on its own card. The built-in Test Controller moves by itself for trying a mapping with no pad in hand, and Replay plays a problem recording back as the devices that made it. Save the Plugin Kit writes a guide and the same sample plugin in C#, Python, PowerShell and AutoHotkey. See [Plugins](https://padforge.org/docs/features/plugins/).

### Scripts in AutoHotkey, Python and PowerShell.

One object model in all three: a device is an object whose properties are its own controls in plain units, so `pad.A := true` holds A for the game and `pad.LeftX` reads the stick. Hotkeys take AutoHotkey's own forms, `pad.Hotkey("A", fn)` takes A from the game inside PadForge's own pass, and Tap and Sequence run on PadForge's clock. A script and PadForge start in either order and carry on through a restart, and a script can add a controller of its own that hears the game's rumble. Install on the Scripts card puts each library where its language finds it. Some online games' anti-cheat flags a player while a script drives the game, so check a game's rules first. See [Scripts](https://padforge.org/docs/features/scripts/).

### Every switch on the command line.

PadForge stays one copy, and a second start hands its switches to the running one: profiles, the engine, each virtual controller, the window, snapshots and recordings, with exit codes a script can test and `--json` for a machine to read. The [Command Line](https://padforge.org/docs/reference/command-line/) page lists every switch and has a PowerShell function for the pipe.

### Record the problem, read it, then send it.

Record a Problem in Settings keeps everything a developer needs in one zip: settings and devices, input, output, feedback, timing, the window and its errors, Automation's activity and the diagnostics lines. Names, serials and addresses are replaced before a line is written. Stop opens the recording inside PadForge, part by part, as it will be shared, with a check that none of this PC's own values got through, and Save writes it where you pick. Keep the Last 60 Seconds holds the last minute in memory for a problem that comes once an evening. While the window does not answer, the recording names what the window was doing and Windows' wait chain of its thread. The [Problem Recorder](https://padforge.org/docs/features/problem-recorder/) page also covers memory dumps and sending a file privately.

### Polling from 60 to 10,000 Hz.

**Polling Rate** in Settings sets how many times a second the engine reads every device and updates the virtual controllers. Eight levels run from Power saver at 125 Hz through Light, Balanced, Responsive at 1000 Hz, Fast, Faster and Fastest to Maximum at 10000 Hz, and Custom rate takes any rate from 60 to 10000 Hz. A settings file with no rate has the PC timed when the engine first starts: PadForge picks the fastest level up to Responsive at which its passes take at most 0.5% of the whole processor, and tags that level "Picked for this PC". **Pick again** times it again. A profile can carry its own rate from the same list. A higher rate uses more processor time. Windows wakes the engine at most 2000 times a second on a PC whose timer ticks every 0.5 ms, and 1000 times on one whose timer ticks every millisecond, so a higher rate runs several passes at each wake. Above 1000 Hz, what a game reads from a virtual controller whose frames carry a clock has not been measured.

While PadForge's window is hidden, the engine skips work that reaches nothing. A keyboard, mouse, touchpad or microphone that no controller, macro, menu or setting uses is not read, and the mice are not listened to while none is read. A plain Xbox controller whose devices have not moved since its last pass keeps that pass's mapping, which is what running it again would write. Every device is read while the window shows or a program is connected through Automation, and a device Remote Link shares is always read. PadForge also asks Windows not to slow its engine while the window is in the background.

### The web controller over plain HTTP, and your menus on the phone.

Some browsers refuse PadForge's self-signed certificate, and a tunnel brings a certificate of its own. Also Serve Plain HTTP adds a second address for both, guarded by a ten-character access code that its link and QR code carry. Web Menus turns a phone into a panel of tiles for a slot's Touch Grid menus, and menu cells and shift layers take emoji and pictures as icons.

![Plain HTTP Address on the Web Controller page, under More](screenshots/dashboard-web-plain.jpg)

### Your stream's chat, at the controls.

Turn on Read Twitch Chat on the Twitch Chat page, under Extras, and enter your channel's name. Viewers type ! and a word in your chat, and each word is a button on the Twitch Chat row on the Devices page, mapped like any controller's: !a500ms holds A for 500 ms, !a+b presses both, and !a b presses one after the other. Viewers take turns with !claim, approved by viewers or by moderators as you choose, and skip a command with !skip, which takes two viewers or one moderator. Only the newest 20 commands wait in line, and a command plays for at most 10 seconds. The controller picture for your broadcast is an address you add to OBS as a browser source. It has not run against a live channel yet.

![The Twitch Chat page, under Extras](screenshots/twitch-chat.jpg)

### A crosshair and a scope over any game.

**Crosshair** shows up to ten crosshairs, each in a window of its own that clicks pass through, centered on the display it names with an offset if you want one. Pick a style. **Cross** has a gap, a center dot and a T shape. **Circle** is a ring of 3 to 64 sides. **Dot** is a filled dot. **Picture** takes any PNG, GIF, BMP, ICO, TIFF, JPEG or WebP with its transparency. Color, rotation, an outline and Smooth Edges apply, and each crosshair draws a live preview.

![The Crosshair page, under Extras](screenshots/crosshair.jpg)

**Magnifier** is a lens like a sniper scope, the whole display zoomed in, or a spotlight that darkens the rest. It centers on the display, the pointer or the first crosshair that is on, and zooms from 1.25 to 16 times. Three macro actions drive the two: Toggle Crosshair, for one crosshair or every one, Toggle Magnifier, and Magnifier (While Held), for aiming down sights. reWASD's crosshair commands import as Toggle Crosshair.

![The Magnifier page, under Extras](screenshots/magnifier.jpg)

A game in exclusive full screen hides the crosshairs, the lens and the spotlight, so run it windowed or borderless. Full Screen mode zooms the whole desktop with Windows' full-screen magnifier, crosshairs included, and Windows gives that magnifier to one program at a time. The [Crosshair](https://padforge.org/docs/features/crosshair/) and [Magnifier](https://padforge.org/docs/features/magnifier/) pages list every setting.

### PadForge in your game's colors.

Appearance, under Settings, has a gallery of themes. Ten ship with PadForge, two looks each for Sonic the Hedgehog, The Lord of the Rings, Harry Potter, Star Wars and Star Trek, and each puts its picture behind the top of the page. **New Theme** builds your own: four colors, a dark or light base, and a picture from a Steam game's library art or from a file. **Match the Picture** takes the four colors from the picture, and PadForge wears the theme while you build it. A theme is one `.pftheme` file to keep or share, and a text editor can change one that has colors only. PadForge works out every other color from the four and keeps its text readable whatever colors a file holds.

A profile imported from the Steam Workshop can **Wear the Game's Look**. While that profile is active PadForge shows the game's picture and colors, and your own theme returns when another profile is active. The web controller's pages follow the theme. The [Themes](https://padforge.org/docs/features/themes/) page lists the file's fields and has sample themes to download.

---

## Every device: local co-op without limits.

Two sim racers on two wheels at once. A flight stick plus throttle plus rudder pedals as one virtual HOTAS. Mixed gamepad types in one session. Up to 16 controllers. One combo press toggles every virtual controller on or off when you need to step away.

Home shows them all. Each virtual controller has a card with a picture of its controller that lights as you press, pull and push, and that moves in 3D or 2D while the controller runs. Cards are Detailed, Compact or Auto, and one switch on the engine's card starts and stops them all. When PadForge first meets a game controller that is connected and on no virtual controller, Home offers one for it: **Use It** opens Add a Controller for that device, and **Not Now** ends the offer.

![Home with several virtual controllers](screenshots/dashboard.jpg)

![Home on a first run, asking what games should see](screenshots/home-first-run.jpg)

The Devices page lists every device by kind, Gamepad, Joystick, Wheel, Keyboard, Mouse and Other, with the connected ones first. A device's panel shows its picture, its link and its battery, then **Used By**, **Test Inputs**, a **Settings** card and **Details**.

Ctrl+click and Shift+click pick several devices. They drag onto a controller in the sidebar together, and their panel shows Used By for all of them, **Hide from List**, **Copy Details** and **Remove Devices**. Hide from List moves a device you never use to a Hidden fold at the end of the list, and the device keeps working for its controllers, macros, scripts and recordings. On a controller's page, the X beside a device under **Driven by** takes it off that controller after a question.

### The PlayStation 3 pad, wired or wireless.

Plug a DualShock 3 in over USB and PadForge binds it with WinUSB on the spot, no manual driver dance. To go wireless, open the Devices page and pair it over Bluetooth. PadForge installs a signed BthPS3 driver on demand, and the radio keeps working for everything else. Sixaxis motion runs through the gyro pipeline, and the ten pressure axes, rumble, the player LED, and battery all report. Remove the pad from the Devices page and PadForge tears the pairing down behind it. It has its own 3D model and 2D art, and since its gyro measures yaw only, Pitch and Roll Simulation fills pitch and roll from the accelerometer. The DualShock 3 (SIXAXIS): Full preset hands its pressure to games the way PCSX2 and RPCS3 read it.

On a PC that enforces Code Integrity, such as an ARM64 Surface with Memory integrity on, Windows refuses the WinUSB package PadForge signs for the pad. PadForge then binds it to Windows' own WinUSB driver, and uninstalling BthPS3 from the Drivers group in Settings undoes that. The vendor USB controllers PadForge's SDL build reads take the same route, except clone Xbox 360 receivers and the Guitar Hero Live dongle, which need Windows' Xbox 360 driver.

![Pair a DualShock 3](screenshots/ds3-pair.jpg)

### Pair a Wii Remote over Bluetooth, in-app.

A Wii controller's Bluetooth PIN is six raw bytes, not a string, and it changes with which sync button you press. The Windows pairing prompt can't supply that, so PadForge runs the pairing itself. Open the Devices page, click **Pair a Controller**, and press the red SYNC button under the battery cover. The controller bonds, so it reconnects on any button press from then on. (Hold 1 and 2 instead for a temporary pairing that lasts the session.) The Wii Remote, Remote plus Nunchuk, Classic Controller, and Wii U Pro Controller all map as normal pads through SDL. Accelerometer and Wii Motion Plus gyro run through the gyro pipeline, so gyro-to-mouse, gyro-to-stick, and motion mapping work. Swap a Nunchuk on or off mid-session and PadForge re-identifies it without a restart. Needs a Bluetooth radio on the PC. A Wii Balance Board reports total weight and left-right / front-back lean as mapping sources.

![Pair a Wii controller](screenshots/wii-pair.jpg)

### Your keyboard's media keys, mapped.

The media row on a keyboard, a media remote, a headset's transport buttons: PadForge reads them as their own device with named button chips. Map Play/Pause, Mute, Volume, or Next and Previous Track to a virtual button or a macro trigger, same as any other input.

### See the charge. Sleep it when idle.

Every wireless pad that reports a battery shows its charge on the Devices page, with a charging glyph while it tops up. Set an Idle Disconnect timer and a Bluetooth controller drops its link after a few quiet minutes, so it sleeps instead of draining on the coffee table. A Disconnect Controller macro turns one off on command, from a chord or a button.

### Know when a pad drops, even in fullscreen.

Turn on the device overlays in Overlays and a mapped device that disconnects puts its name over the game. One that connects names the virtual controllers it drives, with its battery level when it reports one. The Unmapped Device Overlay names a device that connects with no virtual controller using it, for the kinds you pick. A burst names every device it took, a pad that keeps dropping is said once and then left quiet for five minutes, and nothing is said at startup or across sleep. The overlays stay 1 to 10 seconds, a disconnect twice as long, and show in PadForge's window on the monitor of the window in front, through RivaTuner Statistics Server inside a game in exclusive fullscreen, or both. A macro can read a device's connection as a value, and keyboard screens and the Screen Overlay can list the mapped devices that are offline. See [Connection Overlays](https://padforge.org/docs/features/connection-overlays/).

![A device's battery and its Settings card on the Devices page](screenshots/devices.jpg)

### Plug it in, and the radio lets go.

Turn on Disconnect Bluetooth When Plugged In over USB and a controller that reports it is charging drops its Bluetooth link, so it charges without powering the radio. It reads the pad's own charging report rather than a vendor table, so any controller that reports its radio address as its serial on both transports qualifies. Any USB power source counts, wall chargers included. It fires once per plug cycle, and if you turn Bluetooth back on with the cable still in, PadForge leaves it alone until the next unplug.

### Retro controllers through a Bliss-Box.

Turn on Read Bliss-Box Adapters and each port of a Bliss-Box adapter names the console controller plugged into it and maps it the way SDL maps that console's pad. A DualShock 2's pressure-sensitive buttons read as analog, rumble reaches the pads that have motors, a Dreamcast pad's VMU shows your pictures, and an N64 Controller Pak backs up to a file and restores from one.

### The screen on your keyboard, and the keys beside it.

Logitech's GamePanel devices, the G15, G19, G510 and G13 among them, the Mad Catz S.T.R.I.K.E. 7, and a phone running Logitech Arx Control each get a row of their own. The screen shows the profile, a clock, play time, a stopwatch, a picture, or a PlayStation controller's lightbar color, and the keys beside it map as buttons. A macro can play pictures on a screen, switch its mode and run its stopwatch.

![Keyboard Screens in Settings, under Hardware](screenshots/settings-keyboard-screens.jpg)

### A keyboard screen, without the keyboard.

The Screen Overlay extra shows what a keyboard screen shows, a picture, a timer, the time or a lightbar's color, in a window above your game on any PC. Add several, zoom and pan a picture, and place each one: while PadForge is in front, drag it with the right mouse button and size it from its corner, and while another program is in front, clicks pass through it. The macros that drive a keyboard screen drive an overlay too.

![The Screen Overlay page, under Extras](screenshots/screen-overlay.jpg)

### A keyboard or mouse for PadForge alone.

Use Only in PadForge on a USB keyboard's or mouse's row moves it to Windows' WinUSB driver, so it stops typing or moving the pointer in every other program, and its keys and buttons reach only your mappings and macros: a second keyboard becomes a macro pad. A laptop's precision touchpad works the same way while PadForge runs, through HidHide. A 15-second Keep prompt gives the device back to Windows unless you keep it, and its row restores the Windows driver at any time. On a PC that enforces Code Integrity, where Windows refuses PadForge's package, a keyboard or mouse cannot be taken. The switch and its restore have run on one keyboard and one mouse, and no key or button read through PadForge has been confirmed yet.

### SInput pads, in and out.

SInput is Hand Held Legend's HID gamepad protocol. A pad that speaks it arrives with its buttons, sticks, triggers, gyro, accelerometer, touchpads, battery and rumble. Its player light shows its PadForge slot, and its HD haptics play PadForge's tones, so it gets the Audio card, sound macros and touchpad pulses. An Extended slot can pick **SInput Gamepad**, a virtual SInput controller with motion and both touchpads, and a game's rumble on it reaches the slot's devices.

No SInput pad has run against PadForge yet. HOJA firmware plays a tone's pitch, and OpenPuck its amplitude alone. The SInput Gamepad preset was read back through SDL, and no game has run on it.

### A Switch 2 controller that rides out a dropped link.

A Bluetooth Switch 2 controller whose link drops keeps its place, with its controls at rest, while the link comes back for up to 12 seconds. Then input resumes or the pad leaves the list. A pad PadForge turns off, on idle or with the disconnect chord, leaves at once. A Joy-Con 2 clone such as the Mobapad M12-S sends a pairing request after each connect, and Windows drops its link about 30 seconds later. Such a clone is expected to pause for a moment each time, where it was lost for good. No clone has run this build, so that is a hypothesis.

### 2,721 devices by name, and the ones Windows can't read.

PadForge's SDL3 build adds 310 pads from the community SDL_GameControllerDB to the pads SDL knows on its own, and it reads controllers Windows gives no usable input: Bluetooth LE pads, the iCade, serial I-Force wheels with their force feedback, DJI RC remotes, clone Xbox 360 receivers, the Ring-Con, the PS Move Sharp Shooter and Racing Wheel, Namco USIO arcade boards and more. The [Supported Devices](https://padforge.org/docs/devices/supported/) page names every one.

Each device's panel shows how SDL reads it, under what name and ID, and where its mapping came from. Copy SDL Mapping writes the device's row in the community database's form, Paste SDL Mapping keeps a row as yours in PadForge.xml and applies it, Find a Mapping lends a known pad's row to a clone, and Guess a Layout starts one for a pad no database knows. Update Now in Settings downloads newer community rows into the same file. See [Controller Database](https://padforge.org/docs/features/controller-database/).

![Pair a serial controller](screenshots/serial-pair.jpg)

---

## PadForge vs other controller mappers

Comparison reflects each tool's shipping release as of July 2026, with the rows added for 4.4.0 re-checked in September 2026 and x360ce's column re-read in November 2026 against the release notes of its v4.18 through v4.32. Verified against each project's own docs and source: x360ce v4.32.25.0 (Nov 2026), XOutput v3.32 (archived and deprecated Dec 2024), reWASD v9.4.0 (May 2026), ds4windowsapp/DS4Windows v3.5 (Feb 2026), and Steamworks Documentation (Action Set Layers / Activators / Mode Shifting / Input Source Modes). ⚠ means the feature exists but is limited or unverified at the level of detail PadForge implements it.

<details>
<summary><b>Feature by feature</b></summary>

| | PadForge | x360ce | XOutput | reWASD | DS4Windows | Steam Input |
|---|:---:|:---:|:---:|:---:|:---:|:---:|
| Free | ✅ | ✅ | ✅ | $9.99+ | ✅ | ✅ |
| Source available | ✅ CC BY-NC-SA | ✅ | ✅ archived | ❌ | ✅ | ❌ |
| Works outside Steam | ✅ | ✅ | ✅ | ✅ | ✅ | only via Add Non-Steam Game |
| Actively developed | ✅ 2026 | ✅ v4.32 (Nov 2026) | deprecated 2024 | ✅ v9.4 (2026) | ✅ v3.5 (Feb 2026) | ✅ |
| Xbox 360 virtual output | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Xbox One / Series virtual output | ✅ | ❌ | ❌ | ✅ Xbox One | ❌ | ❌ |
| DualShock 4 virtual output | ✅ | ❌ | ❌ | ✅ | ✅ | ❌ |
| DualSense virtual output | ✅ | ❌ | ❌ | ❌ input only | ❌ | ❌ |
| Switch Pro virtual output | ✅ via HIDMaestro | ❌ | ❌ | ✅ | ❌ | ❌ |
| Steam Deck / Steam Controller virtual output | ✅ via HIDMaestro, Valve VID/PID, both trackpads | ❌ | ❌ | ❌ Xbox 360 / Xbox One / DS4 / Switch Pro / DS3 only | ❌ xbox360 / dualshock4 only | ❌ |
| Flight stick / wheel / HOTAS virtual output (DirectInput) | ✅ 102 Extended profiles + Custom | ❌ | ❌ | ❌ | ❌ | ❌ |
| MIDI virtual output | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ |
| MIDI input as a mapping source | ✅ notes / CC / pitch bend / encoders | ❌ | ❌ | ❌ | ❌ | ❌ |
| Keyboard + Mouse virtual output | ✅ | ❌ | ❌ | ✅ | ✅ | ✅ |
| Multi-source per row (one output, many inputs) | ✅ 6 combine modes + formula | ⚠ "Combine Into" merges pads, a formula on a mapping row (v4.18+) | ⚠ MapperDataCollection (basic) | ❌ uses per-input Activators | ❌ | ⚠ per-input Activators |
| Custom formula editor (arithmetic, logic, if-then-else) | ✅ drag-and-drop operators + 15 starter recipes | ⚠ typed formula on a mapping row (v4.18+) | ❌ | ❌ | ❌ | ❌ |
| Shift layers / modifier overlays | ✅ Hold / Toggle / Latch / Cycle / Sticky / No Button | ⚠ a held button turns other buttons into a second set (v4.28 help) | ❌ | ✅ up to 10 (Hold / Toggle / Custom) | ✅ Mode Shifts | ✅ Action Set Layers (stackable) |
| Cross-device chords (input on pad A + input on pad B) | ✅ | ⚠ a formula can read another device on the controller (v4.27+) | ❌ | ✅ via Group of devices | ❌ | ❌ same controller only |
| SOCD cleaning (opposite-key resolution) | ✅ last-wins Snap Tap / first-wins / neutral, keys and controller buttons | ❌ | ❌ | ❌ open feature request | ❌ | ❌ |
| Mouse gestures (flick a held mouse button) | ✅ up / down / left / right / click, per-gesture actions | ❌ | ❌ | ❌ | ❌ | ❌ |
| Gyro mapping | ✅ Local / Player / World, RWC, Aim Engage, Flick Stick | ❌ | ❌ | ✅ since v5.3 (curves, Flick Stick) | ✅ gyro-to-mouse, gyro-to-RS | ✅ |
| Xbox Impulse Trigger passthrough | ✅ + DualSense AT Vibration auto-route | ❌ | ❌ | ✅ Xbox One output only | ❌ | ❌ |
| Constant trigger force | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ |
| Stick-assisted analog triggers (a stick ramps a held digital trigger) | ✅ Stick Trim, per-mapping deadzone / rate / reset | ❌ | ❌ | ⚠ trigger output + 3-zone actuation, not graded-from-digital | ❌ | ❌ |
| Audio-bass trigger rumble | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ |
| Audio-bass body rumble | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ |
| DualSense Adaptive Triggers | ✅ 7 modes + GameCube preset | ❌ | ❌ | ✅ 11 presets | ⚠ limited | ❌ |
| DualSense lightbar | ✅ 15 modes inc. Strobe, Battery + Screen Color | ❌ | ❌ | ✅ 6 modes + Player LED + Mic LED | ⚠ basic, no audio | ⚠ unverified |
| Xbox Guide button LED brightness | ✅ Xbox One / Elite / Series + Steam Controller, fixed or battery-following | ❌ | ❌ | ❌ | ❌ | ❌ |
| Controller speaker audio (DualSense / DualShock 4) | ✅ mirror Windows audio + macro sounds, USB / BT | ❌ | ❌ | ❌ | ❌ | ❌ |
| Touchpad: joystick / D-pad / mouse + gesture engine | ✅ joystick (anchor-relative), wedge D-pad, per-axis mouse (sensitivity + invert), in-box gestures (4-way / 8-way swipes, taps, longpress, pinch, rotate, two- to five-finger), shape templates (Circle in either direction, Square, Triangle, Z, Checkmark), custom recorded shapes | ❌ | ❌ | ⚠ touchpad-as-mouse / -as-stick + click, no gesture engine | ⚠ touchpad-as-mouse + four-direction Touchpad Swipe bindings | ⚠ joystick / D-pad / mouse / touch menu, no multi-finger or shape recognition |
| HID PID 1.0 force feedback (wheels) | ✅ | ✅ constant + periodic (DirectInput) | ⚠ basic passthrough only | ❌ | ❌ | ❌ |
| Native wheel FFB protocol (Logitech / Fanatec / Thrustmaster) | ✅ + rotation range, centering by spring or a car's steering model, RPM LEDs | ⚠ Logitech wheel range and a centering spring with a Car list (v4.21+), soft lock, telemetry-driven centering and Logitech RPM LEDs (v4.31) | ❌ | ❌ | ❌ | ❌ |
| DSU / Cemuhook motion server (Cemu, Dolphin, Yuzu, Ryujinx) | ✅ | ❌ | ❌ | ✅ port 26760 | ✅ | ❌ |
| Phone as controller | ✅ in-browser, no app install, up to 16 phones at once, touchpad layout included | ❌ | ❌ | ⚠ reWASD Mobile app (one phone, no touchpad layout) | ❌ | ❌ |
| Share a controller with another PC's games over a network | ✅ Remote Link, LAN or internet by code, both directions, feedback returns | ❌ | ❌ | ❌ | ❌ | ❌ |
| Per-app profile switching | ✅ | ✅ since v4.17.12 (Nov 2020) | ❌ | ✅ Autodetect | ✅ | ✅ per-game by design |
| Profile switching driven by a launcher or script | ✅ local named pipe, profile held until released | ⚠ unverified | ⚠ unverified | ✅ reWASDCommandLine `apply` | ✅ `-command LoadProfile` / `LoadTempProfile` | ⚠ unverified |
| Max simultaneous virtual controllers | 16 | 4 (hard-coded PAD1-4 in UI) | 4 (UI matches XInput slot indices) | 4 (Slot UI cap) | 4 (Output Slots UI cap) | 1 per physical pad |
| Polling rate | ✅ 60 to 10,000 Hz | ✅ up to 4000 Hz (v4.30) | ⚠ unverified | ✅ user-selectable 500 / 1000 Hz | ✅ 1000 Hz on USB DS4 | ⚠ unverified |
| 3D + 2D controller visualization | ✅ | ⚠ 2D Xbox 360 only | ❌ | ⚠ 2D only | ⚠ basic | ⚠ configurator preview |
| Multi-point sensitivity curve editor | ✅ unlimited points | ⚠ single slider | ⚠ deadzone only | ✅ custom 4-point | ⚠ preset curves | ✅ response curves |
| 2026 Steam Controller support | ✅ via SDL3 fork | ❌ | ❌ | ⚠ unverified | ❌ | ✅ |
| Handheld PC hidden buttons (rear paddles, vendor hotkeys) as mappable inputs | ✅ learned per device, no per-model table | ⚠ unverified | ⚠ unverified | ⚠ back paddles unsupported on the original ROG Ally and some buttons on the AYANEO 2S, full ROG Ally X support since 9.0 | ⚠ unverified | ⚠ unverified |
| DualShock 3 support | ✅ USB + in-app Bluetooth pairing, sixaxis, pressure, rumble | ❌ | ❌ | ✅ input + gyro | ✅ input, accel pitch/roll | ✅ native, no gyro |
| Wii Remote / Nunchuk / Classic / Wii U Pro as a source | ✅ all four forms, in-app pairing, IR pointer | ❌ | ❌ | ✅ pairing, no IR pointer (v9.4+) | ❌ | ❌ |

</details>

---

## Screenshots

<details>
<summary><b>Every page, in screenshots</b></summary>

### Home
![Home](screenshots/dashboard.jpg)
The engine's card with its one switch, the polling rate, the controllers that are live and the devices connected, then a card for each virtual controller and the extras that are on. Driver status lives in Settings, under Drivers.

### Home on a first run
![Home on a first run](screenshots/home-first-run.jpg)
What should games see? One click on Xbox, PlayStation or Keyboard + Mouse makes the first virtual controller for the connected controller, mapped 1:1.

### Search
![Search](screenshots/search.jpg)
Ctrl+K, or the box in the title bar, finds pages, controllers, devices, profiles, settings and actions, and opens the one you pick.

### Extras
![The Extras page](screenshots/extras-catalog.jpg)
The twelve extras as tiles in three groups, each with its switch and its state: the web controller, head tracking, game telemetry, Twitch chat, Remote Link, the DSU motion server, game mods and the overlays among them.

### 3D controller visualization
![Controller](screenshots/controller.jpg)
The Picture view of the Mappings section, in 3D. Rotate, zoom, pan. Buttons, sticks, and triggers highlight while you press them. Click one to map it: the next input you press or move becomes its binding. Xbox Series profiles add a clickable Share button.

### 2D controller visualization
![Controller 2D](screenshots/controller-2d.jpg)
Flat schematic of the same controller, same live state. Click a control to map it, as on the 3D model. Useful on small monitors or for streaming overlays.

### Button and axis mappings
![Mappings](screenshots/mappings.jpg)
The List view of the Mappings section. Record a binding by pressing a button. Pick from a dropdown of every available input (including raw HID buttons past the standard 11). Set Inverted, Inverted Half, or an Axis-to-Button Deadzone. Each source's Mode picker sets how it reads: Direct, Incremental, Ramp, Toggle, Rapid Trigger, or Invert On Hold. Ramp turns an Up key and a Down key into a smooth axis, tuned by Attack, Release, Reverse, and Autocenter.

PadForge reads the four Xbox Elite paddles as buttons of their own, beside the XInput state that carries the rest of the pad. Detected paddles use the same mappings, macros, and shift layers as other button sources. Over Bluetooth they come from the controller's own Bluetooth LE service. Over USB and the Xbox Wireless Adapter they come from the Windows GameInput service, which takes Windows 11 24H2 or 25H2 at build 26100.8973 or 26200.8973 (July 28, 2026) or later. The GameInput redistributable is not required. On Windows 10 and older Windows 11, paddles are read over Bluetooth only.

### Rapid Trigger
![A trigger row in Rapid Trigger mode](screenshots/mapping-rapid-trigger.jpg)
Presses and releases on movement, on any input with depth: analog keys, triggers, sticks, MIDI controls. Lifting past the Distance releases, and pushing back past it presses again.

### Motion rows
![The Motion Roll row](screenshots/mapping-motion-rows.jpg)
Motion Pitch, Yaw and Roll give a PlayStation, Nintendo or Valve virtual controller motion from a stick, a trigger or a key.

### Stick deadzones
![Sticks](screenshots/sticks.jpg)
Six deadzone shapes (Scaled Radial, Radial, Axial, Hybrid, Sloped Scaled Axial, Sloped Axial). Per-axis deadzone, anti-deadzone, linear response, center calibration, and a custom sensitivity-curve editor with unlimited draggable points.

### Trigger deadzones
![Triggers](screenshots/triggers.jpg)
Floor and ceiling per trigger. Anti-deadzone. Sensitivity curves. Live value bars at 0.1% precision.

### Force feedback and rumble
![Force Feedback](screenshots/force-feedback.jpg)
Per-motor strength, overall gain, motor swap. Live motor activity bars. Audio Rumble captures system audio, isolates bass through a 48 dB/octave filter, and pushes it to the rumble motors. Its Sensitivity runs from 1 to 60 and its Bass Cutoff from 20 to 2000 Hz, high enough for engine notes above the bass range. Music feels physical even when the game is silent.

### Novint Falcon
![The Novint Falcon card in the Rumble & Haptics section](screenshots/novint-falcon.jpg)
How a Falcon feels on this slot: the Joystick or Aim feel, the centering spring, the kick and shake a game's rumble plays, gravity compensation and the force limit.

### Trigger routing
![Trigger Routing](screenshots/trigger-routing.jpg)
Send the main rumble motors into the trigger motors, one trigger at a time. Duplicate keeps the main motor running, Redirect silences it. Each trigger has its own Source, a 0-200% Scale, and an optional button Activator. Reaches Xbox impulse triggers and DualSense Adaptive Trigger Vibration.

### Wheel
![Wheel](screenshots/wheel.jpg)
Native force feedback for Logitech, Fanatec, and Thrustmaster wheels: constant force plus spring, damper, and friction from the game. The Wheel card sets the rotation range in degrees and the RPM shift LEDs, and the Centering card sets Spring mode with its Auto Centering Strength, or Vehicle mode. Other force-feedback wheels still work through the generic path.

### Steering Angle Rumble
![Steering Angle Rumble on the Force Feedback card, under More](screenshots/steering-angle-rumble.jpg)
Rumble that grows as a virtual stick axis leaves center, split by direction across the two motors or kept on one.

### DualSense Adaptive Triggers
![Adaptive Triggers](screenshots/adaptive-triggers.jpg)
Seven trigger effect modes. Off, Feedback, Weapon, Vibration, Multiple-Position Feedback, Slope Feedback, Multiple-Position Vibration. A live preview draws the resistance and amplitude curve while you drag Range, Strength, and Frequency. One-click GameCube preset loads parameters that mimic the click of a real GameCube trigger.

### DualSense lightbar
![Lighting](screenshots/lighting.jpg)
Fifteen lightbar modes including three Audio Pulse variants and three Audio Bands variants that react to system audio in real time, and Screen Color. A separate Input Reactive overlay flashes on button presses in three variants (Random Color per Press, Cycle Through Palette, Base Color per Press). Strobe is a square-wave flash at the period you set. Battery paints the bar by charge level (red at low, yellow at mid, green at full). Plus the indicator-LED card for player pattern, mute LED, and brightness.

### Screen Color
![Screen Color on the Lighting card](screenshots/screen-color.jpg)
The display to read, the part of it, Most Common Color or Average Color, and saturation, brightness and smoothing. A device whose lights are known one by one spreads the screen across them.

### Guide button LED
![Guide LED](screenshots/guide-led.jpg)
Xbox Guide button LED brightness on an Xbox One, Elite, or Series pad over USB, the 2015 Steam Controller's home LED, and the HOME button LED on Switch Pro and right Joy-Con over any connection. Set a fixed level or let it follow the battery.

### Audio
![Audio](screenshots/audio.jpg)
Controller speaker output for the DualSense and DualShock 4. Pick a Windows audio output to mirror, route a slot's macro sounds to the pad, and set a master volume. DualSense over USB or Bluetooth, DualShock 4 over Bluetooth, and the second-model DualShock 4 on a cable through its speaker or its headphone jack.

### Touchpad
![Touchpad](screenshots/touchpad.jpg)
Per-slot touchpad tuning on any source with a touchpad surface (DualSense, DualSense Edge, DS4, Steam Controller, Steam Deck, Steam Controller 2026, Web Controller, on-screen Touchpad Overlay, Windows Precision Touchpad). Eight cards: Touchpad, which holds the mouse output (per-axis sensitivity, invert, and a Simple or Trackpad response with acceleration), Stick / D-Pad Output (anchor-relative virtual stick + wedge D-pad), Absolute Pointer (the screen region the pointer sources map onto), Synthetic Pressure (a set pressure for pads that report every touch at full pressure), Swipe Haptics (travel ticks with intensity), Gesture Detection (master enable + cooldown), In-Box Gestures (swipes, taps, longpress, pinch, rotate, two- to five-finger, shape templates), and Custom Gestures (recorded shape templates per profile).

### Wii pointer modes
![Wii pointer modes](screenshots/pointer.jpg)
The Wii Remote's IR camera as an on-screen pointer. FPS-mouse mode, aspect-corrected border modes, and an off-screen freeze that holds position instead of snapping to a corner.

### Wii Remote grip
![The Grip card under the Gyro card](screenshots/gyro-grip.jpg)
How the controller is held: "Pointing", "Sideways, Face Up", "Wii Wheel, Face Toward You", or "Upright". The gyro, the accelerometer, gravity, and the D-pad all rotate into the game's frame together.

### Macros
![Macros](screenshots/macros.jpg)
Combo triggers from buttons, axes, and POV directions. Action sequences with key presses, mouse moves, scroll, delays, system volume, app volume, lightbar overrides, rumble overrides, and axis actions that latch, release, and scale virtual axes. Twelve fire modes: On Press, On Single / Double / Triple Press, On Long Press, On Short Press, On Release, While Held, Toggle, Turbo, Always, and a custom formula. The Macros & Menus section lists macros and menus beside the editor: a macro reads When, Do and More, with its actions as numbered steps. A Switch Layer action jumps the slot to Base or any authored layer, and a per-macro layer scope limits a macro to chosen shift layers. Duplicate copies a macro in place, and Copy, Paste and Copy From…, under More, carry macros to and from another virtual controller. Mouse-cursor actions snap the pointer to center (Recenter Mouse), pin it at a coordinate (Fix Mouse Position), or fence it inside a rectangle (Limit Mouse Region).

### Set Chroma Color
![A Set Chroma Color action in the macro editor](screenshots/macro-set-chroma-color.jpg)
Paints the Razer devices assigned to its virtual controller, and every other Razer device of their kinds, one color while the action runs, or every Razer device when the Razer Chroma row is assigned, over any virtual controller's Lighting card. When macros on two virtual controllers paint the same kind of device, the smaller player number wins. Needs Razer Synapse.

### Menu macro cells
![A radial menu cell bound to a macro](screenshots/menu-macro-cell.jpg)
A cell in a radial or grid menu can run a macro instead of pressing a button.

### Keyboard menu
![A Keyboard menu in the Macros & Menus section](screenshots/menus-keyboard.jpg)
A menu set to the Keyboard style: its layout, what opens it, its controls and where its keys type.

### Hotbar menu
![A Hotbar menu in the Macros & Menus section](screenshots/menus-hotbar.jpg)
A menu set to the Hotbar style: Show or Hide, Previous, Next and Fire, and Steam's three switches.

### Menu icon packages
![The Icon Packages card in the Macros & Menus section](screenshots/menu-icon-packs.jpg)
An icon package is one zip of images with a .pficons extension. Add one and its icons are available on any menu cell. PadForge reads straight from the file and never unpacks it.

### Icon picker
![The icon picker on its Emoji tab](screenshots/icon-picker.jpg)
Emoji by category, pictures from your icon packages, or an image file, for a menu cell or a shift layer.

### Per-app profiles
![Profiles](screenshots/profiles.jpg)
Each profile holds its own mappings, deadzones, force feedback, lighting, and macros, and has a card on the Profiles page with Load on it and Edit…, Save As…, Save Current Setup Here, Export… and Delete under More. With Switch Profiles by Game on, PadForge watches the foreground window and switches profiles when a matching app gains focus. The Shortcuts card assigns button combos that switch profiles from any controller.

### Get Profiles
![Get Profiles on Import a File](screenshots/profiles-get-file.jpg)
One window for a new profile from elsewhere: Starters, Community for Steam Workshop configs, and Import a File for PadForge, reWASD, DS4Windows and DSX files.

### External profile control
![The External Control card on the Profiles page, with Open Automation](screenshots/profiles-external-control.jpg)
A local named pipe lets Playnite, LaunchBox, or a script activate a profile and hold it until the script releases it or you switch profiles yourself. It is Automation's, under Extras, and off until you turn it on. The External Control card says what Automation allows, with Open Automation.

### Per-profile polling rate
![The polling rate picker in the profile dialog](screenshots/profile-polling-override.jpg)
A profile can override the Settings polling rate: 10000, 8000, 4000, 2000, 1000, 500, 250, 125, or 60 Hz, or Default (Global Setting) to follow Settings. Windows wakes the engine at most 2000 times a second on a PC whose timer ticks every 0.5 ms, and 1000 times on one whose timer ticks every millisecond, so a higher rate runs several passes at each wake.

### Steam Workshop config import
![Steam Workshop config browser](screenshots/workshop-search.jpg)
Browse community controller configs from the Steam Workshop over an anonymous Steam connection with no account, and translate the one you pick into a PadForge profile. A per-import report lists what came across clean, what was approximated, and what was skipped. Off by default until you turn on Enable Community Configs in Settings, under Data & Privacy.

### reWASD, DS4Windows and DSX import
![The import preview for a reWASD config](screenshots/import-preview.jpg)
Every binding of the file, Clean, Partial or Skipped with its reason, before you click Import.

### Keyboard + Mouse virtual controller
![KBM Preview](screenshots/kbm-preview.jpg)
Map a controller stick to mouse movement. Map face buttons to WASD. Cursor and scroll speeds are time-based rates (1200 px/s at full deflection), so they feel the same at every polling rate. The keyboard and the mouse each send through Windows input, which needs no driver, or through one of HIDMaestro's 51 keyboard and 52 mouse models, which Windows sees as that hardware rather than as software input. The preview lights up every mapped key and mouse button in real time. It draws the picked keyboard's own board, from full size and ISO to 60 percent and Happy Hacking JIS, and the picked mouse's buttons, wheel and tilt. Nine keyboards without an exact drawing show the nearest standard board and say so. Click any key, mouse control or lock light to map it: the next input you press or move becomes its binding.

### SOCD cleaning
![SOCD cleaning](screenshots/kbm-socd.jpg)
Resolve opposite key presses on the Keyboard & Mouse controller. Last-wins (Snap Tap), first-wins, or neutral, across every mapped key.

### Mouse gestures
![Mouse gestures](screenshots/mouse-gestures.jpg)
Hold a mouse button and flick up, down, left, or right. Each direction, plus a click while held, fires its own action.

### Extended virtual controller
![Extended](screenshots/extended.jpg)
Flight sticks, racing wheels, HOTAS, third-party gamepads. HIDMaestro ships 344 profiles and can deploy 247 of them: 246 from a captured HID descriptor, and the Xbox One S: Full profile without one. PadForge offers the 246 that remain once the GameCube adapter's Full persona is held back: 143 controllers across the Xbox, PlayStation, Nintendo and Extended types, and 51 keyboards and 52 mice for the Keyboard + Mouse type. A Custom mode builds a HID descriptor from scratch. Up to 8 axes, 128 buttons, 4 POV hats. Configurable VID, PID, and product string.

### Steam Deck virtual controller
![An Extended slot presenting a Steam Deck](screenshots/extended-steam-deck.jpg)
An Extended slot on a Steam Deck profile: Valve's own vendor and product IDs, both trackpads, and the rear buttons, with a one-to-one automap from a real Deck.

### Steam Controller virtual controller
![An Extended slot presenting a Steam Controller 2026](screenshots/extended-steam-controller.jpg)
The Steam Controller (Wired) and the Steam Controller (2026) present the same way, each with its own input frame, its own automap, and a 3D body meshed from Valve's published CAD.

### PlayStation virtual controller
![PlayStation](screenshots/playstation.jpg)
DualShock 4, DualSense, and DualSense Edge through HIDMaestro. Source gyro, accelerometer, touchpad, and battery passed through to the game.

### MIDI virtual controller
![MIDI](screenshots/midi.jpg)
Channel 1-16. Configurable CC mapping, note mapping, and velocity. Axes send Control Change. Buttons send Note On / Off. With Windows MIDI Services, PadForge creates its own system endpoint and no loopMIDI is required. On the legacy MIDI API, each slot sends to an existing port picked on its page.

### MIDI input
![MIDI input](screenshots/midi-input.jpg)
A MIDI keyboard or pad controller as a mapping source. Notes, Control Change, pitch bend, and encoder dials bind like buttons and axes. Same MIDI API as the virtual output. On the legacy MIDI API, PadForge opens only the input devices assigned to a slot.

### Add a Controller
![Add a Controller](screenshots/add-controller-popup.jpg)
Pick the device under Driven By, or Choose Later, then click a type: Xbox, PlayStation and Nintendo under Common, and Keyboard + Mouse, Extended, MIDI and VR under More Outputs. Each type has one line on what it is for, and a type that cannot be made says why.

### Devices
![Devices](screenshots/devices.jpg)
Every detected device as a row, by kind: Gamepad, Joystick, Wheel, Keyboard, Mouse and Other, connected ones first, each with its link and a tile that lights while it sends. Select one and its panel shows Used By, then Test Inputs with live raw axes, buttons, POV compass, gyro / accelerometer values, and touchpad finger positions. Its Settings card holds Hide from Games, and Details holds Force Raw Joystick Mode for when SDL3 guesses the gamepad layout wrong.

### Map Key Lights
![The Map Key Lights window](screenshots/map-key-lights.jpg)
One key light lit at a time: press the key under it to name it, for every keyboard of that model.

### Twitch Chat
![The Chat Commands window over the Twitch Chat row](screenshots/twitch-chat-commands.jpg)
The Twitch Chat row, a button per chat word, and the Chat Commands window that adds words and restores the usual ones.

### Analog keyboard
![An analog keyboard on the Devices page](screenshots/devices-analog-keyboard.jpg)
A Hall effect or analog keyboard as its own row, every key a source with its depth.

### Light gun
![Gun Calibration on a Wii Remote's Settings card, on the Devices page](screenshots/devices-light-gun.jpg)
Calibrate a Wii Remote or a GunCon 2 to your screen: four targets, one press each.

### Quick Charge
![Disconnect Bluetooth When Plugged In over USB on a DualSense's Settings card](screenshots/devices-quick-charge.jpg)
Disconnect Bluetooth When Plugged In over USB drops the radio link when the pad reports it is charging, so it charges without powering the radio. Any USB power source counts.

### DualShock 3
![A DualShock 3 on the Devices page](screenshots/devices-ds3.jpg)
A PlayStation 3 pad over USB (WinUSB) or Bluetooth. Sixaxis motion, ten pressure axes, rumble, player LED, and battery all report.

### Pair a DualShock 3
![Pair a DualShock 3](screenshots/ds3-pair.jpg)
Pair over Bluetooth from the Devices page. PadForge installs a signed BthPS3 driver on demand and cleans the pairing up when the pad is removed.

### Pair a PS Move
![Pair a PlayStation Move](screenshots/move-pair.jpg)
Pair a PlayStation Move or Navigation controller over USB, the same way as a DualShock 3.

### Pair a serial controller
![Pair a serial controller](screenshots/serial-pair.jpg)
Pick the COM port and the controller behind it, and PadForge opens that port from then on.

### Pair a DJI remote
![Pair a DJI remote](screenshots/dji-pair.jpg)
Read a DJI RC or RC 2 over the network by its IPv4 address.

### DualShock 3 motion
![DualShock 3 motion](screenshots/ds3-gyro.jpg)
Sixaxis accelerometer and gyro through the gyro pipeline: gyro-to-mouse, gyro-to-stick, and the DSU motion server.

### DualShock 3 virtual controller
![A PlayStation slot on the DualShock 3 preset](screenshots/playstation-ds3.jpg)
The DualShock 3 (SIXAXIS) presets, with the pad's own 3D model in the Picture view.

### Web controller
![Web Controller](screenshots/web-controller.jpg)
Connect a phone or tablet over Wi-Fi or scan the QR code on the Web Controller page. Ten controller layouts, a multi-touch touchpad, and a blank-surface builder, with virtual sticks, D-pad, analog trigger sliders, and rumble. Touch the sticks to push them. Tap to click. Served over HTTPS so the browser will hand over the handset's motion sensors.

### Plain HTTP address
![Plain HTTP Address on the Web Controller page, under More](screenshots/dashboard-web-plain.jpg)
A second address over plain HTTP, behind a ten-character access code, for browsers that refuse the certificate and for tunnels.

### Remote Link
![Remote Link](screenshots/remote-link.jpg)
Pair your PCs and share their controllers every way. A wheel on one drives a game on another, with rumble, force feedback, adaptive triggers, lightbar, player LEDs, and speaker audio returning to the physical pad. Pair each pair once with a six-digit code. Trusted PCs reconnect on their own.

### Head tracking
![The Head Tracking page, under Extras](screenshots/dashboard-head-tracking.jpg)
OpenTrack over UDP, the FreeTrack 2.0 shared memory, and a VR headset through an OpenXR runtime, as one six-axis Head Tracker device. Set the UDP port, the rotation range in degrees, and the translation range in centimeters, and pin any single axis to its own range.

### Game Mods
![The Game Mods page, under Extras](screenshots/game-mods.jpg)
Accept DSX Game Mods and the line that says the server is listening, with the port mods send to and the DSX.exe stand-in some mods look for under More.

### Game Telemetry
![The Game Telemetry page, under Extras](screenshots/game-telemetry.jpg)
Listen for Game Telemetry, the game, and the line that waits for a game, with the ports, Forward to Port, Full Speed and Custom Formats… under More.

### Custom telemetry formats
![The Custom Telemetry Formats window](screenshots/telemetry-custom-formats.jpg)
A game PadForge does not know, described field by field: what each value reads into, its offset, its type and its scale.

### VR controller input
With OpenXR headset input on, each hand controller is its own device row: six pose axes in the same order as the head's, named Controller rather than Head, plus the thumbstick, trigger, grip, and four buttons. PadForge suggests bindings for Oculus Touch, Valve Index, and the Khronos simple profile, and the runtime picks the match. Not to be confused with a VR virtual controller slot, which is the opposite direction.

### Logitech G-keys
Read the G-keys on a Logitech keyboard, and a Logitech mouse's buttons 6 through 20, straight through the G-key SDK as their own device row. 29 keys in each of M1, M2 and M3. Needs Logitech Gaming Software 8.55 or later, with the G-key command dragged onto each key in the PadForge profile and that profile set to Persistent. A G600 or G300 mouse also has to be out of on-board memory mode.

### Assignment prompts
![The Assignment Prompts card in Settings](screenshots/settings-assignment-prompts.jpg)
When a device connects while a virtual controller's page is open, PadForge offers to assign it there, and Home offers a new device a virtual controller of its own. Three switches, all on. Nothing is assigned until you accept an offer, and keyboards, mice, touchpads, and media keys are never offered.

### Hardware Support
![The Hardware Support card in Settings](screenshots/settings-handheld-buttons.jpg)
Flydigi Enhanced Protocol, Read Logitech G-Keys, Read Analog Keyboards and Read Bliss-Box Adapters, the last two each with a line that says what it found, then Handheld PC Buttons: learn a handheld's rear paddles, menu keys, and vendor hotkeys by pressing each one. Learned key combinations are swallowed before the shell sees them.

### Settings
![Settings](screenshots/settings.jpg)
Five groups and a search box. General: Language (112 languages, switched live with no restart, laid out right to left for Arabic, Persian, Urdu, and Central Kurdish, and drawn in the Aurebesh alphabet for Galactic Basic), Theme (System Default, Light and Dark, ten starter themes, and the theme files you add or build), Start at Login, Minimize to System Tray, and Updates, with Update Now for the controller database. Input: the Input Engine with its Polling Rate (eight levels from 125 to 10000 Hz, or a custom rate from 60), Assignment Prompts and Battery Alerts. Hardware: Hardware Support. Drivers: one list with a status and a button each for HidHide, HIDMaestro, BthPS3 Bluetooth, Windows MIDI Services, and SteamVR, and HidHide Options with the Hide Devices from Games switch for every device. Data & Privacy: Community Configs, the settings file and Diagnostics, with Record a Problem.

### Settings search
![The Settings search box with a result](screenshots/settings-search.jpg)
Type in the search box at the top of Settings and the settings that match show, whatever group they are in.

### Input Engine
![The Input Engine card in Settings](screenshots/settings-input-engine.jpg)
Auto-Start Engine on Launch, Continue Polling When Window Loses Focus, the Polling Rate's levels with the one picked for this PC and Pick again, and the Inactivity Timeout.

### Keyboard screens
![Keyboard Screens in Settings, under Hardware](screenshots/settings-keyboard-screens.jpg)
Drive Keyboard Screens, the lines that say what a PC without a screen is missing, and the S.T.R.I.K.E. 7 library's buttons.

### Screen Overlay
![The Screen Overlay page, under Extras](screenshots/screen-overlay.jpg)
Enable Screen Overlay, its opacity, Choose What It Shows… and Add Overlay.

### Crosshair
![The Crosshair page, under Extras](screenshots/crosshair.jpg)
Show Crosshair, the Style, and the live preview of a crosshair, with Add Crosshair for as many as ten.

### Magnifier
![The Magnifier page, under Extras](screenshots/magnifier.jpg)
Show Magnifier, the Mode (Lens, Full Screen or Spotlight), what it centers on, and the Zoom.

### Novint Falcon library
![Novint Falcon in Settings, under Hardware](screenshots/settings-novint-falcon.jpg)
Drive Novint Falcon, the line that says which Force Dimension library loaded, and the buttons that choose one or fetch it.

### Updates
![Updates](screenshots/settings-updates.jpg)
Checks GitHub 20 seconds after launch and every 12 hours. Install and Restart replaces PadForge.exe in place, or Install Updates Automatically installs at the next launch. Include Pre-Releases adds the latest dev build.

</details>

---

## Known limits

- PadForge runs elevated so it can install and manage the HIDMaestro driver. Non-elevated games still read the virtual controllers normally.
- HidHide's device hiding is machine-wide, not per-game.
- A game in exclusive full screen hides the crosshairs, the magnifier's lens and spotlight, and the Touch Controller's pad. Run it windowed or borderless.
- On a PC that enforces Code Integrity, a DualShock 3 or a vendor USB controller goes on Windows' own WinUSB driver, and no vendor USB controller has run that yet. Clone Xbox 360 receivers, the Guitar Hero Live dongle, and keyboards and mice for Use Only in PadForge have no route there.
- No wheel has run Vehicle mode centering or the Release Test, and no Flydigi Apex pad and no SInput pad has run against PadForge. Their sections above say what each was checked against.
- MIDI runs on Windows MIDI Services where it is available: the API built into Windows, or a Windows MIDI Services runtime, which PadForge installs from Settings on Windows 11 24H2 or later. Where neither runs, as on Windows 10, on Windows 11 before 24H2 or in Legacy API mode, PadForge uses the legacy MIDI API, which cannot create a port. Each MIDI slot then sends to an existing port picked on its page, and MIDI input opens only the devices assigned to a slot.

---

## Requirements

Windows 10 or 11 on x64, or Windows 11 on ARM64 ([Windows on ARM](#windows-on-arm)). Each has its own download: `win-x64` and `win-arm64`. The [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) is bundled in the single-file release, so there is nothing else to install.

### Windows on ARM

The `win-arm64` download is a native build for Windows 11 on ARM64. It works as the x64 build does: virtual controllers and HidHide run there, and the DualShock 3 Bluetooth driver, Vosk voice recognition and Xbox Elite paddles are built for it. HidHide and the DualShock 3 Bluetooth driver install their ARM64 versions. A virtual controller there is a USB device on usbip-win2's host controller, which HIDMaestro installs, and Windows' own drivers bind it.

A few features wait on their vendors, because an ARM64 program can load ARM64 libraries only:

| Feature | In the ARM64 build |
|---|---|
| Razer Sensa HD haptics | Not available. Razer ships no ARM64 engine, and lists Synapse for x86-64 Windows only |
| Logitech G-keys | Not available. Logitech Gaming Software installs x64 and x86 libraries only |
| VR headset and controllers through SteamVR | Not available. PadForge loads SteamVR's win64 library |
| Logitech LIGHTSYNC, OpenXR headset input | Only if the vendor's software installs an ARM64 engine or runtime |

Until 6.0 the ARM64 build's virtual controllers did not work with HIDMaestro. HIDMaestro 2.3.0 runs every one of its profiles on Windows 11 on ARM64, and PadForge 6.0 was tested on a Surface Pro with a Snapdragon X2 Plus: a DualSense over Bluetooth drove an Xbox virtual controller, hidden from games through HidHide. On a Surface Pro with Memory integrity on, PadForge 6.1 pairs a DualShock 3 by USB and connects it over Bluetooth through BthPS3. Vosk voice recognition and Xbox Elite paddles have not run on an ARM64 PC.

Where Windows enforces Code Integrity, as on a Surface with Memory integrity on, it refuses the WinUSB packages PadForge signs for a DualShock 3 on USB and for the vendor USB controllers its SDL build reads. PadForge then binds them to Windows' own WinUSB driver. If anything does not work on your ARM64 PC, tell us right away ([Community](#community)).

### Drivers

PadForge installs **HIDMaestro** the first time it starts an Xbox, PlayStation, Nintendo, or Extended virtual controller. HIDMaestro is the engine that creates virtual controllers. Assign a device to a slot and HIDMaestro spins up a HID device matching the controller "shape" you picked. A controller that is a USB device needs usbip-win2's virtual USB host controller, and the first one created installs it from the drivers HIDMaestro carries inside itself, together with usbip-win2's root hub filter driver, which runs on that host controller's hub alone. On x64 those are the composite USB controllers and a few profiles such as Xbox One S: Full. On Windows on ARM every virtual controller is one.

To take HIDMaestro off the PC, open Settings, and in the **Drivers** group select **Uninstall** on the HIDMaestro row. PadForge lists what HIDMaestro left first: its virtual controllers, its driver and signing certificate, its registry keys and its files, and the Windows settings it changed go back to what they were. Other programs that use HIDMaestro lose its driver until they next start, and PadForge installs it again the next time it starts a virtual controller. On a PC where PadForge is already gone, run `HIDMaestroUninstall.exe` from the [HIDMaestro release](https://github.com/hifihedgehog/HIDMaestro/releases/latest).

Three more drivers are optional. PadForge offers to install each one only when you need its feature:

| Driver | Install when |
|---|---|
| [BthPS3](https://github.com/nefarius/BthPS3) | You pair a DualShock 3, PlayStation Move, or Navigation controller over Bluetooth |
| [HidHide](https://github.com/nefarius/HidHide) | A game sees both your physical and virtual controller at once |
| [Windows MIDI Services runtime](https://github.com/hifihedgehog/PadForge-MIDI-Runtime) | Your PC runs Windows 11 24H2 or later without the built-in MIDI API, and you want each MIDI slot to have a port of its own |

**OpenXInput** is bundled inside `PadForge.exe`. No separate install. It filters PadForge's own virtual controllers out of its own XInput view so device enumeration stays clean.

---

## Build from source

```bash
dotnet publish PadForge.App/PadForge.App.csproj -c Release
```

Output: `PadForge.App/bin/Release/net10.0-windows10.0.26100.0/win-x64/publish/PadForge.exe`

Add `-r win-arm64` for the ARM64 build. [BUILD.md](BUILD.md#arm64-since-451) lists what that build needs.

See [BUILD.md](BUILD.md) for project structure, architecture notes, and developer reference. See the [Technical Reference](https://padforge.org/docs/reference/) for deeper dives into the input pipeline, virtual controller backends, settings file format, and visualization renderer.

Reading this repository with an assistant? PadForge's own skill for assistants lives in [skills/padforge](skills/padforge) and travels inside PadForge.exe, where `PadForge.exe --skill` prints it. Its description of every page, generated from PadForge's catalog, is [skills/padforge/references/pages.md](skills/padforge/references/pages.md). The tools an assistant calls live in [PadForge.App/Services/Automation/Assistant](PadForge.App/Services/Automation/Assistant), `PadForge.exe --mcp` serves them over standard input and output, and `PadForge.exe --tools` lists them with their levels.

---

## Don't see your controller in the picker?

PadForge's controller picker holds the HIDMaestro profiles it can deploy. Of HIDMaestro's 344 profiles, 97 cannot be deployed yet, since they are missing their captured HID descriptors, so they don't appear. If you own one of those controllers, you can capture it yourself from inside PadForge. No extra tools, no admin.

To capture and use a preset locally:

1. Create or open any **Extended**-type slot.
2. In its Mappings section, click **Controller Presets…** on the Extended Controller card under the picture.
3. Under **Import from a Connected Device**, pick your plugged-in device and click **Import**.
4. The new preset appears in the slot's **Preset** picker with a "(User Generated)" suffix and stays available across every Extended slot from then on.

Presets live inside `PadForge.xml` and travel with your settings.

To share a captured preset upstream:

1. In the same window, find your preset under **Imported**.
2. Click **Export…** and save the JSON.
3. Open a [profile contribution issue on HIDMaestro](https://github.com/hifihedgehog/HIDMaestro/issues/new?template=profile-contribution.yml) and attach the file. Once merged, the profile ships in the next HIDMaestro release for everyone.

To import a preset someone else captured:

1. Click **Import from File…** in the same window and pick the `.json` they sent you.

PadForge reads only the HID descriptor during capture. It does not record or forward your controller's input.

---

## Community

The [PadForge Discord](https://discord.gg/qawTZHVhNH) is where users help each other: setup questions, profile sharing, and general chat. Bug reports and feature requests belong on GitHub, in [Discussions](https://github.com/hifihedgehog/PadForge/discussions), where they are tracked and nothing gets lost. If something does not work, on Windows on ARM or anywhere else, tell us right away: [start a Q&A discussion](https://github.com/hifihedgehog/PadForge/discussions/new?category=q-a) and attach the file from **Save a Snapshot** on the Diagnostics card in Settings.

---

## Built on the work of these projects

PadForge stands on these projects. Please consider supporting them directly.

| Project | Role | License |
|---|---|---|
| [3doverstock](https://www.cgtrader.com/designers/3doverstock) | 3D model of the DualShock 3, bought on CGTrader and split into per-part meshes | CGTrader Royalty Free License |
| Analog keyboard references | The reports, requests and key tables behind the rest of analog keyboard input, read from the [AnalogSense JavaScript SDK](https://github.com/AnalogSense/JavaScript-SDK) and [Soup](https://github.com/calamity-inc/Soup) by Calamity, Inc., the Soup forks of [DenkiSuki](https://github.com/DenkiSuki/Soup), [LeiterConsulting](https://github.com/LeiterConsulting/Soup) and [paysdelest](https://github.com/paysdelest/Soup), the [Wooting Analog SDK](https://github.com/WootingKb/wooting-analog-sdk), [AnalogKeys](https://github.com/nisayera/AnalogKeys), [KeyAxis](https://github.com/RigZeeel/KeyAxis), [HallEffectAnalogMapper](https://github.com/Richard121292/HallEffectAnalogMapper), [libhmk](https://github.com/peppapighs/libhmk) and [hmkconf](https://github.com/peppapighs/hmkconf), [TinyUSB](https://github.com/hathach/tinyusb), [OpenRazer](https://github.com/openrazer/openrazer), [razer-analog-keyboard](https://github.com/Abbytech/razer-analog-keyboard) and Sainan's capture gists, with Razer's Synapse Web and NuPhy's NuPhyIO configurators | MIT, MPL-2.0, GPL-3.0-or-later (libhmk, hmkconf), GPL-2.0-or-later (OpenRazer), none published (razer-analog-keyboard, Sainan's capture gists) |
| [AntiMicroX](https://github.com/AntiMicroX/antimicrox) | Strategy and desktop layouts behind the starter profiles, and the turbo behavior the pressure-scaled turbo avoids. Documentation only, no GPL code ships | GPL-3.0-or-later |
| Arcade I/O references | The protocols behind the SDL fork's drivers for Namco and Konami arcade I/O boards and JVS boards, read from [arcade-docs](https://github.com/shizmob/arcade-docs), [bemanitools](https://github.com/djhackersdev/bemanitools), [Dolphin](https://github.com/dolphin-emu/dolphin), [ITAIKO-firmware](https://github.com/itaiko-project/ITAIKO-firmware), [JoypadOS](https://github.com/joypad-ai/joypad-os), [jvsio](https://github.com/toyoshim/jvsio), [MAME](https://github.com/mamedev/mame), [OpenITG](https://github.com/openitg/openitg), [p4io-mdxfdrv](https://github.com/KokoseiJ/p4io-mdxfdrv), [RPCS3](https://github.com/RPCS3/rpcs3) and [TaikoZucchini](https://github.com/LucaSilva-r/TaikoZucchini). Documentation only, no code ships | Apache-2.0, BSD-3-Clause, GPL-2.0, GPL-2.0-or-later, GPL-3.0, MIT, StepMania license, Unlicense, WTFPL |
| [AudioEndPointLibrary](https://github.com/Belphemur/AudioEndPointLibrary) | Layout of Windows' undocumented IPolicyConfig interface, which PadForge uses to re-enable a controller's audio endpoint, by Antoine Aflalo. Documentation only, no code ships | MIT |
| [Aurebesh font](https://github.com/vinorodrigues/font-aurebesh) | SilvinoR's font, which ships inside PadForge unmodified and draws the interface when its language is Galactic Basic | OFL-1.1 |
| [Aurora](https://github.com/Aurora-RGB/Aurora) and friends | Logitech LED SDK engine entry points, calling convention and zone layout behind Logitech lighting through G HUB, with [Artemis.Plugins](https://github.com/Artemis-RGB/Artemis.Plugins), [LogiLed2Corsair](https://github.com/VRocker/LogiLed2Corsair), [Logitech-LED](https://github.com/sidewinder94/Logitech-LED), [logitech-led-sdk-rs](https://github.com/nathaniel-daniel/logitech-led-sdk-rs) and [RGB.NET](https://github.com/DarthAffe/RGB.NET). PadForge loads G HUB's own engine and ships no Logitech code | MIT, PolyForm Noncommercial, GPL-2.0, MIT OR Apache-2.0, LGPL-2.1 |
| [AutoEq](https://github.com/jaakkopasanen/AutoEq) | The parametric EQ profile format a controller's Parametric EQ card imports, by Jaakko Pasanen. Format reference only, no code ships | MIT |
| [AutoHotkey](https://github.com/AutoHotkey/AutoHotkey) | SendInput techniques behind Text Block macros and the keyboard chord hook: Unicode typing, batch limits, the Win-key mask key and tagged injected input. Documentation only, no GPL code ships | GPL-2.0-or-later |
| Bliss-Box references | The Bliss-Box API behind Read Bliss-Box Adapters, read from Bliss-Box LLC's [API Tool](https://sourceforge.net/p/bliss-box-api/code/HEAD/tree/) and [DeviceBuddy](https://github.com/ulao/DeviceBuddy), with button names from the Bliss-Box files in SteveFox1620's [retroarch-joypad-autoconfig](https://github.com/SteveFox1620/retroarch-joypad-autoconfig) fork, Controller Pak checksums checked against [libdragon](https://github.com/DragonMinded/libdragon), and the PlayStation pad reply from [psx-spx](https://psx-spx.consoledev.net/) and Linux's [psxpad-spi](https://github.com/torvalds/linux/blob/master/drivers/input/joystick/psxpad-spi.c) driver. Controller names and support notes also come from Bliss-Box LLC's [compatibility list](https://docs.google.com/spreadsheets/d/1oMFpFBTok4IsV2DBt48HlUafx2qMWoTxGjpKMFjfSDM/edit#gid=0), and the adapters' behavior was checked against their firmware. Documentation only, no code ships | BSD-style with redistribution free of charge (API Tool), source available (DeviceBuddy), Unlicense (libdragon), GPL-2.0-or-later (psxpad-spi), no license published (the autoconfig fork, psx-spx, the compatibility list, the firmware) |
| [Bluepad32](https://github.com/ricardoquesada/bluepad32) | The Bluetooth HID feature-report request PadForge sends to identify a PS Move accessory, by Ricardo Quesada. Documentation only, no code ships | Apache-2.0 |
| Bluetooth LE controller references | The protocols behind the SDL fork's Bluetooth LE drivers for the Poke Ball Plus, Daydream, Gear VR, Oculus Go, Guitar Hero Live iOS, Zwift and Myo controllers, read from [Access-GearVR-Controller-from-PC](https://github.com/gb2111/Access-GearVR-Controller-from-PC), [daydream-catcher](https://github.com/nullstalgia/daydream-catcher), [daydream-controller.js](https://github.com/mrdoob/daydream-controller.js), [daydream2hid](https://github.com/ryukoposting/daydream2hid), [dl-myo](https://github.com/iomz/dl-myo), [find-a-cig](https://github.com/jCOTINEAU/find-a-cig), [gear_vr_controller](https://github.com/Tinnci/gear_vr_controller), [gearVRC](https://github.com/uutzinger/gearVRC), [gearvr-controller](https://github.com/dennisonbertram/gearvr-controller), [gearvr-controller-webbluetooth](https://github.com/jsyang/gearvr-controller-webbluetooth), [GHLtarUtility](https://github.com/ghlre/GHLtarUtility), [ghlioscon](https://github.com/tomyun/ghlioscon), [hardfault.life](https://hardfault.life/p/daydream-controller), [jsyang.ca](http://jsyang.ca/hacks/gear-vr-rev-eng/), [makinolo.com](https://www.makinolo.com/blog/2023/10/08/connecting-to-zwift-play-controllers/), [myo-bluetooth](https://github.com/thalmiclabs/myo-bluetooth), [myo-raw](https://github.com/dzhu/myo-raw), [OculusGo-Air-Mouse-4-macOS](https://github.com/volkanger/OculusGo-Air-Mouse-4-macOS), [PlasticBand](https://github.com/TheNathannator/PlasticBand), [pokeball-plus-4-windows](https://github.com/rna0/pokeball-plus-4-windows), [pokeball-plus-mouse](https://github.com/TwinPeaksTownie/pokeball-plus-mouse), [PokeBall-Plus-Controller-Driver-App-Mac](https://github.com/bmyhny/PokeBall-Plus-Controller-Driver-App-Mac), [PokeballPlus-4-PC](https://github.com/nfsking2/PokeballPlus-4-PC), [pyomyo](https://github.com/PerlinWarp/pyomyo), [qdomyos-zwift](https://github.com/cagnulein/qdomyos-zwift), [Santroller](https://github.com/Santroller/Santroller), [SwiftControl](https://github.com/jonasbark/swiftcontrol), [Zephyr](https://github.com/zephyrproject-rtos/zephyr) and [zwiftplay](https://github.com/ajchellew/zwiftplay). Documentation only, no code ships | Apache-2.0, CC BY-SA 4.0, GPL-3.0, MIT, noncommercial, none published (daydream-catcher, hardfault.life, jsyang.ca, makinolo.com, pokeball-plus-4-windows, PokeBall-Plus-Controller-Driver-App-Mac, zwiftplay) |
| Bluetooth RFCOMM and iCade references | The protocols behind the SDL fork's drivers for the MOGA, Zeemote, BGP100 and Phonejoy pads and the ION iCade, read from [android-bluez-ime](https://github.com/kenkendk/android-bluez-ime), [flatlib.jp](https://wlog.flatlib.jp/2011/12/02/n1540/), [iCade-iOS](https://github.com/scarnie/iCade-iOS), [Linux kernel](https://github.com/torvalds/linux), [MogaSerial](https://github.com/Zel-os/MogaSerial), [moga-uinput](https://github.com/jakobend/moga-uinput), [ZeeClient](https://github.com/AlexEmashev/ZeeClient), [zeemoted](https://github.com/dafugg/zeemoted) and [zeemouse](https://github.com/bitbank2/zeemouse). Documentation only, no code ships | GPL-2.0-or-later, GPL-3.0-or-later, LGPL-2.1-or-later, MIT, none published (flatlib.jp, zeemouse) |
| [Bouncy Castle](https://github.com/bcgit/bc-csharp) | Remote Link pairing and transport cryptography: X25519, Ed25519, ChaCha20-Poly1305. Remote Play's DTLS | MIT |
| [bs2b](https://github.com/kcat/openal-soft/blob/master/core/bs2b.cpp) | Bauer stereophonic-to-binaural crossfeed for the controller headphone output, by Boris Mikhaylov | MIT |
| [BthPS3](https://github.com/nefarius/BthPS3) | Bundled Bluetooth profile driver + PSM filter that lets a DualShock 3 connect. PadForge installs it in-app at pairing time and the radio stays shared | BSD 3-Clause |
| [cemuhook-protocol](https://github.com/v1993/cemuhook-protocol) | DSU protocol reference behind the motion server, by v1993 | Unlicense |
| [chiaki-ng](https://github.com/streetpea/chiaki-ng) | The PS5 haptic PCM format, signed 16-bit at 3 kHz, which settled the signed 8-bit Bluetooth haptics encoding. Documentation only, no AGPL code ships | AGPL-3.0 |
| [Colore](https://github.com/chroma-sdk/Colore) | Razer Chroma REST API framing corroboration for Razer lighting, by Adam Hellberg and Brandon Scott. Documentation only, no code ships | MIT |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MVVM data binding framework | MIT |
| [Concentus](https://github.com/lostromb/concentus) | Pure C# Opus encoder and decoder for DualSense audio over Bluetooth and for Remote Play's sound, by Logan Stromberg | BSD 3-Clause |
| [CPython](https://github.com/python/cpython) | How a Python plugin or script is started when the file names no program: the py launcher and the installs it finds, as "Using Python on Windows" and the launcher's source describe them. Documentation only, no code ships | PSF-2.0 |
| Crosshair and magnifier references | The crosshairs and the magnifier: the Cross and its dot as Skarbo's [CSGOCrosshair](https://github.com/Skarbo/CSGOCrosshair) generator draws them, the Circle, picture and outlined styles, rotation, smooth edges and the overlay's whole-pixel center from [Crosshair-Overlay](https://github.com/c-m-w/Crosshair-Overlay), and the Lens and full-screen zoom from Microsoft's magnification samples in [Windows-classic-samples](https://github.com/microsoft/Windows-classic-samples). Documentation only, no code ships | MIT (Crosshair-Overlay, Windows-classic-samples), none published (CSGOCrosshair) |
| DJI remote references | The DUML messages behind the SDL fork's drivers for DJI's drone remotes, read from [dji-firmware-tools](https://github.com/o-gs/dji-firmware-tools), [dji-rc-joystick](https://github.com/gregszero/dji-rc-joystick) by gregszero, [dji-rc-joystick](https://github.com/voluminor/dji-rc-joystick) by voluminor, [dji-rc-linux](https://github.com/stiad/dji-rc-linux), [dji-rc-windows](https://github.com/jdenicola/dji-rc-windows), [DJI_RC-N1_SIMULATOR_FLY_DCL](https://github.com/IvanYaky/DJI_RC-N1_SIMULATOR_FLY_DCL), DJI_RC_Motion_Bridge by v1kr4m-ai (repository since deleted), [DJI_RCN1_for_drone_simulators](https://github.com/pverhaert/DJI_RCN1_for_drone_simulators), [DJI_RCNx_for_drone_simulators](https://github.com/pverhaert/DJI_RCNx_for_drone_simulators), [DJI-RC-Emulator](https://github.com/deviverr/DJI-RC-Emulator), [DjiMini2RCasJoystick](https://github.com/usatenko/DjiMini2RCasJoystick), [mDjiController](https://github.com/Matsemann/mDjiController) by Matsemann, [mDjiController](https://github.com/mishavoloshchuk/mDjiController) by mishavoloshchuk, [mDjiController](https://github.com/slaterbbx/mDjiController) by slaterbbx and [miniDjiController](https://github.com/hjstn/miniDjiController). Documentation only, no code ships | Apache-2.0, GPL-3.0, GPL-3.0-or-later, LGPL-2.1, MIT, none published (dji-rc-windows, DJI_RCN1_for_drone_simulators, DJI_RCNx_for_drone_simulators) |
| [Dolphin](https://github.com/dolphin-emu/dolphin) | Wii controller documentation (the Bluetooth pairing ceremony's Win32 call order and the Wii Remote speaker's Yamaha ADPCM constants), the stick-gate model and its storage format, and the gyro axis convention. Documentation only, no GPL code ships | GPL-2.0-or-later |
| [DS4AudioStreamer](https://github.com/nefarius/DS4AudioStreamer) | DualShock 4 Bluetooth audio reference by nefarius: report 0x14/0x17 framing, frame counter, and volume-enable layout for PadForge's DS4 speaker stream. PadForge's SBC encoder is an original C# implementation from the Bluetooth A2DP specification (no libsbc code) | MIT |
| [ds4drv](https://github.com/chrippa/ds4drv) | DualShock 4 Bluetooth output-report framing, by Christopher Rosell | MIT |
| [ds4mac](https://github.com/khallmark/ds4mac) | DualShock 4 audio protocol documentation: SBC parameters, packet layouts, and the finding that DS4 audio is Bluetooth-only. Documentation only, no GPL code ships | GPL-2.0 |
| [DS4MapperTest](https://github.com/Ryochan7/DS4MapperTest) | DualShock 4 battery ranges, touchpad haptic pulse timing and intensity steps for the DualShock 4 and Steam Controller (2015), and touchpad fling behavior. Documentation only, no GPL code ships | GPL-3.0 |
| [DS4Windows](https://web.archive.org/web/2023/https://github.com/Ryochan7/DS4Windows) | DualShock behavior documentation by Ryochan7: idle-disconnect slop, touchpad boundaries, battery decode, the Bluetooth disconnect IOCTL, the DualSense rumble-mode bits, the gyro jitter curve, the stick-as-mouse scale and the Bluetooth output-report CRC seed. Its virtual keyboard's key table guided PadForge's. Documentation only, no GPL code ships. The link is an archived copy, since the repository was deleted | GPL-3.0-or-later |
| [DS4Windows (hbashton fork)](https://github.com/hbashton/DS4Windows) | DualSense audio volume ranges, signed 8-bit haptic samples and the combined Bluetooth transport layout. Documentation only, no GPL code ships | GPL-3.0 |
| [DS5_Bridge](https://github.com/SundayMoments/DS5_Bridge) | Jack-detect audio routing pattern behind Follow Headphone Jack, by SundayMoments. Documentation only, no AGPL code ships | AGPL-3.0 |
| [DS5Dongle](https://github.com/awalol/DS5Dongle) | Default and floor of the DualSense Bluetooth audio buffer length, by awalol | MIT |
| [DsHidMini](https://github.com/nefarius/DsHidMini) | DualShock 3 protocol reference: sixpair feature reports, Bluetooth output-report template, enable ordering, battery map. HIDMaestro's DualShock 3 (SIXAXIS): Full controller presents DsHidMini's SXS-mode report descriptor and derives that mode's reports the way DsHidMini does | BSD 3-Clause |
| DSX game mod references | The UDP instructions, replies, port files and trigger effect bytes behind Game Mods, read from Paliverse's official mod examples for [DSX](https://github.com/Paliverse/DSX) v3.1 and [DualSenseX](https://github.com/Paliverse/DualSenseX) v2, WujekFoliarz's [DualSenseY](https://github.com/WujekFoliarz/DualSenseY) and [DualSenseY-v2](https://github.com/WujekFoliarz/DualSenseY-v2), tommargar's [DualSense4Rockstar](https://github.com/tommargar/DualSense4Rockstar), [DSZ](https://github.com/MaximumFreak/dsz), [pydualsense](https://github.com/flok/pydualsense), the [Wujek Dualsense API](https://github.com/ThreeDeeJay/Wujek-Dualsense-API) and the DSX server in hbashton's [DS4Windows fork](https://github.com/hbashton/DS4Windows). DSX itself is closed source. Documentation only, no code ships | Apache-2.0 (the DSX examples), no license published (the DualSenseX examples, DualSenseY, DualSense4Rockstar), MIT (DualSenseY-v2, DSZ, pydualsense), GPL-3.0 (the Wujek Dualsense API, the DS4Windows fork) |
| [duaLib](https://github.com/WujekFoliarz/duaLib) | DualSense output-report byte map and Sony scePad semantics, by WujekFoliarz | MIT |
| [dualsense-bt-haptics](https://github.com/awalol/dualsense-bt-haptics) | Bluetooth speaker recipe by awalol: Opus framing and packet layout (HeadsetPlayMusic) | MIT |
| [dualsense-tester](https://github.com/daidr/dualsense-tester) | Browser DualSense test suite by Xuezhou Dai ([ds.daidr.me](https://ds.daidr.me/)): reference for the Sony feature-report CRC framing and firmware test commands PadForge forwards from virtual to physical pads | MIT |
| [DualSense-Windows](https://github.com/Ohjurot/DualSense-Windows) | The player light bit order behind a DualSense's battery level on its player lights, by Ludwig Füchsl. Documentation only, no code ships | MIT |
| [DualSenseSupport](https://github.com/Mxater/DualSenseSupport) | GameCube adaptive-trigger preset values, by Mxater. Facts only, no code copied | none published |
| [DualSenseY-v2](https://github.com/WujekFoliarz/DualSenseY-v2) | Reference implementation for USB controller audio passthrough and adaptive trigger effects, by WujekFoliarz | MIT |
| DualShock 4 headset references | The headphone and speaker routing, volume ceilings, microphone framing and report mode behind DualShock 4 Bluetooth audio, read from [DS4-Sound-Link](https://github.com/abh1shekbana/DS4-Sound-Link), [ds4mac](https://github.com/khallmark/ds4mac), [ds4drv](https://github.com/chrippa/ds4drv) and hbashton's [DS4Windows fork](https://github.com/hbashton/DS4Windows), with the SBC decoder's synthesis windows checked against Google's [libsbc](https://github.com/google/libsbc), and the USB headsets of the second model and Sony's adapter read from DJm00n's [ControllersInfo](https://github.com/DJm00n/ControllersInfo) descriptor dumps and linux-hardware.org's [LsUSB](https://github.com/linuxhw/LsUSB) probes. The speaker route of a DualShock 4 on a cable comes from the [Controllers Wiki](https://controllers.fandom.com/wiki/Sony_DualShock_4) and mihaits' [NFSU2-SplitScreen](https://github.com/mihaits/NFSU2-SplitScreen). Documentation only, no code ships | MIT (DS4-Sound-Link, ds4drv, NFSU2-SplitScreen), GPL-2.0 (ds4mac), GPL-3.0 (the DS4Windows fork), Apache-2.0 (libsbc), no license published (ControllersInfo), CC BY 4.0 (LsUSB), CC BY-SA (the Controllers Wiki) |
| [Eden](https://git.eden-emu.dev/eden-emu/eden) | DSU motion axis signs, checked against its UDP decoder, and a custom web pad's control sizes, measured against the screen's shorter side as its Android overlay measures them, and the Touch Controller's Arrange editor, which moves one control at a time and counts a touch as a drag from 20 pixels, as Eden's overlay editor does. Documentation only, no GPL code ships | GPL-3.0-or-later |
| [EDRefCard2](https://github.com/brammmers/edrefcard2) | Elite Dangerous default presets behind the Space Sim starter profile, by Richard Buckle | MIT |
| [FFmpeg](https://github.com/FFmpeg/FFmpeg) | The Wii Remote speaker's ADPCM nibble order, and the SBC decoder that checked the DualShock 4 encoder. Documentation only, no LGPL code ships | LGPL-2.1-or-later |
| Flydigi Apex references | Trigger effect translation and write pacing, the Apex 6 Pro trigger rendering, haptic stream and lighting block, and the Apex 5 lighting writes, ported from [ApexSenseBridge](https://github.com/ReynArts/ApexSenseBridge) by ReynArts. The lighting block transfers, the screen format and both screen uploads follow [openflydigi](https://github.com/mkaliaha/openflydigi) by Mikalai Kaliaha and [flydigi-space-station-mac](https://github.com/uiltonlopes/flydigi-space-station-mac) by Uilton Lopes and contributors, and the Apex 4 trigger commands and pacing follow [flydigi-apex4-linux](https://github.com/Jackwmtr/flydigi-apex4-linux) by Jackwmtr | GPL-3.0-or-later (ApexSenseBridge), MIT and CC0-1.0 (openflydigi, by file), MIT (the others) |
| Flydigi Vader references | The SDL fork's Vader 3 and Vader 3 Pro motion: the report bytes and the accelerometer's 4096 per g that fishchev measured in [vader-3-pro-gyro](https://github.com/fishchev/vader-3-pro-gyro), the device table and the factory both pads share, from [openflydigi](https://github.com/mkaliaha/openflydigi)'s notes, and the Apex 4 dongle's name from [flydigi-apex4-linux](https://github.com/Jackwmtr/flydigi-apex4-linux). Documentation only, no code ships | none published (vader-3-pro-gyro), MIT and CC0-1.0 (openflydigi, by file, MIT for its docs), MIT (flydigi-apex4-linux) |
| [ForgePlay](https://github.com/KLAVIATURKIN/ForgePlay) | The Twitch Chat row's command grammar and turn-taking rules, ported to C#, and the web controller's WLG finish, by Yuriy (KLAVIATURKIN) | ISC |
| [Fusion](https://github.com/xioTechnologies/Fusion) | Tilt-compensated compass heading behind compass yaw, ported to C#, and its default AHRS correction gain, by x-io Technologies | MIT |
| [Gamepad Battery Monitor](https://github.com/fruel/GamepadBatteryMonitor) | Low-battery notification rule and the Identify rumble pattern, by Lukas Frühstück | MIT |
| [Gamepad-Asset-Pack](https://github.com/AL2009man/Gamepad-Asset-Pack) | 2D controller PNG schematics (Xbox 360, Xbox One S, Xbox Series, DualShock 4, DualSense) | MIT |
| [GamepadMotionHelpers](https://github.com/JibbSmart/GamepadMotionHelpers) | Player/world-space gyro conversion and the Gyro Tilt gravity estimate, by JibbSmart | MIT |
| [GestureSign](https://github.com/TransposonY/GestureSign) | Touchpad angular-margin matcher: follows the scoring algorithm of GestureSign's PointPatternAnalyzer. Documentation only, no GPL code ships | GPL-2.0 |
| [GLFW](https://github.com/glfw/glfw) | How a window with administrator rights takes a file dropped from Explorer: the shell's older drop, and the three messages the window lets through for it. Documentation only, no code ships | zlib |
| GunCon references | The GunCon 2 reports behind the SDL fork's driver and PadForge's screen scaling, read from [guncon2](https://github.com/beardypig/guncon2) by beardypig, [guncon2](https://github.com/psakhis/guncon2) by psakhis, [GunconUSB](https://github.com/sonik-br/GunconUSB), [IR-Light-Gun](https://github.com/88hcsif/IR-Light-Gun), [PCSX2](https://github.com/PCSX2/pcsx2) and [topgun-linux-driver](https://github.com/Ansa89/topgun-linux-driver). Documentation only, no code ships | GPL-2.0, GPL-3.0-or-later, LGPL-2.1-or-later, none published (guncon2 by psakhis) |
| [hado](https://www.cgtrader.com/designers/hado) | 3D models of the DualShock 4, DualSense, DualSense Edge, Xbox Series and Switch 2 Pro Controller, bought on CGTrader and split into per-part meshes | CGTrader Royalty Free License |
| [HallJoy](https://github.com/PashOK7/HallJoy) | By PashOK7. The analog keyboard routes for ATTACK SHARK, AULA, MADLIONS MAD 68 Pro R, ATK Hex80, IROK, Chilkey Slice75, the RongYuan RY5088 boards, Neo65, SteelSeries Apex Pro, MCHOSE Mix 87, SayoDevice O3C and the ASUS ROG Azoth 96 HE are ported to C# from its source, with its fixes to the DrunkDeer, Keychron and Madlions readers, its DrunkDeer and Keychron model catalogs and its Wooting split-key aliases | AGPL-3.0 |
| [Handheld Companion](https://github.com/Valkirie/HandheldCompanion) | 3D controller OBJ meshes (Xbox 360, Steam Deck) and the 3D view's model and animation code. Also the reference for the Steam Deck report and haptic decode, the Steam Controller (2015) power-off report, the handheld daemon watch list, the update check timing, and the hub port cycle, 500 ms apart, that reconnects a hidden USB controller so programs that opened it first lose it | CC BY-NC-SA 4.0 |
| [HelixToolkit](https://github.com/helix-toolkit/helix-toolkit) | 3D viewport rendering for WPF | MIT |
| HID device references | The reports behind the SDL fork's drivers for the Speed Force Wireless, PhoenixRC adapter, SideWinder Game Voice, P5 Glove, Dream Cheeky drum kit, OCZ NIA, Gametrak, Rift DK1, Windows Mixed Reality controllers, SteelSeries Nimbus and Prodikeys, read from [acassis.wordpress.com](https://acassis.wordpress.com/2023/05/04/khobby-phoenixrc-flight-controller-usb-adapter-clone/), [drwho.virtadpt.net](https://drwho.virtadpt.net/archive/2009-03-18/ocz-neural-impulse-actuator-notes-and-roll-up-post/), [Foculus Rift Tracker](https://github.com/michael-betz/Foculus_Rift_Tracker_STM32F3DISCOVERY), [GameTrak-Liberation](https://github.com/CreativeInquiry/GameTrak-Liberation), [libgametrak](https://github.com/casiez/libgametrak), [libp5glove](https://github.com/ezrec/libp5glove), [Linux kernel](https://github.com/torvalds/linux), [Linux VR Adventures wiki](https://vronlinux.org/docs/fossvr/envision/wmr_controllers_on_arch/), [marcusfolkesson.se](https://www.marcusfolkesson.se/blog/hid-report-descriptors/), [MFIGamepadFeeder](https://github.com/Axadiw/MFIGamepadFeeder), [ml-driver](https://github.com/mavam/ml-driver), [Monado](https://gitlab.freedesktop.org/monado/monado), [new-lg4ff](https://github.com/berarma/new-lg4ff), [nia_reaction_lab](https://github.com/zeittresor/nia_reaction_lab), [nia4linux](https://sourceforge.net/projects/nia4linux/), [Oculus SDK](https://github.com/jherico/OculusSDK), [OpenHMD](https://github.com/OpenHMD/OpenHMD), [P5 Glove USB Packet Format](https://web.archive.org/web/20051215112447/http://zzz.com.ru/zzz_original_site/roid/USB%20Packet%20Format.doc), [PCSX2](https://github.com/PCSX2/pcsx2), [pynia](https://github.com/kevinmershon/pynia), [Scratchpad wiki](https://web.archive.org/web/20210729185426/https://scratchpad.fandom.com/wiki/P5_Glove:Specs), [seewald.at](https://www.seewald.at/en/2009/07/ocz_neural_impulse_actuator__linux_driver), [VRPN](https://github.com/vrpn/vrpn), [weewx](https://github.com/weewx/weewx) and [WiiBrew](https://wiibrew.org/). Documentation only. The OpenHMD and Monado code in the fork has its own entries | BSL-1.0, CC BY-SA, GPL-2.0, GPL-2.0-or-later, GPL-3.0, GPL-3.0-or-later, LGPL-2.1-or-later, MIT, Oculus VR SDK License 2.0, none published (acassis.wordpress.com, drwho.virtadpt.net, Foculus Rift Tracker, Linux VR Adventures wiki, marcusfolkesson.se, nia_reaction_lab, P5 Glove USB Packet Format, seewald.at, WiiBrew) |
| [HIDAPI](https://github.com/libusb/hidapi) | The HID layer compiled into the bundled SDL3.dll, by Alan Ott, Signal 11 Software. PadForge's own raw HID writes follow its Windows backend | BSD-style (LICENSE-bsd.txt) |
| [HidHide](https://github.com/nefarius/HidHide) | Per-device hiding driver to prevent double input. The x64 setup, and upstream's Microsoft-signed ARM64 driver for Windows on ARM | MIT |
| [HIDMaestro](https://github.com/hifihedgehog/HIDMaestro) | User-mode UMDF2 virtual HID controller engine with 344 device profiles | MIT |
| [hitboxer](https://github.com/valignatev/hitboxer) | SOCD-cleaning semantics reference for the Keyboard & Mouse Snap Tap modes, by valignatev | MIT |
| I-Force references | The I-Force commands and reports behind the SDL fork's driver for USB and serial I-Force wheels and joysticks, read from [forcers](https://github.com/jeffintheusa/forcers), [iforce-binary-driver](https://github.com/timschumi/iforce-binary-driver), [iforce-feedback-wheel-driver-port](https://github.com/jsmolina/iforce-feedback-wheel-driver-port), [JUa9Win11Driver](https://github.com/spenc302/JUa9Win11Driver), [linuxconsole](https://sourceforge.net/p/linuxconsole/code/) and [Linux kernel](https://github.com/torvalds/linux). Documentation only, no code ships | GPL-2.0-or-later, MIT/GPL-2.0-or-later, none published (forcers, iforce-binary-driver, JUa9Win11Driver) |
| Icon sources | The flame glyph from [Material Design Icons](https://github.com/Templarian/MaterialDesign) (Pictogrammers), the Extended joystick from [Jam Icons](https://jam-icons.com/) (Michael Amprimo), and the Xbox and PlayStation icons from [SVG Repo](https://www.svgrepo.com/) | Apache-2.0 (Material Design Icons), MIT (Jam Icons), license per icon page (SVG Repo) |
| [iCUE SDK](https://github.com/CorsairOfficial/cue-sdk) | Corsair's library, `iCUESDK.x64_2019.dll` 4.0.84.0. Lights Corsair devices while iCUE runs. Ships unmodified inside the executable | Corsair's SDK terms |
| [InputPlumber](https://github.com/ShadowBlip/InputPlumber) | Handheld PC identity strings and vendor-report notes cross-checked for the hidden-button learner, and the lengths of a Steam Deck's tick and click haptics. Documentation only, no GPL code ships | GPL-3.0-or-later |
| Instrument and Wii extension references | The protocols behind the SDL fork's drivers for Wii Remote instrument and tablet extensions, Guitar Hero Live dongles, Rock Band 3 Pro instruments and PS3 peripherals, read from [AutoCalibrationRB](https://github.com/dynamix1337/AutoCalibrationRB), [brandonw.net](https://brandonw.net/udraw/), [Dolphin](https://github.com/dolphin-emu/dolphin), [GHLtarUtility](https://github.com/ghlre/GHLtarUtility), [GHLtarUtility](https://github.com/Sera486/GHLtarUtility) by Sera486, [hid-ghlive-dkms](https://github.com/evilynux/hid-ghlive-dkms), [JoypadOS](https://github.com/joypad-ai/joypad-os), [Linux kernel](https://github.com/torvalds/linux), [NintendoExtensionCtrl](https://github.com/dmadison/NintendoExtensionCtrl), [PlasticBand](https://github.com/TheNathannator/PlasticBand), [raphnet.net](https://www.raphnet.net/divers/wii_graphics_tablets/index_en.php), [rb3_keytar](https://github.com/nthmost/rb3_keytar), [RB4InstrumentMapper](https://github.com/TheNathannator/RB4InstrumentMapper), [RPCS3](https://github.com/RPCS3/rpcs3), [Santroller](https://github.com/Santroller/Santroller), [uDrawTablet](https://github.com/brandonlw/uDrawTablet), [WiiBrew](https://wiibrew.org/), [WiitarThing](https://github.com/Meowmaritus/WiitarThing) and [xpad](https://github.com/paroj/xpad) by paroj. Documentation only, no code ships | Apache-2.0, CC BY-SA 4.0, GPL-2.0, GPL-2.0-or-later, GPL-3.0, LGPL-3.0-or-later, MIT, none published (AutoCalibrationRB, brandonw.net, raphnet.net, uDrawTablet, WiiBrew) |
| [Interhaptics](https://github.com/WyvrnOfficial/Interhaptics_Unity_CoreSDK) | Haptic engine and Razer provider behind the Razer Sensa row's rumble, by Wyvrn. Ships unmodified inside the executable as `HAR.dll` and `Interhaptics.RazerProvider.dll` | Wyvrn EULA |
| [iroh](https://github.com/n0-computer/iroh) and [FlexInput](https://github.com/x-iso/FlexInput) | Remote Link's relay fallback: the iroh relay protocol, spoken to n0.computer's free public relays, as FlexInput does. Documentation only, no code ships | MIT OR Apache-2.0, MIT |
| [jc2mouse](https://github.com/coffincolors/jc2mouse), [joycon2cpp](https://github.com/TheFrano/joycon2cpp) and [joycon2mouse](https://github.com/moutella/joycon2mouse) | Joy-Con 2 optical mouse counters: report bytes, 16-bit wraparound deltas and the warm-up guard behind Mouse Motion X and Y. Documentation only, no code ships | MIT |
| [joycon-singer](https://github.com/Sergey004/joycon-singer) | Joy-Con HD-rumble wire-format documentation, cross-checked against dekuNukem's research. Facts only | none published |
| [JoyShockMapper](https://github.com/Electronicks/JoyShockMapper) | Winding-angle steering and lean math, ported to C# for the 2D-steering sources, by JibbSmart and Electronicks | MIT |
| [Kaldi](https://github.com/alphacep/kaldi), [OpenFst](https://github.com/alphacep/openfst), [OpenBLAS](https://github.com/OpenMathLib/OpenBLAS) and [CLAPACK](https://github.com/alphacep/clapack) | The speech decoder, transducer library and linear algebra libvosk is made of, linked statically into it. OpenBLAS is built on GotoBLAS2 and CLAPACK brings the f2c runtime, each with a notice of its own | Apache-2.0 (Kaldi, OpenFst), BSD 3-Clause (OpenBLAS, CLAPACK), own notices (GotoBLAS2, f2c) |
| Keyboard screen references | The libraries, frames and keys behind keyboard screens, read from Logitech's LCD and Arx Control SDKs and Mad Catz's S.T.R.I.K.E. 7 SDK, cross-checked against [logitech-lcd](https://github.com/henninglive/logitech-lcd), [dcspy](https://github.com/emcek/dcspy), [foo_logitech_lcd](https://github.com/ectotropic/foo_logitech_lcd), [LogitechStuff](https://github.com/exp111/LogitechStuff), [ArxWidgetManager](https://github.com/Roemer/ArxWidgetManager), Linux's [hid-lg-g15](https://github.com/torvalds/linux/blob/master/drivers/hid/hid-lg-g15.c) driver, [libg15](https://github.com/vividnightmare/libg15), [G15Interface](https://github.com/madscientist42/G15Interface), [lcdproc](https://github.com/lcdproc/lcdproc), [gnome15](https://github.com/achilleas-k/gnome15) and [G19USB](https://github.com/MagicMau/G19USB). PadForge loads Logitech Gaming Software's libraries and the Strike7API.dll you download or choose, and ships no code from any of them | each maker's own terms (the Logitech and Mad Catz SDKs), MIT OR Apache-2.0 (logitech-lcd), MIT (dcspy), LGPL-2.1 (foo_logitech_lcd), no license published (LogitechStuff, ArxWidgetManager), GPL-2.0-or-later (hid-lg-g15), GPL-2.0 (libg15, G15Interface, lcdproc), GPL-3.0 (gnome15), Apache-2.0 (G19USB) |
| Klingon and Sindarin references | The words of the Klingon and Sindarin translations, checked against [klingon-assistant-data](https://github.com/De7vID/klingon-assistant-data), the dictionary behind boQwI', and [Eldamo](https://github.com/pfstrack/eldamo), Paul Strack's Elvish lexicon. Dictionary data only, none of it ships | Apache-2.0 (klingon-assistant-data), CC BY 4.0 (Eldamo) |
| [Kodi](https://github.com/xbmc/xbmc) | The fullscreen video controls in its joystick keymap, behind the Media Remote starter profile. Documentation only, no GPL code ships | GPL-2.0-or-later |
| [Lenovo Legion Toolkit](https://github.com/BartoszCichecki/LenovoLegionToolkit) | The Lenovo WMI utility-event class the handheld hidden-button learner subscribes to, and the elevated IPC server pattern behind external profile control. Documentation only, no GPL code ships | GPL-3.0 |
| [libinput](https://gitlab.freedesktop.org/libinput/libinput) | Trackpad pointer acceleration curve for touchpad-to-mouse output: a C# port of the touchpad accel profile in `src/filter-touchpad.c` | MIT |
| [libusb](https://github.com/libusb/libusb) | USB access library the bundled SDL3 fork uses for the Switch 2 Pro wired driver and for the controllers PadForge binds to WinUSB. Bundled unmodified as `libusb-1.0.dll` inside the single-file exe | LGPL-2.1-or-later |
| [libwdi](https://github.com/pbatard/libwdi) | The one-INF-per-device packaging and device listing behind the automatic WinUSB binding, by Pete Batard. Documentation only, no code ships | LGPL-3.0-or-later |
| Lighting references | Report frames, key names and program names for the direct lighting families, read from [SignalRGB's plugins](https://gitlab.com/signalrgb/signal-plugins) (facts only), [qmk-plugins](https://github.com/SRGBmods/qmk-plugins), [SRGBmods plugins](https://github.com/SRGBmods/plugins) (facts only), [uchroma](https://github.com/cyanogen/uchroma), [Polychromatic](https://github.com/polychromatic/polychromatic), [ckb-next](https://github.com/ckb-next/ckb-next), [libratbag](https://github.com/libratbag/libratbag), [tuxedo-drivers](https://github.com/tuxedocomputers/tuxedo-drivers), [vial-qmk](https://github.com/vial-kb/vial-qmk), [ite8291r3-ctl](https://github.com/pobrn/ite8291r3-ctl), [libcmmk](https://github.com/chmod222/libcmmk), [Eruption](https://github.com/eruption-project/eruption), [roccat-vulcan-api-rs](https://github.com/ChickenStorm/roccat-vulcan-api-rs), [cherryrgb-rs](https://github.com/skraus-dev/cherryrgb-rs), [node-lib](https://github.com/diefarbe/node-lib), [wooting-rgb-sdk](https://github.com/WootingKb/wooting-rgb-sdk), [asusctl](https://gitlab.com/asus-linux/asusctl), [g-helper](https://github.com/seerge/g-helper), [Lenovo Legion Toolkit](https://github.com/BartoszCichecki/LenovoLegionToolkit) and its [LenovoLegionToolkit-Team](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit) continuation, [L5P-Keyboard-RGB](https://github.com/4JX/L5P-Keyboard-RGB), [OmenMon](https://github.com/OmenMon/OmenMon), [Kaleidoscope](https://github.com/keyboardio/Kaleidoscope) and [Dygma's fork](https://github.com/Dygmalab/Kaleidoscope) of it, [Bazecor](https://github.com/Dygmalab/Bazecor), [mouse_m908](https://github.com/dokutan/mouse_m908), [Nexus-Manager](https://github.com/codingncaffeine/Nexus-Manager), [legion-spectrum-control](https://github.com/alstergee/legion-spectrum-control), [alienfx-tools](https://github.com/T-Troll/alienfx-tools), [msi-perkeyrgb](https://github.com/Askannz/msi-perkeyrgb), [Aurora](https://github.com/Aurora-RGB/Aurora), [Colore](https://github.com/chroma-sdk/Colore), [cooler_master_sdk](https://github.com/FrankvdStam/cooler_master_sdk), [BlinkyTape_Arduino](https://github.com/Blinkinlabs/BlinkyTape_Arduino), [blink1-tool](https://github.com/todbot/blink1-tool), [Blink1Control2](https://github.com/todbot/Blink1Control2), [LuxaforOnAir](https://github.com/jschlackman/LuxaforOnAir), Elgato's [cli](https://github.com/elgatosf/cli), [OpenRGB.NET](https://github.com/diogotr7/OpenRGB.NET), Razer's [CSDK_ChromaModSample](https://github.com/razerofficial/CSDK_ChromaModSample), [WyvrnChroma](https://github.com/moeilijk/WyvrnChroma), [Annemone](https://github.com/manualmanul/Annemone), [RGB.NET](https://github.com/DarthAffe/RGB.NET), [mystic-light-sdk](https://github.com/meskill/mystic-light-sdk), [python-elgato-streamdeck](https://github.com/abcminiuser/python-elgato-streamdeck), [stb_image_write](https://github.com/nothings/stb) and [hidapi](https://github.com/libusb/hidapi) | Each project's own: GPL-2.0, GPL-3.0, LGPL-2.1, LGPL-3.0, MPL-2.0, MIT, Apache-2.0, BSD-3-Clause, CC BY-SA 4.0, public domain, or none published |
| [Linux kernel](https://github.com/torvalds/linux) drivers | Protocol facts for the DualShock 3, Navigation and Move controllers (hid-sony), DualSense player LEDs and output flags (hid-playstation), Steam Deck rumble (hid-steam), PID force feedback (hid-pidff), the ACPI WMI block layout (wmi.c), the report descriptor parsing PadForge reads keyboard and mouse models by (hid-core) and the keyboard and mouse reports PadForge reads by itself (hid-core, hid-input, usbmouse). Documentation only, no GPL code ships | GPL-2.0-or-later |
| [linuxmotehook](https://github.com/v1993/linuxmotehook) and [WiimoteHook](https://github.com/epigramx/WiimoteHook) | Wii Remote hold-orientation presets the Grip setting mirrors. No code ships | Apache-2.0, closed source |
| [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) | The Model Context Protocol server inside PadForge and the client and server of `PadForge.exe --mcp`, the assistant connection. Ships inside the executable as ModelContextProtocol.Core.dll | Apache-2.0, with earlier contributions under MIT |
| Menu references | The On-Screen Keyboard's Wheel layout and its first three character sets, from [daisywheeljs](https://github.com/likethemammal/daisywheeljs), and the stick deflections that engage and release a radial menu's selection, from [sc-controller](https://github.com/kozec/sc-controller). No GPL code ships | MIT (daisywheeljs), GPL-2.0 (sc-controller) |
| [Microsoft GameInput](https://www.nuget.org/packages/Microsoft.GameInput/3.5.270) | Windows controller input, including Xbox Elite paddles. The SDK loader is linked into SDL | MIT (SDK loader) |
| [Microsoft Visual C++ Runtime](https://learn.microsoft.com/en-us/visualstudio/releases/2026/redistribution) | The C++ runtime SDL3.dll needs: msvcp140.dll and vcruntime140.dll, plus vcruntime140_1.dll in the x64 build (14.51.36247.0), shipped unmodified inside the executable | Microsoft Visual Studio license terms |
| [Microsoft.Extensions abstractions](https://github.com/dotnet/extensions) | Microsoft.Extensions.AI.Abstractions, Microsoft.Extensions.Logging.Abstractions and Microsoft.Extensions.DependencyInjection.Abstractions, which the MCP C# SDK is built on, from [dotnet/extensions](https://github.com/dotnet/extensions) and [dotnet/runtime](https://github.com/dotnet/runtime). Ship inside the executable | MIT |
| [MinGW-w64 runtime](https://www.mingw-w64.org/) | `libgcc_s_seh-1.dll`, `libstdc++-6.dll` and `libwinpthread-1.dll`, the native runtime the Vosk recognizer needs, shipped inside the x64 executable. Parts of winpthreads derive from Lockless Inc.'s Posix Threads library for Microsoft Windows. The ARM64 `libvosk.dll` is built with [llvm-mingw](https://github.com/mstorsjo/llvm-mingw) and carries its runtime inside itself: mingw-w64, winpthreads, and LLVM's libc++, libunwind and compiler-rt | GPL-3.0-or-later with the GCC Runtime Library Exception 3.1, MIT and BSD 3-Clause (winpthreads), Apache-2.0 with LLVM Exceptions |
| [Monado](https://gitlab.freedesktop.org/monado/monado) | The Windows Mixed Reality configuration key in the SDL fork, from Monado's `wmr_config_key.h` (Copyright 2021 Jan Schmidt). Ships inside SDL3.dll. Monado is also among the HID device references | BSL-1.0 |
| [Mumble](https://github.com/mumble-voip/mumble) | Logitech G-key SDK library search order and shutdown lifecycle, read alongside LogitechGkeyLib.h from the SDK itself. PadForge loads the library Logitech Gaming Software installs and ships no Logitech code | BSD-3-Clause |
| Mystic Light SDK | MSI's library, `MysticLight_SDK_x64.dll` 1.0.0.8. Lights MSI devices while Mystic Light runs. Ships unmodified inside the executable | None named in MSI's download |
| [NAudio](https://github.com/naudio/NAudio) | WASAPI loopback capture for the controller-audio mirror and the audio-bass trigger rumble, by Mark Heath. NAudio.Midi, which does not ship, is also the reference for the legacy MIDI API's WinMM declarations and port sequences, for the rule that a Note On with velocity 0 is a Note Off, and for the on/off controllers such as sustain | MIT |
| [Nefarius.Utilities.DeviceManagement](https://github.com/nefarius/Nefarius.Utilities.DeviceManagement) | Driver-store install, Bluetooth class filter registration, and USB port cycling for the in-app BthPS3 setup and for releasing a hidden USB controller | MIT |
| [nefcon](https://github.com/nefarius/nefcon) | HidHide's install tool. Its ARM64 build installs and removes the HidHide driver on Windows on ARM. It links Argh!, colorwin, easyloggingpp, Microsoft Detours, scope_guard, the Windows Implementation Libraries and neflib | MIT, BSD 3-Clause (Argh!), Unlicense (scope_guard) |
| [.NET](https://github.com/dotnet/runtime) | Runtime, class libraries and [WPF](https://github.com/dotnet/wpf), shipped self-contained inside the executable | MIT |
| [Nintendo_Switch_Reverse_Engineering](https://github.com/dekuNukem/Nintendo_Switch_Reverse_Engineering) and [switch2_controller_research](https://github.com/ndeadly/switch2_controller_research) | Joy-Con and Pro Controller HID, HD rumble and home LED notes, by dekuNukem, and the Switch 2 controller commands and report notes, by ndeadly. Facts only, no code copied | none published |
| [nipplejs](https://github.com/yoannmoinet/nipplejs) | Touch joystick widget in the phone Web Controller, by Yoann Moinet | MIT |
| Novint Falcon references | The library calls, feels and game forces behind Novint Falcon support, read from Force Dimension's SDK (its dhdc.h header, documentation and multithread example), with the Joystick feel from [FalconJoystick](https://github.com/Cyclops-11B/FalconJoystick) and the Aim feel and rumble from [FalconJoyForce](https://github.com/Cyclops-11B/FalconJoyForce1.0), both by Cyclops-11B, checked against [CHAI3D](https://github.com/chai3d/chai3d) and [libnifalcon](https://github.com/libnifalcon/libnifalcon). PadForge loads the Force Dimension library you install and ships no code from any of them | Force Dimension's SDK license (use, no redistribution), no license published (FalconJoystick, FalconJoyForce), BSD-3-Clause (CHAI3D), BSD (libnifalcon) |
| [obs-browser](https://github.com/obsproject/obs-browser) | OBS's browser cancels a page whose certificate it does not trust, so the controller picture page for an OBS browser source is served on the plain address. Documentation only, no GPL code ships | GPL-2.0-or-later |
| [OpenHMD](https://github.com/OpenHMD/OpenHMD) | The SDL fork's Rift DK1 sensor fusion, a port of OpenHMD's `fusion.c` (Copyright 2013 Fredrik Hultin and Jakob Bornecrantz). Ships inside SDL3.dll. OpenHMD is also among the HID device references | BSL-1.0 |
| [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB) | Detection rules, report frames, LED tables and key layouts for the lighting families PadForge drives directly, ported and generated from OpenRGB at commit a4d6ce27, DualSense and DualShock 4 lightbar output-report byte usage, and the Logitech HID++ 0x8070 lighting frames and collection layout | GPL-2.0-or-later |
| [OpenTabletDriver](https://github.com/OpenTabletDriver/OpenTabletDriver) | The elevated update-verb pattern behind the in-app updater's helper. Documentation only, no LGPL code ships | LGPL-3.0 |
| [opentrack](https://github.com/opentrack/opentrack) | UDP tracker datagram and FreeTrack 2.0 shared-memory layout for head tracking. Documentation only, no code ships | ISC |
| [OpenVR](https://github.com/ValveSoftware/openvr) | VR headset pose and motion controllers as input sources (C# binding only, the native runtime comes from your SteamVR) | BSD 3-Clause |
| [OpenXInput](https://github.com/hifihedgehog/OpenXinput) | Drop-in `xinput1_4.dll` replacement that filters PadForge's own virtual controllers from its own XInput view | upstream trademark disclaimer |
| [OpenXR-SDK](https://github.com/KhronosGroup/OpenXR-SDK) and [VirtualDesktop-OpenXR](https://github.com/mbucchia/VirtualDesktop-OpenXR) | Runtime negotiation interface, structure layout, registry keys and performance-counter time conversion behind headset and motion controller input. PadForge talks to your own installed runtime and ships no Khronos code | Apache-2.0, MIT |
| [pcsc-sharp](https://github.com/danm-de/pcsc-sharp) | WinSCard signatures and the reader-monitoring call sequence behind NFC tag input, taken from its Windows interop and examples, by Daniel Mueller | BSD 2-Clause |
| Peripheral output references | The Logitech HID++ haptic, lighting, pairing and battery frames, read from [Solaar](https://github.com/pwr-Solaar/Solaar), [libratbag](https://github.com/libratbag/libratbag), [LiveHaptics](https://github.com/Paul00O/LiveHaptics), [OpenLogi](https://github.com/AprilNEA/OpenLogi), the [OpenLogi docs](https://openlogi.org/hidpp/features/x19b0-haptic-feedback), [keyleds](https://github.com/keyleds/keyleds), [g810-led](https://github.com/MatMoul/g810-led) and its captures in [g810-led-resources](https://github.com/MatMoul/g810-led-resources), [rigdeck](https://github.com/gabriellaines/rigdeck), [OpenGHub](https://github.com/Slyvan25/OpenGHub) and [g915x-heatmap](https://github.com/TheMorpheus407/g915x-heatmap), with notes from [OpenRGB-Fixed](https://github.com/kylejduan/OpenRGB-Fixed) and [HaloDaemon-plugins](https://github.com/TimP4w/HaloDaemon-plugins). The Razer product IDs and lighting reports, read from [OpenRazer](https://github.com/openrazer/openrazer) and [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB) and checked against [uncoil](https://github.com/justinthevoid/uncoil), [OpenSynapse](https://github.com/A1mAssist/OpenSynapse), [openrazer-win](https://github.com/Ar4ikov/openrazer-win), [sanshoku](https://github.com/ushineko/sanshoku), [razer_test](https://github.com/z3ntu/razer_test) and [razer-life](https://github.com/thesmilingsloth/razer-life), with the lock those tools share from OpenRGB, uncoil, [Aurora](https://github.com/Aurora-RGB/Aurora) and [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor). The SteelSeries product IDs and lighting reports, read from OpenRGB and [rivalcfg](https://github.com/flozz/rivalcfg) and checked against [SignalRGB's plugins](https://gitlab.com/signalrgb/signal-plugins), [Aerox_5](https://github.com/LennardKittner/Aerox_5), [apex-3-tkl](https://github.com/gorkemgun/apex-3-tkl), [ApexCtl](https://github.com/tuxmark5/ApexCtl), [SteelSeriesControl](https://github.com/Kira-PH/SteelSeriesControl), [rival310-re](https://github.com/FFY00/rival310-re) and a capture in [Cricetus-Imperator](https://github.com/DerMaista/Cricetus-Imperator), with the size of Windows' input report queue from [Wine](https://gitlab.winehq.org/wine/wine). The HID LampArray reports, read from the USB-IF HID Usage Tables, Microsoft's Dynamic Lighting documentation and its [ArduinoHidForWindows](https://github.com/microsoft/ArduinoHidForWindows) and [RP2040MacropadHidSample](https://github.com/microsoft/RP2040MacropadHidSample) samples, and checked against [lampctl](https://github.com/mrp2003/lampctl), [hid-rgb-ctl](https://github.com/xz-dev/hid-rgb-ctl), [keybackcon](https://github.com/Soluciones-Alexendros/keybackcon), [mistel-lights](https://github.com/h3ct0rjs/mistel-lights), [acer-predator-helios-rgb](https://github.com/TensorRaya/acer-predator-helios-rgb), [CaYaLight](https://github.com/CaYatur/CaYaLight), [crosrgbkblight](https://github.com/coolstar/crosrgbkblight), [hp-omen-35l-rgb](https://github.com/daives01/hp-omen-35l-rgb), [mac-dynamic-lighting](https://github.com/ondrejbohac/mac-dynamic-lighting), [aura-loq](https://github.com/lacina-dev/aura-loq) and [Apex3TklDynamicLighting](https://github.com/BlastCode78/Apex3TklDynamicLighting). The iFeel buzz report, read from [iFeel](https://github.com/mgrdcm/iFeel) by Dan Moore, the [Linux iFeel driver](http://tactile.sourceforge.net/) by Josh Bobruk and [Logitech-iFeel-Vibration-POC](https://github.com/Krutonium/Logitech-iFeel-Vibration-POC), with a descriptor rule from the [Linux kernel](https://github.com/torvalds/linux) and the strength scale from Logitech's MouseWare 9.80 driver. The tactile and color handlers from the [GameSense SDK](https://github.com/SteelSeries/gamesense-sdk). Documentation only, no code ships | GPL-2.0-or-later (Solaar, OpenRazer, OpenRGB, OpenRGB-Fixed, openrazer-win, razer-life, the Linux iFeel driver, the Linux kernel's hid-core.c), GPL-2.0-only (acer-predator-helios-rgb), GPL-3.0-or-later (keyleds, rigdeck, uncoil, razer_test), GPL-3.0 (g810-led, g810-led-resources, SteelSeriesControl), LGPL-3.0 (ApexCtl, rival310-re), LGPL-2.1-or-later (Wine), MPL-2.0 (LibreHardwareMonitor), AGPL-3.0-only, MIT when read (OpenSynapse), MIT (libratbag, OpenGHub, g915x-heatmap, sanshoku, Aurora, Aerox_5, apex-3-tkl, Cricetus-Imperator, ArduinoHidForWindows, RP2040MacropadHidSample, hid-rgb-ctl, keybackcon, mistel-lights, CaYaLight, hp-omen-35l-rgb, mac-dynamic-lighting, aura-loq, Apex3TklDynamicLighting), MIT OR Apache-2.0 (lampctl), 0BSD and MIT OR Apache-2.0 (OpenLogi), WTFPL (rivalcfg), several, one for each plugin (HaloDaemon-plugins), none published (LiveHaptics, OpenLogi docs, GameSense SDK, SignalRGB's plugins, crosrgbkblight, iFeel, Logitech-iFeel-Vibration-POC) |
| [PortMidi](https://github.com/PortMidi/portmidi) and [RtMidi](https://github.com/thestk/rtmidi) | The WinMM call sequences behind the legacy MIDI API: opening a port, sending to it and closing it, by Ross Bencina, Phil Burk and Roger B. Dannenberg (PortMidi) and Gary P. Scavone (RtMidi). Documentation only, no code ships | MIT (PortMidi), MIT-style RtMidi license |
| Profile import references | The reWASD profile format, read from hcn1z1's [shunt](https://github.com/hcn1z1/shunt) schema dump, DatMoshu's [reWASD-Powertools](https://github.com/DatMoshu/Claude-Code-reWASD-Powertools) docs and [reWASD's help](https://help.rewasd.com/), the DS4Windows profile format, read from Schmaldeo's [DS4Windows fork](https://github.com/schmaldeo/DS4Windows), and the DSX profile format, read from the profiles in winkywong1998's [DSX-profile-share](https://github.com/winkywong1998/DSX-profile-share), RAIZ-Zzz's [DualSense project](https://github.com/RAIZ-Zzz/Experience-Your-DualSense-Controller-in-ANY-Video-Games) and the Mod System of [DSX](https://github.com/Paliverse/DSX) by Paliverse. Documentation only, no code ships | MIT (shunt by its README, reWASD-Powertools, RAIZ-Zzz's project), GPL-3.0-or-later (the DS4Windows fork), Apache-2.0 (the Mod System of DSX), no license published (reWASD's help, DSX-profile-share) |
| Program signer references | Who signed a program that asks Automation for access, or a plugin: the embedded and catalog Authenticode checks of [System Informer](https://github.com/winsiderss/systeminformer)'s phlib/verify.c and [PowerShell](https://github.com/PowerShell/PowerShell)'s Authenticode.cs. Documentation only, no code ships | MIT |
| [protobuf-net](https://github.com/protobuf-net/protobuf-net) | Protocol Buffers serializer SteamKit2 uses for the Steam wire protocol, by Marc Gravell | Apache-2.0 |
| [psmoveapi](https://github.com/thp/psmoveapi) | PlayStation Move report layouts, sensor calibration decode, LED pacing and the read-over-USB, cache-for-Bluetooth calibration design, plus the EXT accessory handshake behind the Sharp Shooter and Racing Wheel, by Thomas Perl, cross-checked against the [moveonpc](https://github.com/nitsch/moveonpc/wiki) wiki. PadForge's implementation is original C# | BSD 2-Clause, none published (moveonpc) |
| [$Q Recognizer](https://depts.washington.edu/acelab/proj/dollar/qdollar.html) | Touchpad shape-template matcher: re-derived C# port of the canonical JS reference by Magrofuoco / Vatavu / Anthony / Wobbrock | BSD 3-Clause |
| [QMK Firmware](https://github.com/qmk/qmk_firmware) | Key positions and base-layer keys of the keyboards the Keyboard + Mouse preview draws, generated by tools/gen_kbm_layouts.py from QMK's layout data and, for the Q6, [Keychron's QMK fork](https://github.com/Keychron/qmk_firmware). The keys of keyboards flashed with SignalRGB's firmware, generated from both by tools/gen_plugin_key_tables.py, with the GMMK 3's LED order read from [QMK-OpenRGB](https://github.com/ell1010/QMK-OpenRGB) | GPL-2.0-or-later |
| [QR-Code-generator](https://github.com/nayuki/QR-Code-generator) | Byte-mode QR encoder for the Web Controller's addresses, ported from Nayuki's reference implementation | MIT |
| Racing telemetry references | Shared-memory and UDP layouts behind Game Telemetry and the wheel RPM shift LEDs, read from [assettocorsasharedmemory](https://github.com/mdjarv/assettocorsasharedmemory), [CMTelemetry](https://github.com/gazz/CMTelemetry), [CrewChiefV4](https://gitlab.com/mr_belowski/CrewChiefV4), [dirt-rally-telemetry-dashboard](https://github.com/gabrielgouv/dirt-rally-telemetry-dashboard), [ets2-telemetry-udp](https://github.com/MrHokss/ets2-telemetry-udp), [f1-24-udp](https://github.com/MacManley/f1-24-udp), [fh6-tel](https://github.com/TheBanHammer/fh6-tel), [forza-data-web](https://github.com/geeooff/forza-data-web), [forza-telemetry](https://github.com/austinbaccus/forza-telemetry), [Forza-Telemetry-Splitter](https://github.com/jakemismas/Forza-Telemetry-Splitter), [InSim.NET](https://github.com/alexmcbride/insimdotnet), [irsdkSharp](https://github.com/SlevinthHeaven/irsdkSharp), [IRSDKSharper](https://github.com/mherbold/IRSDKSharper), [out-gauge-cluster](https://github.com/fuelsoft/out-gauge-cluster), [PCars2UdpNet](https://github.com/RacingSimTools/PCars2UdpNet), [project-cars-2-udp](https://github.com/MacManley/project-cars-2-udp), [pyirsdk](https://github.com/kutu/pyirsdk), [r3e-api](https://github.com/sector3studios/r3e-api), [rF2SharedMemoryMapPlugin](https://github.com/TheIronWolfModding/rF2SharedMemoryMapPlugin), [rFactorSharedMemoryMap](https://github.com/dallongo/rFactorSharedMemoryMap), [rust_ams2_sharedmem](https://github.com/chris-ldgk/rust_ams2_sharedmem), [scs-sdk-plugin](https://github.com/RenCloud/scs-sdk-plugin), [simapi](https://github.com/Spacefreak18/simapi), [tm-bt-led](https://github.com/mplutka/tm-bt-led) and [vAzhureRacingHub](https://github.com/vazhure/vAzhureRacingHub). The RPM lights' Assetto Corsa reader reproduces assettocorsasharedmemory's static-page struct prefix. No GPL or LGPL code ships | Apache-2.0, GPL-2.0, GPL-3.0, LGPL-2.1, LGPL-3.0, MIT, Unlicense, none published (CMTelemetry, rust_ams2_sharedmem) |
| [RawInputDemo](https://github.com/DJm00n/RawInputDemo) | How a keyboard's Raw Input records are read: an overrun and a record with no key code are no key, and the On-Screen Keyboard sets the break bit on a make code. By Dimitriy Ryazantcev. Documentation only, no code ships | MIT |
| Remote Play references | How Remote Play sends the picture and the sound, takes input and connects, read from [Android](https://github.com/aosp-mirror/platform_frameworks_base), [AutoHotkey](https://github.com/AutoHotkey/AutoHotkey), [BoringSSL](https://github.com/google/boringssl), [Chromium](https://github.com/chromium/chromium), [displayrecorder](https://github.com/robmikh/displayrecorder), [FFmpeg](https://github.com/FFmpeg/FFmpeg), [FingerprintJS](https://github.com/fingerprintjs/fingerprintjs), [Firefox](https://github.com/mozilla-firefox/firefox) and its nICEr, [Input Leap](https://github.com/input-leap/input-leap), [Intel Media Driver](https://github.com/intel/media-driver), [libdatachannel](https://github.com/paullouisageneau/libdatachannel), [libinput](https://gitlab.freedesktop.org/libinput/libinput), [libjuice](https://github.com/paullouisageneau/libjuice), [libpeer](https://github.com/sepfy/libpeer), [libsrtp](https://github.com/cisco/libsrtp), [libwebrtc](https://webrtc.googlesource.com/src), [Mesa](https://gitlab.freedesktop.org/mesa/mesa), [Moonlight](https://github.com/moonlight-stream/moonlight-qt), [noVNC](https://github.com/novnc/noVNC), [OBS Studio](https://github.com/obsproject/obs-studio), [Pion Interceptor](https://github.com/pion/interceptor), [QEMU](https://gitlab.com/qemu-project/qemu), [ReactOS](https://github.com/reactos/reactos), [Selkies](https://github.com/selkies-project/selkies), [SharpSRTP](https://github.com/jimm98y/SharpSRTP), [spice-gtk](https://gitlab.freedesktop.org/spice/spice-gtk), [Sunshine](https://github.com/LizardByte/Sunshine), [WebKit](https://github.com/WebKit/WebKit) and [ZeroTier](https://github.com/zerotier/ZeroTierOne). Documentation only, no code ships | Apache-2.0, BSD-2-Clause, BSD-3-Clause, GPL-2.0, GPL-2.0-or-later, GPL-3.0, LGPL-2.1-or-later, MIT, MPL-2.0 |
| [RetroArch](https://github.com/libretro/RetroArch) | A custom web pad keeps each cluster's distance from the nearer edge of a wider screen, as RetroArch's overlays move their two halves, and the Touch Controller's touch rules follow its overlay: a hit area wider than the drawing, a held press that keeps a wider reach, the D-pad's diagonal sensitivity and a stick's full throw at its edge. Documentation only, no GPL code ships | GPL-3.0-or-later |
| Ring-Con references | The Ring-Con start and stop sequences behind the SDL fork's Switch driver and the strain scale PadForge reads, read from [demo-of-ring-con-with-web-hid](https://github.com/mascii/demo-of-ring-con-with-web-hid), [Eden](https://git.eden-emu.dev/eden-emu/eden), [joy](https://github.com/Yamakaky/joy) by Yamakaky, [joy-con-webhid](https://github.com/tomayac/joy-con-webhid), [Nintendo_Switch_Reverse_Engineering](https://github.com/dekuNukem/Nintendo_Switch_Reverse_Engineering), [osc-ringcon](https://github.com/nil-vr/osc-ringcon), [Ringcon-Driver](https://github.com/ringrunnermg/Ringcon-Driver) and [RingconProtocolDebug](https://github.com/nobu-e758/RingconProtocolDebug). Documentation only, no code ships | Apache-2.0, GPL-3.0-or-later, MIT, none published (demo-of-ring-con-with-web-hid, Nintendo_Switch_Reverse_Engineering) |
| RivaTuner references | The overlays shown through RivaTuner Statistics Server: the RTSSSharedMemoryV2 layout from the RivaTuner SDK's RTSSSharedMemory.h, written as [CapFrameX](https://github.com/CXWorld/CapFrameX)'s RTSSCoreControl.cpp and [RTSSSharedMemoryNET](https://github.com/spencerhakim/RTSSSharedMemoryNET)'s OSD.cpp write it, as [Handheld Companion](https://github.com/Valkirie/HandheldCompanion) and [steam-deck-tools](https://github.com/ayufan/steam-deck-tools) do. Documentation only, no code ships | none published (RivaTuner SDK), MIT (CapFrameX), LGPL-3.0 (RTSSSharedMemoryNET), CC BY-NC-SA 4.0 (Handheld Companion, steam-deck-tools) |
| [SAxense](https://apps.sdore.me/SAxense) | DualSense Bluetooth audio research by [egormanga](https://github.com/egormanga/SAxense): the packet transport the controller speaker stream rides on | MPL-2.0 |
| [ScpToolkit](https://github.com/nefarius/ScpToolkit), [sixad](https://github.com/RetroPie/sixad) and [transbt](https://github.com/null-dev/transbt) | DualShock 3 Bluetooth pairing and report documentation. Documentation only, no GPL code ships | GPL-2.0 (sixad), GPL-3.0 (ScpToolkit, transbt) |
| Screen Color references | The capture behind Screen Color lighting, read from [Prismatik](https://github.com/psieg/Lightpack) (Desktop Duplication on every adapter, the waits while Windows holds the desktop and the check for a changed display before each grab), AlkaidLab's [foundation-sunshine](https://github.com/AlkaidLab/foundation-sunshine) fork of Sunshine (the HDR checks, the SDR white level and the scRGB capture format), [ScreenCapture.NET](https://github.com/DarthAffe/ScreenCapture.NET) (the GPU mip chain, the frames that only move the pointer and the turns for a rotated display), [RazerAmbilight](https://github.com/nicojeske/RazerAmbilight) (the saturation weights), [OpenRGBEffectsPlugin](https://gitlab.com/OpenRGBDevelopers/OpenRGBEffectsPlugin) (the smoothing of its Ambient effect), [Aurora](https://github.com/Aurora-RGB/Aurora) (30 pictures a second at most) and [alienfx-tools](https://github.com/T-Troll/alienfx-tools) (the laptops with two GPUs that need Windows.Graphics.Capture). Documentation only, no GPL code ships | GPL-2.0-or-later (Prismatik, OpenRGBEffectsPlugin), GPL-3.0 (foundation-sunshine), LGPL-2.1 (ScreenCapture.NET), MIT (RazerAmbilight, Aurora, alienfx-tools) |
| [SDL3](https://github.com/libsdl-org/SDL) | Controller input: joystick, gamepad, and sensor enumeration | zlib |
| [SDL_GameControllerDB](https://github.com/mdqinc/SDL_GameControllerDB) | Community gamepad mapping database that PadForge's bundled mapping file extends | zlib |
| Serial controller references | The protocols behind the SDL fork's serial drivers for six-axis controllers, gamepads, flight sticks, RC transmitters, flight panels and ergometers, read from [Async.fi](https://past.async.fi/2012/03/kettler-ergometer-serial-protocol/), [hidsporb](https://sourceforge.net/projects/hidsporb/), [JoypadOS](https://github.com/joypad-ai/joypad-os), [KettlerBLE](https://github.com/hb9tvk/KettlerBLE), [kettlerUSB2BLE](https://github.com/bbashinskiy/kettlerUSB2BLE), [libsball](https://github.com/aughey/mpv) by John E. Stone, [linuxconsole](https://sourceforge.net/p/linuxconsole/code/), [Linux kernel](https://github.com/torvalds/linux), [spacenavd](https://github.com/FreeSpacenav/spacenavd), [vJoySerialFeeder](https://github.com/Cleric-K/vJoySerialFeeder), [VRInsight-Xplane-Interface](https://github.com/jmpEA31/VRInsight-Xplane-Interface), [vrinsight-cdu-ii-msfs-driver](https://github.com/callebstrom/vrinsight-cdu-ii-msfs-driver), [VRPN](https://github.com/vrpn/vrpn), [xf86-input-magellan](https://github.com/freedesktop-unofficial-mirror/xorg__driver__xf86-input-magellan), [xf86-input-spaceorb](https://github.com/freedesktop-unofficial-mirror/xorg__driver__xf86-input-spaceorb) and [XPComboTest](https://github.com/xprezzo-marco/XPComboTest). Documentation only, no code ships | Apache-2.0, BSD-style, BSL-1.0, GPL-2.0, GPL-2.0-or-later, GPL-3.0, GPL-3.0-or-later, MIT, MIT/X11, none published (Async.fi, hidsporb) |
| SInput references | The reports behind SInput pad support and the SInput persona: the input report, feature reply and haptic frame from Hand Held Legend's [SINPUT-LIB-HID](https://github.com/HandHeldLegend/SINPUT-LIB-HID), the frame a pad keeps playing and its oscillator scale from [HOJA-LIB-RP2040](https://github.com/HandHeldLegend/HOJA-LIB-RP2040), and the dual-stage trigger and two-touchpad shape and the louder band played on each side from [OpenPuck](https://github.com/safijari/OpenPuck)'s SInput mode. Documentation only, no AGPL code ships | MIT-0 (SINPUT-LIB-HID), CC BY-NC-SA 3.0 (HOJA-LIB-RP2040), AGPL-3.0 (OpenPuck) |
| [SIPSorcery](https://github.com/sipsorcery-org/sipsorcery) | The STUN Binding message layout, magic cookie and XOR-MAPPED-ADDRESS decode behind Remote Link's NAT traversal, vendored from its C# source, by Aaron Clauson | BSD 3-Clause, plus the use restriction in section 2 of its license |
| SpaceMouse references | 3Dconnexion SpaceMouse report layout, device table and axis scale, read from [hid.spacemouse](https://github.com/microdee/hid.spacemouse), [PySpaceMouse](https://github.com/JakubAndrysek/PySpaceMouse), [spacemouse](https://github.com/AndunHH/spacemouse) by AndunHH and [spacenavd](https://github.com/FreeSpacenav/spacenavd). Documentation only, no code ships | CC BY-NC-SA 4.0, GPL-3.0-or-later, MIT |
| [Special K](https://github.com/SpecialKO/SpecialK) | The Bluetooth link drop by host IOCTL, the hidden XInput power-off and capabilities ordinals, and DualSense trigger-vibration defaults. Documentation only, no GPL code ships | GPL-3.0-or-later |
| Specialty USB device references | The protocols behind the SDL fork's drivers for the Intel Wireless Series base station, the Xbox 360 Big Button receiver, the CH Products Multi-Function Panel, the Ergodex DX1, the TrackIR 2 and 3 and Tacx trainer head units, read from [antifier](https://github.com/john-38787364/antifier), [chmfp](https://sourceforge.net/projects/chmfp/), [dx1-studio](https://github.com/TempestTpot/dx1-studio), [ergodex-dx1-linux](https://github.com/sheppoor/ergodex-dx1-linux), [fortius_1942](https://www.spinics.net/lists/linux-usb/msg15908.html), [FortiusANT](https://github.com/WouterJD/FortiusANT), [intel-wings](http://intel-wings.sourceforge.net/), [JoypadOS](https://github.com/joypad-ai/joypad-os), [linuxtrack](https://github.com/uglyDwarf/linuxtrack), [t19xx_usb](https://github.com/switchabl/t19xx_usb), [ttyT1941](https://github.com/totalreverse/ttyT1941) by totalreverse and [xbox360bb](https://github.com/micolous/xbox360bb). Documentation only, no code ships | Apache-2.0, GPL-2.0, GPL-2.0-or-later, GPL-3.0, GPL-3.0-or-later, MIT, none published (ttyT1941 wiki) |
| Steam Controller protocol references | Swipe-haptic ticks, the touchpad tick and click gains and which pad each haptic command plays on, report 0x42 button bits, the power-off command and the dongle relay, read from [libvirtualgamepad](https://github.com/Nonary/libvirtualgamepad), [OpenPuck](https://github.com/safijari/OpenPuck), [sc2-research](https://github.com/CouchTurtle/sc2-research), [sc26re](https://github.com/mwdmwd/sc26re), [steam_controller_tools](https://github.com/mitchmikusek/steam_controller_tools) and [SteamlessController](https://github.com/ddeverill/SteamlessController). Documentation only, no GPL or AGPL code ships | AGPL-3.0 (OpenPuck), AGPL-3.0-or-later (sc26re), GPL-2.0, MIT |
| [SteamControllerSinger](https://github.com/Roboron3042/SteamControllerSinger) | Steam Controller (2015) haptic feature-report layout and note-period math, by Pila and Roboron3042 | BSD 3-Clause |
| [SteamHapticsSinger](https://github.com/CrazyCritic89/SteamHapticsSinger) | Steam Controller 2026 and Steam Deck LFO-tone haptic report layout and gain tables | BSD 3-Clause |
| [SteamKit2](https://github.com/SteamRE/SteamKit) | .NET Steam network client the Steam Workshop controller-config import uses. Connects over an anonymous session, no Steam account needed | LGPL-2.1-or-later (license.txt), LGPL-2.1-only (package metadata) |
| Steering feel references | The steering torque model behind Centering's Vehicle mode, from Balachandran and Gerdes, [Designing Steering Feel for Steer-by-Wire Vehicles Using Objective Measures](https://doi.org/10.1109/TMECH.2014.2324593). Vehicle parameters read from [commonroad-vehicle-models](https://gitlab.lrz.de/tum-cps/commonroad-vehicle-models) and [global_racetrajectory_optimization](https://github.com/TUMFTM/global_racetrajectory_optimization), the tire's trail from Pacejka's Tire and Vehicle Dynamics, and road grip from Wong's Theory of Ground Vehicles. Figures only, no code from them ships | BSD-3-Clause, LGPL-3.0 |
| Theme pictures | The pictures of the ten starter themes, each with its franchise's logo: frames of the Sonic Frontiers and Hogwarts Legacy trailers, SEGA's art of Sonic running, photos of the Hobbiton film set, the Millennium Falcon at Galaxy's Edge and the Smithsonian's studio model of the USS Enterprise, a map of Middle-earth, the four Hogwarts house crests, Darth Vader's helmet and the Enterprise-D | Several licenses |
| [Thumbstick Deadzones](https://github.com/Minimuino/thumbstick-deadzones) | The six deadzone shapes, by Minimuino. Documentation only, no GPL code ships | GFDL-1.3-or-later (article), GPL-3.0-or-later (code) |
| Touch Controller references | The Touch Controller's D-pad still middle, its fade and its on-screen Arrange editor: [PPSSPP](https://github.com/hrydgard/ppsspp)'s touch controls and layout editor, and [GlassPad](https://github.com/dansunmi/GlassPad)'s D-pad zone and layout editor. Documentation only, no GPL code ships | GPL-2.0-or-later (PPSSPP), MIT (GlassPad) |
| [Touchmote](https://github.com/simphax/Touchmote) | Wii Remote IR pointer behavior: dot-pair midpoint, margins, sensor-bar offset, smoothing and the FPS Mouse curve, with the [Ryochan7](https://github.com/Ryochan7/Touchmote), [Suegrini](https://github.com/Suegrini/Touchmote) and [Trihy](https://github.com/Trihy/Touchmote) forks. Documentation only, no GPL code ships | GPL-3.0 |
| Train controller references | The protocols behind the SDL fork's drivers for Densha de GO!, Multi Train, Train Mascon and Master Controller train controllers, read from [amy.hi-ho.ne.jp](http://www.amy.hi-ho.ne.jp/takatani/shop/keikyu/keikyu_pwm.htm) by Takatani, [bvets.net](http://bvets.net/) by Mackoy, [ConToJREts](https://github.com/cracrayol/ConToJREts), [ddgo-pnp-controller](https://github.com/marcriera/ddgo-pnp-controller), [OpenBVE](https://github.com/leezer3/OpenBVE), [PCSX2](https://github.com/PCSX2/pcsx2), [Qiita](https://qiita.com/kazuhidet/items/849c259f57e51ab32ab6) by kazuhidet, [RPCS3](https://github.com/RPCS3/rpcs3), [Scrapbox](https://scrapbox.io/p4ken/) by p4ken and [Train Controller Database](https://github.com/marcriera/train-controller-db). Documentation only, no code ships | BSD-2-Clause, GPL-2.0, GPL-3.0, GPL-3.0-or-later, none published (amy.hi-ho.ne.jp by Takatani, bvets.net by Mackoy, ConToJREts, Qiita by kazuhidet, Scrapbox by p4ken, Train Controller Database) |
| [TriggerEffectGenerator](https://gist.github.com/Nielk1/6d54cc2c00d2201ccb8c2720ad7538db) | DualSense adaptive-trigger effect layouts and the zone bitmap packing, reproduced in C#, by John "Nielk1" Klein | MIT |
| [TritonLib](https://github.com/Pixel1011/TritonLib) | Steam Controller 2026 PCM haptics stream (reports 0x86, 0x88, 0x44), with [sc2ds](https://github.com/ga2mer/sc2ds), [steam-controller-live-haptics](https://github.com/FamBoy32-dev/steam-controller-live-haptics), [steam-controller-stuff](https://github.com/iczero/steam-controller-stuff) and [SteamHapticsPlayer](https://github.com/Pixel1011/SteamHapticsPlayer). Documentation only, no code ships | Apache-2.0, MIT, none published (sc2ds) |
| Twitch chat references | Reading chat without signing in and the `!` command rule, read from [tmi.js](https://github.com/tmijs/tmi.js) and [ComfyJS](https://github.com/instafluff/ComfyJS), and keeping only the newest 20 commands, from DougDoug's [TwitchPlays](https://github.com/DougDougGithub/TwitchPlays) template. Documentation only, no code ships | MIT |
| [usbip-win2](https://github.com/vadimgrn/usbip-win2) | USB transport for the HIDMaestro controllers that are USB devices: every controller on Windows on ARM, and on x64 the composite controllers, the Steam Controller (2026), the Xbox One S: Full profile and the Joy-Con Charging Grip forms. Its 0.9.8.1 host controller driver and root hub filter driver (`usbip2_filter.sys`) for x64 and ARM64 ship unmodified inside `HIDMaestro.Core.dll` and install the first time such a controller is created. The filter runs on the root hub of HIDMaestro's own host controller alone | BSD 2-Clause |
| [Valve Steam Controller CAD](https://gitlab.steamos.cloud/SteamHardware/SteamController) | Steam Controller (2015) and Steam Controller (2026) 3D models, meshed from Valve's published STEP files. Not associated with or endorsed by Valve | CC BY-NC-SA 4.0 |
| [ViGEmClient](https://github.com/nefarius/ViGEmClient) | The DS4_REPORT_EX layout behind the virtual DualShock 4 input report, by Benjamin Höglinger-Stelzer | MIT |
| [VIIPER (hbashton fork)](https://github.com/hbashton/VIIPER) | The virtual DualSense microphone's 48 dB attenuation range. Documentation only, no GPL code ships | GPL-3.0-or-later |
| [Vosk](https://alphacephei.com/vosk/) | Offline speech recognition for voice macro phrases, by Alpha Cephei. The model ships inside the executable | Apache-2.0 |
| Wheel protocol references | Native Fanatec, Thrustmaster and Logitech force feedback and RPM shift LED reports, read from [hid-fanatecff](https://github.com/gotzl/hid-fanatecff), [hid-tmff2](https://github.com/Kimplul/hid-tmff2), [new-lg4ff](https://github.com/berarma/new-lg4ff), [oversteer](https://github.com/berarma/oversteer) and [thrustmaster-led-linux](https://github.com/wKoja/thrustmaster-led-linux), and cross-checked against the [SimHub Thrustmaster Wheel LED Controller](https://gitlab.com/prodigal.knight/simhub-thrustmaster-wheel-led-controller) by prodigal.knight and [tm-bt-led](https://github.com/mplutka/tm-bt-led). Documentation only, no GPL code ships | GPL-2.0, GPL-2.0-or-later, GPL-3.0, MIT |
| [WiiBrew](https://wiibrew.org/wiki/Wiimote) | Wii Remote speaker protocol, 8-bit PCM configuration and IR calibration block. Facts only, no code copied | none published |
| [WiimoteLib](https://github.com/BrianPeek/WiimoteLib) | Wii IR camera and Balance Board behavior documentation | MIT |
| [Windows MIDI Services](https://github.com/microsoft/MIDI) | Virtual MIDI device SDK | MIT |
| [Wine](https://gitlab.winehq.org/wine/wine) | How DirectInput reads a HID game controller, behind steering with a relative axis and a recording's second reader: the object formats and their matching, each object's report and collection, and the axis and hat scaling. Documentation only, no LGPL code ships | LGPL-2.1-or-later |
| [WPF UI](https://github.com/lepoco/wpfui) | Fluent 2 design system for WPF. `Wpf.Ui.dll` carries VirtualizingWrapPanel, the fluentui-system-icons fonts and code from WPF and microsoft-ui-xaml | MIT |
| [X1nput](https://github.com/araghon007/X1nput) | The Xbox impulse-trigger 9-byte report and its write path, by araghon007 | MIT |
| [x360ce](https://github.com/x360ce/x360ce) | Original codebase this fork started from | LGPL-3.0-or-later |
| [xbledctl](https://github.com/Leclowndu93150/xbledctl) | Xbox Guide button LED brightness: the `\\.\XboxGIP` interface research and LED packet layout PadForge's writer derives from | MIT |
| Xbox controller references | The protocols behind the SDL fork's original Xbox, Steel Battalion, Xbox 360 chatpad and Xbox 360 uDraw drivers, and the Xbox 360 receivers PadForge binds to Windows' own driver, read from [brandonw.net](https://brandonw.net/udraw/), [Chatpad Super Driver](https://github.com/GAFBlizzard/chatpad-super-driver), [Cxbx-Reloaded](https://github.com/Cxbx-Reloaded/Cxbx-Reloaded), [euc.jp](http://euc.jp/periphs/xbox-controller.en.html) by ITO Takayuki, [JoypadOS](https://github.com/joypad-ai/joypad-os), [libSteelBattalion](https://github.com/faha223/libSteelBattalion), [libsteelbat](https://github.com/qdot/libsteelbat), [Linux kernel](https://github.com/torvalds/linux), [ogx360](https://github.com/Ryzee119/ogx360), [s-config.com](https://www.s-config.com/), [SBC](https://github.com/SantiagoSaldana/SBC), [Spivey's Corner](https://spivey.oriel.ox.ac.uk/corner/Notes_on_the_XBox360_chatpad), [steel-battalion-net](https://github.com/jcoutch/steel-battalion-net), [SteelBattalionController](https://github.com/faha223/SteelBattalionController), [SteelBattalionDriver](https://github.com/caosdoar/SteelBattalionDriver), [SteelBattalionMapper](https://github.com/Shopcreeper/SteelBattalionMapper), [tusb_xinput](https://github.com/Ryzee119/tusb_xinput), [uDrawTablet](https://github.com/brandonlw/uDrawTablet), [Xb2XInput](https://github.com/emoose/Xb2XInput), [xb360ChatpadToKM](https://github.com/jackdarker/xb360ChatpadToKM), [xbox360wirelesschatpad](https://github.com/Kytech/xbox360wirelesschatpad), [xboxdevwiki](https://xboxdevwiki.net/Xbox_Input_Devices), [xboxdrv](https://github.com/xboxdrv/xboxdrv) and [xemu](https://github.com/xemu-project/xemu). Documentation only, no code ships | Apache-2.0, GPL-2.0-or-later, GPL-3.0, GPL-3.0-or-later, LGPL-2.0-or-later, LGPL-3.0, MIT, none published (brandonw.net, euc.jp by ITO Takayuki, libSteelBattalion, libsteelbat, s-config.com, Spivey's Corner, uDrawTablet, xbox360wirelesschatpad, xboxdevwiki) |
| [xone](https://github.com/medusalix/xone) / [xow](https://github.com/medusalix/xow) | GIP LED command documentation corroborating xbledctl. Documentation only, no GPL code ships | GPL-2.0-or-later |
| [Zacksly Icon Pack](https://zacksly.itch.io/) | Stick and trigger icon artwork PadForge's icon geometry derives from, by Zacksly | CC BY 3.0 |
| [Zergatul.Obs.InputOverlay](https://github.com/Zergatul/Zergatul.Obs.InputOverlay) | Mouse artwork in the Keyboard + Mouse visualization, by Igor Budzhak | MIT |
| [ZstdSharp](https://github.com/oleg-st/ZstdSharp) | Zstandard decompression SteamKit2 uses for Steam depot chunks. A C# port of the zstd compression library, by Oleg Stepanischev | MIT |

Special thanks to [TechAntohere](https://github.com/TechAntohere) (u/Idkiamaguy645) for sharing his DualSense Bluetooth findings and testing, and for pointing PadForge to the working speaker recipe.

---

## Donations

Knowing PadForge is useful is reward enough. If you truly insist on donating, please donate to your charity of choice and bless humanity. If you can't think of one, consider [Humanitarian Services of The Church of Jesus Christ of Latter-day Saints](https://philanthropies.churchofjesuschrist.org/humanitarian-services). Also consider donating directly to the upstream projects above. They made all of this possible.

**My promise:** PadForge will never become paid, freemium, or Patreon early-access paywalled. Free means free.

---

## License

This project is licensed under **CC BY-NC-SA 4.0** (Creative Commons Attribution-NonCommercial-ShareAlike 4.0 International). The tables generated from OpenRGB and the family classes that cite OpenRGB source lines are GPL-2.0-or-later, and the LICENSE file says so.

- **2D controller assets** from [Gamepad-Asset-Pack](https://github.com/AL2009man/Gamepad-Asset-Pack) (MIT), by AL2009man. The web controller's WLG finish is drawn from them by Yuriy (KLAVIATURKIN), from [ForgePlay](https://github.com/KLAVIATURKIN/ForgePlay) (ISC).
- **3D controller models**: the Xbox 360 and Steam Deck bodies and the 3D view's model and animation code are adapted from [Handheld Companion](https://github.com/Valkirie/HandheldCompanion) (CC BY-NC-SA 4.0). Copyright (c) CasperH2O, Lesueur Benjamin, trippyone. The DualShock 4, DualSense, DualSense Edge, Xbox Series and Switch 2 Pro Controller models are by [hado](https://www.cgtrader.com/designers/hado), bought on CGTrader under its Royalty Free License. The DualShock 3 model is by [3doverstock](https://www.cgtrader.com/designers/3doverstock), bought on CGTrader under the same license. Handheld Companion also documented the Steam Deck report and haptic decode, the Steam Controller (2015) power-off report, the handheld daemon watch list, the update check timing, and the hub port cycle, 500 ms apart, that reconnects a hidden USB controller so programs that opened it first lose it.
- **Analog keyboard references**: the reports, requests and key tables behind the rest of analog keyboard input were read from the [AnalogSense JavaScript SDK](https://github.com/AnalogSense/JavaScript-SDK) (MIT, Calamity, Inc.), [Soup](https://github.com/calamity-inc/Soup) (MIT, Calamity, Inc.), the Soup forks of [DenkiSuki](https://github.com/DenkiSuki/Soup), [LeiterConsulting](https://github.com/LeiterConsulting/Soup) and [paysdelest](https://github.com/paysdelest/Soup) (MIT), the [Wooting Analog SDK](https://github.com/WootingKb/wooting-analog-sdk) (MPL-2.0), [AnalogKeys](https://github.com/nisayera/AnalogKeys) (MIT, Nisayera), [KeyAxis](https://github.com/RigZeeel/KeyAxis) (MIT, RigZeeel), [HallEffectAnalogMapper](https://github.com/Richard121292/HallEffectAnalogMapper) (MIT, Ricards Mironovs), [libhmk](https://github.com/peppapighs/libhmk) and [hmkconf](https://github.com/peppapighs/hmkconf) (GPL-3.0-or-later), [TinyUSB](https://github.com/hathach/tinyusb) (MIT), [OpenRazer](https://github.com/openrazer/openrazer) (GPL-2.0-or-later), [razer-analog-keyboard](https://github.com/Abbytech/razer-analog-keyboard) and Sainan's capture gists, neither of which publishes a license, with Razer's Synapse Web and NuPhy's NuPhyIO configurators.
- **AntiMicroX** (GPL-3.0-or-later) documented the strategy and desktop layouts behind the starter profiles and the turbo behavior the pressure-scaled turbo avoids. Read as documentation only, no GPL code ships.
- **Arcade I/O references**: the protocols behind the SDL fork's drivers for Namco and Konami arcade I/O boards and JVS boards were read from [arcade-docs](https://github.com/shizmob/arcade-docs) (WTFPL), [bemanitools](https://github.com/djhackersdev/bemanitools) (Unlicense), [Dolphin](https://github.com/dolphin-emu/dolphin) (GPL-2.0-or-later), [ITAIKO-firmware](https://github.com/itaiko-project/ITAIKO-firmware) (MIT), [JoypadOS](https://github.com/joypad-ai/joypad-os) (Apache-2.0), [jvsio](https://github.com/toyoshim/jvsio) (BSD-3-Clause), [MAME](https://github.com/mamedev/mame) (BSD-3-Clause), [OpenITG](https://github.com/openitg/openitg) (MIT-style StepMania license), [p4io-mdxfdrv](https://github.com/KokoseiJ/p4io-mdxfdrv) (GPL-3.0), [RPCS3](https://github.com/RPCS3/rpcs3) (GPL-2.0) and [TaikoZucchini](https://github.com/LucaSilva-r/TaikoZucchini) (MIT) as documentation. No code from them ships.
- **AudioEndPointLibrary** (MIT, by Antoine Aflalo) documented the layout of Windows' undocumented IPolicyConfig interface, which PadForge uses to re-enable a controller's audio endpoint. No code from it ships.
- **Aurebesh font** is licensed under the SIL Open Font License, Version 1.1, with Reserved Font Name AUREBESH. Copyright (c) 2022, SilvinoR. [font-aurebesh](https://github.com/vinorodrigues/font-aurebesh)'s Aurebesh.ttf ships unmodified inside the executable, and its license is in [PadForge.App/Resources/Fonts/LICENSE.md](PadForge.App/Resources/Fonts/LICENSE.md).
- **AutoEq** (MIT, by Jaakko Pasanen) defines the parametric EQ profile format a controller's Parametric EQ card imports. No code from it ships.
- **AutoHotkey** (GPL-2.0-or-later) documented the SendInput techniques behind Text Block macros and the keyboard chord hook: Unicode typing, batch limits, the Win-key mask key and tagged injected input. Read as documentation only, no GPL code ships.
- **Bliss-Box references**: the Bliss-Box API behind Read Bliss-Box Adapters was read from Bliss-Box LLC's [API Tool](https://sourceforge.net/p/bliss-box-api/code/HEAD/tree/) (BSD-style with redistribution free of charge, by Sean Green, with John "Nielk1" Klein's Controller Pak work) and [DeviceBuddy](https://github.com/ulao/DeviceBuddy) (source available, Bliss-Box LLC), with button names from the Bliss-Box files in SteveFox1620's [retroarch-joypad-autoconfig](https://github.com/SteveFox1620/retroarch-joypad-autoconfig) fork (no license published), Controller Pak checksums checked against [libdragon](https://github.com/DragonMinded/libdragon) (Unlicense), and the PlayStation pad reply from [psx-spx](https://psx-spx.consoledev.net/) (Martin Korth's specification and its contributors, no license published) and Linux's [psxpad-spi](https://github.com/torvalds/linux/blob/master/drivers/input/joystick/psxpad-spi.c) driver (GPL-2.0-or-later). Controller names and support notes also come from Bliss-Box LLC's [compatibility list](https://docs.google.com/spreadsheets/d/1oMFpFBTok4IsV2DBt48HlUafx2qMWoTxGjpKMFjfSDM/edit#gid=0) (no license published), and the adapters' behavior was checked against their firmware (Bliss-Box LLC, no license published). Read as documentation only, no code ships.
- **Bluepad32** (Apache-2.0, by Ricardo Quesada) documented the Bluetooth HID feature-report request PadForge sends to identify a PS Move accessory. Read as documentation only, no code ships.
- **Bluetooth LE controller references**: the protocols behind the SDL fork's Bluetooth LE drivers for the Poke Ball Plus, Daydream, Gear VR, Oculus Go, Guitar Hero Live iOS, Zwift and Myo controllers were read from [Access-GearVR-Controller-from-PC](https://github.com/gb2111/Access-GearVR-Controller-from-PC) (Apache-2.0), [daydream-catcher](https://github.com/nullstalgia/daydream-catcher) (no license published), [daydream-controller.js](https://github.com/mrdoob/daydream-controller.js) (MIT), [daydream2hid](https://github.com/ryukoposting/daydream2hid) (Apache-2.0), [dl-myo](https://github.com/iomz/dl-myo) (GPL-3.0), [find-a-cig](https://github.com/jCOTINEAU/find-a-cig) (MIT per its readme), [gear_vr_controller](https://github.com/Tinnci/gear_vr_controller) (MIT), [gearVRC](https://github.com/uutzinger/gearVRC) (MIT), [gearvr-controller](https://github.com/dennisonbertram/gearvr-controller) (MIT), [gearvr-controller-webbluetooth](https://github.com/jsyang/gearvr-controller-webbluetooth) (GPL-3.0), [GHLtarUtility](https://github.com/ghlre/GHLtarUtility) (GPL-3.0), [ghlioscon](https://github.com/tomyun/ghlioscon) (MIT), [hardfault.life](https://hardfault.life/p/daydream-controller) (no license published), [jsyang.ca](http://jsyang.ca/hacks/gear-vr-rev-eng/) (no license published), [makinolo.com](https://www.makinolo.com/blog/2023/10/08/connecting-to-zwift-play-controllers/) (no license published), [myo-bluetooth](https://github.com/thalmiclabs/myo-bluetooth) (Apache-2.0), [myo-raw](https://github.com/dzhu/myo-raw) (MIT), [OculusGo-Air-Mouse-4-macOS](https://github.com/volkanger/OculusGo-Air-Mouse-4-macOS) (MIT), [PlasticBand](https://github.com/TheNathannator/PlasticBand) (CC BY-SA 4.0 documentation), [pokeball-plus-4-windows](https://github.com/rna0/pokeball-plus-4-windows) (no license file, MIT claimed in its readme), [pokeball-plus-mouse](https://github.com/TwinPeaksTownie/pokeball-plus-mouse) (Apache-2.0), [PokeBall-Plus-Controller-Driver-App-Mac](https://github.com/bmyhny/PokeBall-Plus-Controller-Driver-App-Mac) (no license published), [PokeballPlus-4-PC](https://github.com/nfsking2/PokeballPlus-4-PC) (MIT), [pyomyo](https://github.com/PerlinWarp/pyomyo) (MIT), [qdomyos-zwift](https://github.com/cagnulein/qdomyos-zwift) (GPL-3.0), [Santroller](https://github.com/Santroller/Santroller) (GPL-3.0), [SwiftControl](https://github.com/jonasbark/swiftcontrol) (noncommercial license, GPL-3.0 before its gpl3 tag), [Zephyr](https://github.com/zephyrproject-rtos/zephyr) (Apache-2.0) and [zwiftplay](https://github.com/ajchellew/zwiftplay) (no license published) as documentation. No code from them ships.
- **Bluetooth RFCOMM and iCade references**: the protocols behind the SDL fork's drivers for the MOGA, Zeemote, BGP100 and Phonejoy pads and the ION iCade were read from [android-bluez-ime](https://github.com/kenkendk/android-bluez-ime) (LGPL-2.1-or-later), [flatlib.jp](https://wlog.flatlib.jp/2011/12/02/n1540/) (no license published), [iCade-iOS](https://github.com/scarnie/iCade-iOS) (MIT), [Linux kernel](https://github.com/torvalds/linux) (GPL-2.0-or-later), [MogaSerial](https://github.com/Zel-os/MogaSerial) (MIT), [moga-uinput](https://github.com/jakobend/moga-uinput) (MIT), [ZeeClient](https://github.com/AlexEmashev/ZeeClient) (MIT), [zeemoted](https://github.com/dafugg/zeemoted) (GPL-3.0-or-later) and [zeemouse](https://github.com/bitbank2/zeemouse) (no license published) as documentation. No code from them ships.
- **Bouncy Castle** (bc-csharp) provides the Remote Link pairing and transport cryptography (X25519, Ed25519, ChaCha20-Poly1305) and Remote Play's DTLS. Copyright (c) 2000-2026 The Legion of the Bouncy Castle Inc. Licensed under the MIT License.
- **bs2b** is licensed under the MIT License. By Boris Mikhaylov. PadForge ports its crossfeed filter to C# for headphone output on the controller audio path.
- **BthPS3** is licensed under the BSD 3-Clause License. Copyright (c) 2018-2026, Nefarius Software Solutions e.U. PadForge bundles the Microsoft-attestation-signed BthPS3 and BthPS3PSM driver binaries unmodified and installs them on demand for DualShock 3 Bluetooth support. Full license text in [LICENSE](LICENSE).
- **cemuhook-protocol** by v1993 is released under the Unlicense. It documents the DSU protocol the motion server speaks.
- **chiaki-ng** (AGPL-3.0) documented the PS5 haptic PCM format, signed 16-bit at 3 kHz, which settled the signed 8-bit Bluetooth haptics encoding. Read as documentation only, no AGPL code ships.
- **CommunityToolkit.Mvvm** is licensed under the MIT License. Copyright (c) .NET Foundation and Contributors.
- **Concentus** is licensed under the Opus license, BSD 3-Clause terms whose third condition names the Internet Society, IETF and IETF Trust. By Logan Stromberg, with copyrights held by Skype Limited, Xiph.Org Foundation, CSIRO, Microsoft Corporation, Jean-Marc Valin, Gregory Maxwell, Mark Borgerding, Timothy B. Terriberry and Logan Stromberg. Full notice in [LICENSE](LICENSE).
- **CPython** (PSF-2.0, Copyright (c) 2001 Python Software Foundation): a Python plugin or script whose file names no program is started with the py launcher, found as CPython's "Using Python on Windows" and its launcher source describe. Read as documentation only, no code ships.
- **Crosshair and magnifier references**: the Cross and its dot follow Skarbo's [CSGOCrosshair](https://github.com/Skarbo/CSGOCrosshair) generator (no license published), the Circle, picture and outlined styles, rotation, smooth edges and the overlay's whole-pixel center follow [Crosshair-Overlay](https://github.com/c-m-w/Crosshair-Overlay) (MIT, Copyright (c) 2019 c-m-w), and the magnifier's Lens and full-screen zoom follow Microsoft's magnification samples in [Windows-classic-samples](https://github.com/microsoft/Windows-classic-samples) (MIT, Copyright (c) Microsoft Corporation). Read as documentation only, no code ships.
- **DJI remote references**: the DUML messages behind the SDL fork's drivers for DJI's drone remotes were read from [dji-firmware-tools](https://github.com/o-gs/dji-firmware-tools) (GPL-3.0-or-later), [dji-rc-joystick](https://github.com/gregszero/dji-rc-joystick) by gregszero (GPL-3.0), [dji-rc-joystick](https://github.com/voluminor/dji-rc-joystick) by voluminor (LGPL-2.1), [dji-rc-linux](https://github.com/stiad/dji-rc-linux) (MIT), [dji-rc-windows](https://github.com/jdenicola/dji-rc-windows) (no license published), [DJI_RC-N1_SIMULATOR_FLY_DCL](https://github.com/IvanYaky/DJI_RC-N1_SIMULATOR_FLY_DCL) (Apache-2.0), DJI_RC_Motion_Bridge by v1kr4m-ai (MIT, repository since deleted), [DJI_RCN1_for_drone_simulators](https://github.com/pverhaert/DJI_RCN1_for_drone_simulators) (no license published), [DJI_RCNx_for_drone_simulators](https://github.com/pverhaert/DJI_RCNx_for_drone_simulators) (no license published), [DJI-RC-Emulator](https://github.com/deviverr/DJI-RC-Emulator) (MIT), [DjiMini2RCasJoystick](https://github.com/usatenko/DjiMini2RCasJoystick) (Apache-2.0), [mDjiController](https://github.com/Matsemann/mDjiController) by Matsemann (Apache-2.0), [mDjiController](https://github.com/mishavoloshchuk/mDjiController) by mishavoloshchuk (Apache-2.0), [mDjiController](https://github.com/slaterbbx/mDjiController) by slaterbbx (Apache-2.0) and [miniDjiController](https://github.com/hjstn/miniDjiController) (Apache-2.0) as documentation. No code from them ships.
- **DS4AudioStreamer** is licensed under the MIT License. By nefarius. Reference for the DualShock 4 Bluetooth audio report framing. PadForge's SBC encoder is an original C# implementation from the public Bluetooth A2DP specification and contains no libsbc (GPL) code.
- **ds4drv** (MIT, by Christopher Rosell) documented the DualShock 4 Bluetooth output-report framing. No code from it ships.
- **ds4mac** is licensed under the GPL-2.0. By khallmark. Read as the protocol reference for DualShock 4 audio. No GPL code ships.
- **DS4MapperTest** (GPL-3.0) documented DualShock 4 battery ranges, touchpad haptic pulse timing and intensity steps for the DualShock 4 and Steam Controller (2015), and touchpad fling behavior. Read as documentation only, no GPL code ships.
- **DS4Windows (hbashton fork)** is licensed under the GPL-3.0. It documented DualSense audio volume ranges, signed 8-bit haptic samples and the combined Bluetooth transport layout. Read as documentation only, no GPL code ships.
- **DS5_Bridge** is licensed under the GNU Affero General Public License v3.0. Copyright (c) SundayMoments. Its jack-detect routing pattern informed Follow Headphone Jack. PadForge ships no code from it.
- **DsHidMini** is licensed under the BSD 3-Clause License. Copyright (c) 2020-2026, Benjamin Höglinger-Stelzer. Protocol reference for the DualShock 3 (sixpair feature reports, Bluetooth output-report template, enable ordering, battery status map). PadForge's implementation is original C#. HIDMaestro.Core.dll carries DsHidMini's SXS-mode report descriptor for its DualShock 3 (SIXAXIS): Full controller. Full license text in [LICENSE](LICENSE).
- **DSX game mod references**: the UDP instructions, replies, port files and trigger effect bytes behind Game Mods were read from Paliverse's official mod examples for [DSX](https://github.com/Paliverse/DSX) v3.1 (Apache-2.0, Copyright 2022-2026 Paliverse) and [DualSenseX](https://github.com/Paliverse/DualSenseX) v2 (no license published), WujekFoliarz's [DualSenseY](https://github.com/WujekFoliarz/DualSenseY) (no license published) and [DualSenseY-v2](https://github.com/WujekFoliarz/DualSenseY-v2) (MIT, Copyright (c) 2026 WujekFoliarz), tommargar's [DualSense4Rockstar](https://github.com/tommargar/DualSense4Rockstar) (no license published), [DSZ](https://github.com/MaximumFreak/dsz) (MIT, Copyright (c) 2026 DSZ contributors), [pydualsense](https://github.com/flok/pydualsense) (MIT, Copyright (c) 2020 Florian K.), the [Wujek Dualsense API](https://github.com/ThreeDeeJay/Wujek-Dualsense-API) (GPL-3.0) and the DSX server in hbashton's [DS4Windows fork](https://github.com/hbashton/DS4Windows) (GPL-3.0). DSX itself is closed source. Read as documentation only, no code ships.
- **duaLib** is licensed under the MIT License. By WujekFoliarz. DualSense output-report byte map and Sony scePad semantics reference. PadForge's implementation is original C#.
- **DualSense Bluetooth speaker audio** builds on research by awalol ([dualsense-bt-haptics](https://github.com/awalol/dualsense-bt-haptics) and [DS5Dongle](https://github.com/awalol/DS5Dongle), both MIT), egormanga ([SAxense](https://apps.sdore.me/SAxense), MPL-2.0), and [TechAntohere](https://github.com/TechAntohere). DS5Dongle set the default and floor of the Bluetooth audio buffer length. PadForge's implementation is original C#.
- **dualsense-tester** is licensed under the MIT License. Copyright (c) 2023 Xuezhou Dai (daidr). Reference for the Sony Bluetooth feature-report CRC framing and vendor test commands. PadForge's implementation is original C#.
- **DualSense-Windows** (MIT, Copyright (c) 2020 Ludwig Füchsl) documented the player light bit order behind a DualSense's battery level on its player lights. No code from it ships.
- **DualSenseSupport** by Mxater publishes no license. Its GameCube adaptive-trigger preset values were read as facts only, no code copied.
- **DualSenseY-v2** is licensed under the MIT License. Copyright (c) 2026 WujekFoliarz. It served as the behavioral reference for USB controller audio passthrough. PadForge's implementation is original C#.
- **DualShock 3 Bluetooth research** also drew on [ScpToolkit](https://github.com/nefarius/ScpToolkit), [sixad](https://github.com/RetroPie/sixad), and [transbt](https://github.com/null-dev/transbt) (all GPL) as protocol documentation only. PadForge's pairing and reader code is original C# and contains no GPL code.
- **DualShock 4 headset references**: the headphone and speaker routing, volume ceilings, microphone framing and report mode behind DualShock 4 Bluetooth audio were read from [DS4-Sound-Link](https://github.com/abh1shekbana/DS4-Sound-Link) (MIT, Copyright (c) 2026 ControllerAudioSwitcher Contributors), [ds4mac](https://github.com/khallmark/ds4mac) (GPL-2.0), [ds4drv](https://github.com/chrippa/ds4drv) (MIT) and hbashton's [DS4Windows fork](https://github.com/hbashton/DS4Windows) (GPL-3.0), the SBC decoder's synthesis windows were checked against Google's [libsbc](https://github.com/google/libsbc) (Apache-2.0), and the USB headsets of the second model and Sony's adapter were read from DJm00n's [ControllersInfo](https://github.com/DJm00n/ControllersInfo) descriptor dumps (no license published) and linux-hardware.org's [LsUSB](https://github.com/linuxhw/LsUSB) probes (CC BY 4.0), and the speaker route of a DualShock 4 on a cable from the [Controllers Wiki](https://controllers.fandom.com/wiki/Sony_DualShock_4) (CC BY-SA) and mihaits' [NFSU2-SplitScreen](https://github.com/mihaits/NFSU2-SplitScreen) (MIT, Copyright (c) 2026 mihaits). Read as documentation only, no code ships.
- **Eden** (GPL-3.0-or-later): PadForge's DSU motion axis signs were checked against its UDP decoder, and a custom web pad measures its control sizes against the screen's shorter side, as Eden's Android overlay does, and the Touch Controller's Arrange editor moves one control at a time and counts a touch as a drag from 20 pixels, as Eden's overlay editor does. Read as documentation only, no GPL code ships.
- **EDRefCard2** (MIT, by Richard Buckle) carries the Elite Dangerous default presets behind the Space Sim starter profile. No code from it ships.
- **FFmpeg** (LGPL-2.1-or-later) documented the Wii Remote speaker's ADPCM nibble order, and its SBC decoder checked the DualShock 4 encoder in testing. Read as documentation only, no LGPL code ships.
- **Flydigi Apex references**: PadForge's Flydigi Apex trigger effect translation and write pacing, its Apex 6 Pro trigger rendering, mix, haptic stream and lighting block, and its Apex 5 lighting writes are ported to C# from [ApexSenseBridge](https://github.com/ReynArts/ApexSenseBridge) by ReynArts, licensed under the GPL-3.0-or-later, whose full text is in [LICENSE](LICENSE). The lighting block transfers, the screen frame format and both screen uploads follow [openflydigi](https://github.com/mkaliaha/openflydigi) (licensed per file: MIT for its flydigi/ code, CC0-1.0 for PROTOCOL.md, Copyright (c) 2026 Mikalai Kaliaha) and [flydigi-space-station-mac](https://github.com/uiltonlopes/flydigi-space-station-mac) (MIT, Copyright (c) 2026 Uilton Lopes and contributors), and the Apex 4 trigger commands and pacing follow [flydigi-apex4-linux](https://github.com/Jackwmtr/flydigi-apex4-linux) (MIT, Copyright (c) 2026 Jackwmtr).
- **Flydigi Vader references**: the SDL fork reads Vader 3 and Vader 3 Pro motion from the report bytes and the 4096-per-g accelerometer scale fishchev measured in [vader-3-pro-gyro](https://github.com/fishchev/vader-3-pro-gyro) (no license published), and from the device table and shared factory described in [openflydigi](https://github.com/mkaliaha/openflydigi)'s notes (licensed by file under MIT and CC0-1.0, its docs MIT, Copyright (c) 2026 Mikalai Kaliaha). The Apex 4 dongle's name comes from [flydigi-apex4-linux](https://github.com/Jackwmtr/flydigi-apex4-linux) (MIT, Copyright (c) 2026 Jackwmtr). Read as documentation only, no code ships.
- **ForgePlay** is licensed under the ISC License. Copyright (c) 2026, YURIY (KLAVIATURKIN). The Twitch Chat row's command grammar and turn-taking rules are ported to C# from it, and the web controller's WLG finish is its art.
- **Fusion** is licensed under the MIT License. Copyright (c) 2021 x-io Technologies. PadForge's tilt-compensated compass heading is a C# port of FusionCompass, and the compass yaw correction uses Fusion's default AHRS gain.
- **Gamepad Battery Monitor** (MIT, by Lukas Frühstück) is the reference for the low-battery notification rule and the Identify rumble pattern. No code from it ships.
- **GestureSign's PointPatternAnalyzer** is licensed under the GPL-2.0. By TransposonY. The angular-margin scoring in PadForge.Engine.Touchpad.AngularMarginRecognizer follows the algorithm it describes, in original C# with no GPL code.
- **GLFW** (zlib, Copyright (c) 2002-2006 Marcus Geelnard, Copyright (c) 2006-2019 Camilla Löwy): how a window with administrator rights takes a file dropped from Explorer was read from its Windows code: the shell's older drop, and the three messages the window lets through for it. No code from it ships.
- **GunCon references**: the GunCon 2 reports behind the SDL fork's driver and PadForge's screen scaling were read from [guncon2](https://github.com/beardypig/guncon2) by beardypig (GPL-2.0), [guncon2](https://github.com/psakhis/guncon2) by psakhis (no top-level license, GPL-2.0 in its linux folder), [GunconUSB](https://github.com/sonik-br/GunconUSB) (GPL-2.0), [IR-Light-Gun](https://github.com/88hcsif/IR-Light-Gun) (LGPL-2.1-or-later), [PCSX2](https://github.com/PCSX2/pcsx2) (GPL-3.0-or-later) and [topgun-linux-driver](https://github.com/Ansa89/topgun-linux-driver) (GPL-3.0-or-later) as documentation. No code from them ships.
- **HallJoy**: the analog keyboard routes for ATTACK SHARK, AULA, MADLIONS MAD 68 Pro R, ATK Hex80, IROK, Chilkey Slice75, the RongYuan RY5088 boards, Neo65, SteelSeries Apex Pro, MCHOSE Mix 87, SayoDevice O3C and the ASUS ROG Azoth 96 HE are ported to C# from [HallJoy](https://github.com/PashOK7/HallJoy) (AGPL-3.0, PashOK7), with its fixes to the DrunkDeer, Keychron and Madlions readers, its DrunkDeer and Keychron model catalogs and its Wooting split-key aliases.
- **HelixToolkit** is licensed under the MIT License. Copyright (c) 2022 Helix Toolkit contributors.
- **HID device references**: the reports behind the SDL fork's drivers for the Speed Force Wireless, PhoenixRC adapter, SideWinder Game Voice, P5 Glove, Dream Cheeky drum kit, OCZ NIA, Gametrak, Rift DK1, Windows Mixed Reality controllers, SteelSeries Nimbus and Prodikeys were read from [acassis.wordpress.com](https://acassis.wordpress.com/2023/05/04/khobby-phoenixrc-flight-controller-usb-adapter-clone/) (no license published), [drwho.virtadpt.net](https://drwho.virtadpt.net/archive/2009-03-18/ocz-neural-impulse-actuator-notes-and-roll-up-post/) (no license published), [Foculus Rift Tracker](https://github.com/michael-betz/Foculus_Rift_Tracker_STM32F3DISCOVERY) (no license published), [GameTrak-Liberation](https://github.com/CreativeInquiry/GameTrak-Liberation) (MIT), [libgametrak](https://github.com/casiez/libgametrak) (GPL-2.0-or-later), [libp5glove](https://github.com/ezrec/libp5glove) (LGPL-2.1-or-later), [Linux kernel](https://github.com/torvalds/linux) (GPL-2.0), [Linux VR Adventures wiki](https://vronlinux.org/docs/fossvr/envision/wmr_controllers_on_arch/) (no license published), [marcusfolkesson.se](https://www.marcusfolkesson.se/blog/hid-report-descriptors/) (no license published), [MFIGamepadFeeder](https://github.com/Axadiw/MFIGamepadFeeder) (MIT), [ml-driver](https://github.com/mavam/ml-driver) (GPL-2.0), [Monado](https://gitlab.freedesktop.org/monado/monado) (BSL-1.0), [new-lg4ff](https://github.com/berarma/new-lg4ff) (GPL-2.0-or-later), [nia_reaction_lab](https://github.com/zeittresor/nia_reaction_lab) (no license published), [nia4linux](https://sourceforge.net/projects/nia4linux/) (GPL-2.0), [Oculus SDK](https://github.com/jherico/OculusSDK) (Oculus VR SDK License 2.0, read in the jherico mirror), [OpenHMD](https://github.com/OpenHMD/OpenHMD) (BSL-1.0), [P5 Glove USB Packet Format](https://web.archive.org/web/20051215112447/http://zzz.com.ru/zzz_original_site/roid/USB%20Packet%20Format.doc) (no license published), [PCSX2](https://github.com/PCSX2/pcsx2) (GPL-3.0-or-later), [pynia](https://github.com/kevinmershon/pynia) (MIT), [Scratchpad wiki](https://web.archive.org/web/20210729185426/https://scratchpad.fandom.com/wiki/P5_Glove:Specs) (CC BY-SA), [seewald.at](https://www.seewald.at/en/2009/07/ocz_neural_impulse_actuator__linux_driver) (no license published), [VRPN](https://github.com/vrpn/vrpn) (BSL-1.0), [weewx](https://github.com/weewx/weewx) (GPL-3.0) and [WiiBrew](https://wiibrew.org/) (no license published) as documentation. The OpenHMD and Monado code in the fork has its own entries.
- **HIDAPI** is compiled into the bundled SDL3.dll as SDL's HID layer and used under its BSD-style license. Copyright (c) 2010, Alan Ott, Signal 11 Software. Full license text in [LICENSE](LICENSE).
- **HidHide** is licensed under the MIT License. Copyright (c) 2020 Eric Korff de Gidts and 2021-2024 Benjamin Höglinger-Stelzer. PadForge carries the x64 setup and, for Windows on ARM, upstream's Microsoft-signed ARM64 driver package, both unmodified.
- **HIDMaestro** is licensed under the MIT License. Copyright (c) 2026 HIDMaestro Contributors.
- **hitboxer** is licensed under the MIT License. By valignatev. The SOCD-cleaning mode semantics reference. PadForge's state machine is original C#.
- **I-Force references**: the I-Force commands and reports behind the SDL fork's driver for USB and serial I-Force wheels and joysticks were read from [forcers](https://github.com/jeffintheusa/forcers) (no license published), [iforce-binary-driver](https://github.com/timschumi/iforce-binary-driver) (no license published), [iforce-feedback-wheel-driver-port](https://github.com/jsmolina/iforce-feedback-wheel-driver-port) (MIT license file, GPL-2.0-or-later source headers), [JUa9Win11Driver](https://github.com/spenc302/JUa9Win11Driver) (no license published), [linuxconsole](https://sourceforge.net/p/linuxconsole/code/) (GPL-2.0-or-later) and [Linux kernel](https://github.com/torvalds/linux) (GPL-2.0-or-later) as documentation. No code from them ships.
- **Icon sources**: the flame glyph is from [Material Design Icons](https://github.com/Templarian/MaterialDesign) (Apache-2.0, by Pictogrammers), the Extended joystick from [Jam Icons](https://jam-icons.com/) (MIT, Copyright (c) 2017-Present Michael Amprimo), and the Xbox and PlayStation icons from [SVG Repo](https://www.svgrepo.com/) (license per icon page).
- **iCUE SDK** (Corsair's SDK terms) and **Mystic Light SDK** (MSI's download names no terms): vendor libraries that ship unmodified inside the executable and light their makers' devices while the vendor's program runs.
- **InputPlumber** (GPL-3.0-or-later) documented handheld PC identity strings and vendor-report notes cross-checked for the hidden-button learner, and the lengths of a Steam Deck's tick and click haptics. Read as documentation only, no GPL code ships.
- **Instrument and Wii extension references**: the protocols behind the SDL fork's drivers for Wii Remote instrument and tablet extensions, Guitar Hero Live dongles, Rock Band 3 Pro instruments and PS3 peripherals were read from [AutoCalibrationRB](https://github.com/dynamix1337/AutoCalibrationRB) (no license published), [brandonw.net](https://brandonw.net/udraw/) (no license published), [Dolphin](https://github.com/dolphin-emu/dolphin) (GPL-2.0-or-later), [GHLtarUtility](https://github.com/ghlre/GHLtarUtility) (GPL-3.0), [GHLtarUtility](https://github.com/Sera486/GHLtarUtility) by Sera486 (GPL-3.0), [hid-ghlive-dkms](https://github.com/evilynux/hid-ghlive-dkms) (GPL-3.0), [JoypadOS](https://github.com/joypad-ai/joypad-os) (Apache-2.0), [Linux kernel](https://github.com/torvalds/linux) (GPL-2.0), [NintendoExtensionCtrl](https://github.com/dmadison/NintendoExtensionCtrl) (LGPL-3.0-or-later), [PlasticBand](https://github.com/TheNathannator/PlasticBand) (CC BY-SA 4.0 documentation), [raphnet.net](https://www.raphnet.net/divers/wii_graphics_tablets/index_en.php) (no license published), [rb3_keytar](https://github.com/nthmost/rb3_keytar) (MIT), [RB4InstrumentMapper](https://github.com/TheNathannator/RB4InstrumentMapper) (MIT), [RPCS3](https://github.com/RPCS3/rpcs3) (GPL-2.0), [Santroller](https://github.com/Santroller/Santroller) (GPL-3.0), [uDrawTablet](https://github.com/brandonlw/uDrawTablet) (no license published), [WiiBrew](https://wiibrew.org/) (no license published), [WiitarThing](https://github.com/Meowmaritus/WiitarThing) (MIT) and [xpad](https://github.com/paroj/xpad) by paroj (GPL-2.0-or-later) as documentation. No code from them ships.
- **Interhaptics** is distributed under the Wyvrn End User License Agreement (https://www.wyvrn.com/eula/). Copyright (c) 2025 Wyvrn. All rights reserved. The two files name Go Touch VR SAS, a Razer company, in their own version information. The Interhaptics haptic engine and its Razer provider turn controller rumble into Razer Sensa HD effects and ship unmodified inside the executable as `HAR.dll` and `Interhaptics.RazerProvider.dll`, the same pair every application embedding the public Core SDK redistributes.
- **iroh** (MIT OR Apache-2.0, Copyright 2025 N0, INC.) documented the relay protocol behind Remote Link's fallback lane, and **FlexInput** (MIT, Copyright (c) 2025 kvkuls) the design of reaching n0.computer's free public relays with it. No code from them ships.
- **jc2mouse** (MIT, by coffincolors), **joycon2cpp** (MIT, by Frano) and **joycon2mouse** (MIT, by moutella) documented the Joy-Con 2 optical mouse counters behind Mouse Motion X and Y. No code from them ships.
- **JoyShockMapper** and **GamepadMotionHelpers** are licensed under the MIT License. By JibbSmart (Julian Smart) and Electronicks. PadForge's winding-angle steering and player/world-space gyro conversions are C# ports. The Gyro Tilt gravity update is adapted from GamepadMotionHelpers.
- **Kaldi** and **OpenFst** (Apache-2.0), **OpenBLAS** and **CLAPACK** (BSD 3-Clause) are the speech decoder, transducer library and linear algebra libvosk is made of, linked statically into it. OpenBLAS is built on GotoBLAS2 (Copyright 2009, 2010 The University of Texas at Austin), which carries a notice of its own. CLAPACK is Fortran translated to C and links the f2c runtime (libf2c, Copyright 1990 - 1997 by AT&T, Lucent Technologies and Bellcore), which carries a notice of its own. Full texts in [LICENSE](LICENSE).
- **Keyboard screen references**: the libraries, frames and keys behind keyboard screens were read from Logitech's LCD and Arx Control SDKs and Mad Catz's S.T.R.I.K.E. 7 SDK (each under its maker's own terms, and the S.T.R.I.K.E. 7 SDK carries no license text), cross-checked against [logitech-lcd](https://github.com/henninglive/logitech-lcd) (MIT OR Apache-2.0), [dcspy](https://github.com/emcek/dcspy) (MIT, Copyright (c) 2019-2026 Michał Plichta), [foo_logitech_lcd](https://github.com/ectotropic/foo_logitech_lcd) (LGPL-2.1), [LogitechStuff](https://github.com/exp111/LogitechStuff) and [ArxWidgetManager](https://github.com/Roemer/ArxWidgetManager) (no license published), Linux's [hid-lg-g15](https://github.com/torvalds/linux/blob/master/drivers/hid/hid-lg-g15.c) driver (GPL-2.0-or-later), [libg15](https://github.com/vividnightmare/libg15), [G15Interface](https://github.com/madscientist42/G15Interface) and [lcdproc](https://github.com/lcdproc/lcdproc) (GPL-2.0), [gnome15](https://github.com/achilleas-k/gnome15) (GPL-3.0) and [G19USB](https://github.com/MagicMau/G19USB) (Apache-2.0). PadForge loads Logitech Gaming Software's libraries and the Strike7API.dll the user downloads or chooses. Read as documentation only, no code ships.
- **Klingon and Sindarin references**: the words of the Klingon and Sindarin translations were checked against [klingon-assistant-data](https://github.com/De7vID/klingon-assistant-data) (Apache-2.0), the dictionary behind boQwI', and [Eldamo](https://github.com/pfstrack/eldamo) (data CC BY 4.0, code MIT), Paul Strack's Elvish lexicon. Dictionary data only, none of it ships.
- **Kodi** (GPL-2.0-or-later) documented the fullscreen video controls in its joystick keymap, behind the Media Remote starter profile. Read as documentation only, no GPL code ships.
- **Lenovo Legion Toolkit** (GPL-3.0) documented the Lenovo WMI utility-event class the handheld hidden-button learner subscribes to and the elevated IPC server pattern behind external profile control. Read as documentation only, no GPL code ships.
- **libinput** is licensed under the MIT License. Copyright (c) Simon Thum, Kristian Høgsberg, Intel Corporation, Benjamin Franzke, Collabora, Ltd., Jonas Ådahl, Red Hat, Inc. PadForge's trackpad pointer acceleration curve is a C# port of `touchpad_accel_profile_linear` from `src/filter-touchpad.c`.
- **libusb** is licensed under the LGPL-2.1-or-later. Copyright (c) 2001 Johannes Erdfelt, 2007-2009 Daniel Drake, 2010-2012 Peter Stuge, 2008-2016 Nathan Hjelm, 2009-2013 Pete Batard, 2009-2013 Ludovic Rousseau, 2010-2012 Michael Plante, 2011-2013 Hans de Goede, 2012-2013 Martin Pieuchot, 2012-2013 Toby Gray and 2013-2018 Chris Dickens, with the other contributors its AUTHORS file lists. PadForge bundles the unmodified `libusb-1.0.dll` inside the single-file executable. The self-extractor unpacks it at runtime, and replacing it means rebuilding from source. Source: [github.com/libusb/libusb](https://github.com/libusb/libusb). Full license text in [LICENSE](LICENSE).
- **libwdi** (LGPL-3.0-or-later, by Pete Batard) documented the one-INF-per-device packaging and the device listing behind the automatic WinUSB binding. Read as documentation only, no code ships.
- **Lighting references**: report frames, key names and program names for the direct lighting families, read from SignalRGB's plugins and SRGBmods' plugins (no license published, facts only), qmk-plugins (GPL-2.0), uchroma (LGPL-3.0), Polychromatic (GPL-3.0), ckb-next (GPL-2.0), libratbag (MIT), tuxedo-drivers and vial-qmk (GPL-2.0-or-later), ite8291r3-ctl (GPL-2.0), libcmmk (LGPL-3.0), Eruption (GPL-3.0-or-later), roccat-vulcan-api-rs, cherryrgb-rs and node-lib (MIT), wooting-rgb-sdk and asusctl (MPL-2.0), g-helper, Lenovo Legion Toolkit and its LenovoLegionToolkit-Team continuation, L5P-Keyboard-RGB, OmenMon, Kaleidoscope and Dygma's fork of it, Bazecor, mouse_m908 and Nexus-Manager (GPL-3.0), legion-spectrum-control, alienfx-tools, msi-perkeyrgb, Aurora, Colore, cooler_master_sdk, BlinkyTape_Arduino, LuxaforOnAir, elgatosf/cli, OpenRGB.NET, Razer's CSDK_ChromaModSample, WyvrnChroma and Annemone (MIT), RGB.NET (LGPL-2.1), mystic-light-sdk and Blink1Control2 (Apache-2.0), blink1-tool (CC BY-SA 4.0), python-elgato-streamdeck (permissive), stb_image_write (public domain or MIT) and hidapi (BSD-3-Clause).
- **Linux kernel** drivers (GPL-2.0-or-later) documented the DualShock 3, Navigation, Move, DualSense and Steam Deck report details, the PID force-feedback conventions, the ACPI WMI block layout PadForge reads, the report descriptor parsing (hid-core) it reads keyboard and mouse models by and the keyboard and mouse reports it reads by itself (hid-core, hid-input, usbmouse). Read as documentation only, no GPL code ships.
- **linuxmotehook** (Apache-2.0) and **WiimoteHook** (closed source, read through its documentation) documented the Wii Remote hold-orientation presets the Grip setting mirrors. No code from them ships.
- **Logitech LIGHTSYNC** engine entry points and calling convention were read from [Artemis.Plugins](https://github.com/Artemis-RGB/Artemis.Plugins) (PolyForm Noncommercial 1.0.0), [Aurora](https://github.com/Aurora-RGB/Aurora) (MIT), [LogiLed2Corsair](https://github.com/VRocker/LogiLed2Corsair) (MIT), [Logitech-LED](https://github.com/sidewinder94/Logitech-LED) (GPL-2.0), [logitech-led-sdk-rs](https://github.com/nathaniel-daniel/logitech-led-sdk-rs) (MIT OR Apache-2.0) and [RGB.NET](https://github.com/DarthAffe/RGB.NET) (LGPL-2.1) as documentation. PadForge loads G HUB's own engine at run time and ships no Logitech binary and no code from these projects.
- **MCP C# SDK** (ModelContextProtocol.Core 2.4.0) is licensed under the Apache License 2.0, with contributions made before the project's relicensing under the MIT License. Copyright (c) 2024-2026 Model Context Protocol a Series of LF Projects, LLC. It descends from mcpdotnet, MIT, Copyright (c) 2024 Peder Holdgaard Pedersen. It ships unmodified inside the executable. Full notice in [LICENSE](LICENSE).
- **Menu references**: the On-Screen Keyboard's Wheel layout and its first three character sets follow [daisywheeljs](https://github.com/likethemammal/daisywheeljs) (MIT, Copyright (c) 2014 Christopher J. Dolphin), and the stick deflections that engage and release a radial menu's selection follow [sc-controller](https://github.com/kozec/sc-controller) (GPL-2.0). No GPL code ships.
- **Microsoft GameInput's SDK loader** is licensed under MIT. Copyright (c) Microsoft Corporation. The SDL fork links the loader from Microsoft.GameInput 3.5.270. The Microsoft runtime is installed separately. Its binaries are not bundled with PadForge. Full loader notice in [LICENSE](LICENSE).
- **Microsoft Visual C++ Runtime**: SDL3.dll needs the C++ runtime, so the x64 build carries msvcp140.dll, vcruntime140.dll and vcruntime140_1.dll and the ARM64 build msvcp140.dll and vcruntime140.dll, version 14.51.36247.0, redistributed unmodified under the Microsoft Visual Studio license terms.
- **Microsoft.Extensions abstractions**: Microsoft.Extensions.AI.Abstractions 10.11.0, Microsoft.Extensions.Logging.Abstractions 10.0.14 and Microsoft.Extensions.DependencyInjection.Abstractions 10.0.14 are licensed under the MIT License. Copyright (c) .NET Foundation (AI.Abstractions) and Copyright (c) .NET Foundation and Contributors (Logging.Abstractions and DependencyInjection.Abstractions). They arrive with the MCP C# SDK and ship unmodified inside the executable.
- **MinGW-w64 runtime**: `libgcc_s_seh-1.dll` and `libstdc++-6.dll` are the GNU Compiler Collection runtime libraries (GPL-3.0-or-later with the GCC Runtime Library Exception 3.1, Copyright (C) Free Software Foundation, Inc., both texts published at https://www.gnu.org/licenses/), and `libwinpthread-1.dll` is the mingw-w64 winpthreads library (MIT, Copyright (c) 2011 mingw-w64 project, with parts derived from Lockless Inc.'s Posix Threads library for Microsoft Windows under the BSD 3-Clause License). They arrive with the Vosk package as the native runtime libvosk needs and ship unmodified inside the x64 executable. The ARM64 `libvosk.dll` is built with llvm-mingw and carries its runtime inside itself: the mingw-w64 runtime and winpthreads, and LLVM's libc++, libunwind and compiler-rt (Apache-2.0 with LLVM Exceptions).
- **Monado** is licensed under the Boost Software License 1.0. Copyright 2021 Jan Schmidt. The SDL fork's Windows Mixed Reality configuration key comes from Monado's `wmr_config_key.h` and ships inside `SDL3.dll`. Full license text in [LICENSE](LICENSE).
- **Mouse artwork** in the Keyboard + Mouse visualization is from Zergatul.Obs.InputOverlay, licensed under the MIT License. Copyright (c) 2021 Igor Budzhak.
- **Mumble** (BSD-3-Clause) documented the Logitech G-key SDK library search order and shutdown lifecycle, read alongside LogitechGkeyLib.h from the SDK itself, which defines the event word. PadForge loads the library Logitech Gaming Software installs at run time and ships no Logitech binary and no code from these projects.
- **NAudio** is licensed under the MIT License. Copyright 2020 Mark Heath. By Mark Heath and contributors. WASAPI loopback capture for the controller-audio mirror and the audio-bass trigger rumble. Its NAudio.Midi package, which PadForge does not ship, was also read as documentation for the legacy MIDI API's WinMM declarations and port sequences, for the rule that a Note On with velocity 0 is a Note Off, and for the on/off controllers such as sustain.
- **Nefarius.Utilities.DeviceManagement** is licensed under the MIT License. Copyright (c) 2022 Benjamin Höglinger-Stelzer. Driver-store installation, device class filters, and USB hub port cycling for the DualShock 3 driver setup and for releasing a hidden USB controller.
- **nefcon** is licensed under the MIT License. Copyright (c) 2022-2025 Nefarius Software Solutions e.U. The ARM64 console build of nefcon 1.20.0 ships unmodified inside the executable and installs the HidHide driver on Windows on ARM, the way HidHide's own setup does. It links Argh! (BSD 3-Clause, Copyright (c) 2016, Adi Shavit), colorwin (MIT, Copyright (c) 2016 Jeff Rebacz), easyloggingpp (MIT, Copyright (c) 2012-present @abumq (Majid Q.)), Microsoft Detours (MIT, Copyright (c) Microsoft Corporation), scope_guard (Unlicense), the Windows Implementation Libraries (MIT, Copyright (c) Microsoft Corporation) and neflib (MIT, Copyright (c) 2024 Benjamin Höglinger-Stelzer).
- **.NET** is licensed under the MIT License. Copyright (c) .NET Foundation and Contributors. The runtime, class libraries and WPF ship self-contained inside the executable.
- **Nintendo_Switch_Reverse_Engineering** by dekuNukem and **switch2_controller_research** by ndeadly publish no license. Their Joy-Con, Pro Controller and Switch 2 controller notes were read as facts only, no code copied.
- **nipplejs** is licensed under the MIT License. Copyright (c) 2014 Yoann Moinet. The Web Controller's touch joystick.
- **Novint Falcon references**: the library calls, feels and game forces behind Novint Falcon support were read from Force Dimension's SDK (its dhdc.h header, documentation and multithread example, under a license that allows use and grants no right to redistribute), with the Joystick feel from Cyclops-11B's [FalconJoystick](https://github.com/Cyclops-11B/FalconJoystick) and the Aim feel and rumble from [FalconJoyForce](https://github.com/Cyclops-11B/FalconJoyForce1.0) (neither publishes a license), checked against [CHAI3D](https://github.com/chai3d/chai3d) (BSD 3-Clause) and [libnifalcon](https://github.com/libnifalcon/libnifalcon) (BSD, Copyright 2007-2016 The libnifalcon Project). PadForge loads the Force Dimension library the user installs. Read as documentation only, no code ships.
- **obs-browser** (GPL-2.0-or-later) documented that OBS's browser cancels a page whose certificate it does not trust, which is why the controller picture page for an OBS browser source is served on the plain address. Read as documentation only, no GPL code ships.
- **OpenHMD** is licensed under the Boost Software License 1.0. Copyright 2013 Fredrik Hultin, Copyright 2013 Jakob Bornecrantz. The SDL fork's Rift DK1 sensor fusion is a port of OpenHMD's `fusion.c` and ships inside `SDL3.dll`. Full license text in [LICENSE](LICENSE).
- **OpenRGB** (GPL-2.0-or-later): detection rules, report frames, LED tables and key layouts for the lighting families PadForge drives directly, ported and generated from OpenRGB at commit a4d6ce27, with DualSense and DualShock 4 lightbar bytes and the Logitech HID++ 0x8070 lighting frames.
- **OpenTabletDriver** (LGPL-3.0) documented the elevated update-verb pattern behind the in-app updater's helper. Read as documentation only, no LGPL code ships.
- **opentrack** (ISC) documented the UDP tracker datagram and the FreeTrack 2.0 shared-memory layout behind head tracking. No code from it ships.
- **OpenVR** is licensed under the BSD 3-Clause License. Copyright (c) 2015, Valve Corporation. PadForge compiles the C# client binding (openvr_api.cs) for reading VR headsets and motion controllers as input sources. The native openvr_api.dll is not distributed and loads from your own SteamVR install. Full license text in [LICENSE](LICENSE).
- **OpenXInput**: upstream's LICENSE file is a Microsoft trademark disclaimer, and the sources that build the `xinput1_4.dll` PadForge ships carry no license grant. Upstream's devobj stub, a separate library that PadForge does not ship, is GPL-3.0-or-later. Redistributed as-is under the same terms as upstream.
- **OpenXR-SDK** (Apache-2.0) and **VirtualDesktop-OpenXR** (MIT) documented the runtime negotiation interface, structure layout, registry keys and performance-counter time conversion behind headset and motion controller input. PadForge talks to the runtime installed on your own machine and ships no Khronos binary and no code from these projects.
- **Original codebase** forked from [x360ce](https://github.com/x360ce/x360ce) (LGPL-3.0-or-later). Copyright (C) 2002-2010 Racer_S, Copyright (C) 2010-2013 Robert Krawczyk, Copyright (c) 2018 TocaEdit, Copyright (c) 2021 Jocys.com. Full license text in [LICENSE](LICENSE).
- **pcsc-sharp** is licensed under the BSD 2-Clause License. Copyright (c) 2007-2024 Daniel Mueller. PadForge's WinSCard signatures and the reader-monitoring call sequence behind NFC tag input are taken from it. Full license text in [LICENSE](LICENSE).
- **Peripheral output references**: the Logitech HID++ haptic, lighting, pairing and battery frames were read from [Solaar](https://github.com/pwr-Solaar/Solaar) (GPL-2.0-or-later), [libratbag](https://github.com/libratbag/libratbag) (MIT, Red Hat, Inc. and David Herrmann), [LiveHaptics](https://github.com/Paul00O/LiveHaptics) (no license published), [OpenLogi](https://github.com/AprilNEA/OpenLogi) (0BSD for its openlogi-hidpp crate, Lukas Schulte Pelkum, and MIT OR Apache-2.0 for the rest, AprilNEA), the [OpenLogi docs](https://openlogi.org/hidpp/features/x19b0-haptic-feedback) (no license published), [keyleds](https://github.com/keyleds/keyleds) (GPL-3.0-or-later), [g810-led](https://github.com/MatMoul/g810-led) and its captures in [g810-led-resources](https://github.com/MatMoul/g810-led-resources) (both GPL-3.0, MatMoul), [rigdeck](https://github.com/gabriellaines/rigdeck) (GPL-3.0-or-later), [OpenGHub](https://github.com/Slyvan25/OpenGHub) (MIT, Silvan Paul) and [g915x-heatmap](https://github.com/TheMorpheus407/g915x-heatmap) (MIT, The Morpheus), with notes from [OpenRGB-Fixed](https://github.com/kylejduan/OpenRGB-Fixed) (GPL-2.0-or-later) and [HaloDaemon-plugins](https://github.com/TimP4w/HaloDaemon-plugins) (several licenses, one for each plugin). The Razer product IDs and lighting reports were read from [OpenRazer](https://github.com/openrazer/openrazer) (GPL-2.0-or-later) and [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB) (GPL-2.0-or-later), and checked against [uncoil](https://github.com/justinthevoid/uncoil) (GPL-3.0-or-later), [OpenSynapse](https://github.com/A1mAssist/OpenSynapse) (AGPL-3.0-only since November 7, 2026, MIT when PadForge read it), [openrazer-win](https://github.com/Ar4ikov/openrazer-win) (GPL-2.0-or-later), [sanshoku](https://github.com/ushineko/sanshoku) (MIT, ushineko), [razer_test](https://github.com/z3ntu/razer_test) (GPL-3.0-or-later, Luca Weiss) and [razer-life](https://github.com/thesmilingsloth/razer-life) (GPL-2.0-or-later). The lock those tools share was read from OpenRGB, uncoil, [Aurora](https://github.com/Aurora-RGB/Aurora) (MIT) and [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0). The SteelSeries product IDs and lighting reports were read from OpenRGB and [rivalcfg](https://github.com/flozz/rivalcfg) (WTFPL), and checked against [SignalRGB's plugins](https://gitlab.com/signalrgb/signal-plugins) (no license published), [Aerox_5](https://github.com/LennardKittner/Aerox_5) (MIT, Lennard Kittner), [apex-3-tkl](https://github.com/gorkemgun/apex-3-tkl) (MIT, gorkemgun), [ApexCtl](https://github.com/tuxmark5/ApexCtl) (LGPL-3.0), [SteelSeriesControl](https://github.com/Kira-PH/SteelSeriesControl) (GPL-3.0), [rival310-re](https://github.com/FFY00/rival310-re) (LGPL-3.0) and a capture in [Cricetus-Imperator](https://github.com/DerMaista/Cricetus-Imperator) (MIT, Der Maista), with the size of Windows' input report queue from [Wine](https://gitlab.winehq.org/wine/wine) (LGPL-2.1-or-later). The HID LampArray reports were read from the USB-IF HID Usage Tables, Microsoft's Dynamic Lighting documentation and its [ArduinoHidForWindows](https://github.com/microsoft/ArduinoHidForWindows) and [RP2040MacropadHidSample](https://github.com/microsoft/RP2040MacropadHidSample) samples (both MIT, Microsoft Corporation), and checked against [lampctl](https://github.com/mrp2003/lampctl) (MIT OR Apache-2.0, mrp2003), [hid-rgb-ctl](https://github.com/xz-dev/hid-rgb-ctl) (MIT, Xiangzhe), [keybackcon](https://github.com/Soluciones-Alexendros/keybackcon) (MIT, Alexendros), [mistel-lights](https://github.com/h3ct0rjs/mistel-lights) (MIT, Hector Fabio Jimenez S), [acer-predator-helios-rgb](https://github.com/TensorRaya/acer-predator-helios-rgb) (GPL-2.0-only), [CaYaLight](https://github.com/CaYatur/CaYaLight) (MIT, Çağan Turgut), [crosrgbkblight](https://github.com/coolstar/crosrgbkblight) (no license published), [hp-omen-35l-rgb](https://github.com/daives01/hp-omen-35l-rgb) (MIT, Daniel Ives), [mac-dynamic-lighting](https://github.com/ondrejbohac/mac-dynamic-lighting) (MIT, Ondřej Boháč), [aura-loq](https://github.com/lacina-dev/aura-loq) (MIT, Robert Lacina) and [Apex3TklDynamicLighting](https://github.com/BlastCode78/Apex3TklDynamicLighting) (MIT, Francesco). The iFeel buzz report was read from [iFeel](https://github.com/mgrdcm/iFeel) (no license published, Dan Moore), the [Linux iFeel driver](http://tactile.sourceforge.net/) (GPL-2.0-or-later, Josh Bobruk) and [Logitech-iFeel-Vibration-POC](https://github.com/Krutonium/Logitech-iFeel-Vibration-POC) (no license published), with a descriptor rule from the [Linux kernel](https://github.com/torvalds/linux) (GPL-2.0-or-later for hid-core.c) and the strength scale from Logitech's MouseWare 9.80 driver. The tactile and color handlers were read from the [GameSense SDK](https://github.com/SteelSeries/gamesense-sdk) (no license published). All of it as documentation. No code from them ships.
- **PortMidi** (MIT, Copyright (c) 1999-2000 Ross Bencina and Phil Burk, Copyright (c) 2001-2009 Roger B. Dannenberg) and **RtMidi** (MIT-style RtMidi license, Copyright (c) 2003-2023 Gary P. Scavone) documented the WinMM call sequences behind the legacy MIDI API: opening a port, sending to it and closing it. No code from them ships.
- **Profile import references**: the reWASD profile format was read from hcn1z1's [shunt](https://github.com/hcn1z1/shunt) schema dump (MIT by its README, which ships no license file), DatMoshu's [reWASD-Powertools](https://github.com/DatMoshu/Claude-Code-reWASD-Powertools) docs (MIT) and [reWASD's help](https://help.rewasd.com/) (no license published), the DS4Windows profile format from Schmaldeo's [DS4Windows fork](https://github.com/schmaldeo/DS4Windows) (GPL-3.0-or-later, Copyright (C) 2023 Travis Nickles), and the DSX profile format from the profiles in winkywong1998's [DSX-profile-share](https://github.com/winkywong1998/DSX-profile-share) (no license published), RAIZ-Zzz's [DualSense project](https://github.com/RAIZ-Zzz/Experience-Your-DualSense-Controller-in-ANY-Video-Games) (MIT, Copyright (c) 2026 YH Z) and the Mod System of [DSX](https://github.com/Paliverse/DSX) by Paliverse (Apache-2.0, Copyright 2022-2026 Paliverse). PadForge reads the files a user gives it, and no code from any of them ships.
- **Program signer references**: the signer PadForge names for a program that asks Automation for access, and for a plugin, is checked in the steps of [System Informer](https://github.com/winsiderss/systeminformer)'s phlib/verify.c (MIT, Copyright (c) 2022 Winsider Seminars & Solutions, Inc.) and [PowerShell](https://github.com/PowerShell/PowerShell)'s Authenticode.cs (MIT, Copyright (c) Microsoft Corporation). Read as documentation only, no code ships.
- **protobuf-net** is licensed under the Apache License 2.0. Copyright 2008 onwards Marc Gravell. Protocol Buffers serializer SteamKit2 uses for the Steam wire protocol. Full license text in [LICENSE](LICENSE).
- **psmoveapi** is licensed under the BSD 2-Clause License. Copyright (c) 2011, 2012 Thomas Perl. Reference for the PlayStation Move report layouts, sensor calibration decode, LED pacing, calibration caching and the EXT accessory handshake behind the Sharp Shooter and Racing Wheel, cross-checked against the [moveonpc](https://github.com/nitsch/moveonpc/wiki) wiki, which publishes no license. PadForge's implementation is original C#.
- **$Q Recognizer** is licensed under the BSD 3-Clause License. Copyright (c) 2018-2019, Nathan Magrofuoco, Jacob O. Wobbrock, Radu-Daniel Vatavu, and Lisa Anthony. The touchpad shape-matcher in PadForge.Engine.Touchpad.ShapeRecognizer is a C# re-derivation of the canonical JavaScript reference at depts.washington.edu/acelab/proj/dollar/qdollar.js.
- **QMK Firmware** and [Keychron's QMK fork](https://github.com/Keychron/qmk_firmware) are licensed under the GNU General Public License v2.0 or later. The key positions and base-layer keys of the keyboards the Keyboard + Mouse preview draws are generated from their layout data by tools/gen_kbm_layouts.py, the keys of keyboards flashed with SignalRGB's firmware from their LED lists, layouts and default keymaps by tools/gen_plugin_key_tables.py, and LICENSE carries the full GPL-2.0 text.
- **QR-Code-generator** is licensed under the MIT License. Copyright (c) Project Nayuki. The QR encoder for the Web Controller's addresses is a C# port of its reference implementation.
- **Racing telemetry references**: the shared-memory and UDP layouts behind Game Telemetry and the wheel RPM shift LEDs were read from assettocorsasharedmemory (MIT, Copyright (c) 2016 Mathias Djärv, whose static-page struct prefix the RPM lights' Assetto Corsa reader reproduces), CMTelemetry (no license published), CrewChiefV4 (MIT, Copyright (c) 2019-2024 Britton IT Ltd), dirt-rally-telemetry-dashboard (MIT), ets2-telemetry-udp (MIT), f1-24-udp (MIT), fh6-tel (MIT), forza-data-web (Apache-2.0), forza-telemetry (MIT), Forza-Telemetry-Splitter (MIT), InSim.NET (LGPL-2.1), irsdkSharp (MIT), IRSDKSharper (GPL-3.0), out-gauge-cluster (Apache-2.0), PCars2UdpNet (MIT), project-cars-2-udp (MIT), pyirsdk (MIT), r3e-api (Unlicense), rF2SharedMemoryMapPlugin (GPL-3.0), rFactorSharedMemoryMap (GPL-2.0), rust_ams2_sharedmem (no license published), scs-sdk-plugin (MIT), simapi (LGPL-3.0), tm-bt-led (MIT) and vAzhureRacingHub (GPL-3.0). Apart from that struct prefix, the readers are original C#, and no GPL or LGPL code ships.
- **RawInputDemo** (MIT, Copyright (c) 2020 Dimitriy Ryazantcev): how a keyboard's Raw Input records are read was checked against its keyboard handler: an overrun and a record with no key code are no key, and the On-Screen Keyboard sets the break bit on a make code. No code from it ships.
- **Razer Chroma** framing was corroborated against [Colore](https://github.com/chroma-sdk/Colore) (MIT, by Adam Hellberg and Brandon Scott) as documentation. No code from it ships.
- **Remote Play references**: how Remote Play sends the picture and the sound, takes input and connects was read from [Android](https://github.com/aosp-mirror/platform_frameworks_base) (Apache-2.0), [AutoHotkey](https://github.com/AutoHotkey/AutoHotkey) (GPL-2.0-or-later), [BoringSSL](https://github.com/google/boringssl) (Apache-2.0), [Chromium](https://github.com/chromium/chromium) (BSD-3-Clause), [displayrecorder](https://github.com/robmikh/displayrecorder) (MIT), [FFmpeg](https://github.com/FFmpeg/FFmpeg) (LGPL-2.1-or-later), [FingerprintJS](https://github.com/fingerprintjs/fingerprintjs) (MIT), [Firefox](https://github.com/mozilla-firefox/firefox) (MPL-2.0) and its nICEr (BSD-3-Clause), [Input Leap](https://github.com/input-leap/input-leap) (GPL-2.0), [Intel Media Driver](https://github.com/intel/media-driver) (MIT), [libdatachannel](https://github.com/paullouisageneau/libdatachannel) (MPL-2.0), [libinput](https://gitlab.freedesktop.org/libinput/libinput) (MIT), [libjuice](https://github.com/paullouisageneau/libjuice) (MPL-2.0), [libpeer](https://github.com/sepfy/libpeer) (MIT), [libsrtp](https://github.com/cisco/libsrtp) (BSD-3-Clause), [libwebrtc](https://webrtc.googlesource.com/src) (BSD-3-Clause), [Mesa](https://gitlab.freedesktop.org/mesa/mesa) (MIT), [Moonlight](https://github.com/moonlight-stream/moonlight-qt) (GPL-3.0), [noVNC](https://github.com/novnc/noVNC) (MPL-2.0), [OBS Studio](https://github.com/obsproject/obs-studio) (GPL-2.0-or-later), [Pion Interceptor](https://github.com/pion/interceptor) (MIT), [QEMU](https://gitlab.com/qemu-project/qemu) (GPL-2.0), [ReactOS](https://github.com/reactos/reactos) (GPL-2.0), [Selkies](https://github.com/selkies-project/selkies) (MPL-2.0), [SharpSRTP](https://github.com/jimm98y/SharpSRTP) (MIT), [spice-gtk](https://gitlab.freedesktop.org/spice/spice-gtk) (LGPL-2.1-or-later), [Sunshine](https://github.com/LizardByte/Sunshine) (GPL-3.0), [WebKit](https://github.com/WebKit/WebKit) (BSD-2-Clause) and [ZeroTier](https://github.com/zerotier/ZeroTierOne) (MPL-2.0) as documentation. No code from them ships.
- **RetroArch** (GPL-3.0-or-later): a custom web pad keeps each cluster's distance from the nearer edge of a wider screen, as RetroArch's overlays move their two halves, and the Touch Controller's touch rules follow its overlay: a hit area wider than the drawing, a held press that keeps a wider reach, the D-pad's diagonal sensitivity and a stick's full throw at its edge. Read as documentation only, no GPL code ships.
- **Ring-Con references**: the Ring-Con start and stop sequences behind the SDL fork's Switch driver and the strain scale PadForge reads were read from [demo-of-ring-con-with-web-hid](https://github.com/mascii/demo-of-ring-con-with-web-hid) (no license published), [Eden](https://git.eden-emu.dev/eden-emu/eden) (GPL-3.0-or-later), [joy](https://github.com/Yamakaky/joy) by Yamakaky (MIT), [joy-con-webhid](https://github.com/tomayac/joy-con-webhid) (Apache-2.0), [Nintendo_Switch_Reverse_Engineering](https://github.com/dekuNukem/Nintendo_Switch_Reverse_Engineering) (no license published), [osc-ringcon](https://github.com/nil-vr/osc-ringcon) (MIT), [Ringcon-Driver](https://github.com/ringrunnermg/Ringcon-Driver) (MIT) and [RingconProtocolDebug](https://github.com/nobu-e758/RingconProtocolDebug) (Apache-2.0) as documentation. No code from them ships.
- **RivaTuner references**: the overlays PadForge shows through RivaTuner Statistics Server write the RTSSSharedMemoryV2 layout of the RivaTuner SDK's RTSSSharedMemory.h (no license published), as [CapFrameX](https://github.com/CXWorld/CapFrameX)'s RTSSCoreControl.cpp (MIT, Copyright (c) 2018-2026 DevTechProfile) and [RTSSSharedMemoryNET](https://github.com/spencerhakim/RTSSSharedMemoryNET)'s OSD.cpp (LGPL-3.0, Copyright (c) Spencer Hakim 2014) write it, and as [Handheld Companion](https://github.com/Valkirie/HandheldCompanion) and [steam-deck-tools](https://github.com/ayufan/steam-deck-tools) (CC BY-NC-SA 4.0) drive it. Read as documentation only, no code ships.
- **Screen Color references**: the capture behind Screen Color lighting was read from [Prismatik](https://github.com/psieg/Lightpack) (GPL-2.0-or-later), AlkaidLab's [foundation-sunshine](https://github.com/AlkaidLab/foundation-sunshine) fork of Sunshine (GPL-3.0), [ScreenCapture.NET](https://github.com/DarthAffe/ScreenCapture.NET) (LGPL-2.1), [RazerAmbilight](https://github.com/nicojeske/RazerAmbilight) (MIT, Copyright (c) 2020 Nico Jeske), [OpenRGBEffectsPlugin](https://gitlab.com/OpenRGBDevelopers/OpenRGBEffectsPlugin) (GPL-2.0-or-later), [Aurora](https://github.com/Aurora-RGB/Aurora) (MIT, Copyright (c) 2016 Anton Pupkov) and [alienfx-tools](https://github.com/T-Troll/alienfx-tools) (MIT, Copyright (c) 2020 Rik Lain). Read as documentation only, no GPL code ships.
- **SDL3** is licensed under the [zlib License](https://github.com/libsdl-org/SDL/blob/main/LICENSE.txt). Copyright (C) 1997-2026 Sam Lantinga.
- **SDL_GameControllerDB** is licensed under the zlib License. Copyright (C) 1997-2025 Sam Lantinga. PadForge's bundled `gamecontrollerdb_padforge.txt` extends it and keeps the source citation in its header.
- **Serial controller references**: the protocols behind the SDL fork's serial drivers for six-axis controllers, gamepads, flight sticks, RC transmitters, flight panels and ergometers were read from [Async.fi](https://past.async.fi/2012/03/kettler-ergometer-serial-protocol/) (no license published), [hidsporb](https://sourceforge.net/projects/hidsporb/) (no license published), [JoypadOS](https://github.com/joypad-ai/joypad-os) (Apache-2.0), [KettlerBLE](https://github.com/hb9tvk/KettlerBLE) (MIT per its readme, no license file), [kettlerUSB2BLE](https://github.com/bbashinskiy/kettlerUSB2BLE) (MIT), [libsball](https://github.com/aughey/mpv) by John E. Stone (4-clause BSD-style license, read in the copy aughey/mpv carries), [linuxconsole](https://sourceforge.net/p/linuxconsole/code/) (GPL-2.0-or-later), [Linux kernel](https://github.com/torvalds/linux) (GPL-2.0), [spacenavd](https://github.com/FreeSpacenav/spacenavd) (GPL-3.0-or-later), [vJoySerialFeeder](https://github.com/Cleric-K/vJoySerialFeeder) (GPL-3.0), [VRInsight-Xplane-Interface](https://github.com/jmpEA31/VRInsight-Xplane-Interface) (MIT), [vrinsight-cdu-ii-msfs-driver](https://github.com/callebstrom/vrinsight-cdu-ii-msfs-driver) (MIT), [VRPN](https://github.com/vrpn/vrpn) (BSL-1.0), [xf86-input-magellan](https://github.com/freedesktop-unofficial-mirror/xorg__driver__xf86-input-magellan) (MIT/X11), [xf86-input-spaceorb](https://github.com/freedesktop-unofficial-mirror/xorg__driver__xf86-input-spaceorb) (MIT/X11) and [XPComboTest](https://github.com/xprezzo-marco/XPComboTest) (MIT) as documentation. No code from them ships.
- **SInput references**: the reports behind SInput pad support and the SInput persona were read from Hand Held Legend's [SINPUT-LIB-HID](https://github.com/HandHeldLegend/SINPUT-LIB-HID) (MIT-0, Copyright (c) 2026 Hand Held Legend, LLC), [HOJA-LIB-RP2040](https://github.com/HandHeldLegend/HOJA-LIB-RP2040) (CC BY-NC-SA 3.0, Hand Held Legend) and [OpenPuck](https://github.com/safijari/OpenPuck)'s SInput mode (AGPL-3.0). Read as documentation only, no code ships.
- **SIPSorcery** is licensed under the BSD 3-Clause License with the additional use restriction in section 2 of its license. Copyright (c) 2006–2026 Aaron Clauson. PadForge's STUN client vendors its message layout, magic cookie and XOR-MAPPED-ADDRESS decode (STUNHeader.cs, STUNMessage.cs, STUNXORAddressAttribute.cs). Full license text, with section 2, in [LICENSE](LICENSE).
- **SpaceMouse references**: the 3Dconnexion report layout, device table and axis scale were read from [hid.spacemouse](https://github.com/microdee/hid.spacemouse) (MIT, by David Mórász), [PySpaceMouse](https://github.com/JakubAndrysek/PySpaceMouse) (MIT, by johnhw and Kuba Andrýsek), [spacemouse](https://github.com/AndunHH/spacemouse) by AndunHH (CC BY-NC-SA 4.0) and [spacenavd](https://github.com/FreeSpacenav/spacenavd) (GPL-3.0-or-later) as documentation. No code from them ships.
- **Special K** (GPL-3.0-or-later) documented the Bluetooth link drop by host IOCTL, the hidden XInput power-off and capabilities ordinals, and DualSense trigger-vibration defaults. Read as documentation only, no GPL code ships.
- **Specialty USB device references**: the protocols behind the SDL fork's drivers for the Intel Wireless Series base station, the Xbox 360 Big Button receiver, the CH Products Multi-Function Panel, the Ergodex DX1, the TrackIR 2 and 3 and Tacx trainer head units were read from [antifier](https://github.com/john-38787364/antifier) (MIT), [chmfp](https://sourceforge.net/projects/chmfp/) (GPL-3.0-or-later), [dx1-studio](https://github.com/TempestTpot/dx1-studio) (GPL-3.0), [ergodex-dx1-linux](https://github.com/sheppoor/ergodex-dx1-linux) (GPL-3.0), [fortius_1942](https://www.spinics.net/lists/linux-usb/msg15908.html), a Linux driver posted to the linux-usb list (GPL-2.0-or-later), [FortiusANT](https://github.com/WouterJD/FortiusANT) (GPL-3.0), [intel-wings](http://intel-wings.sourceforge.net/) (GPL-2.0), [JoypadOS](https://github.com/joypad-ai/joypad-os) (Apache-2.0), [linuxtrack](https://github.com/uglyDwarf/linuxtrack) (MIT), [t19xx_usb](https://github.com/switchabl/t19xx_usb) (GPL-3.0), [ttyT1941](https://github.com/totalreverse/ttyT1941) by totalreverse (GPL-3.0, with a wiki that publishes no license) and [xbox360bb](https://github.com/micolous/xbox360bb) (GPL-2.0-or-later) as documentation. No code from them ships.
- **Steam Controller 2026 PCM haptics** drew on [sc2ds](https://github.com/ga2mer/sc2ds) (no license published), [steam-controller-live-haptics](https://github.com/FamBoy32-dev/steam-controller-live-haptics) (MIT), [steam-controller-stuff](https://github.com/iczero/steam-controller-stuff) (MIT), [SteamHapticsPlayer](https://github.com/Pixel1011/SteamHapticsPlayer) and [TritonLib](https://github.com/Pixel1011/TritonLib) (both Apache-2.0, by Pixel1011) as documentation. No code from them ships.
- **Steam Controller protocol references**: swipe-haptic ticks, the touchpad tick and click gains and which pad each haptic command plays on, report 0x42 button bits, the power-off command and the dongle relay were read from [libvirtualgamepad](https://github.com/Nonary/libvirtualgamepad) (MIT, Copyright (c) 2026 Chase Payne), [OpenPuck](https://github.com/safijari/OpenPuck) (AGPL-3.0), [sc2-research](https://github.com/CouchTurtle/sc2-research) (MIT), [sc26re](https://github.com/mwdmwd/sc26re) (AGPL-3.0-or-later), [steam_controller_tools](https://github.com/mitchmikusek/steam_controller_tools) (GPL-2.0) and [SteamlessController](https://github.com/ddeverill/SteamlessController) (MIT, by Dylan Deverill) as documentation. No code from them ships.
- **SteamControllerSinger** (by Pila, Roboron3042) and **SteamHapticsSinger** (by Pila, Crazy, AAGaming) are licensed under the BSD 3-Clause License. PadForge's Steam Controller haptic tone encoder reproduces their report layouts and timing math in original C#.
- **SteamKit2** is licensed under the LGPL-2.1. Its license.txt, which its source files name, grants version 2.1 or any later version, and its package metadata says LGPL-2.1-only. Copyright (C) 2018 Ryan Stecker & SteamRE Team. .NET Steam network client for the Steam Workshop controller-config import, shipped unmodified inside the executable. Source: [github.com/SteamRE/SteamKit](https://github.com/SteamRE/SteamKit). Full license text in [LICENSE](LICENSE).
- **Steering feel references**: the steering torque model behind Centering's Vehicle mode follows Avinash Balachandran and J. Christian Gerdes, "Designing Steering Feel for Steer-by-Wire Vehicles Using Objective Measures" (IEEE/ASME Transactions on Mechatronics, vol. 20, no. 1, 2015), whose Table I also gives the Stanford X1's parameters. The compact, sedan and van parameters and the tire's cornering stiffness per load were read from commonroad-vehicle-models 3.0.2 (BSD-3-Clause, Copyright 2020 Technical University of Munich, Professorship of Cyber-Physical Systems), and the race car's from global_racetrajectory_optimization (LGPL-3.0, TUM Institute of Automotive Technology). The tire's trail is from Hans B. Pacejka, Tire and Vehicle Dynamics, and the road grip figures are from J. Y. Wong, Theory of Ground Vehicles, 2nd ed. (1993). PadForge takes figures from them and ships none of their code.
- **Theme pictures**: each of the ten starter themes ships one picture inside the executable, cropped, toned and faded to fit behind the page, with its franchise's logo. Sonic the Hedgehog, Blue Blur: [a frame of the Sonic Frontiers trailer](https://commons.wikimedia.org/wiki/File:Sonic_Frontiers_-_Sonic_on_Kronos_Island.jpg) from SEGA's YouTube channel (CC BY 3.0, on Wikimedia Commons). Sonic the Hedgehog, Night Run: [SEGA's art of Sonic running](https://sonic.fandom.com/wiki/File:Early_render_sonic_lost_world.png), made for Sonic Lost World (copyrighted, on Sonic Wiki Zone, which states no license). The Lord of the Rings, The One Ring: [the Hobbiton film set](https://commons.wikimedia.org/wiki/File:Hobbit_holes_reflected_in_water.jpg), a photo by Jackie.lck (CC BY 2.0, on Wikimedia Commons). The Lord of the Rings, Map of Middle-earth: [a map of Middle-earth](https://lotr.fandom.com/wiki/File:Middle_earth_map.jpg) (copyrighted, on The One Wiki to Rule Them All, which names no artist). Harry Potter, Gryffindor: [a frame of the Hogwarts Legacy trailer](https://commons.wikimedia.org/wiki/File:Hogwarts_school_of_magic_in_late_1800s_according_to_Hogwarts_Legacy.jpg) from the game's YouTube channel (CC BY 3.0, on Wikimedia Commons). Harry Potter, Four Houses: [the four Hogwarts house crests](https://harrypotter.fandom.com/wiki/File:Gryffindor_ClearBG.png), drawn by Atomhawk Design for Pottermore (copyrighted, on the Harry Potter Wiki). Star Wars, Opening Crawl: [the Millennium Falcon at Galaxy's Edge](https://commons.wikimedia.org/wiki/File:Millennium_Falcon_Star_Wars_Galaxy%27s_Edge_Disneyland_Resort_in_Anaheim,_California_(48512627247).jpg), a photo by Tomás Del Coro (CC BY-SA 2.0, on Wikimedia Commons, and the picture made from it stays under that license). Star Wars, Dark Side: [Darth Vader's helmet](https://starwars.fandom.com/wiki/File:Vader_Helmet.jpg), a Lucasfilm promotional photo for Revenge of the Sith (copyrighted, on Wookieepedia). Star Trek, LCARS: [the studio model of the USS Enterprise](https://airandspace.si.edu/collection-objects/model-star-trek-starship-enterprise-television-show/nasm_A19740668000) filmed for the original series, photographed by the Smithsonian National Air and Space Museum, which holds it (inventory A19740668000, under the Smithsonian's terms of use for non-commercial use). Star Trek, Starfleet: [the Enterprise-D](https://memory-alpha.fandom.com/wiki/File:USS_Enterprise-D,_2364.jpg), a frame of Star Trek: The Next Generation (copyrighted, on Memory Alpha). The logos of [Sonic the Hedgehog](https://commons.wikimedia.org/wiki/File:Sonic_the_Hedgehog_logo.png), [The Lord of the Rings](https://commons.wikimedia.org/wiki/File:The_Lord_of_the_Rings_logo.svg), [Harry Potter](https://commons.wikimedia.org/wiki/File:Harry_Potter_wordmark.svg), [Star Wars](https://commons.wikimedia.org/wiki/File:Star_Wars_Logo.svg), [Star Trek: The Original Series](https://commons.wikimedia.org/wiki/File:Star_Trek_-_The_Original_Series_-_official_logo.svg) and [Star Trek: The Next Generation](https://commons.wikimedia.org/wiki/File:Star_Trek_The_Next_Generation_official_logo.svg) are on Wikimedia Commons, which marks each as a text logo in the public domain. Each is its owner's trademark. The pictures keep their own terms and are not under PadForge's license.
- **Thumbstick Deadzones** (GFDL-1.3-or-later for its article and GPL-3.0-or-later for its code, Copyright (C) 2017 Carlos Pérez Ramil, published by Minimuino) documented the six deadzone shapes. Read as documentation only, no GPL code ships.
- **Touch Controller references**: the Touch Controller's D-pad still middle, its fade and its Arrange editor on the screen were read from [PPSSPP](https://github.com/hrydgard/ppsspp)'s touch controls and layout editor (GPL-2.0-or-later, Copyright (c) 2012- PPSSPP Project) and [GlassPad](https://github.com/dansunmi/GlassPad)'s D-pad zone and layout editor (MIT, Copyright (c) 2026 Dansunmi). Read as documentation only, no GPL code ships.
- **Touchmote** (GPL-3.0) and its [Ryochan7](https://github.com/Ryochan7/Touchmote), [Suegrini](https://github.com/Suegrini/Touchmote) and [Trihy](https://github.com/Trihy/Touchmote) forks documented the Wii Remote IR pointer behavior: dot-pair midpoint, margins, sensor-bar offset, smoothing and the FPS Mouse curve. Read as documentation only, no GPL code ships.
- **Train controller references**: the protocols behind the SDL fork's drivers for Densha de GO!, Multi Train, Train Mascon and Master Controller train controllers were read from [amy.hi-ho.ne.jp](http://www.amy.hi-ho.ne.jp/takatani/shop/keikyu/keikyu_pwm.htm) by Takatani (no license published), [bvets.net](http://bvets.net/) by Mackoy (no license published), [ConToJREts](https://github.com/cracrayol/ConToJREts) (no license published), [ddgo-pnp-controller](https://github.com/marcriera/ddgo-pnp-controller) (GPL-3.0), [OpenBVE](https://github.com/leezer3/OpenBVE) (BSD-2-Clause, MIT for SanYingInput), [PCSX2](https://github.com/PCSX2/pcsx2) (GPL-3.0-or-later), [Qiita](https://qiita.com/kazuhidet/items/849c259f57e51ab32ab6) by kazuhidet (no license published), [RPCS3](https://github.com/RPCS3/rpcs3) (GPL-2.0), [Scrapbox](https://scrapbox.io/p4ken/) by p4ken (no license published) and [Train Controller Database](https://github.com/marcriera/train-controller-db) (no license published) as documentation. No code from them ships.
- **TriggerEffectGenerator** is licensed under the MIT License. Copyright (c) 2021-2022 John "Nielk1" Klein. PadForge's DualSense adaptive-trigger effect layouts and zone bitmap packing reproduce it in C#.
- **Twitch chat references**: reading chat without signing in and the `!` command rule were read from [tmi.js](https://github.com/tmijs/tmi.js) (MIT, Copyright (c) 2022 tmi.js contributors) and [ComfyJS](https://github.com/instafluff/ComfyJS) (MIT, Copyright (c) 2019 Instafluff), and keeping only the newest 20 commands from DougDoug's [TwitchPlays](https://github.com/DougDougGithub/TwitchPlays) template (MIT, Copyright (c) 2024 DougDoug). Read as documentation only, no code ships.
- **usbip-win2** is licensed under the BSD 2-Clause License. Copyright (c) 2021-2026, Vadym Hrynchyshyn. HIDMaestro carries the unmodified 0.9.8.1 host controller driver and root hub filter driver (`usbip2_filter.sys`), runs the filter on its own host controller's root hub alone, and installs both only when a controller that is a USB device is first created: any controller on Windows on ARM, and on x64 a composite controller, the Steam Controller (2026), the Xbox One S: Full profile or a Joy-Con Charging Grip form. Full license text in [LICENSE](LICENSE).
- **Valve Steam Controller CAD** is licensed under CC BY-NC-SA 4.0. Copyright 2016 and 2026 Valve Corporation. The Steam Controller (2015) and Steam Controller (2026) 3D models are meshed from Valve's published STEP files. PadForge is not associated with or endorsed by Valve.
- **ViGEmClient** (MIT, by Benjamin Höglinger-Stelzer) documented the DS4_REPORT_EX layout behind the virtual DualShock 4 input report. No code from it ships.
- **VIIPER (hbashton fork)** is licensed under the GPL-3.0-or-later. It documented the virtual DualSense microphone's 48 dB attenuation range. Read as documentation only, no GPL code ships.
- **Vosk** is licensed under the Apache License 2.0. By Alpha Cephei Inc. Offline speech recognition for voice macros, shipped as the native libvosk library. The recognition model (Apache-2.0, Alpha Cephei) ships inside the executable and is unpacked to a cache under the TEMP folder on first use. The x64 library is the one the Vosk package carries. No ARM64 one is published, so the ARM64 library is built from Vosk 0.3.38 by [tools/build-libvosk-arm64.sh](tools/build-libvosk-arm64.sh), which is Alpha Cephei's own Windows ARM64 recipe with every source pinned.
- **Wheel protocol references**: native force feedback and RPM shift LED reports were read from hid-fanatecff (GPL-2.0), hid-tmff2 (GPL-2.0-or-later), new-lg4ff (GPL-2.0-or-later), oversteer (GPL-3.0) and thrustmaster-led-linux (GPL-3.0), and cross-checked against the SimHub Thrustmaster Wheel LED Controller (MIT, Copyright (c) 2023 Prodigal.Knight) and tm-bt-led (MIT, Copyright 2020 Markus Plutka). PadForge's writers are original C# and contain no GPL code.
- **Wii and Xbox protocol documentation** also drew on [Dolphin](https://github.com/dolphin-emu/dolphin) (GPL-2.0-or-later), [DS4Windows](https://web.archive.org/web/2023/https://github.com/Ryochan7/DS4Windows) (GPL-3.0-or-later, an archived copy, since the repository was deleted), [xone](https://github.com/medusalix/xone) and [xow](https://github.com/medusalix/xow) (GPL-2.0-or-later) as documentation only. PadForge's implementations are original C# and contain no GPL code.
- **WiiBrew** publishes no license. Its Wii Remote speaker protocol, 8-bit PCM configuration and IR calibration pages were read as facts only, no code copied.
- **WiimoteLib** (MIT, by Brian Peek) and **joycon-singer** (no license published, by Sergey004) served as behavior documentation for the Wii IR camera, Balance Board, and Joy-Con HD rumble. Facts only, no code copied.
- **Windows MIDI Services** is licensed under the MIT License. Copyright (c) Microsoft Corporation. Its .NET projection ships unmodified inside the executable.
- **Wine** (LGPL-2.1-or-later, Copyright (c) 1993-2026 the Wine project authors): how DirectInput reads a HID game controller was read from Wine's dinput and hid code, for steering with a relative axis and for a recording that compares SDL's reading of a DirectInput device with DirectInput's own: the object formats and their matching, each object's report and collection, and the axis and hat scaling. Read as documentation only, no code ships.
- **WPF UI** is licensed under the MIT License. Copyright (c) 2021-2025 Leszek Pomianowski and WPF UI Contributors. `Wpf.Ui.dll` carries the components its third-party notices list, each under the MIT License: VirtualizingWrapPanel (Copyright (c) 2019 S. Bäumlisberger), the fluentui-system-icons fonts (Copyright (c) 2020 Microsoft Corporation), and code from WPF (Copyright (c) .NET Foundation and Contributors) and microsoft-ui-xaml (Copyright (c) Microsoft Corporation). The notices also give Microsoft's terms for the Segoe Fluent Icons font. Full texts in [LICENSE](LICENSE).
- **X1nput** (MIT, by araghon007) documented the Xbox impulse-trigger 9-byte report and its write path. No code from it ships.
- **xbledctl** is licensed under the MIT License. Copyright (c) 2026 Leclowndu93150. PadForge's Xbox Guide LED writer derives its `\\.\XboxGIP` packet layout and device-discovery sequence from it.
- **Xbox controller references**: the protocols behind the SDL fork's original Xbox, Steel Battalion, Xbox 360 chatpad and Xbox 360 uDraw drivers, and the Xbox 360 receivers PadForge binds to Windows' own driver were read from [brandonw.net](https://brandonw.net/udraw/) (no license published), [Chatpad Super Driver](https://github.com/GAFBlizzard/chatpad-super-driver) (MIT), [Cxbx-Reloaded](https://github.com/Cxbx-Reloaded/Cxbx-Reloaded) (GPL-2.0-or-later), [euc.jp](http://euc.jp/periphs/xbox-controller.en.html) by ITO Takayuki (all rights reserved, read through the Wayback Machine), [JoypadOS](https://github.com/joypad-ai/joypad-os) (Apache-2.0), [libSteelBattalion](https://github.com/faha223/libSteelBattalion) (no license published), [libsteelbat](https://github.com/qdot/libsteelbat) (no license published), [Linux kernel](https://github.com/torvalds/linux) (GPL-2.0-or-later), [ogx360](https://github.com/Ryzee119/ogx360) (GPL-3.0-or-later), [s-config.com](https://www.s-config.com/) (no license published), [SBC](https://github.com/SantiagoSaldana/SBC) (MIT in its license file and headers, LGPL-2.1-or-later in its readme), [Spivey's Corner](https://spivey.oriel.ox.ac.uk/corner/Notes_on_the_XBox360_chatpad) (no license published), [steel-battalion-net](https://github.com/jcoutch/steel-battalion-net) (LGPL-3.0 text, GPL-3.0-or-later file headers), [SteelBattalionController](https://github.com/faha223/SteelBattalionController) (Apache-2.0), [SteelBattalionDriver](https://github.com/caosdoar/SteelBattalionDriver) (GPL-3.0), [SteelBattalionMapper](https://github.com/Shopcreeper/SteelBattalionMapper) (GPL-3.0-or-later), [tusb_xinput](https://github.com/Ryzee119/tusb_xinput) (MIT, with its JoypadOS fork at https://github.com/joypad-ai/tusb_xinput, MIT), [uDrawTablet](https://github.com/brandonlw/uDrawTablet) (no license published), [Xb2XInput](https://github.com/emoose/Xb2XInput) (GPL-3.0), [xb360ChatpadToKM](https://github.com/jackdarker/xb360ChatpadToKM) (GPL-3.0), [xbox360wirelesschatpad](https://github.com/Kytech/xbox360wirelesschatpad) (a warranty disclaimer, no license grant), [xboxdevwiki](https://xboxdevwiki.net/Xbox_Input_Devices) (no license published), [xboxdrv](https://github.com/xboxdrv/xboxdrv) (GPL-3.0-or-later) and [xemu](https://github.com/xemu-project/xemu) (LGPL-2.0-or-later) as documentation. No code from them ships.
- **Zacksly Icon Pack** is licensed under CC BY 3.0. By Zacksly ([zacksly.itch.io](https://zacksly.itch.io/)). PadForge's stick and trigger icon geometry derives from it.
- **ZstdSharp** is licensed under the MIT License. Copyright (c) 2021 Oleg Stepanischev. Zstandard decompression SteamKit2 uses for Steam depot chunks, a C# port of the zstd compression library.
See [LICENSE](LICENSE) for the full license text.

---

## Trademark

PadForge™ is a trademark of its developer, hifihedgehog. A U.S. trademark application is pending.

The project's CC BY-NC-SA 4.0 license covers its code and content. It does not cover the PadForge name or logo. A modified version distributed to others must use a different name, and it may say it is based on PadForge. Forks made to contribute changes back to this repository need no new name.

PadForge is not affiliated with any other app, website or GitHub account that uses the name. Official builds come only from this repository's [Releases page](https://github.com/hifihedgehog/PadForge/releases), which padforge.org links to.
