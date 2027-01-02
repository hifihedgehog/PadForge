"""What each family is made of: base folder, atlas, which part is which region, and where the fine shading comes from."""
import fnmatch
from meshkit import *

SIGNS, LA, LB, LX, LY, MARK, BACK, ARROW, MUTE, STRIP = 14, 15, 16, 17, 18, 19, 20, 21, 22, 23
NAMES = REGIONS + ["signs", "letterA", "letterB", "letterX", "letterY", "mark", "backsigns", "arrows", "mute", "lightstrip"]
LETTER = {"B1": LA, "B2": LB, "B3": LX, "B4": LY}
COMMON = {"B?": 4, "DPad*": 5, "Joystick-*-Ring": 6, "*StickClick": 6, "L1": 7, "R1": 7,
          "Shoulder-*-Trigger": 8, "Back": 10, "Start": 10, "Share": 10, "Special": 11, "Touchpad": 9}


def by_piece(mesh, table, default=0):
    """Region per triangle from the size order of the connected pieces."""
    lab = components(mesh); A = area(mesh); ks = sorted(range(lab.max() + 1), key=lambda i: -A[lab == i].sum())
    out = np.full(len(mesh), default, np.uint8)
    for k, r in table.items():
        if k < len(ks): out[lab == ks[k]] = r
    return out


def letters(r):
    """A face button: the cap, and the letter as its own smaller piece."""
    return lambda m: by_piece(m, {0: 4, 1: r}, 4)


def xbox_body(m):
    out = by_piece(m, {0: 2, 1: 1, 2: 2, 3: 3, 8: 3}); ch = charts(m); lab = components(m); A = area(m)
    back = lab == max(range(lab.max() + 1), key=lambda i: A[lab == i].sum())
    for k in np.unique(ch[back]):                                          # the two long fields at the sides of the rear
        s = ch == k
        if A[s].sum() > 3000 and abs(m.v[s][:, :, 0].mean()) > 30: out[s] = 12
    return out


def dualsense_body(m):
    # by size: rear, middle, right and left front, plate under the touchpad, two stick rings
    return by_piece(m, {0: 2, 1: 3, 2: 1, 3: 1, 4: 3, 5: 13, 6: 13})


def near(names, other=14, size=9.0, mark=None, back=lambda c: c[1] > 0, arrow=None):
    """Which printed sign is which, by its place: {name of a part: region}. mark: a test for the sign on the guide button or the middle."""
    def f(m, fam):
        at = {n: q.v.reshape(-1, 3) for n, q, k in parts(fam) if n in names}; at = {n: (v.min(0) + v.max(0)) / 2 for n, v in at.items()}
        lab = components(m); out = np.full(len(m), other, np.uint8)
        for k in range(lab.max() + 1):
            v = m.v[lab == k].reshape(-1, 3); c = (v.min(0) + v.max(0)) / 2
            for n, a in at.items():
                if np.hypot(c[0] - a[0], c[2] - a[2]) < size / 2 and abs(c[1] - a[1]) < 12: out[lab == k] = names[n]
            if mark and mark(c): out[lab == k] = MARK
            elif back(c): out[lab == k] = BACK
            elif arrow and arrow(c): out[lab == k] = ARROW
        return out
    f.by_family = True; return f


def ds4_signs(m, fam):
    """The words are signs, the PS logo is the mark, the lit strip of the touchpad has a name of its own, and the black label of the rear stays."""
    lab = components(m); A = area(m); out = np.full(len(m), SIGNS, np.uint8)
    for k in range(lab.max() + 1):
        v = m.v[lab == k].reshape(-1, 3); lo, hi = v.min(0), v.max(0); c = (lo + hi) / 2; w = hi[0] - lo[0]
        if w > 45: out[lab == k] = STRIP if c[1] < 5 else 0
        elif c[1] > 10: out[lab == k] = 2                                  # the USB sign is pressed into the rear
        elif c[0] < -33 and c[2] < 20: out[lab == k] = ARROW
        elif abs(c[0]) < 3 and w < 10 and c[1] < -10: out[lab == k] = MARK
        elif abs(c[0]) < 3 and 9 < w < 16 and c[1] > -5: out[lab == k] = 2    # SONY: its plate is the rear, its letters are backsigns
    return out


ds4_signs.by_family = True


def xbox_emblem(L, reg, det, im):
    """The four fields around the X are the mark, the X itself is the guide"""
    s = reg == 11; reg[s & (im[:, :, :3].sum(2) > 450)] = MARK; return reg, det


def clear_caps(m, fam):
    """The clear plastic: over the face buttons, over the directional pad, the rest (light bar, microphone) stays."""
    at = {n: q.v.reshape(-1, 3) for n, q, k in parts(fam) if n in ("B1", "B2", "B3", "B4", "DPadUp", "DPadDown", "DPadLeft", "DPadRight")}; at = {n: (v.min(0) + v.max(0)) / 2 for n, v in at.items()}
    lab = components(m); out = np.zeros(len(m), np.uint8); pad = np.mean([at[n] for n in at if n.startswith("D")], 0)
    for k in range(lab.max() + 1):
        v = m.v[lab == k].reshape(-1, 3); c = (v.min(0) + v.max(0)) / 2
        if np.hypot(c[0] - pad[0], c[2] - pad[2]) < 4: out[lab == k] = 5
        if any(np.hypot(c[0] - a[0], c[2] - a[2]) < 4 for n, a in at.items() if n.startswith("B")): out[lab == k] = 4
    return out


clear_caps.by_family = True


def ds4_sony(L, reg, det, im):
    s = reg == 2; top = L["pos"][:, :, 2] > 20; det[s & ~top] = 108; reg[s & top & (im[:, :, :3].sum(2) > 345)] = BACK; return reg, det


def ds4_body(m):
    """The front shell. Its two round plates under the directional pad and the face buttons are the middle, which takes the shell's color without one of its own."""
    lab = components(m); A = area(m); ch = charts(m); big = lab == max(range(lab.max() + 1), key=lambda i: A[lab == i].sum()); out = np.zeros(len(m), np.uint8); out[big] = 1
    for k in np.unique(ch[big]):
        s = ch == k; v = m.v[s].reshape(-1, 3); a, b = v.min(0), v.max(0)
        if 800 < A[s].sum() < 1000 and b[1] - a[1] < 1 and b[2] - a[2] > 38: out[s] = 3
    return out


def edge_body(m):
    """White wings are the shell, the white rear is the back, the two textured fields the grips, everything black the middle."""
    im = rgb(f"{MODELS}/DualSenseEdge/Edge/Body.jpg").sum(2).astype(float); lab = components(m); A = area(m); ch = charts(m); n = face_normal(m); lum = sample(im[:, :, None], m.uv.mean(1))[:, 0]; out = np.zeros(len(m), np.uint8)
    for k in range(lab.max() + 1):
        s = lab == k; a = A[s].sum(); v = m.v[s].reshape(-1, 3); c = (v.min(0) + v.max(0)) / 2
        if a > 20000:
            for j in np.unique(ch[s]):
                t = ch == j; q = (n[t] * A[t][:, None]).sum(0); w = np.average(lum[t], weights=A[t] + 1e-9)
                out[t] = 3 if w < 330 else np.where(m.v[t].mean(1)[:, 1] < -2, 1, 2) if A[t].sum() < 700 else 1 if q[1] < 0 else 2
        elif a > 5000: out[s] = 3
        elif a > 1500 and abs(c[0]) > 40: out[s] = 12
    return out


def edge_strip(det, L, reg):
    """The strip that bends down behind the touchpad is black on the base. On a colored one it has the touchpad's color, in the photos at seven tenths of its light."""
    n = L["nor"]; s = (L["part"] == list(L["names"]).index("Touchpad")) & (n[:, :, 2] > 0.2 * np.linalg.norm(n, axis=2)) & (det < 128); det = det.copy(); det[s] = 128 - (128 - det[s]) * 0.37; return det


def ds4_dots(det, L, reg):
    """The fine dots of the touchpad belong to the base. Under a color or a picture the face is plain."""
    import cv2
    n = L["nor"]; face = (L["part"] == list(L["names"]).index("Screen")) & (n[:, :, 1] < -0.9 * np.linalg.norm(n, axis=2)); c, lab, st, _ = cv2.connectedComponentsWithStats(face.astype(np.uint8)); det = det.copy()
    k = max((i for i in range(1, c) if st[i, 4] > 20000), key=lambda i: -np.median(L["pos"][lab == i][:, 1]), default=0); w = (lab == k).astype(np.float32) * (k > 0); even = cv2.GaussianBlur(w, (0, 0), 1.5) * w; det = det * (1 - even) + 128 * even; return det


def ds3_body(m):
    """The front with its two round plates is the shell, what lies behind the seam is the back."""
    c = m.v.mean(1); n = face_normal(m); ch = charts(m); A = area(m); out = np.ones(len(m), np.uint8)
    for k in np.unique(ch):
        s = ch == k; q = (n[s] * A[s][:, None]).sum(0); out[s] = 2 if q[1] > 0.5 * np.linalg.norm(q) else np.where((c[s][:, 1] > -4) & (n[s][:, 1] > -0.35), 2, 1)
    return out


# what is still printed into the DS3's one atlas, on the top edge: name of the region and the box around it
DS3_SIGNS = [(20, 864, 80, 1064, 115), (20, 866, 161, 1028, 189), (14, 1092, 69, 1122, 119), (14, 1196, 69, 1328, 90)]


def switch2_body(m):
    """The plate with the buttons is the shell, the front below it with the grips the grips, the rear the back, and the light rail under the bumpers the middle, with the sync button in it."""
    lab = components(m); ch = charts(m); A = area(m); n = face_normal(m); ks = sorted(range(lab.max() + 1), key=lambda i: -A[lab == i].sum()); out = np.zeros(len(m), np.uint8)
    out[lab == ks[1]] = 1; out[lab == ks[2]] = 3
    for k in ks[3:]:
        v = m.v[lab == k].reshape(-1, 3); lo, hi = v.min(0), v.max(0)
        if lo[0] > -12.6 and hi[0] < -8.9 and lo[2] > 46: out[lab == k] = 3
    for k in np.unique(ch[lab == ks[0]]):
        s = (ch == k) & (lab == ks[0]); q = (n[s] * A[s][:, None]).sum(0); out[s] = 2 if q[1] > 0 else 12
    return out


def fields_at(places):
    """Region per triangle from the fields of the picture, each named by a point on it. A field without a name stays as it is."""
    def f(m):
        ch = charts(m); c = m.v.mean(1); out = np.zeros(len(m), np.uint8)
        for p, r in places.items(): out[ch == ch[np.linalg.norm(c - p, axis=1).argmin()]] = r
        return out
    return f


# The first Switch Pro Controller: the front plate is the shell, with the collars of the two sticks and the dips around minus and plus, and the rear is the back. Each has its half of the rolled edge at the top. Each grip has a field in front, one behind and a slope around its screw. The screws and what lies inside stay as they are.
SWITCH_BODY = fields_at({(0, -21, 15): 1, (0, -16.9, 48.3): 1, (-29, -21.2, 21.1): 1, (33, -21.2, 0.1): 1, (-15, -21, 32.6): 1, (22.5, -21, 32.6): 1,
                         (0, 15, 20): 2, (0, 16.4, 41.8): 2, (-60, -14, -10): 12, (60, -14, -10): 12, (-60, 24, -20): 12, (60, 24, -20): 12, (-65.8, 23.9, -47.8): 12, (67.2, 20.5, -49.5): 12})
# Its top piece is the middle, with the strips between L and ZL and between R and ZR, the gaps beside ZL and ZR and the slopes behind them. The port in it stays.
SWITCH_TOP = fields_at({(0, 6, 50): 3, (-12.4, -5, 50.9): 3, (-45, -3, 48.3): 3, (45, -3, 48.3): 3, (-40, 13.2, 43.5): 3, (40, 13.2, 43.5): 3,
                        (-31.32, 2.66, 45.12): 3, (31.83, 3.88, 44.66): 3})


def switch_opaque(L):
    """The picture of the first Switch Pro Controller without what shows through its clear shell, because nothing shows through a color."""
    sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    import switch_pro_through as through
    im = rgb(f"{MODELS}/SwitchPro/SwitchPro_Diffuse.jpg").astype(np.float32); p = L["pos"]
    for r, side in ((1, through.front), (2, through.back)):
        s = (L["reg"] == r) & (L["part"] >= 0); im[s] /= side(p[s][:, 0], p[s][:, 2])[:, None]
    return im


def to_the_back(m):
    """Whether each triangle belongs to the back half. The creases of a body cut it into panels, and a panel belongs to one half as a whole: the half it looks to, or, when it looks to neither or to both, the one of the panels it borders on the most. A panel that looks both ways and is a tenth of the body or more is a body without a seam, which is divided where it turns."""
    from scipy.sparse import coo_matrix
    from scipy.sparse.csgraph import connected_components
    v = m.v.astype(np.float64); look = np.cross(v[:, 1] - v[:, 0], v[:, 2] - v[:, 0]); A = np.linalg.norm(look, axis=1); look = look / np.maximum(A, 1e-300)[:, None]; back = look[:, 1] > 0; n = len(v)
    _, at = np.unique(m.v.reshape(-1, 3), axis=0, return_inverse=True); at = at.reshape(-1, 3).astype(np.int64)
    # the edges, each with the two triangles that share it
    a = at.reshape(-1); b = at[:, [1, 2, 0]].reshape(-1); key = np.minimum(a, b) * (at.max() + 1) + np.maximum(a, b); order = np.argsort(key, kind="stable"); k = key[order]; start = np.r_[True, k[1:] != k[:-1]]
    place = np.arange(len(k)) - np.maximum.accumulate(np.where(start, np.arange(len(k)), 0)); first = np.nonzero((place % 2 == 0) & np.r_[k[1:] == k[:-1], False])[0]
    f = np.stack([order[first] // 3, order[first + 1] // 3], 1); p = v.reshape(-1, 3); corner = order[first]; L = np.linalg.norm(p[corner] - p[corner // 3 * 3 + (corner + 1) % 3], axis=1); cos = (look[f[:, 0]] * look[f[:, 1]]).sum(1)
    s = cos > 0.7071; lab = connected_components(coo_matrix((np.ones(s.sum()), (f[s, 0], f[s, 1])), (n, n)), directed=False)[1]; c = lab.max() + 1
    total = lambda w: np.bincount(lab, weights=w, minlength=c)
    ahead, behind, area = total(A * (look[:, 1] < -0.35)), total(A * (look[:, 1] > 0.35)), total(A)
    side = np.zeros(c, np.int8); side[ahead > 10 * behind] = 1; side[behind > 10 * ahead] = 2; side[(side == 0) & (area >= 0.1 * A.sum())] = 3
    # the other panels, from the decided ones on
    f, L = f[~s], L[~s]; one = np.r_[lab[f[:, 0]], lab[f[:, 1]]]; other = np.r_[lab[f[:, 1]], lab[f[:, 0]]]; beside = np.r_[f[:, 1], f[:, 0]]; L = np.r_[L, L]
    while True:
        known = side[other]; o = (side[one] == 0) & (known != 0)
        if not o.any(): break
        rear = (known == 2) | (known == 3) & back[beside]
        sf = np.bincount(one[o & ~rear], weights=L[o & ~rear], minlength=c); sb = np.bincount(one[o & rear], weights=L[o & rear], minlength=c)
        t = np.unique(one[o]); side[t] = np.where(sb[t] >= 0.8 * sf[t], 2, 1)
    s = side[lab]; return np.where(s == 1, False, np.where(s == 2, True, back))


def halves(m):
    """A body of one picture with two halves: the front is the shell, the rest the back."""
    return np.where(to_the_back(m), 2, 1).astype(np.uint8)


# Nintendo has A on the right, B below, X on top and Y on the left, and the letters go by place.
NINTENDO = {"B1-Symbol": LB, "B2-Symbol": LA, "B3-Symbol": LY, "B4-Symbol": LX}
XBOX_LETTERS = {"B1": letters(LA), "B2": letters(LB), "B3": letters(LX), "B4": letters(LY)}
KNURL = {"Decal-Joystick-*": 6, "Decal-L1": 7, "Decal-R1": 7, "Decal-Shoulder-*": 8}
SYMBOLS = {"B1": LA, "B2": LB, "B3": LX, "B4": LY}
VALVE = {"B1-Symbol": LA, "B2-Symbol": LB, "B3-Symbol": LX, "B4-Symbol": LY, "L?-Symbol": 14, "R?-Symbol": 14, "Shoulder-*-Symbol": 14, "BackIcon": 14, "StartIcon": 14, "ThreeDotsIcon": 14, "SteamText": 14, "*StickTouch": 6,
         "L4": 7, "L5": 7, "R4": 7, "R5": 7, "LeftPad*": 9, "RightPad*": 9, "OEM1": 10, "PowerButton": 10, "Volume*": 10, "LeftGrip": 2, "RightGrip": 2}
FAMILIES = {
    "XboxSeries": dict(dir="XboxSeries/Carbon", atlas="Body.jpg", decal="Decal.png", trans="Transparent.png",
                       parts={**COMMON, **XBOX_LETTERS, "MainBody": xbox_body, "Special": 1, **KNURL, "Decal-Special": 11, "Decal": near({}, back=lambda c: c[1] > -8)}, decal_fix=xbox_emblem,
                       skip=["Motor*"], detail={"*": ("XboxSeries/Robot/Body.jpg", None), 6: ("XboxSeries/PulseRed/Body.jpg", 0)}),
    "DualSense": dict(dir="DualSense/White", atlas="Body.jpg", decal="Decal.png", trans="Transparent.png",
                      parts={**COMMON, "MainBody": dualsense_body, "Transparent": clear_caps, "MuteButton": MUTE, **KNURL, "Decal": near(SYMBOLS, mark=lambda c: abs(c[0]) < 4 and c[1] < -10 and c[2] < 0, back=lambda c: abs(c[0]) < 4 and c[1] > -4, arrow=lambda c: -63 < c[0] < -37 and c[2] < 36)}, trans_parts=["MuteButton"],
                      skip=["Motor*"], detail={"*": ("DualSense/White/Body.jpg", None)}),
    "DS4": dict(dir="DS4/JetBlack", atlas="Body.jpg", decal="Decal.png", box=["MainBody", "MainBodyBack"], decal_parts=["B1-Symbol", "B2-Symbol", "B3-Symbol", "B4-Symbol"],
                parts={**COMMON, "B1-Symbol": LA, "B2-Symbol": LB, "B3-Symbol": LX, "B4-Symbol": LY, "MainBody": ds4_body, "MainBodyBack": 2, "Screen": 9, "Shoulder-*-Middle": 7,
                       "Shoulder-*-Trigger": lambda m: by_piece(m, {0: 8}), **KNURL, "Decal": ds4_signs}, decal_fix=ds4_sony,
                ref_by_part=(6,), grain={6: 0.2}, touch_detail=ds4_dots,
                skip=["Motor*"], detail={"*": ("DS4/JetBlack/Body.jpg", None), 1: ("DS4/MagmaRed/Body.jpg", 0), 2: ("DS4/MagmaRed/Body.jpg", 0), 3: ("DS4/MagmaRed/Body.jpg", 0)}),
    "DS3": dict(dir="DS3", atlas="Body.jpg", parts={**COMMON, "MainBody": ds3_body, "B1-Symbol": LA, "B2-Symbol": LB, "B3-Symbol": LX, "B4-Symbol": LY, "SpecialIcon": MARK, "SonyLogo": 14, "Words": 14, "Label": 0}, printed=DS3_SIGNS, own_shading=True,
                plain={"B1-Symbol": "#8EB8FF", "B2-Symbol": "#FF6464", "B3-Symbol": "#FFA0E6", "B4-Symbol": "#42DEC8", "SpecialIcon": "#A8A9AD", "SonyLogo": "#A8A9AD", "Words": "#D2D4D8"}, decal_parts=["Label"], label="Label.png", skip=["Motor*"], detail={"*": ("DS3/Body.jpg", None)}),
    "DualSenseEdge": dict(dir="DualSenseEdge/Edge", atlas="Body.jpg", decal="Decal.png", trans="Transparent.png", plain={"Decal-Back": "#50545C"}, stick="StickModule.jpg", stick_parts=["Joystick-*-Ring", "*StickClick", "StickHousing?", "*FnButton"],
                          parts={**COMMON, "MainBody": edge_body, "Transparent": clear_caps, "MuteButton": MUTE, "FrontCover": 3, "StickHousing?": 3, "*FnButton": 3, "*BackButton": 0, **KNURL, "Decal-Fn-*": 14, "Decal-Back": BACK, "Decal": near(SYMBOLS, mark=lambda c: abs(c[0]) < 4 and c[1] < -10 and c[2] < 0, back=lambda c: abs(c[0]) < 4 and c[1] > -4, arrow=lambda c: -63 < c[0] < -37 and c[2] < 36)},
                          trans_parts=["MuteButton"], skip=["Motor*"], detail={"*": ("DualSenseEdge/Edge/Body.jpg", None)}, ref_by_part=(3,), touch_detail=edge_strip),
    "Xbox360": dict(dir="XBOX360", part_colors=True, trans_parts=["B?Button"], halves=["MainBody", "MotorLeft", "MotorRight"],
                    parts={**COMMON, "MainBody": halves, "MotorLeft": halves, "MotorRight": halves, "MainBody-Charger": 3, "LeftShoulderBottom": 2, "RightShoulderBottom": 2, "B1-Symbol": LA, "B2-Symbol": LB, "B3-Symbol": LX, "B4-Symbol": LY, "B?Button": 4,
                           "SpecialRing": 13, "SpecialRingLit": STRIP, "SpecialLED": MARK, "ButtonGaps": 0, "ShellSigns": 14, "BackIcon": 14, "StartIcon": 14},
                    own={"*": "#6E7371", "Joystick-*-Ring": "#5C6260", "*StickClick": "#5C6260", "DPad*": "#707572", "Shoulder-*-Trigger": "#E4E5E2", "MainBody": "#E4E5E2", "MotorLeft": "#E4E5E2", "MotorRight": "#E4E5E2", "LeftShoulderBottom": "#E4E5E2", "RightShoulderBottom": "#E4E5E2", "L1": "#E4E5E2", "R1": "#E4E5E2", "Back": "#E4E5E2", "Start": "#E4E5E2",
                         "Special": "#D2D3D3", "SpecialLED": "#6FA02C", "SpecialRing": "#1C1D1F", "SpecialRingLit": "#35D050", "ShellSigns": "#A1A29F", "BackIcon": "#A1A29F", "StartIcon": "#A1A29F", "ButtonGaps": "#1C1D1F",
                         "B1": "#5E9C08", "B2": "#DC1A0A", "B3": "#1160CC", "B4": "#F79E08", "B1-Symbol": "#A8CF50", "B2-Symbol": "#FF7E5C", "B3-Symbol": "#70AEF2", "B4-Symbol": "#FFDC5A",
                         "B1Button": "#5E9C083C", "B2Button": "#DC1A0A3C", "B3Button": "#1160CC3C", "B4Button": "#F79E083C"}),
    "SwitchPro": dict(dir="SwitchPro", atlas="SwitchPro_Diffuse.jpg", dots=("SwitchPro/SwitchPro_Diffuse.jpg", 12),
                      parts={**COMMON, "MainBody": SWITCH_BODY, "TopPiece": SWITCH_TOP, "StickRings": 13, "Capture": 10, "SyncButton": 10, "HomeRing": 0, "LampWindow": 0, "Logo": MARK, "BackPrint": BACK, **NINTENDO, "DPad*-Symbol": ARROW, "LED?": 0, "ChargeLamp": 0, "InnerLiner": 0},
                      plain={"Logo": "#1A1A1B", "BackPrint": "#2B2C2E", "B?-Symbol": "#C6C8C9", "DPad*-Symbol": "#B4B7B9", "LED1": "#2196F3", "LED?": "#2C2D30", "ChargeLamp": "#2C2D30", "InnerLiner": "#08080A"}, detail={"*": ("SwitchPro/SwitchPro_Diffuse.jpg", None)}, ref_by_part=(6,), clean=switch_opaque),
    "Switch2Pro": dict(dir="Switch2Pro", atlas="Switch2Pro_Diffuse.jpg",
                       parts={**COMMON, "MainBody": switch2_body, "CButton": 10, "Capture": 10, "GL": 10, "GR": 10, "Logo": MARK, **NINTENDO, "DPad*-Symbol": ARROW, "LED?": 0, "InnerLiner": 0, "WellFill": 0},
                       plain={"Logo": "#070708", "B?-Symbol": "#C6C8C9", "DPad*-Symbol": "#B4B7B9", "LED1": "#2196F3", "LED?": "#5D6266", "InnerLiner": "#26272A", "WellFill": "#26272A"}, skip=["Motor*"], detail={"*": ("Switch2Pro/Switch2Pro_Diffuse.jpg", None)}, ref_by_part=(6,)),
    "SteamController": dict(dir="SteamController", part_colors=True, halves=["MainBody", "MainBody-Gloss"], stays=["MainBody-Gloss"], rear=["LeftGrip", "RightGrip"], skip=["Motor*"],
                            parts={**COMMON, "MainBody": halves, "MainBody-Gloss": halves, "MainBody-Inside": 0, **VALVE, "DPad*": 9, "SpecialIcon": 11, "SteamLogo": MARK},
                            own={"*": "#0E0F10", "Joystick-*": "#1A1B1D", "MainBody": "#202224", "MainBody-Gloss": "#0E0F10", "MainBody-Inside": "#202224", "Shoulder-*": "#26272A", "L1": "#26272A", "R1": "#26272A", "*Grip": "#202224", "*Pad*": "#3A3B3D", "LeftStickClick": "#2E2F31",
                                 "B1-Symbol": "#7CB63B", "B2-Symbol": "#FF5F4B", "B3-Symbol": "#6AC4F6", "B4-Symbol": "#FAA51F", "*Icon": "#808284", "SpecialIcon": "#0E0F10", "SteamLogo": "#D4D4D4"}),
    "SteamController2": dict(dir="SteamController2", part_colors=True, halves=["MainBody"], skip=["Motor*"],
                             parts={**COMMON, "MainBody": halves, **VALVE, "ThreeDots": 10, "SpecialIcon": MARK, "ValvePlate": 0, "Gaps": 0},
                             own={"*": "#0E0F10", "MainBody": "#202224", "LeftPad*": "#202224", "RightPad*": "#202224", "Shoulder-*": "#26272A", "L?": "#26272A", "R?": "#26272A", "Joystick-*": "#1B1C1D", "Back": "#202224", "Start": "#202224", "Special": "#202224", "ThreeDots": "#202224",
                                  "B?-Symbol": "#D4D4D4", "*Icon": "#D4D4D4", "Shoulder-*-Symbol": "#0A0A0B", "L?-Symbol": "#0A0A0B", "R?-Symbol": "#0A0A0B", "ValvePlate": "#0A0A0B", "Gaps": "#050506"}),
    "SteamDeck": dict(dir="SteamDeck", part_colors=True, halves=["MainBody"], skip=["Motor*"],
                      parts={**COMMON, "MainBody": halves, "MainBody-Inside": 0, **VALVE, "ThreeDots": 14, "Openings": 0, "Seams": 0, "Light": 0, "Screen": 0, "*StickWell": 0},
                      own={"*": "#2E2F31", "MainBody": "#202224", "MainBody-Inside": "#202224", "LeftPad*": "#202224", "RightPad*": "#202224", "Joystick-*": "#26272A", "*StickClick": "#66686B", "*StickTouch": "#26272A", "DPad*": "#0E0F10", "B?": "#0E0F10", "L4": "#26272A", "L5": "#26272A", "R4": "#26272A", "R5": "#26272A",
                           "PowerButton": "#26272A", "Volume*": "#26272A", "B?-Symbol": "#D4D4D4", "*Icon": "#D4D4D4", "SteamText": "#D4D4D4", "ThreeDots": "#D4D4D4", "Shoulder-*-Symbol": "#0A0A0B", "L?-Symbol": "#0A0A0B", "R?-Symbol": "#0A0A0B",
                           "Openings": "#08090A", "Seams": "#08090A", "*StickWell": "#08090A", "Screen": "#0C0D10", "Light": "#4A4C4F"}),
}
ALIAS = {"XBOX360": "Xbox360"}


def folder(fam): return f"{MODELS}/{FAMILIES[fam]['dir']}"


def parts(fam):
    """[(name, mesh, kind)] kind: body, stick, decal, trans, and plain for a part with a color of its own beside an atlas"""
    import glob
    F = FAMILIES[fam]; out = []
    for p in sorted(glob.glob(folder(fam) + "/*.obj"), key=lambda p: ("MainBody" in p, p)):   # where parts share texels, the small part comes before the body
        n = os.path.basename(p)[:-4]
        if any(fnmatch.fnmatch(n, q) for q in F.get("skip", [])): continue
        is_in = lambda key: any(fnmatch.fnmatch(n, q) for q in F.get(key, []))
        k = "plain" if is_in("plain") else "decal" if n.startswith("Decal") or is_in("decal_parts") else "trans" if n.startswith("Transparent") or is_in("trans_parts") else "body"
        for q in F.get("stick_parts", []):
            if fnmatch.fnmatch(n, q) and k == "body": k = "stick"
        out.append((n, load_obj(p), k))
    return out


def region_of(fam, name, mesh):
    """Region per triangle of a part."""
    P = FAMILIES[fam]["parts"]; r = P.get(name)
    if r is None:
        for q, v in sorted(P.items(), key=lambda i: -len(i[0])):              # the longest name that fits
            if fnmatch.fnmatch(name, q): r = v; break
    if r is None: return np.zeros(len(mesh), np.uint8)
    if getattr(r, "by_family", False): return r(mesh, fam)
    return r(mesh) if callable(r) else np.full(len(mesh), r, np.uint8)


def newest(fam):
    """When the newest mesh of the family was written: what is stored of an older one is made anew."""
    return max(os.path.getmtime(p) for p in __import__("glob").glob(folder(fam) + "/*.obj"))


def layout(fam, kind="body", size=2048):
    """The atlas of one kind drawn triangle by triangle: region, part number, place on the model and normal per texel."""
    c = f"{CACHE}/layout-{fam}-{kind}-{size}.npz"; new = max(os.path.getmtime(__file__), newest(fam))
    if os.path.exists(c) and os.path.getmtime(c) > new: z = np.load(c); return {k: z[k] for k in z.files}
    ps = [(n, m) for n, m, k in parts(fam) if k == kind]
    reg = np.zeros((size, size), np.uint8); part = np.full((size, size), -1, np.int16); pos = np.zeros((size, size, 3), np.float32); nor = np.zeros((size, size, 3), np.float32)
    for i, (n, m) in enumerate(ps):
        f = np.full((size, size), -1, np.int32); b = np.zeros((size, size, 2), np.float32)
        raster_uv(m.uv[:, :, 0].astype(np.float64) * size, m.uv[:, :, 1].astype(np.float64) * size, f, b, size, size)
        k = (f >= 0) & (part < 0); r = region_of(fam, n, m); f = np.where(k, f, -1)
        reg[k] = r[f[k]]; part[k] = i; pos[k] = interp(m.v, f, b)[k]; nor[k] = interp(m.vn, f, b)[k]
    L = dict(reg=reg, part=part, pos=pos, nor=nor, names=np.array([n for n, _ in ps])); keep(c, **L)
    return L


def widen(reg, covered, px=4):
    """Carries every island on by `px` texels into the empty ground. Returns the wider map and, per texel, the place its value came from."""
    from scipy.ndimage import distance_transform_edt
    d, idx = distance_transform_edt(~covered, return_indices=True)
    k = (d <= px + 0.01); out = np.where(k, reg[idx[0], idx[1]], 0).astype(np.uint8)
    return out, idx, k


_box = {}


def box(fam):
    """The frame of the front and back pictures: the box around the body"""
    if fam not in _box:
        v = np.concatenate([m.v.reshape(-1, 3) for n, m, _ in parts(fam) if n in FAMILIES[fam].get("box", ["MainBody"])]); _box[fam] = v.min(0).astype(float), v.max(0).astype(float)
    return _box[fam]
