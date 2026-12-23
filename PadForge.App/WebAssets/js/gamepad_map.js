// PadForge: a controller read through the browser's Gamepad API, put into
// PadForge's normalized slots. The Browser Gamepad page forwards it as a
// device of its own, and Remote Play's page as part of its pad.
// BrowserGamepadForwardingTests holds these tables to the server's.
var GamepadMap = (function () {
    "use strict";

    // Standard mapping (W3C Gamepad, "standard"): browser button index to
    // PadForge slot. Triggers (6, 7) and the D-pad (12..15) are handled
    // separately: triggers are analog axes 2 and 5, the D-pad is one hat.
    var STD_BUTTON_TO_SLOT = { 0: 0, 1: 1, 2: 2, 3: 3, 4: 4, 5: 5, 8: 6, 9: 7, 10: 8, 11: 9, 16: 10 };
    var STD_TRIGGER_TO_AXIS = { 6: 2, 7: 5 };
    var STD_AXIS_TO_SERVER = [0, 1, 3, 4];
    // Extra browser buttons (17 and up) in standard mode land on PadForge's
    // extended slots in this order. Slot 16 is the touchpad click and is
    // never assigned. The server's GamepadExtendedSlots mirrors this table.
    var EXTRA_SLOTS = [11, 12, 13, 14, 15, 17, 18, 19, 20, 21];
    var STANDARD_BUTTON_COUNT = 17;
    var MAX_RAW_BUTTON_SLOT = 21;   // raw mode: browser index i -> slot i, skipping 16
    var MAX_AXES = 6;

    function quantizeStick(v) {
        if (typeof v !== "number" || isNaN(v)) v = 0;
        if (v < -1) v = -1; else if (v > 1) v = 1;
        // Piecewise so neutral is exactly 32767 and the ends are 0 and 65535.
        var raw = v < 0 ? Math.round(32767 + v * 32767) : Math.round(32767 + v * 32768);
        return raw < 0 ? 0 : raw > 65535 ? 65535 : raw;
    }
    function quantizeTrigger(v) {
        if (typeof v !== "number" || isNaN(v)) v = 0;
        if (v < 0) v = 0; else if (v > 1) v = 1;
        return Math.round(v * 65535);
    }
    // Opposing directions cancel: up+down is neutral on that axis.
    function composePov(up, down, left, right) {
        var x = (right ? 1 : 0) - (left ? 1 : 0);
        var y = (down ? 1 : 0) - (up ? 1 : 0);
        if (x === 0 && y === 0) return -1;
        var deg = Math.atan2(x, -y) * 180 / Math.PI;   // 0 = north, 90 = east
        if (deg < 0) deg += 360;
        return (Math.round(deg / 45) % 8) * 4500;
    }
    function rawButtonSlot(i) {
        // Raw mode: index i is slot i, slot 16 (touchpad click) is skipped, so
        // 16 and up shift by one, and anything past 21 is dropped.
        var slot = i < 16 ? i : i + 1;
        return slot <= MAX_RAW_BUTTON_SLOT ? slot : -1;
    }
    function isPressed(b) {
        if (b == null) return false;
        if (typeof b === "object") return !!b.pressed;
        return b > 0.5;
    }
    function buttonValue(b) {
        if (b == null) return 0;
        if (typeof b === "object") return typeof b.value === "number" ? b.value : (b.pressed ? 1 : 0);
        return b;
    }
    // Translate one Gamepad sample into {buttons:{slot:0|1}, axes:{code:raw}, pov:int|null}.
    function translate(gp, mode) {
        var out = { buttons: {}, axes: {}, pov: null, droppedButtons: 0, droppedAxes: 0 };
        var buttons = gp.buttons || [], axes = gp.axes || [];
        if (mode === "standard") {
            for (var i = 0; i < buttons.length; i++) {
                if (STD_BUTTON_TO_SLOT.hasOwnProperty(i)) out.buttons[STD_BUTTON_TO_SLOT[i]] = isPressed(buttons[i]) ? 1 : 0;
                else if (STD_TRIGGER_TO_AXIS.hasOwnProperty(i)) out.axes[STD_TRIGGER_TO_AXIS[i]] = quantizeTrigger(buttonValue(buttons[i]));
                else if (i >= 12 && i <= 15) { /* composed below */ }
                else if (i >= STANDARD_BUTTON_COUNT) {
                    var k = i - STANDARD_BUTTON_COUNT;
                    if (k < EXTRA_SLOTS.length) out.buttons[EXTRA_SLOTS[k]] = isPressed(buttons[i]) ? 1 : 0;
                    else out.droppedButtons++;
                }
            }
            out.pov = composePov(isPressed(buttons[12]), isPressed(buttons[13]), isPressed(buttons[14]), isPressed(buttons[15]));
            for (var a = 0; a < axes.length; a++) {
                if (a < STD_AXIS_TO_SERVER.length) out.axes[STD_AXIS_TO_SERVER[a]] = quantizeStick(axes[a]);
                else out.droppedAxes++;
            }
        } else {
            // Raw: forwarded axes keep the browser's values on a
            // centered scale (-1 -> 0, 0 -> 32767, +1 -> 65535). A trigger the
            // pad reports as an axis at -1 reads at the low end at rest. The
            // server returns each raw axis to the rest sampled at connection
            // when the session expires.
            for (var j = 0; j < buttons.length; j++) {
                var slot = rawButtonSlot(j);
                if (slot < 0) out.droppedButtons++;
                else out.buttons[slot] = isPressed(buttons[j]) ? 1 : 0;
            }
            for (var b = 0; b < axes.length; b++) {
                if (b < MAX_AXES) out.axes[b] = quantizeStick(axes[b]);
                else out.droppedAxes++;
            }
        }
        return out;
    }
    function neutralFor(mode, buttonCount, axisCount) {
        var fake = { buttons: [], axes: [] };
        for (var i = 0; i < buttonCount; i++) fake.buttons.push({ pressed: false, value: 0 });
        for (var a = 0; a < axisCount; a++) fake.axes.push(0);
        return translate(fake, mode);
    }

    // Whether a controller's motors can be driven from here. Chromium lists
    // the effects it can play. When the list exists and lacks dual-rumble,
    // empty included, the actuator cannot serve us.
    function canRumble(actuator) {
        if (!actuator || typeof actuator.playEffect !== "function") return false;
        return !(Array.isArray(actuator.effects) && actuator.effects.indexOf("dual-rumble") < 0);
    }

    return {
        EXTRA_SLOTS: EXTRA_SLOTS,
        STANDARD_BUTTON_COUNT: STANDARD_BUTTON_COUNT,
        translate: translate,
        neutralFor: neutralFor,
        canRumble: canRumble
    };
})();
