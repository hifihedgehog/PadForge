"""Draw the DualShock 3's 2D art and lay it out for the preview.

The picture has flat tones: the body black, button gray, outline gray, legend
gray and symbol colors and the cyan press ring and wash of the DualShock 4 in
AL2009man's Gamepad-Asset-Pack. The PS logo is the one of the model in
3DModels/DS3. Shapes and positions come from a front photograph of the
controller (GameStop product 10069638), measured once:

  * the outline is the photo's silhouette, mirrored about its center line
    (the shot is 99% symmetric) and traced to a 130-point half polygon,
  * the two raised discs, the stick bezels and caps, the face buttons and
    the PS button are circles fitted with a Hough transform,
  * the d-pad keys, SELECT and START are the photo's light-gray
    components, and the two cross-shaped recesses its darkest ones.

The photo is not in the repository. The traced polygon and the measured
primitives are, in the photo's pixels (1778 px across the body, 11.1 px
per mm), with x measured from the controller's center line and y from the
top of the photo.

The fronts of L2 and R2 sit behind L1 and R1 and do not show in the
photo. They are drawn the way the DualShock 4 art draws its triggers: a
cap of the bumper's width rising behind it, labeled, with the body in
front of its lower part.

Every shape is drawn as the number of a paint (see Board). A paint has the
color of the black controller, which the pictures show, and for the other
colorways a region of the model and a step lighter or darker than it. The
maps hold that, and which place of the model's atlas each pixel shows, and
PadForge puts the picture together from them (see flat_art.keep). The
drawing follows the photo and not the model, so the tables of places below
tell where on the drawing the places of the model's front are.

tools/overlay_positions.py imports this and writes DualShock3Layout from
what build() returns. Rerunning rewrites every DS3_* file.
"""
import os

import cv2
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy.interpolate import RBFInterpolator

import flat_art as art

# ----------------------------------------------------------------------
#  Measured geometry, photo pixels
# ----------------------------------------------------------------------

# Left half of the silhouette, from the top of the center line around the
# left side to the bottom of the center line.
SILHOUETTE_LEFT = [
    (0.0, 302.5), (-47.0, 302.4), (-66.0, 299.7), (-177.0, 299.0), (-190.0, 300.0), (-294.0, 299.9),
    (-354.0, 299.1), (-357.7, 297.0), (-359.9, 292.0), (-364.1, 269.0), (-365.1, 259.0), (-367.4, 252.0),
    (-373.9, 219.0), (-380.4, 203.0), (-385.0, 195.8), (-394.9, 186.0), (-413.0, 173.0), (-425.0, 152.2),
    (-429.0, 147.8), (-441.0, 143.6), (-455.0, 140.2), (-497.0, 134.6), (-525.0, 134.6), (-555.0, 136.0),
    (-588.0, 140.6), (-614.0, 148.4), (-623.0, 154.0), (-626.0, 158.0), (-629.2, 168.0), (-633.0, 174.6),
    (-646.0, 185.0), (-656.6, 195.0), (-662.7, 204.0), (-665.6, 210.0), (-669.0, 221.0), (-677.3, 261.0),
    (-684.0, 300.0), (-688.5, 315.0), (-693.0, 321.2), (-719.0, 343.6), (-731.0, 356.0), (-739.0, 362.6),
    (-752.0, 379.6), (-755.9, 387.0), (-761.2, 394.0), (-782.4, 427.0), (-793.4, 454.0), (-800.8, 478.0),
    (-802.8, 489.0), (-808.8, 511.0), (-814.7, 537.0), (-825.7, 594.0), (-828.8, 617.0), (-834.8, 651.0),
    (-840.2, 687.0), (-848.3, 732.0), (-850.5, 750.0), (-853.1, 761.0), (-858.0, 797.0), (-867.5, 847.0),
    (-871.3, 876.0), (-880.5, 923.0), (-887.9, 975.0), (-889.5, 998.0), (-889.4, 1016.0), (-886.1, 1041.0),
    (-882.1, 1058.0), (-876.1, 1076.0), (-867.5, 1095.0), (-852.1, 1120.0), (-844.0, 1130.6), (-836.8, 1138.0),
    (-829.0, 1144.2), (-812.0, 1160.0), (-802.0, 1166.6), (-795.0, 1172.5), (-782.0, 1180.4), (-772.0, 1185.1),
    (-756.0, 1191.3), (-748.0, 1193.0), (-729.0, 1194.9), (-704.0, 1195.5), (-664.0, 1194.4), (-649.0, 1193.0),
    (-631.0, 1188.6), (-617.0, 1183.6), (-608.0, 1179.3), (-597.0, 1172.7), (-576.7, 1156.0), (-561.8, 1141.0),
    (-551.6, 1132.0), (-537.8, 1115.0), (-530.0, 1103.0), (-511.0, 1078.1), (-506.1, 1070.0), (-499.8, 1062.0),
    (-481.5, 1033.0), (-473.6, 1022.0), (-467.7, 1012.0), (-464.6, 1005.0), (-459.4, 998.0), (-444.8, 974.0),
    (-439.0, 967.0), (-424.0, 942.5), (-421.0, 939.6), (-417.0, 938.8), (-413.6, 940.0), (-405.0, 950.5),
    (-389.2, 965.0), (-375.0, 973.2), (-364.0, 981.3), (-342.0, 993.7), (-314.0, 1002.2), (-290.0, 1006.3),
    (-275.0, 1007.4), (-241.0, 1004.7), (-219.0, 1000.4), (-201.0, 994.7), (-188.0, 989.0), (-152.0, 968.4),
    (-145.8, 964.0), (-133.0, 953.3), (-112.3, 931.0), (-98.6, 913.0), (-91.5, 901.0), (-87.4, 891.0),
    (-84.0, 887.9), (-78.0, 885.8), (-70.0, 884.6), (0.0, 884.5),
]
SIL_TOP = 134.6

TOP_STRIP_Y = 350       # the face starts below the top edge's strip
TOWER_X = 356           # inner side of each shoulder tower
BUMPER_Y = 186          # bottom of the L1 / R1 cap at the tower's sides
BUMPER_SAG = 10         # and how much lower it reaches in the middle

DISC = (529, 566, 275)          # dx, y, r: the raised disc under each cluster
STICK = (267, 824)              # dx, y
BEZEL_R, WELL_R, CAP_R = 182, 137, 115

DPAD = (-530, 570)              # center of the d-pad cross
DPAD_ARM, DPAD_HALF = 160, (215, 210)
KEY_OFF = 95                    # key center from the cross center
KEY_ACROSS, KEY_ALONG = 87, 102
ARROW_OFF, ARROW_W, ARROW_H = 192, 24, 14

FACE = (528, 563)               # center of the face-button cross
FACE_ARM, FACE_HALF = 152, (228, 212)
FACE_OFF = (148, 137)
FACE_R = 57

PS = (0, 664, 50)
SELECT = (-158, 566, 78, 48)    # dx, y, w, h
START = (158, 566, 86, 54)
LABEL_Y = 503
SONY_Y = 415
LEDS = (-297, -137, 322)        # first and last LED x, and y
USB = (0, 322, 46, 16)

TRIGGER_RISE = 62               # L2 / R2 caps stand this far above L1 / R1
BAND = 26                       # the darker edge below each grip
BAND_FROM_Y = 760               # it starts below the discs
BAND_FROM_X = 430               # and outside the stick bulges

# ----------------------------------------------------------------------
#  The model's front on the drawing: x and z on the model in mm, then dx
#  and y on the photo
# ----------------------------------------------------------------------

PX_PER_MM = 11.09
ZERO_Y = 698                    # the photo's y of the model's z = 0

# Along the outline of the left half, from the middle of the top edge around
# the grip to the middle of the lower edge.
OUTLINE_PLACES = [
    (0.0, 33.4, 0, 302), (-15.7, 33.6, -179, 299), (-31.7, 33.6, -358, 297), (-33.3, 40.1, -372, 228),
    (-36.7, 45.3, -413, 173), (-42.4, 48.4, -482, 137), (-49.6, 48.3, -565, 137), (-55.3, 45.3, -633, 175),
    (-58.6, 39.5, -673, 239), (-60.1, 32.6, -688, 315), (-65.9, 26.8, -755, 385), (-69.6, 19.8, -799, 471),
    (-71.4, 12.1, -820, 566), (-73.6, 1.1, -838, 674), (-75.7, -9.9, -856, 782), (-78.2, -20.8, -874, 890),
    (-80.1, -31.9, -890, 998), (-78.7, -38.4, -877, 1072), (-75.1, -43.9, -838, 1137), (-69.5, -47.4, -778, 1182),
    (-63.1, -48.6, -704, 1196), (-55.2, -46.6, -624, 1186), (-48.9, -41.1, -559, 1139), (-44.4, -34.2, -509, 1075),
    (-40.2, -27.2, -466, 1007), (-36.2, -20.3, -421, 940), (-30.4, -25.2, -355, 986), (-23.1, -26.9, -275, 1007),
    (-14.3, -24.4, -165, 976), (-7.9, -17.4, -87, 891), (0.0, -17.5, 0, 884),
]

# Inside of it: the lower edges of the top strip and of the faceplate, the
# raised disc and the stick's bezel. The right half has them mirrored, as it
# has the outline.
FIELD_PLACES = [
    (0.0, 29.8, 0, 350), (-15.7, 29.8, -179, 350), (-29.0, 29.8, -330, 350), (0.0, -13.4, 0, 843),
    (-46.2, -13.0, -529, 841), (-21.4, 11.8, -254, 566),
    (-23.1, 4.9, -267, 642), (-7.1, -11.1, -85, 824), (-39.1, -11.1, -449, 824), (-23.1, -11.1, -267, 824),
]

# And what differs from one half to the other: the middles and the ends of
# the two crosses, SELECT, START, the PS button and SONY.
OTHER_PLACES = [
    (-46.5, 11.9, -530, 570), (-65.6, 11.9, -745, 570), (-27.4, 11.9, -315, 570), (-46.5, 30.8, -530, 360), (-46.5, -7.0, -530, 780),
    (46.35, 12.05, 528, 563), (26.1, 12.05, 300, 563), (66.6, 12.05, 756, 563), (46.35, 31.2, 528, 351), (46.35, -7.1, 528, 775),
    (-14.2, 11.7, -158, 566), (14.0, 11.7, 158, 566), (0.0, 2.8, 0, 664), (-0.35, 25.0, 0, 415),
]

# ----------------------------------------------------------------------
#  Canvas
# ----------------------------------------------------------------------

SCALE = 0.81                    # photo to canvas: 1440 px across the body
CANVAS_W = 1466
TOP_MARGIN = 58                 # room for the L2 / R2 caps
SS = 4                          # every shape is drawn at 4x and reduced

BODY = (28, 25, 23, 255)
SHELL = (38, 30, 30, 255)
STRIP = (33, 30, 30, 255)
RECESS = (20, 18, 17, 255)
WELL = (14, 13, 12, 255)
LINE = (110, 107, 110, 255)
RIM = (33, 30, 30, 255)
CAP = (85, 84, 85, 255)
LEGEND = (189, 186, 186, 255)
LED = (61, 58, 58, 255)
TRIANGLE = (39, 200, 204, 255)
CIRCLE = (238, 118, 121, 255)
CROSS = (144, 180, 218, 255)
SQUARE = (203, 159, 200, 255)
WHITE = (255, 255, 255, 255)
PRESS_RING = (36, 210, 246, 255)
PRESS_WASH = (16, 120, 147, 128)

LINE_W = 2                      # canvas px
RIM_W = 3
RING_W = 6                      # press ring, as on DS4_Face_Button.png
STROKE_W = 6                    # face-button symbols

# How each region of the model is drawn on the black controller, and the
# real colors that are drawn so (see flat_art.lift).
PLAIN = {
    "shell": BODY, "bumpers": CAP, "triggers": CAP, "dpad": CAP, "buttons": CAP, "small": CAP, "sticks": CAP,
    "guide": RIM, "signs": LEGEND, "letterA": CROSS, "letterB": CIRCLE, "letterX": SQUARE, "letterY": TRIANGLE,
    "mark": WHITE,
}
COLORS = {region: art.unlift(color[:3]) for region, color in PLAIN.items()}
# So close to black one step in a real color is four in the drawn one. Of
# the whole numbers these are drawn nearest to BODY.
COLORS["shell"] = (2, 1, 1)

# How much darker than its region a paint is in a colorway. The lines that
# are light gray on the black controller are dark there.
LINE_STEP = -0.45
BAND_STEP = -0.12
STRIP_STEP = -0.06
RECESS_STEP = -0.06
ARROW_STEP = -0.3
CAP_RING_STEP = -0.28

HERE = os.path.dirname(os.path.abspath(__file__))
MODEL = os.path.join(art.MODELS, "DS3")
# The model's parts under the controls.
PARTS = {
    "ButtonA": "B1", "ButtonB": "B2", "ButtonX": "B3", "ButtonY": "B4", "Up": "DPadUp", "Down": "DPadDown",
    "Left": "DPadLeft", "Right": "DPadRight", "ButtonBack": "Back", "ButtonStart": "Start", "ButtonGuide": "Special",
}


def canvas_h():
    bottom = max(y for _, y in SILHOUETTE_LEFT)
    return int(round(TOP_MARGIN + (bottom - SIL_TOP) * SCALE + 8))


def px(dx, y):
    """Photo point (x from center line, y) to supersampled canvas pixels."""
    return ((CANVAS_W / 2 + dx * SCALE) * SS, (TOP_MARGIN + (y - SIL_TOP) * SCALE) * SS)


def plen(v):
    """Photo length to supersampled canvas pixels."""
    return v * SCALE * SS


# ----------------------------------------------------------------------
#  Masks and drawing
# ----------------------------------------------------------------------

def new_mask(size):
    return Image.new("L", size, 0)


def silhouette_points():
    left = [px(x, y) for x, y in SILHOUETTE_LEFT]
    right = [px(-x, y) for x, y in reversed(SILHOUETTE_LEFT)]
    return left + right


def circle_box(cx, cy, r):
    return (cx - r, cy - r, cx + r, cy + r)


def ring(draw, cx, cy, r, color, width):
    draw.ellipse(circle_box(cx, cy, r), outline=color, width=int(round(width * SS)))


def cross_points(c, arm, half):
    """A plus sign: arms ARM wide, reaching HALF from its center."""
    cx, cy = c
    a = arm / 2
    hx, hy = half
    pts = [(-a, -hy), (a, -hy), (a, -a), (hx, -a), (hx, a), (a, a), (a, hy),
           (-a, hy), (-a, a), (-hx, a), (-hx, -a), (-a, -a)]
    return [px(cx + x, cy + y) for x, y in pts]


def key_points(c, direction):
    """A d-pad key: square at its outer end, pointed toward the center."""
    cx, cy = c
    w, l = KEY_ACROSS / 2, KEY_ALONG / 2
    shape = [(-w, -l), (w, -l), (w, l * 0.35), (0, l), (-w, l * 0.35)]   # pointing down
    rot = {"Up": (1, 0, 0, 1), "Down": (-1, 0, 0, -1),
           "Left": (0, -1, 1, 0), "Right": (0, 1, -1, 0)}[direction]
    a, b, c2, d = rot
    return [px(cx + a * x + b * y, cy + c2 * x + d * y) for x, y in shape]


def disc_kernel(r):
    r = max(1, int(round(r)))
    return cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (2 * r + 1, 2 * r + 1))


def local(mask, pad):
    """The mask's bounding box grown by PAD, clamped, and that crop."""
    bb = mask.getbbox()
    x0, y0 = max(0, bb[0] - pad), max(0, bb[1] - pad)
    x1, y1 = min(mask.width, bb[2] + pad), min(mask.height, bb[3] + pad)
    return (x0, y0, x1, y1), np.asarray(mask.crop((x0, y0, x1, y1)))


def round_mask(mask, radius):
    """Round a mask's corners, convex and concave, by RADIUS."""
    if radius <= 0 or mask.getbbox() is None:
        return mask
    box, a = local(mask, int(radius) * 2 + 2)
    k = disc_kernel(radius)
    a = cv2.morphologyEx(cv2.morphologyEx(a, cv2.MORPH_OPEN, k), cv2.MORPH_CLOSE, k)
    out = new_mask(mask.size)
    out.paste(Image.fromarray(a), box[:2])
    return out


def fill(img, mask, color):
    img.paste(color, (0, 0), mask)


def outline(img, mask, color, width):
    """A line WIDTH canvas px wide along the inside of a mask's edge."""
    if mask.getbbox() is None:
        return
    box, a = local(mask, 2)
    inner = cv2.erode(a, disc_kernel(width * SS))
    edge = np.where((a > 127) & (inner <= 127), 255, 0).astype(np.uint8)
    full = new_mask(mask.size)
    full.paste(Image.fromarray(edge), box[:2])
    fill(img, full, color)


def font(name, size):
    path = os.path.join(r"C:\Windows\Fonts", name)
    if not os.path.exists(path):
        raise SystemExit(f"font {name} not found")
    return ImageFont.truetype(path, int(size))


def text_centered(img, cx, cy, text, fnt, color, tracking=0.0):
    """Text centered on its ink box, with optional letter spacing in em."""
    mask = new_mask(img.size)
    draw = ImageDraw.Draw(mask)
    bb = draw.textbbox((0, 0), text, font=fnt)
    y = cy - (bb[1] + bb[3]) / 2
    if tracking == 0.0:
        draw.text((cx - (bb[0] + bb[2]) / 2, y), text, font=fnt, fill=255)
    else:
        gap = tracking * fnt.size
        widths = [draw.textlength(ch, font=fnt) for ch in text]
        x = cx - (sum(widths) + gap * (len(text) - 1)) / 2
        for ch, w in zip(text, widths):
            draw.text((x, y), ch, font=fnt, fill=255)
            x += w + gap
    fill(img, mask.point(lambda v: 255 if v > 127 else 0), color)


def reduce(img):
    """Supersampled RGBA to final size, filtering in premultiplied alpha."""
    w, h = img.size
    return img.convert("RGBa").resize((w // SS, h // SS), Image.LANCZOS).convert("RGBA")


def press_art(mask, rect=None):
    """The DS4 set's press art over one control: a cyan ring at full
    alpha around the edge and a translucent wash inside. Returns the
    final-size image and its canvas rect (x, y, w, h). RECT, in
    supersampled pixels, fixes the frame instead of fitting it."""
    if rect is None:
        x0, y0, x1, y1 = mask.getbbox()
        pad = (RING_W + 2) * SS
        x0, y0 = max(0, x0 - pad) // SS * SS, max(0, y0 - pad) // SS * SS
        x1, y1 = -(-(x1 + pad) // SS) * SS, -(-(y1 + pad) // SS) * SS
    else:
        x0, y0, x1, y1 = rect
    a = np.asarray(mask.crop((x0, y0, x1, y1)))
    inner = cv2.erode(a, disc_kernel(RING_W * SS))
    press = np.zeros((*a.shape, 4), np.uint8)
    press[a > 127] = PRESS_RING
    press[inner > 127] = PRESS_WASH
    out = reduce(Image.fromarray(press, "RGBA"))
    return out, (x0 // SS, y0 // SS, out.width, out.height), (x0, y0, x1, y1)


# ----------------------------------------------------------------------
#  Paints
# ----------------------------------------------------------------------

class Board:
    """A picture at SS times its size, in which each pixel is the number of
    a paint, or 0. `origin` is the pixel of the finished picture that the
    model's point zero stands at. `ground` is the picture before the signs
    were printed on it."""

    def __init__(self, size, origin):
        self.image, self.ground, self.origin = Image.new("L", size, 0), None, origin
        self.paints = [((0, 0, 0, 0), None, 0.0)]

    def paint(self, color, region=None, step=0.0):
        """The number of a paint: `color` on the black controller, and in a
        colorway the color of `region`, a step lighter or darker. Without a
        region it has its color in every colorway."""
        if (color, region, step) not in self.paints:
            self.paints.append((color, region, step))
        return self.paints.index((color, region, step))

    def darken(self, mask, region, step):
        """Gives the paints of a region another step inside a mask. The
        black controller stays as it is."""
        numbers, inside = np.asarray(self.image), np.asarray(mask) > 127
        for i in np.unique(numbers[inside]):
            color, own, _ = self.paints[i]
            if own == region:
                fill(self.image, Image.fromarray(np.uint8(inside & (numbers == i)) * 255), self.paint(color, region, step))

    def picture(self):
        """The finished picture in the colors of the black controller."""
        colors = np.array([color for color, _, _ in self.paints], np.uint8)
        return reduce(Image.fromarray(colors[np.asarray(self.image)], "RGBA"))

    def sheet(self):
        """The finished picture as a sheet of flat_art, which knows how much
        of each pixel a paint makes up and what lies under a sign."""
        w, h = self.image.width // SS, self.image.height // SS
        sheet = art.Sheet(w, h, self.origin, SCALE * PX_PER_MM, COLORS)

        def share(image, i):
            own = np.uint8(np.asarray(image) == i) * 255
            return cv2.resize(own, (w, h), interpolation=cv2.INTER_AREA).astype(np.float32) / 255

        most = np.zeros((h, w), np.float32)
        for i, (color, region, step) in enumerate(self.paints[1:], 1):
            if region is None:
                tone = color[:3]
            elif step == 0 and color == PLAIN[region]:
                tone = art.Tone(region)
            else:
                tone = art.drawn(region, color[:3], step)
            own = sheet.share_of(tone)
            own += share(self.image, i)
            if self.ground is not None and region not in art.PRINTED:
                under = share(self.ground, i)
                more = under > most
                most[more] = under[more]
                sheet.beneath[more] = next(k for k, s in enumerate(sheet.shares) if s is own)
        return sheet


# ----------------------------------------------------------------------
#  Places on the model
# ----------------------------------------------------------------------

def model_front():
    """The model seen from the front, pulled to where the drawing has each
    of its places."""
    places = OUTLINE_PLACES + FIELD_PLACES
    places = np.array(places + [(-x, z, -dx, y) for x, z, dx, y in places if x] + OTHER_PLACES, float)
    drawn = np.stack([places[:, 2], ZERO_Y - places[:, 3]], 1) / PX_PER_MM
    pull = RBFInterpolator(places[:, :2], drawn, kernel="thin_plate_spline")
    return lambda p: pull(p[:, [0, 2]])


def onto(sheet, part, mask):
    """One of the model's parts for where_on: seen from the front and fitted
    into the box that its mask has on the picture."""
    points = art.mesh(MODEL, part)[0][:, [0, 2]]
    low, size = points.min(0), np.ptp(points, axis=0)
    x0, y0, x1, y1 = np.array(mask.getbbox()) / SS
    corner = np.array([x0 - sheet.origin[0], sheet.origin[1] - y1]) / sheet.scale
    drawn = np.array([x1 - x0, y1 - y0]) / sheet.scale
    return MODEL, part, lambda p: corner + (p[:, [0, 2]] - low) / size * drawn, "body", None


# ----------------------------------------------------------------------
#  Build
# ----------------------------------------------------------------------

def build(out_dir):
    os.makedirs(out_dir, exist_ok=True)
    W, H = CANVAS_W * SS, canvas_h() * SS
    size = (W, H)
    zero = np.array(px(0, ZERO_Y)) / SS
    board = Board(size, zero)
    img, paint = board.image, board.paint
    d = ImageDraw.Draw(img)
    lw = int(round(LINE_W * SS))
    rows = np.arange(H)[:, None]
    cols = np.arange(W)[None, :]
    results, looks = [], {}
    shell, line = paint(BODY, "shell"), paint(LINE, "shell", LINE_STEP)

    def save(name, im):
        im.save(os.path.join(out_dir, name))

    def record(name, target, etype, rect):
        x, y, w, h = rect
        results.append((name, target, etype, x, y, w, h))
        print(f"  {target:18s} {name:26s} -> ({x:4d}, {y:4d}) {w:4d}x{h:3d}")

    def emit(name, target, etype, mask):
        press, rect, _ = press_art(mask)
        save(name, press)
        record(name, target, etype, rect)

    # Body.
    body = new_mask(size)
    ImageDraw.Draw(body).polygon(silhouette_points(), fill=255)
    fill(img, body, shell)
    body_a = np.asarray(body) > 127

    # A band along the bottom of each grip, the DualShock 4 set's two-tone
    # treatment: what the body covers minus the body moved up. On the model
    # it is the front shell that shows there.
    shift = int(round(plen(BAND)))
    above = np.zeros_like(body_a)
    above[:-shift] = body_a[shift:]
    band = body_a & ~above & (rows > px(0, BAND_FROM_Y)[1]) \
        & (np.abs(cols - W / 2) > plen(BAND_FROM_X))
    fill(img, Image.fromarray(band.astype(np.uint8) * 255), paint(SHELL, "shell", BAND_STEP))
    seam = band & np.roll(above, lw, axis=0)
    fill(img, Image.fromarray(seam.astype(np.uint8) * 255), line)
    del above, band, seam

    # Top edge between the shoulder towers.
    strip = new_mask(size)
    ImageDraw.Draw(strip).rectangle(
        (px(-TOWER_X, 0)[0], 0, px(TOWER_X, 0)[0], px(0, TOP_STRIP_Y)[1]), fill=255)
    strip = Image.fromarray(((np.asarray(strip) > 127) & body_a).astype(np.uint8) * 255)
    fill(img, strip, paint(STRIP, "shell", STRIP_STEP))
    d.line((px(-TOWER_X + 4, TOP_STRIP_Y), px(TOWER_X - 4, TOP_STRIP_Y)), fill=line, width=lw)
    # Only a colorway has a line where the strip meets the towers.
    ends = new_mask(size)
    for x in (-TOWER_X, TOWER_X):
        ImageDraw.Draw(ends).line((px(x, 0), px(x, TOP_STRIP_Y)), fill=255, width=lw)
    board.darken(ends, "shell", LINE_STEP)
    x_first, x_last, y_led = LEDS
    for i in range(4):
        cx = x_first + (x_last - x_first) * i / 3
        d.rounded_rectangle((*px(cx - 8, y_led - 3), *px(cx + 8, y_led + 3)),
                            radius=plen(3), fill=paint(LED))
    ux, uy, uw, uh = USB
    d.rounded_rectangle((*px(ux - uw / 2, uy - uh / 2), *px(ux + uw / 2, uy + uh / 2)),
                        radius=plen(4), fill=paint(STRIP), outline=line, width=lw)

    # L1 and R1: the cap on top of each tower.
    bumpers = {}
    bumper_rim = paint(RIM, "bumpers", art.INK_STEP)
    for side, sign in (("Left", -1), ("Right", 1)):
        # The cap's front edge bows down toward its middle, as in the photo.
        m = new_mask(size)
        edge = [px(sign * x, BUMPER_Y + BUMPER_SAG * max(0.0, 1 - ((x - 520) / 150) ** 2))
                for x in range(TOWER_X - 20, 921, 10)]
        ImageDraw.Draw(m).polygon([px(sign * (TOWER_X - 20), 0)] + edge + [px(sign * 920, 0)],
                                  fill=255)
        m = Image.fromarray(((np.asarray(m) > 127) & body_a).astype(np.uint8) * 255)
        fill(img, m, paint(CAP, "bumpers"))
        outline(img, m, bumper_rim, RIM_W)
        bumpers[side] = m
        text_centered(img, *px(sign * 520, 166), "L1" if sign < 0 else "R1",
                      font("arial.ttf", 30 * SS), bumper_rim)

    # Raised discs, drawn only where the body is.
    discs = new_mask(size)
    dd = ImageDraw.Draw(discs)
    for sign in (-1, 1):
        ring(dd, *px(sign * DISC[0], DISC[1]), plen(DISC[2]), 255, LINE_W)
    discs = Image.fromarray(((np.asarray(discs) > 127) & body_a).astype(np.uint8) * 255)
    fill(img, discs, line)

    # Stick bezels: a raised ring in body color over the discs, and the
    # hole inside it in near black.
    for sign in (-1, 1):
        cx, cy = px(sign * STICK[0], STICK[1])
        d.ellipse(circle_box(cx, cy, plen(BEZEL_R)), fill=shell)
        ring(d, cx, cy, plen(BEZEL_R), line, LINE_W)
        d.ellipse(circle_box(cx, cy, plen(WELL_R)), fill=paint(WELL))
        ring(d, cx, cy, plen(WELL_R), line, LINE_W)

    # The faceplate's lower edge between the bezels.
    y_edge = 843
    gap = np.sqrt(BEZEL_R ** 2 - (y_edge - STICK[1]) ** 2)
    d.line((px(-STICK[0] + gap, y_edge), px(STICK[0] - gap, y_edge)), fill=line, width=lw)

    # Cross-shaped recesses.
    for c, arm, half in ((DPAD, DPAD_ARM, DPAD_HALF), (FACE, FACE_ARM, FACE_HALF)):
        m = new_mask(size)
        ImageDraw.Draw(m).polygon(cross_points(c, arm, half), fill=255)
        m = round_mask(m, plen(10))
        fill(img, m, paint(RECESS, "shell", RECESS_STEP))
        outline(img, m, line, LINE_W)

    # D-pad direction marks at the ends of the cross.
    for dx, dy in ((0, -1), (0, 1), (-1, 0), (1, 0)):
        tip = (DPAD[0] + dx * (ARROW_OFF + ARROW_H / 2), DPAD[1] + dy * (ARROW_OFF + ARROW_H / 2))
        foot = (DPAD[0] + dx * (ARROW_OFF - ARROW_H / 2), DPAD[1] + dy * (ARROW_OFF - ARROW_H / 2))
        nx, ny = -dy, dx
        d.polygon([px(*tip),
                   px(foot[0] + nx * ARROW_W / 2, foot[1] + ny * ARROW_W / 2),
                   px(foot[0] - nx * ARROW_W / 2, foot[1] - ny * ARROW_W / 2)],
                  fill=paint(CAP, "shell", ARROW_STEP))

    # In a colorway a dark line runs along the outline, so that a white
    # controller stands out from a white page.
    a = np.asarray(body)
    edge = body_a & (cv2.erode(a, disc_kernel(RIM_W * SS)) <= 127)
    board.darken(Image.fromarray(np.uint8(edge) * 255), "shell", art.INK_STEP)

    # D-pad keys.
    keys = {}
    for name, (dx, dy) in (("Up", (0, -1)), ("Down", (0, 1)), ("Left", (-1, 0)), ("Right", (1, 0))):
        m = new_mask(size)
        ImageDraw.Draw(m).polygon(
            key_points((DPAD[0] + dx * KEY_OFF, DPAD[1] + dy * KEY_OFF), name), fill=255)
        m = round_mask(m, plen(9))
        fill(img, m, paint(CAP, "dpad"))
        outline(img, m, paint(RIM, "dpad", art.INK_STEP), RIM_W)
        keys[name] = m

    # Face buttons.
    face = {}
    fr = plen(FACE_R)
    for target, (dx, dy) in (("ButtonA", (0, 1)), ("ButtonB", (1, 0)), ("ButtonX", (-1, 0)), ("ButtonY", (0, -1))):
        m = new_mask(size)
        ImageDraw.Draw(m).ellipse(
            circle_box(*px(FACE[0] + dx * FACE_OFF[0], FACE[1] + dy * FACE_OFF[1]), fr), fill=255)
        fill(img, m, paint(CAP, "buttons"))
        outline(img, m, paint(RIM, "buttons", art.INK_STEP), RIM_W)
        face[target] = m

    # SELECT and START.
    small = {}
    small_rim = paint(RIM, "small", art.INK_STEP)
    x, y, w, h = SELECT
    m = new_mask(size)
    ImageDraw.Draw(m).rounded_rectangle((*px(x - w / 2, y - h / 2), *px(x + w / 2, y + h / 2)),
                                        radius=plen(10), fill=255)
    fill(img, m, paint(CAP, "small"))
    outline(img, m, small_rim, RIM_W)
    small["ButtonBack"] = m
    x, y, w, h = START
    m = new_mask(size)
    ImageDraw.Draw(m).polygon([px(x - w / 2, y - h / 2), px(x + w / 2, y), px(x - w / 2, y + h / 2)],
                              fill=255)
    m = round_mask(m, plen(6))
    fill(img, m, paint(CAP, "small"))
    outline(img, m, small_rim, RIM_W)
    small["ButtonStart"] = m

    # PS button: rim and chrome ring.
    cx, cy = px(PS[0], PS[1])
    pr = plen(PS[2])
    m = new_mask(size)
    ImageDraw.Draw(m).ellipse(circle_box(cx, cy, pr), fill=255)
    fill(img, m, paint(RIM, "guide"))
    ring(d, cx, cy, pr * 0.9, paint(LINE, "guide", LINE_STEP), LINE_W)
    small["ButtonGuide"] = m

    # What is printed comes last, over the finished parts. First the PS logo
    # as the model has it, in the middle of its button.
    board.ground = img.copy()
    logo = art.place(art.sign(MODEL, "SpecialIcon"), 0, 0)
    k = pr * 1.1 / (logo.bounds[2] - logo.bounds[0])
    for piece in logo.geoms:
        d.polygon([(cx + x * k, cy - y * k) for x, y in piece.exterior.coords], fill=paint(WHITE, "mark"))

    # The symbols of the face buttons.
    sw = int(round(STROKE_W * SS))
    for (dx, dy), color, letter, glyph in (
            ((0, 1), CROSS, "letterA", "cross"),
            ((1, 0), CIRCLE, "letterB", "circle"),
            ((-1, 0), SQUARE, "letterX", "square"),
            ((0, -1), TRIANGLE, "letterY", "triangle")):
        cx, cy = px(FACE[0] + dx * FACE_OFF[0], FACE[1] + dy * FACE_OFF[1])
        color = paint(color, letter)
        g = fr * 0.52
        if glyph == "cross":
            d.line((cx - g, cy - g, cx + g, cy + g), fill=color, width=sw)
            d.line((cx - g, cy + g, cx + g, cy - g), fill=color, width=sw)
        elif glyph == "circle":
            ring(d, cx, cy, g * 1.05, color, STROKE_W)
        elif glyph == "square":
            d.rectangle((cx - g * 0.9, cy - g * 0.9, cx + g * 0.9, cy + g * 0.9),
                        outline=color, width=sw)
        else:
            t = g * 1.1
            pts = [(cx, cy - t), (cx + t * 0.94, cy + t * 0.68), (cx - t * 0.94, cy + t * 0.68)]
            d.line(pts + [pts[0], pts[1]], fill=color, width=sw, joint="curve")

    # The words.
    label, words = font("arial.ttf", 24 * SS), paint(LEGEND, "signs")
    text_centered(img, *px(SELECT[0], LABEL_Y), "SELECT", label, words)
    text_centered(img, *px(START[0], LABEL_Y), "START", label, words)
    text_centered(img, *px(0, SONY_Y), "SONY", font("timesbd.ttf", 56 * SS), words, tracking=0.12)

    base = board.picture()
    save("DS3_base.png", base)
    print(f"  base {base.width}x{base.height}")
    sheet, front = board.sheet(), model_front()
    at = art.where_on(sheet, [(MODEL, "MainBody", front, "body", None)] + [
        onto(sheet, PARTS[name], m) for name, m in (*keys.items(), *face.items(), *small.items())] + [
        onto(sheet, side[0] + "1", m) for side, m in bumpers.items()])
    # What the model has in its picture of the signs lies on the top edge.
    top = np.array(strip.getbbox()).reshape(2, 2) / SS
    (x0, y1), (x1, y0) = (top - zero) * (1, -1) / sheet.scale
    signs = art.where_on(sheet, [(MODEL, "MainBody", front, "signs", art.box(x0, y0, x1, y1))])
    signs[int(np.ceil(top[1, 1])):] = 0
    looks["DS3_base"] = sheet, at, signs

    # ---- Sprites ----------------------------------------------------

    # L2 / R2: a cap the bumper's width rising behind it. The rest art is
    # drawn behind the base, which hides its lower part. The press art
    # covers only what shows above the body. overlay_positions pairs the
    # two by one rect, so the rest art is cut to the press art's frame.
    rise = int(round(plen(TRIGGER_RISE)))
    for side, sign in (("Left", -1), ("Right", 1)):
        letter = "L" if sign < 0 else "R"
        bump = np.asarray(bumpers[side]) > 127
        # The bumper swept up by the rise: every copy of it from where it
        # sits to RISE above. The cap's top and sides follow the bumper's,
        # and it reaches down behind it, so no gap shows between the two.
        box, a = local(bumpers[side], rise + 2)
        swept = cv2.dilate(a, np.ones((rise + 1, 1), np.uint8), anchor=(0, 0))
        cap_l = new_mask(size)
        cap_l.paste(Image.fromarray(swept), box[:2])
        cap = np.asarray(cap_l) > 127
        cap_img = round_mask(Image.fromarray(cap.astype(np.uint8) * 255), plen(6))
        shown = Image.fromarray(((np.asarray(cap_img) > 127) & ~body_a).astype(np.uint8) * 255)
        press, rect, frame = press_art(shown)
        name = f"DS3_{letter}2-Active.png"
        save(name, press)
        record(name, f"{side}Trigger", "Trigger", rect)
        x0, y0, x1, y1 = frame
        rest = Board((x1 - x0, y1 - y0), zero - np.array([x0, y0]) / SS)
        rim = rest.paint(RIM, "triggers", art.INK_STEP)
        cm = cap_img.crop(frame)
        fill(rest.image, cm, rest.paint(CAP, "triggers"))
        outline(rest.image, cm, rim, RIM_W)
        top = np.nonzero(np.asarray(shown.crop(frame)).any(axis=1))[0]
        bump_top = np.nonzero(bump.any(axis=1))[0].min() - y0
        text_centered(rest.image, (x1 - x0) / 2, (top.min() + bump_top) / 2,
                      f"{letter}2", font("arial.ttf", 28 * SS), rim)
        save(f"DS3_{letter}2.png", rest.picture())
        sheet = rest.sheet()
        looks[f"DS3_{letter}2"] = sheet, art.where_on(sheet, [onto(sheet, f"Shoulder-{side}-Trigger", cm)]), None

    emit("DS3_Face_Button.png", "ButtonA", "Button", face["ButtonA"])
    for t in ("ButtonB", "ButtonX", "ButtonY"):
        _, rect, _ = press_art(face[t])
        record("DS3_Face_Button.png", t, "Button", rect)
    for name in ("Up", "Down", "Left", "Right"):
        emit(f"DS3_D-PAD_{name}.png", f"DPad{name}", "Button", keys[name])
    emit("DS3_L1-Active.png", "LeftShoulder", "Button", bumpers["Left"])
    emit("DS3_R1-Active.png", "RightShoulder", "Button", bumpers["Right"])
    emit("DS3_Select_Button.png", "ButtonBack", "Button", small["ButtonBack"])
    emit("DS3_Start_Button.png", "ButtonStart", "Button", small["ButtonStart"])
    emit("DS3_Home_Button.png", "ButtonGuide", "Button", small["ButtonGuide"])

    # Stick caps: gray, rimmed, with the line where the domed top meets
    # the side. The click art is the press art over the same disc.
    r = plen(CAP_R)
    edge = int(np.ceil((r + RIM_W * SS) / SS)) * SS + SS
    cm = new_mask((edge * 2, edge * 2))
    ImageDraw.Draw(cm).ellipse(circle_box(edge, edge, r), fill=255)
    cap = Board(cm.size, np.array([edge, edge]) / SS)
    fill(cap.image, cm, cap.paint(CAP, "sticks"))
    outline(cap.image, cm, cap.paint(RIM, "sticks", art.INK_STEP), RIM_W)
    ring(ImageDraw.Draw(cap.image), edge, edge, r * 0.74, cap.paint(LED, "sticks", CAP_RING_STEP), LINE_W)
    cap_img = cap.picture()
    save("DS3_AnalogStick.png", cap_img)
    sheet = cap.sheet()
    looks["DS3_AnalogStick"] = sheet, art.where_on(sheet, [onto(sheet, "Joystick-Left-Ring", cm)]), None
    click_img, _, _ = press_art(cm, (0, 0, cm.width, cm.height))
    save("DS3_AnalogStick_Click.png", click_img)
    for kind, target, image in (("StickRing", "ThumbRing", cap_img),
                                ("StickClick", "ThumbButton", click_img)):
        for side, sign in (("Left", -1), ("Right", 1)):
            cx, cy = px(sign * STICK[0], STICK[1])
            rect = (int(round(cx / SS - image.width / 2)), int(round(cy / SS - image.height / 2)),
                    image.width, image.height)
            record(f"DS3_AnalogStick{'_Click' if kind == 'StickClick' else ''}.png",
                   f"{side}{target}", kind, rect)

    art.keep(out_dir, looks, COLORS)
    return {"base_width": base.width, "base_height": base.height, "results": results}


if __name__ == "__main__":
    out = os.path.join(os.path.dirname(HERE), "PadForge.App", "2DModels", "DS3")
    data = build(out)
    print(f"{len(data['results'])} elements on a {data['base_width']}x{data['base_height']} base")
