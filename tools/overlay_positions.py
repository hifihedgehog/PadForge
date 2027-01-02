#!/usr/bin/env python3
"""
Write the layout classes of the 2D pictures: where each picture lies on its
controller's base, how large it is and what it is for.

Each controller is drawn by an art script of its own. This runs the script, which
writes the pictures and returns the place of every one of them, and puts the places
into PadForge.App/Models2D/ControllerOverlayLayout.cs.

Usage:
    pip install opencv-python numpy scipy shapely
    python tools/overlay_positions.py
    python tools/overlay_positions.py --only SteamController2Layout

With --only it builds one layout and rewrites its class alone.
"""

import os
import sys
import numpy as np
import cv2

PROJ_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODELS_DIR = os.path.join(PROJ_ROOT, "PadForge.App", "2DModels")


def process_xbox360():
    """Build the Xbox 360 Controller layout from tools/xbox_360_art.py.

    That module draws the controller from the meshes of its 3D model, in the
    white of 2005, and returns every control's rect by construction, as the
    DualShock 3 flow does. The file and target names are the ones the
    layout has always had. The triggers at rest stand beside their press
    pictures in what it returns, and they are longer than those, since they
    go on behind the bumpers.
    """
    print("Drawing Xbox 360 art...")
    return _art_script("xbox_360_art").build(os.path.join(MODELS_DIR, "XBOX360"))


def process_ds4():
    """Build the DualShock 4 layout from tools/dualshock4_art.py.

    That module draws the second version of the controller, with the strip of
    light in the touchpad, from the meshes of its 3D model and returns every
    control's rect by construction, as the DualShock 3 flow does. It writes
    the light bar's two masks as well and prints where they stand, for
    PadPage.BuildLightbarPreview and the web server's own list.
    """
    print("Drawing DualShock 4 art...")
    return _art_script("dualshock4_art").build(os.path.join(MODELS_DIR, "DS4"))


def process_dualsense():
    """Build the DualSense layout from tools/dualsense_art.py.

    That module draws this controller from the meshes of its 3D model and
    returns every control's rect by construction, as the DualShock 3 flow
    does. The triggers at rest are among them, in pictures of a size of
    their own, so the row in LAYOUTS goes without the pass that adds them.
    """
    print("Drawing DualSense art...")
    return _art_script("dualsense_art").build(os.path.join(MODELS_DIR, "DualSense"))


def process_dualsense_edge():
    """Build the DualSense Edge layout from tools/dualsense_edge_art.py.

    That module draws the Edge from the meshes of its 3D model and returns
    every control's rect by construction, as the DualShock 3 flow does. The
    two Fn buttons stand below the sticks, and the two back buttons beside
    the grips."""
    print("Drawing DualSense Edge art...")
    return _art_script("dualsense_edge_art").build(os.path.join(MODELS_DIR, "DUALSENSEEDGE"))


def process_xbox_one_s():
    """Build the Xbox One S layout from tools/xbox_one_art.py.

    That module draws the controller with the means of the Xbox Series
    script and from the same 3D model, and returns every control's rect by
    construction.
    """
    print("Drawing Xbox One S art...")
    return _art_script("xbox_one_art").build(os.path.join(MODELS_DIR, "XBOXONE"))


def process_xbox_series():
    """Build the Xbox Series X|S layout from tools/xbox_series_art.py.

    That module draws the controller from the meshes of its 3D model and
    returns every control's rect by construction, as the DualShock 3 flow
    does.
    """
    print("Drawing Xbox Series art...")
    return _art_script("xbox_series_art").build(os.path.join(MODELS_DIR, "XBOXSERIES"))


def process_switchpro():
    """Build the Nintendo Switch Pro Controller layout from
    tools/switch_pro_art.py.

    That module draws this controller from the meshes of its 3D model and
    returns every control's rect by construction, as the DualShock 3 flow
    does. The targets of the letter buttons follow the letters, so ButtonA
    is the one on the right. ZL and ZR are digital and keep the Trigger
    typing: the preview bridge drives the fill 0/1, so a press shows the
    full highlight.
    """
    print("Drawing Switch Pro art...")
    return _art_script("switch_pro_art").build(os.path.join(MODELS_DIR, "SWITCHPRO"))


def process_switch2pro():
    """Build the Nintendo Switch 2 Pro Controller layout from
    tools/switch_2_pro_art.py.

    That module draws this controller from the meshes of its 3D model and
    returns every control's rect by construction, as the DualShock 3 flow
    does. Its
    target names are the preview grammar the 2D/3D art and the raw bridge
    share, and NintendoPreviewMap maps the switch2-pro wire onto the three
    the first controller does not have: GR b18, GL b19, C b20.
    """
    print("Drawing Switch 2 Pro art...")
    return _art_script("switch_2_pro_art").build(os.path.join(MODELS_DIR, "SWITCH2PRO"))


def _add_trigger_base_entries(results):
    """For each Trigger element, emit a paired TriggerBase entry that
    points at the rest-state PNG (same filename minus '-Active' or
    '_Active') and shares position/size. View renders TriggerBase
    always-visible below Trigger, giving the trigger silhouette a
    rest-state visual under the active-press fill overlay."""
    out = []
    for entry in results:
        out.append(entry)
        fn, target, etype, x, y, w, h = entry
        if etype != "Trigger":
            continue
        # Strip Active suffix in either form
        rest_fn = fn.replace("_Active.png", ".png").replace("-Active.png", ".png")
        if rest_fn == fn:
            continue  # no -Active suffix → can't derive rest filename
        out.append((rest_fn, target + "Base", "TriggerBase", x, y, w, h))
        print(f"  TRIG-BASE  {target+'Base':20s}: {rest_fn} at ({x},{y}) {w}x{h}")
    return out


def _hit_polygons(overlay_path, _cache={}):
    """Trace the overlay's opaque region into simplified polygons for
    per-pixel hit-testing (the view clips the hover/click rectangle to
    this geometry, so a control only answers where its art shows).

    The mask is dilated a few native pixels first so thin strokes (the
    ZL/ZR arcs, D-pad arrow outlines) keep a comfortable grab margin
    while still hugging the visible art. Points are emitted normalized
    to the image so the view scales them to the rendered entry size.
    Returns "x,y x,y ...;x,y ..." (one group per polygon) or None.
    """
    if overlay_path in _cache:
        return _cache[overlay_path]
    ov = cv2.imread(overlay_path, cv2.IMREAD_UNCHANGED)
    if ov is None or ov.ndim < 3 or ov.shape[2] < 4:
        _cache[overlay_path] = None
        return None
    h, w = ov.shape[:2]
    mask = (ov[:, :, 3] > 25).astype(np.uint8)
    k = max(7, int(round(min(w, h) * 0.06)))
    if k % 2 == 0:
        k += 1
    mask = cv2.dilate(mask, np.ones((k, k), np.uint8))
    contours, _ = cv2.findContours(mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    polys = []
    for c in contours:
        if cv2.contourArea(c) < 30:
            continue
        eps = 0.004 * cv2.arcLength(c, True)
        c = cv2.approxPolyDP(c, eps, True).reshape(-1, 2)
        if len(c) < 3:
            continue
        polys.append(" ".join("%.4f,%.4f" % (px / w, py / h) for px, py in c))
    result = ";".join(polys) if polys else None
    _cache[overlay_path] = result
    return result


def process_steamdeck():
    """Build the Steam Deck layout from tools/steam_deck_art.py.

    That module draws the Deck from the meshes of its 3D model and returns
    every control's rect by construction, as the DualShock 3 flow does. The
    paddle target names follow the translator, not Valve's letters:
    PhysicalSlotResolver maps button_back_right -> Paddle1,
    button_back_left -> Paddle2, button_back_right_upper -> Paddle3,
    button_back_left_upper -> Paddle4. So R4=Paddle1, L4=Paddle2,
    R5=Paddle3, L5=Paddle4.
    """
    print("Drawing Steam Deck art...")
    return _art_script("steam_deck_art").build(os.path.join(MODELS_DIR, "STEAMDECK"))


def _art_script(name):
    """Import one of the art scripts beside this one."""
    import importlib.util
    spec = importlib.util.spec_from_file_location(
        name, os.path.join(os.path.dirname(os.path.abspath(__file__)), name + ".py"))
    art = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(art)
    return art


def process_steamcontroller():
    """Build the 2015 Steam Controller layout from
    tools/steam_controller_2015_art.py.

    That module draws this controller from the meshes of its 3D model and
    returns every control's rect by construction, as the DualShock 3 flow
    does.
    """
    print("Drawing 2015 Steam Controller art...")
    return _art_script("steam_controller_2015_art").build(os.path.join(MODELS_DIR, "STEAMCONTROLLER"))


def process_steamcontroller2():
    """Build the 2026 Steam Controller layout from
    tools/steam_controller_2026_art.py.

    That module draws this controller from the meshes of its 3D model and
    returns every control's rect by construction, as the DualShock 3 flow
    does. Its trackpads are turned, so their Touchpad entries carry a frame
    as well.
    """
    print("Drawing 2026 Steam Controller art...")
    return _art_script("steam_controller_2026_art").build(os.path.join(MODELS_DIR, "STEAMCONTROLLER2"))


def process_dualshock3():
    """Build the DualShock 3 layout from tools/dualshock3_art.py.

    That module draws this controller from a measured front photograph and
    returns every control's rect by construction.
    """
    print("Drawing DualShock 3 art...")
    return _art_script("dualshock3_art").build(os.path.join(MODELS_DIR, "DS3"))


HEADER = [
    "// AUTO-GENERATED by tools/overlay_positions.py -- do not edit manually",
    "namespace PadForge.Models2D;",
    "",
    "public enum OverlayElementType { Button, Trigger, TriggerBase, StickRing, StickClick, FaceButtonGroup, Touchpad, Decal }",
    "",
    "public record OverlayElement(string ImageFile, string TargetName, OverlayElementType ElementType, double X, double Y, double Width, double Height, string HitPath = null, PadFrame Frame = null);",
    "",
]


def _class_lines(class_name, data, base_path, stick_travel):
    """One layout's C# class."""
    ov_dir = os.path.join(MODELS_DIR, base_path.split("/")[1])
    lines = [
        f"public static class {class_name}",
        "{",
        f"    public const int BaseWidth = {data['base_width']};",
        f"    public const int BaseHeight = {data['base_height']};",
        f'    public const string BasePath = "{base_path}";',
        f"    public const double StickMaxTravel = {stick_travel};",
        "",
        "    public static readonly OverlayElement[] Overlays =",
        "    {",
    ]
    pictures = {target: fn for fn, target, *_ in data["results"]}
    for fn, target, etype, x, y, w, h, *frame in data["results"]:
        args = f'"{fn}", "{target}", OverlayElementType.{etype}, {x}, {y}, {w}, {h}'
        # A canted pad leaves the corners of its box empty, and so does a
        # round one. Its touch surface, which has no picture, answers by the
        # one of its click.
        round_pad = etype == "Touchpad" and data.get("round_pads")
        shape = pictures[f"{target}Click"] if frame or round_pad else fn
        hit = _hit_polygons(os.path.join(ov_dir, shape)) if shape and etype not in ("TriggerBase", "Decal") else None
        if hit:
            args += f', "{hit}"'
        if frame:
            args += ", Frame: new({}, {}, {}, {}, {})".format(*frame[0])
        lines.append(f"        new({args}),")
    return lines + ["    };", "}"]


def generate_csharp(layouts, output_path):
    """Generate C# source file with overlay position data."""
    lines = list(HEADER)
    for i, layout in enumerate(layouts):
        lines += ([""] if i else []) + _class_lines(*layout)
    with open(output_path, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    print(f"\nGenerated: {output_path}")


def rewrite_class(layout, output_path):
    """Write one class into the source file and leave the others as they are."""
    with open(output_path, encoding="utf-8") as f:
        text = f.read()
    start = text.index(f"public static class {layout[0]}\n")
    end = text.index("\n}\n", start) + 3
    before = text[text.index("public static class "):start]
    with open(output_path, "w", encoding="utf-8") as f:
        f.write("\n".join(HEADER) + "\n" + before + "\n".join(_class_lines(*layout)) + "\n" + text[end:])
    print(f"\nRewrote {layout[0]} in {output_path}")


# Every layout: its C# class, its controller, the flow that builds it, its
# base picture, how far its sticks move on that, and whether its triggers
# get a rest-state picture under the press one.
#
# Steam Deck and the two Steam Controllers go without the last one: their
# base renders already draw the triggers at rest (unlike those of the two
# Switch Pros, whose triggers at rest are pictures of their own), and they
# have no rest-state trigger PNG for the pass to point at. The three Xbox
# controllers, the DualShock 4, the DualSense and the DualSense Edge go
# without it too, because their scripts return those pictures with a size of
# their own.
LAYOUTS = [
    ("Xbox360Layout", "Xbox 360", process_xbox360, "2DModels/XBOX360/XB360_base.png", 30, False),
    ("DualShock3Layout", "DualShock 3", process_dualshock3, "2DModels/DS3/DS3_base.png", 25, True),
    ("DS4Layout", "DualShock 4", process_ds4, "2DModels/DS4/DS4_V2_base.png", 25, False),
    ("DualSenseLayout", "DualSense", process_dualsense, "2DModels/DualSense/DualSense_base.png", 25, False),
    ("DualSenseEdgeLayout", "DualSense Edge", process_dualsense_edge, "2DModels/DUALSENSEEDGE/DualSense_base.png", 25, False),
    ("XboxOneSLayout", "Xbox One S", process_xbox_one_s, "2DModels/XBOXONE/XB1_S_base.png", 30, False),
    ("XboxSeriesXLayout", "Xbox Series X", process_xbox_series, "2DModels/XBOXSERIES/XBSeries_base.png", 30, False),
    ("SwitchProLayout", "Switch Pro", process_switchpro, "2DModels/SWITCHPRO/NSwitchPro_base.png", 25, True),
    ("Switch2ProLayout", "Switch 2 Pro", process_switch2pro, "2DModels/SWITCH2PRO/NSwitch2Pro_base.png", 25, True),
    ("SteamDeckLayout", "Steam Deck", process_steamdeck, "2DModels/STEAMDECK/SD_base.png", 28, False),
    ("SteamControllerLayout", "Steam Controller", process_steamcontroller, "2DModels/STEAMCONTROLLER/SC_base.png", 28, False),
    ("SteamController2Layout", "Steam Controller 2026", process_steamcontroller2, "2DModels/STEAMCONTROLLER2/SC2_base.png", 25, False),
]


def main(only=None):
    if only and only not in [row[0] for row in LAYOUTS]:
        sys.exit(f"There is no layout {only}. There are: {', '.join(row[0] for row in LAYOUTS)}")

    layouts = []
    for class_name, title, flow, base_path, stick_travel, rest_triggers in LAYOUTS:
        if only and class_name != only:
            continue
        print(f"\n=== {title} ===")
        data = flow()

        # Inject TriggerBase entries (rest-state trigger image under each
        # active-press blue overlay). Done after all profile-specific
        # processing so the rest-state inherits the final trigger
        # position/size.
        if rest_triggers:
            data["results"] = _add_trigger_base_entries(data["results"])

        # Hit-test precedence: the view's hover/click rectangles resolve to
        # the LAST-added overlay in an overlap, and every layout's trigger
        # bbox runs 10-70 px down behind its bumper (the lower part of the
        # trigger art is hidden by the body). With triggers emitted after
        # bumpers, a cursor well below the visible trigger arc highlighted
        # the trigger instead of the bumper (reported on Switch Pro,
        # measured on all six layouts). Stable-move Trigger + TriggerBase
        # entries to the front so bumpers win the shared band. Visual
        # stacking is unaffected (Z-indices are explicit in the view).
        trig = [r for r in data["results"] if r[2] in ("Trigger", "TriggerBase")]
        rest = [r for r in data["results"] if r[2] not in ("Trigger", "TriggerBase")]
        data["results"] = trig + rest
        print(f"\n  Total {title} overlays: {len(data['results'])}")

        # Sanity check
        bw, bh = data["base_width"], data["base_height"]
        for _, target, _, x, y, w, h, *_ in data["results"]:
            if x < -10 or y < -10 or x + w > bw + 10 or y + h > bh + 10:
                print(f"  WARNING [{title}]: {target} at ({x},{y}) {w}x{h} out of bounds (base {bw}x{bh})")
        layouts.append((class_name, data, base_path, stick_travel))

    output_path = os.path.join(PROJ_ROOT, "PadForge.App", "Models2D", "ControllerOverlayLayout.cs")
    if only:
        rewrite_class(layouts[0], output_path)
    else:
        generate_csharp(layouts, output_path)
    print("\nDone!")


if __name__ == "__main__":
    import argparse
    args = argparse.ArgumentParser()
    args.add_argument("--only", metavar="CLASS", help="build this layout alone and keep every other class")
    main(args.parse_args().only)
