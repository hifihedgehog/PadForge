"""Put a controller's flat 2D picture together in a colorway, to look at.

    python tools/flat_look.py 2DFOLDER PICTURE COLORWAY OUT.png
    python tools/flat_look.py SWITCH2PRO NSwitch2Pro_base tools/shells/Switch2Pro/Zelda40th out.png

COLORWAY is the folder of a recipe (its shell.json and pictures), or "plain"
for the controller's own colors. PadForge does the same in
Common/Shells/FlatPicture.cs, and the tests compare the two.

For each pixel the two paints of NAME.map.png are worked out and mixed by
its share. A paint in a fixed color is that color. A paint of a region is,
in this order: the region's color in the recipe, the paint's dark color in
look.json where the recipe makes the part it stands on light, the paint's
own plain color there, or the region's. Where NAME.at.png leads to a texel of
the same region, the recipe's pictures lie over that color: the front and
the back picture, read at the place on the model that NAME.on.png holds, and
the layout picture, read at the texel. A controller without an atlas has the
place on the model alone, and a picture lies on the paints of the regions it
names. The fine shading of the model has no part in this. Then the color is
lifted (flat_art.lift) and the paint's step is laid on.

A sign that the recipe leaves out gives way to what it is printed on. Where
a recipe brings a picture of the signs and NAME.signs.png leads to one of
them that is not left out, every sign that is painted there gives way, and
the picture's own lies over that, in the recipe's color for its region or in
its own.
"""
import json
import os
import sys

import cv2
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(HERE, "shell_kit"))
import compose  # noqa: E402
import flat_art as art  # noqa: E402

FLAT = os.path.join(os.path.dirname(HERE), "PadForge.App", "2DModels")
NUMBER = {n: i for i, n in enumerate(compose.NAMES)}


def rgb(text):
    return np.array([int(text[i:i + 2], 16) for i in (1, 3, 5)], float)


def colors_of(recipe):
    """The color of each region a recipe gives one, by name. The round
    plates of the DualShock 4, the X of the Xbox button and the grips of a
    DualSense Edge in a color of the DualSense have the shell's when they have
    none of their own."""
    colors = {compose.NAMES[i]: c for i, c in compose.colors(recipe).items() if c is not None}
    shared = {"DS4": "middle", "XboxSeries": "guide", "DualSense": "grips"}.get(recipe["family"])
    if shared and "shell" in colors:
        colors.setdefault(shared, colors["shell"])
    return colors


def weighed(picture):
    """A picture as it is read: its colors, 0 to 255, weighed by its alpha,
    which comes fourth, 0 to 1."""
    p = picture.astype(np.float32)
    p[..., 3] /= 255
    p[..., :3] *= p[..., 3:]
    return p


def read(picture, across, down):
    """What a weighed picture shows at places from 0 to 1, mixed from the
    four texels around each. Past the edge it is the edge's own."""
    h, w = picture.shape[:2]
    x, y = across * w - 0.5, down * h - 0.5
    a, b = np.floor(x).astype(int), np.floor(y).astype(int)
    fx, fy = (x - a)[:, None], (y - b)[:, None]
    left, right = np.clip(a, 0, w - 1), np.clip(a + 1, 0, w - 1)
    top, bottom = np.clip(b, 0, h - 1), np.clip(b + 1, 0, h - 1)
    return ((picture[top, left] * (1 - fx) + picture[top, right] * fx) * (1 - fy)
            + (picture[bottom, left] * (1 - fx) + picture[bottom, right] * fx) * fy)


def look(folder, name, colorway):
    with open(os.path.join(FLAT, folder, "look.json"), encoding="utf-8") as f:
        made = json.load(f)
    plain = {k: rgb(v) for k, v in made["colors"].items()}
    paints = made["pictures"][name]
    files = [os.path.join(FLAT, folder, name + ending) for ending in (".map.png", ".at.png", ".on.png", ".signs.png")]
    share, places, fronts, signs = (cv2.imread(f, cv2.IMREAD_UNCHANGED) if os.path.exists(f) else None for f in files)
    # From here on the pixels that show something, one after the other. A
    # place is the region there and how far across and down it lies.
    shown = share[..., 3] > 0
    places, fronts, signs = (None if p is None else (p[shown][:, 0].astype(int), p[shown][:, 2] / art.PLACES, p[shown][:, 1] / art.PLACES)
                             for p in (places, fronts, signs))
    first, second = share[shown][:, 2].astype(int), share[shown][:, 1].astype(int)
    weight = share[shown][:, 0] / 255.0
    count = len(first)

    recipe = {} if colorway == "plain" else compose.recipe(colorway)
    colors, gone = (colors_of(recipe), compose.left_out(recipe)) if recipe else ({}, set())
    laid = []                   # picture, the regions it lies on or None for all, and where it is read
    for side, on in (("front", ["shell"]), ("back", ["back"])):
        if recipe.get(side) and fronts:
            region, x, y = fronts
            laid.append((weighed(compose.picture(colorway, recipe[side]["picture"])), recipe[side].get("on", on), region, 1 - x if side == "back" else x, y))
    if recipe.get("layout") and places:
        laid.append((weighed(compose.picture(colorway, recipe["layout"])), None, *places))

    def painted(which):
        out = np.zeros((count, 3))
        for i, paint in enumerate(paints):
            here = np.nonzero(which == i)[0]
            if "color" in paint:
                out[here] = rgb(paint["color"])
                continue
            name_ = paint["region"]
            own = rgb(paint["plain"]) if "plain" in paint else plain.get(name_)
            if "dark" in paint and art.is_light(colors.get(paint["on"], (0, 0, 0))):
                own = rgb(paint["dark"])
            c = np.tile(np.asarray(colors.get(name_, own), float), (len(here), 1))
            for picture, on, region, x, y in laid:
                if on is None or name_ in on:
                    fits = (region[here] == NUMBER[name_]) | (region[here] == art.ANY)
                    p = read(picture, x[here[fits]], y[here[fits]])
                    c[fits] = p[:, :3] + c[fits] * (1 - p[:, 3:])
                    for letter in gone & compose.CAPS.keys() if name_ == "buttons" else ():     # the cap below a letter that goes
                        fits = region[here] == NUMBER[letter]
                        p = read(picture, *(compose.below(letter, fronts[1][here[fits]], fronts[2][here[fits]]) if on is None else (x[here[fits]], y[here[fits]])))
                        c[fits] = p[:, :3] + c[fits] * (1 - p[:, 3:])
            out[here] = art.Tone(name_, paint["step"]).on(art.lift(c))
        return out

    leaves = np.array([p.get("region") in gone for p in paints])
    goes = np.stack([leaves[first], leaves[second]])
    over = np.zeros((count, 4))
    if recipe.get("signs") and signs:
        region, x, y = signs
        new = np.isin(region, [NUMBER[n] for n in art.PRINTED if n not in gone])
        p = read(weighed(compose.picture(colorway, recipe["signs"])), x[new], y[new])
        c = p[:, :3] / np.maximum(p[:, 3:], 1e-6)
        for name_, color in colors.items():
            c[region[new] == NUMBER[name_]] = color
        over[new] = np.hstack([art.lift(c) * p[:, 3:], p[:, 3:]])
        is_sign = np.array([p.get("region") in art.PRINTED for p in paints])
        goes |= new & np.stack([is_sign[first], is_sign[second]])
    weight = np.where(goes[0], 0.0, np.where(goes[1], 1.0, weight))[:, None]
    out = painted(first) * weight + painted(second) * (1 - weight)
    out = out * (1 - over[:, 3:]) + over[:, :3]
    image = np.zeros((*shown.shape, 4), np.uint8)
    image[shown, :3] = np.floor(np.clip(out, 0, 255) + 0.5)[:, ::-1]
    image[..., 3] = share[..., 3]
    return image


if __name__ == "__main__":
    folder, name, colorway, out = sys.argv[1:5]
    art.write(out, look(folder, name, colorway.replace("\\", "/").rstrip("/")))
