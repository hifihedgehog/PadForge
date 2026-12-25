<!-- https://padforge.org/docs/features/remote-play/ as PadForge's skill carries it, from padforge.org's wiki/features/remote-play.md. -->
# Remote Play

*See and hear your PC on a phone, a tablet or another computer, and play from there.*

<figure class="pf-video">
<video controls playsinline preload="none" width="1920" height="1080"
       poster="/assets/video/padforge-tutorial-remote-play-phone-poster.jpg"
       aria-label="Video: play your PC on your phone, recorded live in PadForge 7.0.0">
<source src="https://padforge.org/assets/video/padforge-tutorial-remote-play-phone.mp4" type="video/mp4">
<track kind="captions" srclang="en" label="English" src="https://padforge.org/assets/video/padforge-tutorial-remote-play-phone.vtt" default>
</video>
<figcaption>Remote Play turned on from its Extras page, its address opened in a browser in the shape of a phone, the browser's warning, the card on the PC and its Allow button, and a race played with the pad on the phone's screen, recorded live in PadForge 7.0.0 in 1 minute 16 seconds. The phone's side ran in Microsoft Edge on the same PC, no phone took part, and the view of its camera is drawn. The race is our own. The narration is a generated voice, with English captions. The Sonic the Hedgehog theme's picture: Sonic on Kronos Island, a frame of the Sonic Frontiers trailer from SEGA's own YouTube channel, CC BY 3.0, found on Wikimedia Commons. The Sonic the Hedgehog logo is a trademark of SEGA. <a href="https://padforge.org/assets/video/padforge-tutorial-remote-play-phone-transcript.txt">Read the transcript</a>.</figcaption>
</figure>

## Play in five steps

You need PadForge open on your PC and a phone on the same network, such as your home Wi-Fi. There is nothing to install on the phone.

1. On the PC, open **Extras** in the sidebar, click the **Remote Play** tile and turn on **Enable Remote Play**. A QR code comes up on the page.
2. Scan the code with the phone's camera and open the link.
3. The browser warns you the first time. On an iPhone, tap **Show Details**, then **visit this website** at the end of the text, then **Visit Website**. In Chrome on Android, tap **Advanced**, then **Proceed to 192.168.1.100 (unsafe)**, with your PC's address.
4. On the PC, press **Allow** on the card at the bottom right of the screen.
5. Hold the phone sideways and tap the picture once for the sound.

Your PC's screen is on the phone now, with a controller over it. Start a game and play.

<!-- SCREENSHOT: remote-play-phone -->
![A phone held sideways that shows a game from the PC with a gamepad drawn over the picture](https://padforge.org/docs/images/remote-play-phone.png)

To play with a real controller, connect it to the phone and press one of its buttons. The one on the screen goes away.

A tablet works as a phone does, and so does another computer. On a computer, type the address next to the QR code into the browser, with `https://` and all the rest.

The warning in step 3 is about the certificate, which your PC made for itself. [The warning in your browser](#the-warning-in-your-browser) explains it and has the steps for the other browsers. [Away from home](#away-from-home) it takes ZeroTier on the PC and the phone. When something does not work, look under [Troubleshooting](#troubleshooting).

The game runs on your PC. The PC encodes its picture and its sound and streams them to the device, and the device sends back what you press. Where you allow it, a finger, a mouse and a keyboard on the device work on the PC too.

---

## Watch and play

Tap or click the picture once when it starts, because a browser plays no sound before you touch the page, click it or press a key. While no pad is on the screen, the page says **Tap the picture for sound** or **Click the picture for sound**. That tap or click only starts the sound. On a device that may [control the PC](#touch-mouse-and-keyboard), the next one counts on the PC.

The PC's own screen turns on when a device starts to watch. It stays on, and the PC stays awake, until nobody looks anymore. What you play can be seen there too.

### The pad on the screen

The page draws a standard pad: two sticks, the D-pad, A, B, X and Y, the bumpers, the triggers, Back, Guide and Start. The small button beside each stick is the stick's click.

Hold the phone sideways, and the picture fills the screen with the pad over its two sides. Hold it upright, and the picture is at the top with the pad below it. The pad is gray while it has no connection to the PC.

<!-- SCREENSHOT: remote-play-phone-upright -->
![A phone held upright with a game from the PC at the top and a gamepad under it](https://padforge.org/docs/images/remote-play-phone-upright.png)

The small button with a controller on it hides the pad and brings it back. On a phone held upright it is in the menu, as **Hide Pad**. A computer without a touch screen starts with the pad hidden.

To use another pad, open the [menu](#the-menu-on-the-device) and pick one under **Pad**. The list has **Standard**, each pad you made with [Build Your Own](../guides/web-controller.md#build-your-own-layout) in the Web Controller, and **None** for a picture with nothing over it.

### A controller connected to the device

Connect a controller to the phone, the tablet or the computer and press one of its buttons. The first press only tells the browser that the controller is there. From then on it plays, and the pad on the screen goes away until you touch the screen. Where a touch counts on the PC, the pad's button brings the pad back instead. The PC sees one controller, whichever of the two you use.

Rumble plays on the connected controller where the browser can reach its motors. Where it cannot, the phone vibrates if its browser lets it. On an iPhone or iPad the browser can do neither.

### The controller on the PC

When a device starts to watch with the pad on its screen or a controller connected, it gets a new Xbox Series X|S controller on the PC. If it plays on one of your virtual controllers already, it gets none. Games see the new controller at once. A computer that shows the picture alone gets one when you show the pad there or press a button on its controller.

The device also has a row on the [Devices](devices.md) page, named **Remote Play: Sam (iPhone)**. There you can put it on another virtual controller, and you can map it like any pad.

The new virtual controller stays when the device leaves, ready for the next visit. If you no longer want it, [delete it](controller-slots.md#delete) like any other. Each [profile](../guides/profiles.md) has virtual controllers of its own, so a device that watches while you change profiles can get one in the new profile too.

To assign devices yourself, open **More** on the Remote Play page and turn off **Automatic Virtual Controller**. It is on by default.

### Mute the PC while you play

The PC plays its sound too while a device watches. To keep the room quiet, open **More** on the Remote Play page and turn on **Mute This PC While Streaming**. It is off by default.

The PC's default output is muted from then on while a device watches, and the device still hears everything. If you change to another output meanwhile, that one is muted and the first has its sound again. When nobody watches anymore, the sound is back as it was. An output you muted yourself stays muted, and one you turn on while a device watches stays on.

- After a dropped connection the PC stays muted for the two minutes in which the device can come back.
- When you close PadForge, the sound comes back first. After a crash or a power cut it comes back when PadForge starts again, if not before.
- On Windows 10 before version 2004, HDMI and many USB outputs keep playing.
- A program that has the output for itself alone can go on playing.

<!-- SCREENSHOT: extras-remote-play-more -->
![The More row of the Remote Play page: Automatic Virtual Controller, Mute This PC While Streaming and the web controller's port](https://padforge.org/docs/images/extras-remote-play-more.png)

---

## The menu on the device

The small button with two sliders on it opens the menu. With the pad on the screen it is at the middle of the lower edge. Without the pad it is under the picture, beside it, or over the picture's right edge. A tap beside the menu closes it.

<!-- SCREENSHOT: remote-play-menu -->
![Remote Play's menu on a tablet, with touch, quality, display, picture, sound, pointer size, pad and Fullscreen beside the game](https://padforge.org/docs/images/remote-play-menu.png)

| In the menu | What it does | Default |
|---|---|---|
| **Play** or **Stop** | Starts or stops the picture. The controller goes on working without it. | |
| **Hide Pad** or **Show Pad** | Takes the pad off the screen or brings it back. | |
| **Keyboard** | Opens the [keyboard](#the-phones-keyboard) for the PC. The button is there on a device that may control the PC. | |
| **Touch** | What a finger on the picture does: **Touchscreen**, **Touchpad** or **Off**. [Fingers on the picture](#fingers-on-the-picture) explains them. On a computer without a touch screen the row is **Mouse and Keyboard**, with one line about them. | **Touchscreen** |
| **Quality** | **Least Delay** sends a smaller picture that arrives sooner. **Best Picture** sends the sharpest one this device can show and needs the best network. **Balanced** lies between them. | **Balanced** |
| **Display** | Which of the PC's displays you see. The list is there when the PC has more than one. | **Primary Display** |
| **Picture** | **Whole** shows all of the PC's screen. **Fill Screen** makes it larger until no border is left, which cuts off two of its sides. | **Whole** |
| **Sound** | The PC's sound on this device. | On |
| **Pointer Size** | How large the PC's mouse pointer is in the picture, from 1.0× to 5.0×. | 1.0× |
| **Pad** | The pad on the screen: **Standard**, one of your own, or **None**. | **Standard** |
| **Pad Visibility** | How solid the pad is, from 10% to 100%. | 60% |
| **Play When This Page Opens** | The page asks the PC as soon as it opens. While this is off, it waits until you press **Play**. | On |
| **Fullscreen** | Hides the browser's bars. The button is there where the browser allows it, which an iPhone does not. | |

On a phone the menu is longer than the screen. Slide it up for the rest.

<!-- SCREENSHOT: remote-play-menu-upright -->
![Remote Play's menu on a phone held upright, from the PC's name down to the pointer size](https://padforge.org/docs/images/remote-play-menu-upright.png)

Each device keeps its own picks for the next visit.

A device that is too slow for HEVC video gets H.264 in its place, and nothing on the page changes. One that is too slow for that gets fewer pictures a second or a smaller picture. The menu then says under **Quality**: **This device could not keep up, so the PC sends it less. Pick a quality to try the full picture again.** It stays that way until you do. The same quality counts too, and so does loading the page again.

---

## Touch, mouse and keyboard

A device can also work on the PC itself, on its desktop, its windows and its games, with fingers, a mouse or a keyboard. That happens in the picture while it plays, and only on a device you let control the PC.

### Give the right and take it back

The right is called **Control This PC**. You give it at the PC, in one of two places:

- On the [card that asks](#the-card-that-asks), with the box **Let It Control This PC Too**.
- On the Remote Play page, under **Devices**, with **Control This PC** on the device's row. It counts at once, also while the device watches.

To take it back, turn **Control This PC** off there. What the device holds down is let go, and its picture and its controller keep working.

A device with this right can do everything you can do at the PC. It cannot give the right to another device, because PadForge takes no press for that from a device that watches.

A device without the right says where to turn it on. The line comes up for a few seconds at the first tap or click on the picture, and it stands in the menu under **Touch** or **Mouse and Keyboard**.

### Fingers on the picture

**Touch** in the [menu](#the-menu-on-the-device) says what a finger on the picture does:

| **Touch** | What a finger does |
|---|---|
| **Touchscreen** | It touches the PC's screen at that place. Every device starts with this. |
| **Touchpad** | It moves the PC's mouse pointer, as on a laptop's touchpad. Use it for small buttons and for games that want a mouse. |
| **Off** | Nothing on the PC. Fingers play the pad, and two fingers zoom the picture. |

| You do this | With **Touchscreen** | With **Touchpad** |
|---|---|---|
| Tap | Clicks where you tap | Clicks where the pointer is |
| Slide one finger | Scrolls, as on any touch screen | Moves the pointer |
| Press for a moment | Right click | Right click, once you lift the finger |
| Tap, then slide at once | A tap and a slide | Drags, as with the left button held |
| Tap with two fingers | Nothing | Right click |
| Tap with three fingers | Nothing | Middle click |
| Slide two fingers | Moves a zoomed picture | Scrolls |
| Spread or close two fingers | Zooms the picture | Zooms the picture |

Zooming makes the picture up to five times larger on the device alone. It works with all three settings, and also without the right. With **Touchpad** a zoomed picture follows the pointer. A new pick under **Picture** or **Display** shows all of the picture again.

With **Touchpad** all of the screen is the touchpad, also the part beside the picture. A finger that only rests there clicks nothing, so you can hold the phone by it.

<!-- SCREENSHOT: remote-play-touchpad -->
![The PC's desktop on a phone held sideways, with the pointer that a finger moves](https://padforge.org/docs/images/remote-play-touchpad.png)

The pad comes before the picture. A touch on the picture does nothing on the PC while another finger is on the pad, or when it lands close to one of the pad's controls. Hide the pad to work on the desktop.

Windows shows no pointer on a PC that has no mouse. Use **Touchscreen** there.

### The phone's keyboard

The small button with a keyboard on it opens the device's own keyboard. What you type is on the PC at once. Suggestions, corrections and dictation work too. On a phone held upright with the pad on the screen, the button is in the menu, as **Keyboard**. The pad is away while you type. Press the button again or close the keyboard, and the pad is back.

<!-- SCREENSHOT: remote-play-keyboard -->
![The PC's desktop on a phone held upright, with a row of keys such as Esc, Tab, Win and Ctrl above the phone's keyboard](https://padforge.org/docs/images/remote-play-keyboard.png)

Above the keyboard is a row with the keys a phone lacks: **Esc**, **Tab**, the Windows key, **Ctrl**, **Alt**, **Shift**, **Delete**, the arrows, **Home**, **End**, **Page Up**, **Page Down** and **F1** to **F12**. Slide it sideways to reach them all.

- Tap **Ctrl**, **Alt** or **Shift** once, and it counts for the next key. For Ctrl+C, tap **Ctrl** and type c. Tap it twice, and it stays down until you tap it a third time.
- A tap on the Windows key opens the Start menu. Hold the key for a moment, and it counts for the next key, as in Windows+D.
- An arrow and **Delete** repeat while you hold them.

<!-- SCREENSHOT: remote-play-keyboard-sideways -->
![The PC's desktop on a phone held sideways, with the row of keys above the phone's keyboard](https://padforge.org/docs/images/remote-play-keyboard-sideways.png)

### A mouse and a keyboard

On a computer there is nothing to open. The mouse points and clicks in the picture, and the keyboard types on the PC. A mouse or a keyboard connected to a tablet or a phone works too. The PC's own keyboard layout decides which letter a key types. On a Mac, Cmd is the PC's Windows key and Ctrl stays Ctrl. The volume keys stay with the device.

The browser keeps a few keys for itself, such as Ctrl+W, Ctrl+T and Ctrl+N, and the device keeps Alt+Tab and the Windows key. In full screen, Chrome and Edge send all of them to the PC, and Firefox sends the browser's own. Hold Esc to leave full screen then.

Ctrl+Alt+Shift+Z opens the page's menu, or Ctrl+Option+Shift+Z on a Mac. On a computer without a touch screen the menu names these keys. There the small buttons go away in full screen when they would lie on the picture. Leave full screen to bring them back, or open the menu with the keys.

<!-- SCREENSHOT: remote-play-computer-menu -->
![Remote Play's menu in the browser of another computer, with what it says about the mouse and keyboard](https://padforge.org/docs/images/remote-play-computer-menu.png)

In Firefox, Shift and a right click open the browser's own menu.

When a game hides the PC's pointer, click into the picture once. The browser then holds your mouse, and moving it turns the view in the game. Press Esc to get the mouse back. The game gets that Esc too, which opens the menu of most games. In full screen, hold Esc instead. At an address that starts with `http://`, Safari on a Mac tells the page only a part of each movement, so the view turns less there.

The browser on an iPad cannot hold the mouse. There the view turns only until the pointer is at the edge of the screen. On an iPhone or iPad, letters from a connected keyboard also arrive as text while the row of keys is open. Close the row to play.

### What it does not do

- Touches, clicks and keys from a device go to Windows and the programs on the PC, and not into PadForge's own mappings. The pad and a connected controller do go through them.
- Security prompts and the lock screen take nothing from a device. Answer them at the PC. A key or button that you let go of meanwhile comes up on the PC right after.
- Ctrl+Alt+Del works only on the PC's own keyboard.
- Text from a phone's keyboard reaches the PC as characters. A game that reads only keys does not see it. The row of keys and a real keyboard work there.
- Some programs on the PC complete text by themselves, such as Word or a browser's address bar. A correction that the phone makes later can delete the wrong letters there.
- In some text boxes on the PC, one Backspace on the phone leaves a part of an emoji.
- A pen works like a finger and not like a mouse, so in a game that hides the pointer it moves nothing. On a Mac, and in Firefox on Linux, it works like a mouse.

---

## When the phone locks or loses the network

Lock the phone or open another app, and the page lets go of every button and key, and the PC stops sending. Open the page again soon and the picture comes back by itself. After some minutes away the page asks the PC anew.

When the network stands still for a second, the PC lets go of every key, button and finger of the device. If you still hold a key, let it go and press it again. If a game had your mouse, click into the picture again.

When the connection drops, the page says **Reconnecting** and keeps trying for two minutes. The PC keeps the device's place for those two minutes, so the picture goes on without another question. After that the page says **Connection Lost**, and **Try Again** asks the PC anew.

When the PC wakes from sleep, a device that watched before has ten seconds to come back by itself. Later it has to ask anew.

A device with **Always Allow** starts at once when it asks anew. For any other the card comes up on the PC again.

The device's screen stays on while the page waits or plays, if its browser lets it.

One device plays on one page at a time. Open the address in a second tab, and the first one says **Playing on Another Page**.

---

## Away from home

With [ZeroTier](https://www.zerotier.com/) a device can watch from anywhere with an internet connection. ZeroTier puts your PC and your devices into one private network, wherever they are, and the PC has an address of its own in it.

<figure class="pf-video">
<video controls playsinline preload="none" width="1920" height="1080"
       poster="/assets/video/padforge-tutorial-remote-play-zerotier-poster.jpg"
       aria-label="Video: Remote Play over ZeroTier, recorded live in PadForge 7.0.0">
<source src="https://padforge.org/assets/video/padforge-tutorial-remote-play-zerotier.mp4" type="video/mp4">
<track kind="captions" srclang="en" label="English" src="https://padforge.org/assets/video/padforge-tutorial-remote-play-zerotier.vtt" default>
</video>
<figcaption>Remote Play over ZeroTier: the choice on the Connect card, the PC's address in the ZeroTier network, the browser's warning and the PC's question at that address, a race on the phone with Least Delay, and the phone's two rows under Devices, recorded live in PadForge 7.0.0 in 1 minute 4 seconds. The phone's side ran in Microsoft Edge on the same PC, at the PC's ZeroTier address. No other network took part, and the view of its camera is drawn. The race is our own. The narration is a generated voice, with English captions. The Sonic the Hedgehog theme's picture: Sonic on Kronos Island, a frame of the Sonic Frontiers trailer from SEGA's own YouTube channel, CC BY 3.0, found on Wikimedia Commons. The Sonic the Hedgehog logo is a trademark of SEGA. <a href="https://padforge.org/assets/video/padforge-tutorial-remote-play-zerotier-transcript.txt">Read the transcript</a>.</figcaption>
</figure>

1. Make a network at ZeroTier. Install its app on the PC and on the device, and join both to that network. [ZeroTier's guide](https://docs.zerotier.com/start/) shows how.
2. The **Connect a Phone, Tablet or PC** card now has a choice above its steps, **Same Network** or **ZeroTier**. Pick **ZeroTier**.
3. Scan the QR code or type the address, as you do at home.

<!-- SCREENSHOT: extras-remote-play-zerotier -->
![The Connect card on the Remote Play page with ZeroTier picked, its QR code, its address and the first step](https://padforge.org/docs/images/extras-remote-play-zerotier.png)

The choice is there while the PC is in a ZeroTier network. If it is in several, the card shows the address in the first one, and the page opens at the other addresses too.

A browser knows your PC by its address. At the ZeroTier address it warns once more, the PC asks once more, and the device gets a second row under [Devices](#your-devices). Keep both rows, one for home and one for away.

Away from home the picture goes out through your home's internet connection. PadForge sends up to 10 Mbit/s with **Least Delay**, up to 20 with **Balanced** and up to 50 with **Best Picture**, and less where the connection cannot carry that.

---

## The card that asks

When a device asks to watch, a card comes up at the bottom right of the screen that PadForge's window is on. It names the device: **Let “Sam (iPhone)” watch this PC?** Under the question are the address it came from and what it gets: **It sees this PC’s screen, hears its sound and plays with its own controller.**

<!-- SCREENSHOT: remote-play-card -->
![A card on the PC that asks whether a phone may watch, with two boxes and the buttons Don't Allow and Allow](https://padforge.org/docs/images/remote-play-card.png)

| On the card | What it does |
|---|---|
| **Let It Control This PC Too** | Gives the device the right to control this PC, beside its own controller. Clear the box for a device that should only watch and play. |
| **Remember for This Device** | Keeps your answer. With **Allow** the device watches from now on without asking. With **Don’t Allow** it is turned away from now on without asking. The box is empty at first, and while it is empty, PadForge asks each time. |
| **Don’t Allow** | Turns the device away. It sees nothing of the PC. |
| **Allow** | Starts the picture on the device. |

**Let It Control This PC Too** is checked when a new device asks from its browser. It is empty when a paired PC asks, or a browser whose address starts with `http://`. For a device you allowed before, it is as you left it. The card says what the right means: **With touch, mouse and keyboard it can do everything you can do here.**

[Touch, mouse and keyboard](#touch-mouse-and-keyboard) explains what a device does with it.

The card waits one minute, and no answer counts as no. It takes no keys from your game. For the first moment it ignores clicks, so a click you meant for the game does not answer it. A press that comes from a watching device never answers it, and while a device plays, neither does a click that a controller makes through PadForge. Use the PC's mouse, keyboard or touch screen. The Remote Play page lists the same question under **Waiting for You**, where you can answer it with the keyboard or a screen reader.

Up to three devices can wait at once. The card then says which one you see, such as **1 of 3**.

After **Don’t Allow** the device has to wait before it can ask again, 30 seconds at first and twice as long after each further no. Its button counts down: **Ask Again in 0:30**.

The name on the card is the device's model or its kind, such as iPhone. If you typed a name under **Your Name** on the [Web Controller](../guides/web-controller.md)'s page in the same browser, that name comes first. A device that comes back under another name gets that name on the list of [your devices](#your-devices) too.

---

## The warning in your browser

Every browser shows a warning before it opens the page the first time. PadForge makes the certificate for this address itself, on your PC, and a browser trusts only certificates from issuers it knows. The connection is encrypted all the same. Go on only when the address in the browser is the one PadForge shows.

The warning can come back. Chrome forgets your answer after a week, and every browser warns again when your PC gets a new address.

### iPhone and iPad

1. Safari shows a page that says **This Connection Is Not Private**, with two buttons. Tap **Show Details**.
2. More text comes up. Go to its end and tap **visit this website**.
3. Safari asks once more. Tap **Visit Website**.

### Android

In Chrome:

1. Chrome shows a red warning sign and says **Your connection is not private**. Tap **Advanced**, not **Back to safety**.
2. More text comes up. Tap its last line, **Proceed to 192.168.1.100 (unsafe)**. Your PC's address stands there.

In Firefox:

1. Firefox says **Secure Connection Failed**. Tap **Advanced…** below the text.
2. Tap **Accept the Risk and Continue**.

### Computers

| Browser | What it says | What to press |
|---|---|---|
| Edge | **Your connection isn’t private** | **Advanced**, then **Continue to 192.168.1.100 (unsafe)** |
| Chrome | **Your connection is not private** | **Advanced**, then **Proceed to 192.168.1.100 (unsafe)** |
| Firefox | **Be careful. Something doesn’t look right.** | **Advanced**, then **Proceed to 192.168.1.100 (Risky)** |
| Firefox, older versions | **Warning: Potential Security Risk Ahead** | **Advanced…**, then **Accept the Risk and Continue** |
| Safari on a Mac | **This Connection Is Not Private** | **Show Details**, then **visit this website**, then **Visit Website**. The Mac may ask for your password. |

---

## See who is watching

While somebody watches, the PC shows it. No setting turns these signs off.

| Where | What you see |
|---|---|
| PadForge's title bar | A mark with the number of devices. Point at it to read their names, and click it to open the Remote Play page. The Remote Play page names the devices itself, and so does Home once it shows cards, so the mark is not there. |
| PadForge's icon in the system tray | A red dot. Point at the icon to read the names. |
| A note over the game | **Watching this PC: Sam (iPhone)**, for a few seconds when a device starts. |
| The Remote Play page | The line on the first card, and **Watching Now** with each device, its address and the time it came. For a device that may control the PC the line ends with **It can control this PC.** |

The tray icon is there while PadForge is in the tray, or always with **Always Show in System Tray** on in [Settings](settings.md). [Connection Overlays](connection-overlays.md) sets how long the note stays and which overlay draws it.

<!-- SCREENSHOT: remote-play-watching-mark -->
![PadForge's Devices page with a mark in the title bar while a phone watches this PC](https://padforge.org/docs/images/remote-play-watching-mark.png)

<!-- SCREENSHOT: remote-play-watching -->
![The Watching Now card on the Remote Play page with the phone that watches and the buttons Stop and Stop and Block](https://padforge.org/docs/images/remote-play-watching.png)

### Stop, pause and block

| Press | Where | What it does |
|---|---|---|
| **Stop** | Beside the device under **Watching Now** | Ends its picture, its sound and its controller. The device may ask again. |
| **Stop and Block** | The same row, for a device PadForge can recognize | Ends them and turns the device away from now on. |
| **Stop All** | The first card, while somebody watches | Stops every device and every question that waits. |
| **Pause** | The first card | Stops everything and lets nobody watch for **1 Hour**, **4 Hours** or **1 Day**. A restart of the PC does not end the pause. **Resume** does. |
| **Stop Remote Play** | The menu of the tray icon, while somebody watches | The same as **Stop All**. |

**Stop** does not keep a device out. One with **Always Allow** starts again as soon as somebody presses **Play Again** on it. Any other has to ask again, and its controller stays away until you press **Allow**. To keep a device out, use **Pause**, **Stop and Block** or the page's switch.

---

## Your devices

The **Devices** card lists the devices you allowed and the ones you turned away for good, with the time each one last watched. It holds up to 32. After that, a new device takes the place of the one with **Ask Every Time** that has been away the longest.

| On its row | What it does |
|---|---|
| **Control This PC** | Lets the device use [touch, mouse and keyboard](#touch-mouse-and-keyboard) on the PC. It is the right that **Let It Control This PC Too** gives on the card. A change counts at once. |
| The dropdown beside it | **Always Allow**: it watches without asking. **Ask Every Time**: the card comes up each time. **Never Allow**: it is turned away, and a picture it has ends. |
| **Remove** | Forgets the device and ends its picture. The next time, it asks as a new device. |

**Ask Every Time** is about the picture only. A device on this list plays as a controller on your PC as soon as its page is open, even before you answer the card. After a **Don’t Allow** or a stop the controller stays away until you press **Allow** again or change the dropdown. **Never Allow** and **Remove** end it at once.

PadForge knows a device by its browser. Another browser on the same phone, a private window or cleared browser data makes it a new device, and so does another address of your PC. It then asks again and gets a second row. Remove the row you no longer need.

---

## Another PC

You can watch a PC from another PC in two ways. A browser works on any computer. When PadForge runs on both PCs and they are paired, PadForge shows the other one in a window of its own.

A TV or a monitor at a Raspberry Pi with PadForge Embedded can show the PC as well, once the two are paired over [Remote Link](../guides/remote-link.md). [Its Remote Play page](https://padforge.org/docs/embedded/features/remote-play/) has the steps. That was tried between a Windows 11 PC and a Raspberry Pi 400 whose HDMI port was told that a 1080p display is there. A real TV has not been tried yet.

### In a browser

The computer connects as a phone does. Open the address in its browser. A controller connected to that computer plays through the page.

<figure class="pf-video">
<video controls playsinline preload="none" width="1920" height="1080"
       poster="/assets/video/padforge-tutorial-remote-play-laptop-poster.jpg"
       aria-label="Video: Remote Play from a laptop with a controller, mouse and keyboard, recorded live in PadForge 7.0.0">
<source src="https://padforge.org/assets/video/padforge-tutorial-remote-play-laptop.mp4" type="video/mp4">
<track kind="captions" srclang="en" label="English" src="https://padforge.org/assets/video/padforge-tutorial-remote-play-laptop.vtt" default>
</video>
<figcaption>Remote Play's address opened in the browser of a laptop's shape, allowed on the PC with the right to control it, a race played with a controller there, a search typed on the PC with the laptop's mouse and keyboard, the quality picked in the page's menu, and the PC muted while it sends, recorded live in PadForge 7.0.0 in 1 minute 9 seconds. The laptop's side ran in Microsoft Edge on the same PC, and a script pressed the controller's buttons there. The race is our own. The narration is a generated voice, with English captions. The Sonic the Hedgehog theme's picture: Sonic on Kronos Island, a frame of the Sonic Frontiers trailer from SEGA's own YouTube channel, CC BY 3.0, found on Wikimedia Commons. The Sonic the Hedgehog logo is a trademark of SEGA. <a href="https://padforge.org/assets/video/padforge-tutorial-remote-play-laptop-transcript.txt">Read the transcript</a>.</figcaption>
</figure>

<!-- SCREENSHOT: remote-play-computer -->
![A game from the PC in the browser of another computer, with three small buttons at the right edge](https://padforge.org/docs/images/remote-play-computer.png)

If the two PCs are paired in [Remote Link](../guides/remote-link.md), a controller there can reach this PC twice, once through Remote Link and once through the page. Games then see two controllers that move together. Open the [Devices](devices.md) page on this PC and take one of the two rows off its virtual controller.

### In PadForge's own window

<figure class="pf-video">
<video controls playsinline preload="none" width="1920" height="1080"
       poster="/assets/video/padforge-tutorial-remote-play-pc-to-pc-poster.jpg"
       aria-label="Video: one PC played from another, recorded live in PadForge 7.0.0">
<source src="https://padforge.org/assets/video/padforge-tutorial-remote-play-pc-to-pc.mp4" type="video/mp4">
<track kind="captions" srclang="en" label="English" src="https://padforge.org/assets/video/padforge-tutorial-remote-play-pc-to-pc.vtt" default>
</video>
<figcaption>PadForge's own window for another PC: Watch on the Remote Play page, the other PC's picture, the keyboard and mouse given to it and taken back, the sound, the quality and the full screen, recorded live in PadForge 7.0.0 in 1 minute 7 seconds. Both PCs of the film ran on one computer. The race is our own. The narration is a generated voice, with English captions. The Sonic the Hedgehog theme's picture: Sonic on Kronos Island, a frame of the Sonic Frontiers trailer from SEGA's own YouTube channel, CC BY 3.0, found on Wikimedia Commons. The Sonic the Hedgehog logo is a trademark of SEGA. <a href="https://padforge.org/assets/video/padforge-tutorial-remote-play-pc-to-pc-transcript.txt">Read the transcript</a>.</figcaption>
</figure>

From here on, *your PC* is the one you sit at, and *the other PC* is the one you watch. The window needs this:

- PadForge and its [engine](dashboard.md) run on both PCs, and the two are paired in [Remote Link](../guides/remote-link.md).
- On the other PC, **Enable Remote Play** is on. On your PC it may be off.
- The two have a direct connection. In the same home they do. From farther away, join both to one [ZeroTier](#away-from-home) network.

Then watch the other PC:

1. On your PC, press **Watch** beside the other PC. The button is on the Remote Link page under **Paired PCs**, and on the Remote Play page on the **Watch Another PC** card. It shows while the other PC is connected and its PadForge has Remote Play.
2. A window opens and says **Allow It on GAMING-PC**, with the other PC's name.
3. On the other PC, press **Allow** on the [card that asks](#the-card-that-asks). Check **Remember for This Device** there, and it does not ask about your PC again.
4. The other PC's picture and sound come up in the window.

<!-- SCREENSHOT: remote-play-watch-card -->
![The Watch Another PC card on the Remote Play page, with a paired PC and its Watch button](https://padforge.org/docs/images/remote-play-watch-card.png)

<!-- SCREENSHOT: remote-play-watch-window -->
![The desktop of a second PC in a window of PadForge, with a bar for sound, picture and full screen](https://padforge.org/docs/images/remote-play-watch-window.png)

The controllers that your PC shares over Remote Link play on the other PC. Each one gets a new Xbox Series X|S controller there, unless one of its virtual controllers uses it already.

A Switch 2 controller on Bluetooth waits, and so do [a few others](https://padforge.org/docs/devices/supported/#bluetooth-le) that PadForge connects to by itself when they are in range. One of those can be a neighbor's. Assign it to a virtual controller on the other PC once, on its [Devices](devices.md#used-by) page. After that it plays there at once.

Each PC you watch has a window of its own. When it is open already, **Watch** brings it to the front. Close the window or press **Stop** in it to end the picture. While the window is minimized, the other PC sends nothing, and while the picture shows, your PC's screen saver waits.

### Your keyboard and mouse on the other PC

The other PC has to allow that. Check **Let It Control This PC Too** on its card, or turn on **Control This PC** later on its Remote Play page, on the row of your PC under **Devices**.

Then click anywhere in the picture. From that click on, your keyboard and mouse work on the other PC, with Alt+Tab, the Windows key and the volume keys, and your own pointer is hidden. Press **Ctrl+Alt+Shift+Z** to get them back. The bar over the picture says how it stands, for example **Press Ctrl+Alt+Shift+Z to get your keyboard and mouse back from GAMING-PC.** In a browser the same keys open the page's menu instead.

Without a mouse, press Tab until a line comes up above the picture, and then Enter. In full screen Tab opens the bar instead.

You also get them back when another window comes to the front on your PC, when the picture stops, and when Windows shows the lock screen or a security prompt on your PC.

- Ctrl+Alt+Del and Windows+L act on your PC and give you the keyboard and the mouse back. Ctrl+Shift+Esc opens the Task Manager of the other PC.
- Num Lock changes on both PCs.
- Windows on your PC still counts five taps of Shift and may offer Sticky Keys.
- When you unplug a keyboard while you hold a key on it, the key stays held on the other PC. Press it again, or take the keyboard and the mouse back.
- A finger or a pen on your PC's screen stays on your PC.
- Your PC's engine has to run. When it stops, or when **Hide Devices from Games** is turned off in your PC's [Settings](settings.md), you get the keyboard and the mouse back.

### Full screen

Press F11 or Alt+Enter, or the **Full Screen** button, to see the picture alone. Move the pointer to the top edge for the bar, which goes away again after three seconds. Tab brings it too, and so does a tap with a finger. F11, Alt+Enter, Esc and **Leave Full Screen** in the bar lead back to the window.

While your keyboard and mouse work on the other PC, these keys go there. Press Ctrl+Alt+Shift+Z first.

<!-- SCREENSHOT: remote-play-watch-fullscreen -->
![A game from a second PC in full screen, with PadForge's bar at the top edge](https://padforge.org/docs/images/remote-play-watch-fullscreen.png)

### Sound and picture

The speaker button in the bar turns the other PC's sound on and off, and the slider beside it is its volume on your PC. The button with the gear opens **Picture Settings**:

| **Picture Settings** | What it does | Default |
|---|---|---|
| **Quality** | **Least Delay**, **Balanced** or **Best Picture**, as in [the menu on a device](#the-menu-on-the-device). When your PC is too slow for the picture, the other PC sends it less, and a line below says so. Pick a quality, or the same one again, to try the full picture. | **Balanced** |
| **Display** | Which of the other PC's displays you see. The list is there when it has more than one. | **Primary Display** |
| **Picture** | **Whole** shows all of the other PC's screen. **Fill the Window** makes it larger until no border is left, which cuts off two of its sides. | **Whole** |
| **Pointer Size** | How large the other PC's mouse pointer is in the picture, from 1.0× to 5.0×. | 1.0× |

PadForge remembers these picks, the sound and the window's place for each PC you watch. It keeps the last 32 PCs.

Two PCs can watch each other, each in a window of its own. Each one then sends its sound without what its own PadForge plays, or it would go round in a circle. A game that PadForge started is left out as well. When one of the two watches in a browser, or when both have Windows 10 before version 2004, the sound does go round. Turn it off on one side then.

### What the window says

Most of its words mean the same as [on a device](#what-the-words-on-the-device-mean). These are its own:

| The window says | What to do |
|---|---|
| **Looking for GAMING-PC** | Your PC has no connection to the other one. Check that PadForge and its engine run on both, and that Remote Link is on in both. |
| **GAMING-PC Needs a Newer PadForge** | Update PadForge on the other PC. |
| **No Direct Connection** | The two PCs reach each other only through a relay, and a relay does not carry the picture. Put both on one network, or join both to one ZeroTier network. PadForge goes on by itself. |
| **Stopped on GAMING-PC** | Somebody ended the picture there. **Watch Again** asks again. |
| **This PC Cannot Show It**, **Windows’ own decoder for H.264 video does not work here. On an N edition of Windows, install the Media Feature Pack.** | The other PC sends H.264 video, and an N edition of Windows comes without the decoder for it. Microsoft's Media Feature Pack adds it. |
| **This PC Cannot Show It**, **The graphics card here failed again and again. Updating its driver can help.** | Update the driver of your PC's graphics card and press **Try Again**. |

---

## What you need

- PadForge has to be open on the PC, with its [engine](dashboard.md) running. The engine starts by itself unless **Auto-Start Engine on Launch** is off in [Settings](settings.md).
- An N edition of Windows also needs Microsoft's Media Feature Pack.
- The device needs a browser that can show the picture. Safari can from version 15.4, Chrome and Edge from version 87, and Firefox from version 132.
- Both have to be on one network. [Away from home](#away-from-home) that is a ZeroTier network.

The picture is HEVC video where the PC's graphics card can encode it and the device has hardware that plays it. Everywhere else it is H.264 video. PadForge picks by itself, so there is nothing to set. Safari has HEVC for this from version 18 and Chrome from version 136, and neither one has been tried with it. Firefox and Edge 159 have none for this and get H.264.

So far Remote Play has been played from an iPhone, at home and over ZeroTier, with a PC on Windows 11 that has an NVIDIA graphics card. Nobody has tried Windows 10, Windows on ARM, a graphics card from AMD, Intel or Qualcomm, an HDR display, a display turned upright, an Android device or a second PC yet.

Up to four devices can watch at the same time. Each one that plays has a controller of its own on the PC.

---

## The Remote Play page on the PC

The page is behind the **Remote Play** tile under **Extras**, in the **More Ways to Play** group. The switch on the tile and **Enable Remote Play** at the top of the page are the same. It is off until you turn it on.

<!-- SCREENSHOT: extras-remote-play -->
![The Remote Play page in PadForge with its switch turned on, a QR code, the address under it and a list of three devices](https://padforge.org/docs/images/extras-remote-play.png)

The card under the switch says how things stand:

| The card says | What it means |
|---|---|
| **Off. No device can watch this PC.** | The switch is off. |
| **The engine is stopped. Devices can watch when it starts.** | Start the engine on [Home](dashboard.md). |
| **Starting…** | PadForge is opening the address. This takes a moment. |
| **Ready. Nobody is watching.** | You can connect a device. |
| **Watching now: Sam (iPhone).** | These devices are watching. |
| **Paused until 10:30 PM.** | You [paused](#stop-pause-and-block) Remote Play. |

Any other line there names what is in the way, such as another program that holds the port. [Troubleshooting](#troubleshooting) says what to do about it.

The **Connect a Phone, Tablet or PC** card has the QR code and the address, for example `https://192.168.1.100:8080/play`. **Copy Address** copies it. It is the PC's address in your home network, also while a VPN is on, and it changes by itself when the PC moves to another network.

While Remote Play is on, Home shows a tile for it with the line of the first card. Its **Show QR** button opens the page.

---

## Port, firewall and profiles

Remote Play uses the address and the port of the [Web Controller](../guides/web-controller.md), 8080 unless you change it. Either one works without the other. The setting is **Web Controller Port** under **More**, on both pages. PadForge opens the port in Windows Firewall by itself, TCP for the page and UDP for the picture and the sound. A firewall from another maker needs both opened by hand.

Remote Play belongs to the PC and not to a [profile](../guides/profiles.md). Its switch, its devices and a pause stay the same when the profile changes. While Remote Play is on, a profile does not change the port in use either, so a game that brings its own profile does not cut the picture. The profile keeps its own port and uses it the next time you switch to it while Remote Play is off. A port you set yourself is the active profile's too.

---

## Privacy

- Nobody sees anything before you press **Allow**, unless you gave the device **Always Allow**. The page itself opens for anyone on your network and in your ZeroTier network.
- The picture, the sound and what you press go straight between the PC and the device, encrypted. Nothing goes through a server on the internet, and there is no account. There is one exception: at an address that starts with `http://`, what you press is not encrypted.
- [Away from home](#away-from-home) ZeroTier carries all of that. Where it finds no direct way between the two, its servers pass the data on, encrypted so that they cannot read it.
- PadForge saves nothing of the picture or the sound.
- PadForge's settings file keeps this for each device on the **Devices** card: its name, your answer, when it came on the list and when it last watched, what was picked in its menu, and a fingerprint of the key its browser holds. The fingerprint cannot be turned back into the key.
- For each PC you watched in [PadForge's own window](#in-padforges-own-window) the file keeps that PC's fingerprint, your picks, the sound and the window's place.
- While PadForge keeps an output of this PC muted, the file also holds which one, so that the sound comes back after a crash.
- The browser keeps its key in a cookie for up to 400 days, and beside it the PC's name and the picks of the menu.
- [Problem recordings](problem-recorder.md) leave out the names of the devices and all these fingerprints.

---

## What Remote Play cannot show or play

| What | Why |
|---|---|
| Security prompts and the lock screen | When Windows asks for permission or the PC is locked, the picture stands still and the device says **Waiting for Windows**. Windows keeps those screens private. Answer the prompt at the PC, and the picture goes on. |
| Protected video | Films from many streaming services come out black. Windows blacks them out before PadForge gets the picture. |
| Sound that a program keeps for itself | A music or video player can be set to take the sound output for itself alone. The device does not hear it. |
| Sound on another output | The device hears the PC's default output, and not what a program sends to a second one. |

The last row has an exception. On HDMI and many USB outputs Windows sets the volume itself. While such an output is turned down or muted, by you or by **Mute This PC While Streaming**, PadForge takes the sound of all programs at full strength. The device then also hears what plays on another output, for example the voices in your headset.

On Windows 10 a yellow frame can stand around the PC's display while a device watches. Windows draws it, on a PC where PadForge cannot take the picture in its usual way, such as some laptops with two graphics cards.

The limits of touch, mouse and keyboard are under [What it does not do](#what-it-does-not-do).

---

## Troubleshooting

### The page does not open

1. Check that the PC is on and not asleep. The page cannot wake it.
2. Look at the first card on the Remote Play page. It has to say **Ready. Nobody is watching.** or name a device that is watching.
3. Check that the device is on the same network as the PC. A phone on mobile data is not, and a guest Wi-Fi often keeps devices apart. Turn off a VPN on either one. [Away from home](#away-from-home), check that ZeroTier runs on both and that the address is the one the card shows for **ZeroTier**.
4. Compare the address, with `https://` at its start and the port after the colon.
5. If you use a firewall other than Windows Firewall, allow TCP and UDP on that port.

The card may say **Another program or Windows holds port 8080, so no device can open the page. Choose another port under More.** Open **More**, change **Web Controller Port** and scan the new QR code. If you close the other program instead, PadForge takes the port again within a few seconds. **Access denied for port 8080 (run as admin)** has the same cure: choose another port.

### The browser says the connection is not private

Every browser says that before it opens the page the first time. [The warning in your browser](#the-warning-in-your-browser) has the steps for each one.

### The device waits, and no card comes up

The page says **Allow It on GAMING-PC**, and you see nothing on the PC.

- The card is on the screen where PadForge's window is. Look at your other display.
- An open dialog of PadForge holds the card back, and its minute runs on. Close the dialog.
- A game in exclusive full screen covers the card. Switch the game to borderless, or press Alt+Tab.
- Answer on the Remote Play page instead, under **Waiting for You**.

### It asks again although you checked Remember for This Device

The device came as a new one. That happens with another browser, a private window, cleared browser data or another address of the PC. The PC's address in a ZeroTier network is another one too. To keep the address at home, give the PC a fixed one in your router.

If the Remote Play page says **HTTPS could not be set up, so PadForge cannot recognize a device and asks about it every time**, the address starts with `http://` and the card has no **Remember for This Device** box. The [Web Controller](../guides/web-controller.md) page shows the reason.

### The page opens, and there is no picture

| You see | What to do |
|---|---|
| On the device: **No Picture**, **The picture does not get here from GAMING-PC.** | The page came through and the picture did not. Allow UDP on the same port in your firewall. Leave a guest Wi-Fi, and turn off a VPN. |
| On the PC: **Another program or Windows holds UDP port 8080, so no picture can be sent. Choose another port under More.** | Change **Web Controller Port** under **More** and scan the new QR code. |
| On the device: **No Picture**, **GAMING-PC could not encode the picture. If it has an N edition of Windows, install the Media Feature Pack there.** | Press **Try Again**. If that does not help and the PC runs another edition, restart PadForge there and update the driver of its graphics card. |
| On the device: **No Display** | The PC has no screen connected. Connect one. |
| On the device: **This Browser Cannot Show It** | Update the browser or use another one. On an iPhone, Lockdown Mode turns the picture off. |
| On the device: **Tap to Play** or **Click to Play** | The browser plays nothing by itself, for example on a phone that saves power. Press **Play**. |
| On the device: **Waiting for Windows** | A security prompt or the lock screen is up on the PC. Answer it there. |
| A black picture with sound | The video is protected. |

### The picture stutters or looks coarse

PadForge lowers the quality by itself when the network cannot carry it, and raises it again when it can. When the device is the slow one, it gets a smaller picture and [its menu says so](#the-menu-on-the-device).

1. Connect the PC to the router with a cable.
2. Take the phone closer to the router, and use its 5 GHz network.
3. Set **Quality** to **Least Delay** in the menu on the device. That also helps when the picture comes later and later.
4. Let fewer devices watch at once.

### There is no sound

1. Tap the picture once. Until then the browser keeps it silent.
2. Check **Sound** in the menu on the device, and the device's own volume.
3. Check that the PC plays the sound on its default output. Remote Play sends that one.
4. A player that keeps the sound output for itself cannot be heard. Turn off its exclusive mode.

### The PC itself is silent

**Mute This PC While Streaming** is on, and a device watches or lost its connection less than two minutes ago. Turn the setting off under **More** on the Remote Play page, or turn the sound on in Windows for this one time. If PadForge ended without warning meanwhile, start it again. It turns the sound on by itself.

### The game does not react

1. If the pad is gray, it has no connection to the PC. Wait a moment, or load the page again.
2. Open [Devices](devices.md) on the PC and select **Remote Play:** with the device's name. Press a button and watch **Test Inputs**.
3. If the inputs move there, look at **Used By** under them. The device has to be on a virtual controller. PadForge makes none by itself while **Automatic Virtual Controller** is off or no room is left for another controller.
4. A controller connected to the phone needs one press before the browser shows it to the page.

If two controllers move together, see [Another PC](#another-pc).

### Touches, clicks or keys do nothing on the PC

1. Open the menu on the device and read the line under **Touch** or **Mouse and Keyboard**. If it names **Control This PC**, the device may not control the PC yet. [Give it the right](#give-the-right-and-take-it-back).
2. Check that **Touch** is not **Off**.
3. Take your other fingers off the pad and tap farther from its controls, or hide the pad.
4. Look at the PC. While a security prompt or the lock screen is up, it takes nothing from a device.
5. Some games know no touch. Set **Touch** to **Touchpad** there, and your finger moves a mouse.

In the [window that shows another PC](#in-padforges-own-window), click into the picture first. The bar over it says when the other PC does not allow your keyboard and mouse yet. If it says **Windows kept your keyboard and mouse on this PC. Click the picture again**, click once more.

### Your keyboard and mouse do nothing on your own PC

They work on the other PC, the one in the window. Press **Ctrl+Alt+Shift+Z** to get them back.

### What the words on the device mean

Before it plays, the page shows a word or two on a small card, over a dimmed pad.

<!-- SCREENSHOT: remote-play-page-start -->
![Remote Play's page on a phone, with a Play button over a dimmed gamepad](https://padforge.org/docs/images/remote-play-page-start.png)

| The device says | What happened | What to do |
|---|---|---|
| **No Answer Yet** | The PC does not answer. | Check that PadForge runs and Remote Play is on. The page keeps trying. |
| **No Answer** | Nobody pressed a button on the card within a minute. | Press **Ask Again**. |
| **Not Allowed**, **The answer on GAMING-PC was Don’t Allow.** | Somebody said no. | Wait for the countdown and press **Ask Again**. |
| **Not Allowed**, **GAMING-PC does not show its screen to this device. Its Remote Play page can change that.** | The device has **Never Allow**. | Change it under **Devices** on the PC, or press **Remove** there. |
| **Not Yet**, **GAMING-PC takes no new request from this address yet.** | This device, or another one behind the same address, asked too soon after a no or after two cards nobody answered. | Wait for the countdown. |
| **Other Devices Are Asking** | Three questions wait on the PC. | Answer those first. |
| **Four Devices Are Watching** | No place is free. | Stop one of them. |
| **Remote Play Is Paused** | You paused it. The page says until when. | Press **Resume** on the PC. |
| **Remote Play Is Not Running** | The switch is off, the engine stopped, or PadForge closed. | Open PadForge on the PC, start its engine and turn Remote Play on. |
| **Stopped on the PC**, **PadForge on GAMING-PC ended the picture here.** | Somebody pressed **Stop**, **Stop All** or **Remove** there. At an address with an access code it may also be that **New Code** was pressed. | Press **Play Again**. If the code is new, the page then says to use the full address from the PC. |
| **Playing on Another Page** | The same device plays in another tab. | Press **Play Here** to bring it over. |
| **Connection Lost** | The PC did not come back within two minutes. | Press **Try Again**. |

---

## Related pages

- [Play your PC on your phone](https://padforge.org/docs/guides/remote-play/): the first connection step by step.
- [Web Controller](../guides/web-controller.md): a phone as a controller without the PC's picture, and the pads you build for Remote Play.
- [Devices](devices.md): the rows of the devices that play, and how to assign them.
- [Connection Overlays](connection-overlays.md): how long the note about a watching device stays, and where it shows.
- [Automation](automation.md): what other programs may do with Remote Play.
- [Remote Link](../guides/remote-link.md): how to pair two PCs, and controllers of one PC on another.
- [Remote Play Internals](https://padforge.org/docs/reference/remote-play-internals/): how it works inside, for developers.

---

*Last updated for PadForge 7.0.0.*
