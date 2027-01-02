"""Make the small drawings and recipes FlatPictureTests works with, and what
comes of them.

    python -X utf8 PadForge.Tests/TestData/FlatPicture/make.py

It needs NumPy and OpenCV and writes everything else in this folder. Run it
again after a change of tools/flat_look.py or of what its maps hold
(tools/flat_art.py), and look at what git shows as changed.

drawings/FOLDER is a folder of the 2D art with one picture of 96 by 64
pixels, front. It shows no controller. Twelve bands stand for twelve regions.
Down each band the region's paint is mixed with a lighter one, a darker one,
the next region's and a fixed color, and signs are printed over every second
row of squares. "atlas" has a place on an atlas for each pixel and "bare" has
none, as the controllers without an atlas.

recipes/NAME is a colorway as tools/shells has them, in the smallest pictures
that show every rule: a front and a back picture that lie on some regions
alone, both with clear parts, a layout picture, a picture of the signs, and
signs that are left out.

FOLDER-NAME.png is the picture of a drawing in a recipe, made by
tools/flat_look.py. PadForge has to make the same of it.
"""
import json
import os
import sys

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "..", "..", "tools"))
import flat_art as art  # noqa: E402
import flat_look  # noqa: E402

WIDTH, HEIGHT = 96, 64
BANDS = ["shell", "back", "middle", "buttons", "dpad", "sticks", "bumpers", "triggers", "small", "guide", "grips", "touchpad"]
SIGNS = ["signs", "letterA", "letterB", "mark", "backsigns", "arrows"]
NUMBER = flat_look.NUMBER
Y, X = np.mgrid[:HEIGHT, :WIDTH]
ACROSS, DOWN = (X + 0.5) / WIDTH, (Y + 0.5) / HEIGHT


def places(region, across, down):
    """A map of places: blue, green and red in OpenCV's order."""
    place = np.round(np.dstack([down, across]) * art.PLACES)
    return np.where((region > 0)[..., None], np.dstack([region, place]), 0).astype(np.uint16)


def drawing(folder, atlas):
    paints = [dict(region=n, step=s) for n in BANDS for s in (0.0, 0.3, -0.4)]
    for i in range(1, len(paints), 9):
        paints[i]["plain"] = "#5E9C08"
    for name, on in (("grips", "back"), ("small", "shell")):
        paints[BANDS.index(name) * 3].update(on=on, dark="#203040")
    first_sign = len(paints)
    paints += [dict(region=n, step=0.1) for n in SIGNS] + [dict(color="#101012")]

    band, row, square = X // 8, Y // 16, Y // 8 % 2
    first, second = band * 3, np.choose(row, [band * 3 + 1, band * 3 + 2, (band + 1) % 12 * 3, np.full_like(band, len(paints) - 1)])
    printed = (square == 1) & (X % 8 > 1) & (X % 8 < 6)
    second = np.where(printed, first, second)
    first = np.where(printed, first_sign + (band + row) % len(SIGNS), first)
    share = (X * 7 + Y * 13) % 256
    cover = np.where((X == 0) | (Y == 0), 0, np.where((X == WIDTH - 1) | (Y == HEIGHT - 1), 128, 255))

    at = os.path.join(HERE, "drawings", folder)
    os.makedirs(at, exist_ok=True)
    regions = np.array([NUMBER[n] for n in BANDS])[band]
    art.write(os.path.join(at, "front.map.png"), np.dstack([share, second, first, cover]).astype(np.uint8))
    # Every seventh pixel shows a place of another region, and every
    # eleventh none.
    shown = np.where((X + Y) % 11 == 0, 0, np.where((X + 2 * Y) % 7 == 0, NUMBER["middle"], regions))
    if atlas:
        art.write(os.path.join(at, "front.at.png"), places(shown, ACROSS, DOWN))
    art.write(os.path.join(at, "front.on.png"), places(shown if atlas else np.full_like(shown, art.ANY), DOWN, 1 - ACROSS))
    # The signs of the picture lie half beside those that are painted, and a
    # stick is no sign.
    signs = np.array([NUMBER[n] for n in SIGNS + ["sticks"]])[(band + row + 1) % 7]
    art.write(os.path.join(at, "front.signs.png"), places(np.where((square == 1) & (X % 8 > 3), signs, 0), DOWN, ACROSS))

    colors = {n: "#%02X%02X%02X" % (40 + 12 * i, 200 - 9 * i, 20 * (i % 12)) for i, n in enumerate(BANDS + SIGNS)}
    colors["middle"], colors["letterA"] = "#000000", "#FFFFFF"
    with open(os.path.join(at, "look.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump({"colors": colors, "pictures": {"front": paints}}, f, indent=1)
        f.write("\n")


def picture(name, file, size, hue, clear):
    """A picture with a run of colors, clear in some places and half clear
    in others."""
    at = os.path.join(HERE, "recipes", name)
    os.makedirs(at, exist_ok=True)
    w, h = size
    y, x = np.mgrid[:h, :w]
    u, v = x / (w - 1), y / (h - 1)
    color = 127.5 + 127.5 * np.cos(2 * np.pi * (np.dstack([u + hue, v + hue + 0.33, u - v + hue + 0.66])))
    alpha = np.where((x // 4 + y // 4) % clear == 0, 0, np.where((x // 4 + y // 4) % clear == 1, 120, 255))
    art.write(os.path.join(at, file), np.dstack([color, alpha]).round().astype(np.uint8))


def recipe(name, family, colors, **more):
    at = os.path.join(HERE, "recipes", name)
    os.makedirs(at, exist_ok=True)
    with open(os.path.join(at, "shell.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump({"padforgeShell": 1, "family": family, "name": name, "colors": colors, **more}, f, indent=1)
        f.write("\n")


if __name__ == "__main__":
    drawing("atlas", atlas=True)
    drawing("bare", atlas=False)
    recipe("plain", "XboxSeries", {})
    recipe("colors", "XboxSeries", {"shell": "#D83B01", "back": "#FFFFFF", "sticks": "#000000", "signs": "none", "arrows": "#FFD400",
                                    "letters": "none", "letterB": "#00B7C3", "mark": "none"})
    recipe("pictures", "XboxSeries", {"shell": "#0063B1", "middle": "#767676", "letterA": "#E81123", "signs": "#F2F2F2", "mark": "none"},
           front={"picture": "front.png", "on": ["shell", "buttons", "small"]}, back={"picture": "back.png", "on": ["back", "grips", "shell"]},
           layout="layout.png", signs="signs.png")
    recipe("fronts", "Xbox360", {"shell": "#107C10", "back": "#5E5E5E", "letterX": "#0078D7"},
           front={"picture": "front.png", "on": ["shell", "sticks"]}, back={"picture": "back.png", "on": ["back", "dpad"]})
    for name in ("pictures", "fronts"):
        picture(name, "front.png", (48, 30), 0.1, 7)
        picture(name, "back.png", (40, 28), 0.5, 5)
    picture("pictures", "layout.png", (32, 32), 0.8, 4)
    picture("pictures", "signs.png", (32, 32), 0.3, 6)

    flat_look.FLAT = os.path.join(HERE, "drawings")
    for folder, names in (("atlas", ("plain", "colors", "pictures")), ("bare", ("fronts",))):
        for name in names:
            art.write(os.path.join(HERE, folder + "-" + name + ".png"), flat_look.look(folder, "front", os.path.join(HERE, "recipes", name).replace("\\", "/")))
