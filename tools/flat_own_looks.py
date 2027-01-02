"""Turns the looks a controller's model brings as textures of its own into
recipes for its flat 2D picture.

    python -X utf8 tools/flat_own_looks.py [FAMILY.LOOK ...]

A colorway of the catalog is a recipe already. A look such as Pulse Red or
Sonic is a whole atlas, many of them on meshes of their own, and no list of
colors says what it looks like. This script looks at each one from the front,
from above and from behind. Which region a spot belongs to is told by the
family's first look, which has the same shape, and the shading that is painted
into the atlas is taken out with the first look's fine shading.

It writes PadForge.App/Resources/Shells/Flat/FAMILY.LOOK.pfshell, a recipe as
the catalog has them: the color of each region, and where a region carries a
drawing the controller's front as a picture. PadForge lays it on with
FlatPicture, and the 3D view does not read it.

It needs NumPy, OpenCV and SciPy.
"""
import glob
import json
import os
import sys
import zipfile

import cv2
import numpy as np
from scipy.ndimage import distance_transform_edt

import flat_art as art

OUT = os.path.join(os.path.dirname(art.MODELS), "Resources", "Shells", "Flat")
WIDE = 1600                     # the front picture, about as wide as the flat pictures
REGIONS = art.REGIONS
NUMBER = {n: i for i, n in enumerate(REGIONS)}
SIGNS = [n for n in REGIONS if n in art.PRINTED]

# The first look of each family and what lies on which atlas: the ending of
# the picture of the regions and of the fine shading, by the start of a
# part's name. The body's atlas takes the rest.
FIRST = {"XboxSeries": "Carbon", "DS4": "JetBlack", "DualSense": "White"}

# The look that the files of the flat pictures show is the one a recipe
# leaves alone. Where that is not the first look, the first one is a recipe
# without a color: each paint has its color already.
SHOWN = {**FIRST, "XboxSeries": "Robot"}
ATLAS = (("Decal", "Decal.png", "DecalRegions.png", "DecalDetail.jpg"),
         ("Transparent", "Transparent.png", "TransRegions.png", "TransDetail.jpg"),
         ("", "Body.jpg", "Regions.png", "Detail.jpg"))


# ----------------------------------------------------------------------
#  What one sees of a model
# ----------------------------------------------------------------------

def raster(flat, depth, faces, size):
    """The nearest triangle at each pixel, or -1, its depth, and how much of
    its second and third corner the pixel has. `depth` grows away from the
    viewer."""
    w, h = size
    t, d = flat[faces] - 0.5, depth[faces]
    low = np.maximum(np.ceil(t.min(1)).astype(int), 0)
    span = np.minimum(np.floor(t.max(1)).astype(int), (w - 1, h - 1)) - low + 1
    a, b = t[:, 1] - t[:, 0], t[:, 2] - t[:, 0]
    area = a[:, 0] * b[:, 1] - b[:, 0] * a[:, 1]
    side = np.where((np.abs(area) > 1e-9) & (span > 0).all(1), span.max(1), 0)
    near, seen = np.full(w * h, np.inf), np.full(w * h, -1)
    share = np.zeros((w * h, 2), np.float32)
    last = 0
    for s in (1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64, 96, 128, 256, 512, 1024, 4096):
        group = np.nonzero((side > last) & (side <= s))[0]
        last = s
        for part in np.array_split(group, max(1, len(group) * s * s // 4_000_000 + 1)):
            if not len(part):
                continue
            y, x = (low[part, i][:, None, None] + g for i, g in ((1, np.arange(s)[None, :, None]), (0, np.arange(s)[None, None, :])))
            px, py = x - t[part, 0, 0][:, None, None], y - t[part, 0, 1][:, None, None]
            at, bt, k = a[part], b[part], area[part][:, None, None]
            v = (px * bt[:, 1][:, None, None] - py * bt[:, 0][:, None, None]) / k
            u = (py * at[:, 0][:, None, None] - px * at[:, 1][:, None, None]) / k
            hit = (v >= 0) & (u >= 0) & (u + v <= 1) & (x < w) & (y < h)
            n = np.broadcast_to(part[:, None, None], hit.shape)[hit]
            v, u = v[hit], u[hit]
            z = d[n, 0] * (1 - u - v) + d[n, 1] * v + d[n, 2] * u
            pixel = (np.broadcast_to(y, hit.shape)[hit] * w + np.broadcast_to(x, hit.shape)[hit])
            # Of several in one pixel the last one written stays, which is
            # the nearest.
            order = np.argsort(-z, kind="stable")
            order = order[z[order] < near[pixel[order]]]
            near[pixel[order]], seen[pixel[order]] = z[order], n[order]
            share[pixel[order]] = np.stack([v[order], u[order]], 1)
    return seen.reshape(h, w), near.reshape(h, w), share.reshape(h, w, 2)


def sample(picture, uv):
    """A picture's colors at places on its atlas, between the four nearest
    texels."""
    h, w = picture.shape[:2]
    at = (uv * [w, h] - 0.5).astype(np.float32)
    return cv2.remap(picture, at[..., 0], at[..., 1], cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)


class Model:
    """The meshes of a look and its pictures. A file it does not bring comes
    from the look its shapes are shared with."""

    def __init__(self, family, look, shapes=None):
        self.family = family
        self.folder = os.path.join(art.MODELS, family, look)
        self.shapes = os.path.join(art.MODELS, family, shapes or look)
        first = os.path.join(art.MODELS, family, FIRST[family])
        names = {os.path.basename(f)[:-4] for d in (self.shapes, self.folder) for f in glob.glob(d + "/*.obj")}
        self.parts = {}
        for name in sorted(names):
            own = os.path.join(self.folder, name + ".obj")
            self.parts[name] = art.corners(self.folder if os.path.exists(own) else self.shapes, name)
        self.shell = os.path.join(self.folder, "Shell.jpg")
        self.skin = self.folder if os.path.exists(os.path.join(self.folder, "Body.jpg")) else first
        self.pictures = {}

    def picture(self, name):
        if name not in self.pictures:
            self.pictures[name] = cv2.imread(name, cv2.IMREAD_UNCHANGED)
        return self.pictures[name]

    def atlas(self, part):
        """The picture that lies on a part."""
        if part == "MainBody" and os.path.exists(self.shell):
            return self.picture(self.shell)
        return self.picture(os.path.join(self.skin, next(a[1] for a in ATLAS if part.startswith(a[0]))))


# How one looks at a model: the two axes of the picture and how far away a
# point lies.
VIEWS = {
    "front": lambda p: (p[:, [0, 2]], p[:, 1]),
    "above": lambda p: (p[:, [0, 1]] * [1, -1], -p[:, 2]),
    "behind": lambda p: (p[:, [0, 2]] * [-1, 1], -p[:, 1]),
}


def layers(model, view, box, size, shift=(0, 0, 0)):
    """What one sees of a model: for the opaque parts, the signs and the
    clear parts each (the part's number at each pixel or -1, the depth, the
    place on the atlas)."""
    x0, y0, x1, y1 = box
    out = []
    for kind in ("", "Decal", "Transparent"):
        flats, depths, faces, uvs, owner, start = [], [], [], [], [], 0
        for i, (name, (points, f, uv)) in enumerate(model.parts.items()):
            if next(a[0] for a in ATLAS if name.startswith(a[0])) != kind:
                continue
            flat, depth = VIEWS[view](points + shift)
            flats.append((flat - [x0, y1]) * [size[0] / (x1 - x0), -size[1] / (y1 - y0)])
            depths.append(depth)
            faces.append(f + start)
            uvs.append(uv)
            owner.append(np.full(len(f), i))
            start += len(points)
        if not flats:
            out.append((np.full(size[::-1], -1), np.full(size[::-1], np.inf), np.zeros((*size[::-1], 2), np.float32)))
            continue
        seen, near, share = raster(np.concatenate(flats), np.concatenate(depths), np.concatenate(faces), size)
        uv = np.concatenate(uvs)[seen]
        v, u = share[..., :1], share[..., 1:]
        out.append((np.where(seen >= 0, np.concatenate(owner)[seen], -1), near, (uv[..., 0, :] * (1 - u - v) + uv[..., 1, :] * v + uv[..., 2, :] * u).astype(np.float32)))
    return out


def painted(model, seen):
    """The colors of one of the layers, B, G, R and how far it covers."""
    part, _, uv = seen
    out = np.zeros((*part.shape, 4), np.float32)
    names = list(model.parts)
    atlases = {}
    for i in np.unique(part[part >= 0]):
        atlases.setdefault(id(model.atlas(names[i])), (model.atlas(names[i]), []))[1].append(i)
    for picture, those in atlases.values():
        where = np.isin(part, those)
        c = sample(picture, uv)[where]
        out[where] = c if c.shape[1] == 4 else np.column_stack([c, np.full(len(c), 255)])
    return out


def box_of(points, view):
    flat = VIEWS[view](points)[0]
    return (*flat.min(0), *flat.max(0))


# ----------------------------------------------------------------------
#  A look
# ----------------------------------------------------------------------

# Whose shapes a look that brings no meshes, or not all of them, is laid on
# (ControllerModelBase.SharedGeometry).
SHAPES = {"XboxSeries": {"ElectricVolt": "DeepPink ShockBlue VelocityGreen Porsche75th DaystrikeCamo"},
          "DualSense": {"CosmicRed": "GrayCamo NovaPink", "DeepEarthCobalt": "DeepEarthSterling DeepEarthVolcanic"}}


def shapes_of(family, look):
    if len(glob.glob(os.path.join(art.MODELS, family, look, "*.obj"))) > 30:
        return look
    return next((of for of, looks in SHAPES.get(family, {}).items() if look in looks.split()), FIRST[family])


def looks_of(family):
    """Every look of a model's own but the one the files show."""
    folders = (os.path.basename(os.path.dirname(d)) for d in glob.glob(os.path.join(art.MODELS, family, "*", "")))
    return [f for f in sorted(folders) if f not in (SHOWN[family], "Shell")]


class First:
    """A family's first look from each side: the region at each pixel, of the
    surface and of the signs on it, the fine shading there, and the color of
    each region."""

    def __init__(self, family):
        self.family = family
        self.model = Model(family, FIRST[family])
        front = np.concatenate([self.model.parts[n][0] for n in ("MainBody", "MainBodyBack") if n in self.model.parts])
        whole = np.concatenate([p[0] for p in self.model.parts.values()])
        self.sides = {}
        for view in VIEWS:
            # The front is the box the recipes' pictures are cut to.
            box = box_of(front if view == "front" else whole, view)
            size = (WIDE, round(WIDE * (box[3] - box[1]) / (box[2] - box[0])))
            surface, signs, _ = layers(self.model, view, box, size)
            seen = Seen(self.model, view, box, size)
            print_ = np.where(seen.print[..., 3] > 0.3, self.texels(signs, ATLAS[0][2]), 0)
            if "MuteButton" in self.model.parts:
                # Its texels have other parts' regions.
                print_[surface[0] == list(self.model.parts).index("MuteButton")] = NUMBER["mute"]
            self.sides[view] = (box, size, self.texels(surface, ATLAS[2][2]), print_,
                                np.maximum(self.texels(surface, ATLAS[2][3]).astype(np.float32), 40) / 128, seen)
        self.colors = measure(self, {view: side[-1] for view, side in self.sides.items()})
        self.parts = front_of(self, self.sides["front"][-1])[1]

    def texels(self, seen, name):
        """One number for each pixel from a picture of the folder Shell."""
        part, _, uv = seen
        picture = self.model.picture(os.path.join(art.MODELS, self.family, "Shell", name))
        picture = picture if picture.ndim == 2 else picture[..., 0]
        h, w = picture.shape
        return np.where(part >= 0, picture[np.clip((uv[..., 1] * h).astype(int), 0, h - 1), np.clip((uv[..., 0] * w).astype(int), 0, w - 1)], 0)


class Seen:
    """What one sees of a look from a side: the color of the surface, what is
    printed on it with how far that covers, and how deep the surface is. The
    clear caps over the buttons of the DualSense have the buttons' color. The
    ones of the Xbox Series controller have none."""

    def __init__(self, model, view, box, size, shift=(0, 0, 0)):
        surface, signs, clear = layers(model, view, box, size, shift)
        self.deep = surface[1]
        self.surface = painted(model, surface)[..., :3]
        self.print = painted(model, signs)
        self.print[..., 3] *= (signs[1] <= self.deep + 0.4) / 255
        if model.family == "DualSense":
            over = painted(model, clear)
            a = over[..., 3:] / 255 * (clear[1] <= self.deep + 0.4)[..., None]
            self.surface = self.surface * (1 - a) + over[..., :3] * a


def measure(first, sides):
    """The color of each region: its middle color from the side that shows
    enough of it. The bumpers and triggers are looked at from above."""
    found, prints = {}, {}
    for view in VIEWS:
        box, size, region, signs, detail, plain = first.sides[view]
        seen = sides[view]
        same = np.isfinite(seen.deep) & np.isfinite(plain.deep)
        same[same] = np.abs(seen.deep[same] - plain.deep[same]) < 1.5
        color = np.clip(seen.surface / detail[..., None], 0, 255)
        bare = same & (seen.print[..., 3] < 0.03) & (plain.print[..., 3] < 0.03)
        for r in np.unique(region[region > 0]):
            inside = cv2.erode((region == r).astype(np.uint8), np.ones((5, 5), np.uint8)) > 0
            found.setdefault(REGIONS[r], {})[view] = color[inside & bare]
        a = seen.print[..., 3:]
        shown = seen.surface * (1 - a) + seen.print[..., :3] * a
        for r in np.unique(signs[signs > 0]):
            # The edge of a print is thin and half clear, so its own color
            # counts. A look without the print shows what lies beneath.
            there = (signs == r) & same
            ink = there & (a[..., 0] > 0.6)
            name = REGIONS[r]
            prints.setdefault(name, {})[view] = seen.print[ink][:, :3] if name in SIGNS and ink.sum() >= 30 else shown[there]
    # The Xbox button is a print as a whole. Other parts have theirs in a
    # color of their own.
    found.update({n: p for n, p in prints.items() if n in SIGNS or n in ("guide", "mute")})
    out = {}
    for name, by in found.items():
        order = ("above", "front", "behind") if name in ("bumpers", "triggers") else tuple(VIEWS)
        c = max((by[v] for v in order if v in by), key=lambda c: min(len(c), 400))
        if len(c) >= 30:
            out[name] = np.median(c, axis=0)
    return out


def most(color):
    """The color that most of a drawing has."""
    bins = (color // 16).astype(int) @ [1, 16, 256]
    return color[bins == np.bincount(bins).argmax()].mean(0)


# The regions a drawing can lie on, and how much more of a region than on the
# first look has to have another color than its middle one to be called drawn
# on. The touchpad of the DualShock 4 has its dots on every look. What is left
# of the shading is a share of the color, so a light color may vary more.
DRAWN, SHARE = ("shell", "grips", "touchpad"), 0.03
ODD = lambda mid: 4 + 0.1 * mid.max()


def marks_of(first, seen):
    """How far a look's prints cover where the first look has no sign. They
    are part of its drawing."""
    signs = cv2.dilate((first.sides["front"][3] > 0).astype(np.uint8), np.ones((25, 25), np.uint8)) > 0
    return np.where(signs, 0, seen.print[..., 3])[..., None]


def front_of(first, seen):
    """The front of a look without the fine shading and without the signs, and
    for each region that can carry a drawing its pixels and how much of it
    has another color than the middle one."""
    _, _, region, _, detail, _ = first.sides["front"]
    a = marks_of(first, seen)
    front = np.clip(seen.surface / detail[..., None], 0, 255) * (1 - a) + seen.print[..., :3] * a
    parts = {}
    for name in DRAWN:
        inside = cv2.erode(((region == NUMBER[name]) & np.isfinite(seen.deep)).astype(np.uint8), np.ones((3, 3), np.uint8)) > 0
        if inside.sum() > 100:
            c = front[inside]
            mid = np.median(c, axis=0)
            parts[name] = inside, (np.abs(c - mid).max(1) > ODD(mid)).mean()
    return front, parts


def look_of(first, look):
    """The colors of a look that differ from the first look's, and its front
    with the regions that carry a drawing. The front is clear around small
    marks on a shell of one color, and None when there is nothing on
    it."""
    model = Model(first.family, look, shapes_of(first.family, look))
    shift = shift_of(model, first.model)
    sides = {view: Seen(model, view, side[0], side[1], shift) for view, side in first.sides.items()}
    colors = measure(first, sides)
    front, parts = front_of(first, sides["front"])
    on = [name for name, (_, odd) in parts.items() if odd - first.parts[name][1] > SHARE]
    for name in on:
        colors[name] = most(front[parts[name][0]])
    colors = said(first, colors, on)
    if not on:
        a = marks_of(first, sides["front"]) * (first.sides["front"][2] == NUMBER["shell"])[..., None]
        if (a > 0.6).sum() < 50:
            return colors, None, on
        marks = np.concatenate([sides["front"].print[..., :3], a * 255], 2).round().astype(np.uint8)
        return colors, np.where(marks[..., 3:] > 0, marks, 0), ["shell"]
    # A pixel beside the drawing takes the nearest one of it, so that no edge
    # shows another part's color.
    kept = np.any([parts[name][0] for name in on], axis=0)
    nearest = distance_transform_edt(~kept, return_distances=False, return_indices=True)
    return colors, front[tuple(nearest)].round().astype(np.uint8), on


# Whose color a region takes that has none of its own (ShellRegions.ColorOf).
GROUP = {"backsigns": "signs", "arrows": "signs", "mute": "small"}
GROUP_IN = {"XboxSeries": {"guide": "shell"}, "DS4": {"middle": "shell"}}
NEAR = 7                        # steps of 255 that nobody sees


def said(first, colors, on):
    """The colors a recipe has to name: those that are not the first look's,
    and those that would take another region's."""
    apart = lambda a, b: np.abs(a - b).max() > NEAR
    out = {n: c for n, c in colors.items() if n in on or n not in first.colors or apart(c, first.colors[n])}
    for name, other in {**GROUP, **GROUP_IN.get(first.family, {})}.items():
        if name in colors and other in out:
            if apart(colors[name], out[other]):
                out[name] = colors[name]
            else:
                out.pop(name, None)
    return {n: out[n] for n in REGIONS if n in out}


def shift_of(model, first):
    """How far a look's meshes lie beside the first look's."""
    middle = lambda p: (p.min(0) + p.max(0)) / 2
    return np.median([middle(first.parts[n][0]) - middle(model.parts[n][0]) for n in first.parts
                      if n in model.parts and not n.startswith(("Decal", "Transparent"))], axis=0)


def write(family, look, colors, front, on):
    """The recipe as a file of the catalog has it: JSON alone, or a zip with
    the picture, always with the same date."""
    shell = {"padforgeShell": 1, "family": family, "name": look,
             "colors": {n: "#%02X%02X%02X" % tuple(int(round(v)) for v in np.clip(c[::-1], 0, 255)) for n, c in colors.items()}}
    if front is not None:
        name, how = (("front.png", [cv2.IMWRITE_PNG_COMPRESSION, 9]) if front.shape[2] == 4 else
                     ("front.jpg", [cv2.IMWRITE_JPEG_QUALITY, 90, cv2.IMWRITE_JPEG_OPTIMIZE, 1]))
        shell["front"] = {"picture": name, "on": on}
    manifest = json.dumps(shell, indent=2).encode()
    os.makedirs(OUT, exist_ok=True)
    path = os.path.join(OUT, f"{family}.{look}.pfshell")
    if front is None:
        with open(path, "wb") as f:
            f.write(manifest)
        return path
    with zipfile.ZipFile(path, "w") as package:
        for entry, data, packed in (("shell.json", manifest, zipfile.ZIP_DEFLATED),
                                    (name, cv2.imencode(name[-4:], front, how)[1].tobytes(), zipfile.ZIP_STORED)):
            entry = zipfile.ZipInfo(entry, (1980, 1, 1, 0, 0, 0))
            entry.compress_type = packed
            package.writestr(entry, data)
    return path


if __name__ == "__main__":
    for family in FIRST:
        wanted = [look for look in looks_of(family) if len(sys.argv) < 2 or f"{family}.{look}" in sys.argv[1:]]
        if wanted:
            first = First(family)
        for look in wanted:
            colors, front, on = look_of(first, look)
            path = write(family, look, colors, front, on)
            print(f"{family}.{look}: {len(colors)} colors" + (f", a drawing on {' and '.join(on)}" if on else "") + f", {os.path.getsize(path) // 1024} KB", flush=True)
