"""What shows through the clear shell of the first Switch Pro Controller.

Shell and back are of dark clear plastic. Through it one sees the ribs, posts
and frames on its inside, and through the back also the white print of the
battery. Each of them is a stroke here, in millimeters as one looks straight
at the front: x to the right, z up, and on the back the same x. The places
were measured in Nintendo's own picture of the front and in two photos of each
side by Evan-Amos (Wikimedia Commons, public domain), laid flat at the depth
where the pictures agree, 1 to 1.5 mm below the surface.

front(x, z) and back(x, z) take arrays of millimeters and return the factor by
which the plate is lighter or darker there, 1 where nothing shows.
tools/switch_pro_model.py paints the shell with them, and tools/shell_kit
takes them out again for a colorway, because nothing shows through a color.
tools/switch_pro_art.py takes the strokes of the front as they are for the flat
picture: front_strokes() draws them on a sheet of its own.
"""
import functools

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

FINE = 24                   # pixels a millimeter
LEFT, RIGHT, LOW, HIGH = -76, 76, -56, 54
SOFT = 0.35                 # how far an edge is blurred, in mm

RIB, FRAME, FAINT = 0.905, 0.925, 0.95


class Sheet:
    """The factors of one side, drawn stroke by stroke. Where two strokes of
    one shade meet, they are one stroke."""

    def __init__(self):
        self.sum = np.ones(((HIGH - LOW) * FINE, (RIGHT - LEFT) * FINE), np.float32)

    def layer(self, shade, draw, soft=SOFT):
        image = Image.new("L", (self.sum.shape[1], self.sum.shape[0]), 0)
        draw(Pen(image))
        if soft:
            image = image.filter(ImageFilter.GaussianBlur(soft * FINE))
        self.sum *= 1 + (shade - 1) * np.asarray(image, np.float32) / 255

    def factor(self, x, z):
        u = np.clip((np.asarray(x, float) - LEFT) * FINE - 0.5, 0, self.sum.shape[1] - 1.001)
        v = np.clip((HIGH - np.asarray(z, float)) * FINE - 0.5, 0, self.sum.shape[0] - 1.001)
        i, j = np.floor(u).astype(int), np.floor(v).astype(int)
        s, t = u - i, v - j
        a = self.sum
        return (a[j, i] * (1 - s) + a[j, i + 1] * s) * (1 - t) + (a[j + 1, i] * (1 - s) + a[j + 1, i + 1] * s) * t


class Pen:
    def __init__(self, image):
        self.image, self.d = image, ImageDraw.Draw(image)

    def at(self, x, z):
        return (x - LEFT) * FINE, (HIGH - z) * FINE

    def line(self, *points, width=0.72, closed=False):
        """A stroke through the points, its corners round."""
        points = list(points) + ([points[0]] if closed else [])
        places = [self.at(*p) for p in points]
        self.d.line(places, fill=255, width=max(1, round(width * FINE)))
        for x, y in places[1:-1] if not closed else places:
            r = width * FINE / 2
            self.d.ellipse((x - r, y - r, x + r, y + r), fill=255)

    def box(self, x0, z0, x1, z1):
        a, b = self.at(min(x0, x1), max(z0, z1)), self.at(max(x0, x1), min(z0, z1))
        self.d.rectangle((*a, *b), fill=255)

    def disc(self, x, z, r, fill=255):
        u, v = self.at(x, z)
        self.d.ellipse((u - r * FINE, v - r * FINE, u + r * FINE, v + r * FINE), fill=fill)

    def ring(self, x, z, outer, inner):
        self.disc(x, z, outer)
        self.disc(x, z, inner, 0)

    def arc(self, x, z, r, start, end, width):
        """Counterclockwise from start to end, in degrees from the right."""
        steps = max(2, int(abs(end - start) / 3))
        self.line(*[(x + r * np.cos(np.radians(a)), z + r * np.sin(np.radians(a))) for a in np.linspace(start, end, steps)], width=width)


def cross(pen, x, z, reach=3.2, width=0.74):
    """A post with four ribs."""
    pen.line((x - reach, z), (x + reach, z), width=width)
    pen.line((x, z - reach), (x, z + reach), width=width)
    pen.ring(x, z, 1.9, 0.85)


@functools.cache
def front_strokes(sheet=Sheet):
    """The strokes of the front, drawn on a new sheet."""
    side = sheet()

    def posts(pen):
        # The two screw posts beside minus and plus, each with two ribs.
        for way in (-1, 1):
            pen.line((way * 24.6, 41.05), (way * 30.0, 41.05), width=1.0)
            pen.line((way * 18.6, 40.55), (way * 22.2, 40.55), width=0.95)
            pen.ring(way * 23.4, 40.55, 1.95, 0.8)
            pen.ring(way * 59.85, 27.7, 1.95, 0.8)
        # The one below the directional pad.
        pen.line((-12.2, -15.05), (-8.2, -15.05), width=0.85)
        pen.ring(-13.85, -15.05, 1.95, 0.85)
        for x, z, reach in ((-22.0, 18.85, 3.3), (-42.25, 0.0, 3.2), (0.05, -0.05, 3.2), (51.5, 8.65, 2.9), (0.05, 27.0, 3.2)):
            cross(pen, x, z, reach)
        pen.ring(-4.95, 0.05, 1.8, 0.7)
        pen.line((-3.4, 0.0), (-1.7, 0.0), width=0.74)

    def ribs(pen):
        # Left of minus three ribs, right of plus three on a fourth.
        for x, low, high in ((-42.0, 39.4, 41.0), (-38.7, 39.4, 42.4), (-35.3, 39.4, 43.3), (35.5, 39.0, 43.2), (38.6, 39.0, 42.4), (42.0, 39.0, 41.3)):
            pen.line((x, low), (x, high), width=0.72)
        pen.line((35.15, 39.1), (42.35, 39.1), width=0.72)
        for way in (-1, 1):
            a, b = way * 28.35, way * 32.8
            pen.line((a, 36.1), (a, 38.55), (b, 38.55), (b, 36.1), width=0.8)
        pen.line((-32.1, 10.1), (-30.5, 8.1), width=0.7)
        # The clips at the lower edge.
        for a, b in ((-35.1, -32.0), (12.85, 16.1), (27.4, 30.65)):
            pen.line((a, -19.3), (a, -15.95), (b, -15.95), (b, -19.3), width=0.72)
        # The guides of the letter keys' rubber.
        for box in ([(34.6, 33.1), (31.95, 33.1), (31.95, 30.05), (34.2, 30.05)],
                    [(46.3, 34.3), (48.0, 35.05), (48.85, 31.95), (46.9, 31.2)],
                    [(26.85, 27.2), (26.85, 29.5), (29.95, 29.5), (29.95, 27.2)],
                    [(22.4, 22.55), (20.05, 22.55), (20.05, 19.75), (22.2, 19.75)],
                    [(34.2, 22.55), (36.5, 22.55), (36.5, 19.9), (34.4, 19.9)],
                    [(48.6, 26.3), (47.75, 28.3), (50.55, 29.35), (51.5, 27.3)],
                    [(39.15, 24.9), (39.15, 23.2), (41.85, 23.2), (41.85, 24.9)],
                    [(39.15, 17.0), (39.15, 19.1), (41.85, 19.1), (41.85, 17.0)],
                    [(45.9, 7.9), (47.55, 8.35), (48.0, 6.0), (46.2, 5.5)],
                    [(37.75, 5.0), (37.75, 3.2), (40.45, 3.2), (40.45, 5.0)],
                    [(54.2, 14.9), (56.1, 15.4), (56.75, 13.1), (54.9, 12.4)]):
            pen.line(*box, width=0.7)
        for z, a in ((23.45, 41.85), (21.2, 43.4), (18.75, 41.85)):
            pen.line((a, z), (46.5, z), width=0.6)
        pen.line((43.4, 23.45), (43.4, 21.2), width=0.6)

    def frames(pen):
        # Around minus and plus: a ring cut flat at the top and open at the
        # lower right of minus and the lower left of plus.
        for way, x in ((-1, -18.7), (1, 18.72)):
            start, end = (134.5, 268.0), (-22.0, 45.5)
            for a, b in (start, end):
                if way > 0:
                    a, b = 180 - b, 180 - a
                pen.arc(x, 32.7, 5.45, a, b, 0.95)
            pen.line((x - 3.85, 36.45), (x + 3.85, 36.45), width=0.85)
        # Around Capture, eight corners.
        pen.line((-15.5, 17.7), (-15.5, 23.35), (-12.1, 27.0), (-8.1, 27.0), (-6.0, 24.8), (-6.0, 17.7), (-7.5, 15.85), (-14.1, 15.85), width=0.74, closed=True)
        # Around Home, and down to the ring of the right stick.
        pen.arc(10.7, 21.1, 7.95, 90, 241, 0.85)
        pen.line((6.85, 14.15), (7.75, 12.9), (7.75, 10.8), width=0.85)
        pen.line((10.7, 29.05), (13.4, 29.05), (17.98, 24.6), (17.98, 18.1), (16.75, 14.6), width=0.85)

    side.layer(RIB, posts)
    side.layer(RIB, ribs)
    side.layer(FRAME, frames)
    side.layer(FRAME, lambda pen: pen.ring(-23.5, 0.0, 14.65, 13.75))
    # Light falls through the holes of the posts.
    side.layer(1.05, lambda pen: [pen.disc(x, z, 0.72) for x, z in ((-23.4, 40.55), (23.4, 40.55), (-59.85, 27.7), (59.85, 27.7), (-13.85, -15.05))])

    def pins(pen):
        # Where the pins pushed the shell out of its mold.
        for x, z, r in ((-28.0, 34.3, 2.0), (-9.7, 34.3, 2.3), (9.0, 34.3, 2.1), (28.0, 33.5, 2.0), (52.9, 34.8, 2.6), (44.2, -1.0, 2.6), (38.6, -11.0, 2.6), (6.5, -13.5, 2.0), (-38.8, -11.0, 2.5), (-8.0, 11.2, 2.3), (3.2, 11.2, 2.3)):
            pen.ring(x, z, r, r - 0.28)
    side.layer(1.035, pins, 0.12)
    return side


@functools.cache
def _back():
    side = Sheet()
    # The print of the battery, which lies deeper and is out of focus: rows of
    # words that no one can read through the shell.
    chance = np.random.default_rng(13)

    def words(pen, x, end, z, high):
        while x > end:
            wide = chance.uniform(0.7, 2.6)
            pen.box(x, z - high / 2, max(x - wide, end), z + high / 2)
            x -= wide + chance.uniform(0.25, 0.55)

    def rows(pen):
        for z, high, end in ((27.3, 1.5, -6), (23.9, 1.2, -5), (20.7, 1.3, -6), (17.2, 1.2, -4)):
            words(pen, 21.8, end, z, high)
    side.layer(1.06, lambda pen: pen.box(27.0, 4.0, -13.0, 15.5), 1.2)
    side.layer(1.06, rows, 0.45)
    side.layer(1.11, lambda pen: words(pen, 17.7, -10.5, 13.4, 1.6), 0.4)
    side.layer(1.14, lambda pen: words(pen, 17.6, -12.4, 9.9, 1.5), 0.35)
    side.layer(1.18, lambda pen: [words(pen, 17.6, end, z, 0.62) for z, end in ((7.1, -3.6), (5.95, -8.6), (4.85, -6.4))], 0.24)
    side.layer(1.15, lambda pen: [words(pen, 26.6, 18.6, z, 1.5) for z in (13.4, 9.9)], 0.4)
    side.layer(1.24, lambda pen: words(pen, 26.3, 19.3, 6.7, 1.5), 0.3)
    side.layer(1.16, lambda pen: pen.line((26.9, 7.7), (18.5, 7.7), (18.5, 5.6), (26.9, 5.6), width=0.3, closed=True), 0.15)
    side.layer(1.08, lambda pen: pen.line((-14.2, 16.0), (-14.2, 8.4), (-18.2, 8.4), width=0.5), 0.25)
    side.layer(1.2, lambda pen: pen.disc(-19.8, 8.5, 0.95), 0.3)

    def case(pen):
        # The edges of the battery's case.
        pen.line((28.5, 3.4), (28.5, -0.35), (-23.1, -0.35), (-23.1, 5.0), width=0.5)
    side.layer(FAINT, case)
    side.layer(0.945, lambda pen: pen.box(33.7, 10.7, 30.0, 27.0), 0.3)
    side.layer(0.92, lambda pen: pen.disc(-0.35, -6.5, 2.5))
    side.layer(0.9, lambda pen: [pen.disc(-0.35, -6.5, 1.15), pen.disc(-14.1, -15.8, 2.1)])

    def ribs(pen):
        pen.line((25.1, 35.1), (25.1, 4.2), width=0.76)
        for z in (34.75, 28.85, 23.0, 17.15, 11.3, 5.4):
            pen.line((27.7, z), (22.6, z), width=0.74)
        pen.line((-19.9, 28.4), (-19.9, 10.4), width=0.8)
        for z in (24.8, 20.95, 17.05, 13.25):
            pen.line((-16.4, z), (-23.5, z), width=0.74)
        pen.line((-18.1, 28.45), (-16.2, 28.45), (-16.2, 26.5), width=0.78)
        pen.line((-21.8, 28.45), (-23.75, 28.45), (-23.75, 26.5), width=0.78)
        pen.line((4.0, 36.7), (-4.2, 36.7), width=0.82)
        pen.line((-0.1, 36.7), (-0.1, 34.9), width=0.82)
        for way in (-1, 1):
            pen.ring(way * 59.8, 27.7, 1.75, 0.8)
    side.layer(0.91, ribs)
    return side


def front(x, z):
    return front_strokes().factor(x, z)


def back(x, z):
    return _back().factor(x, z)
