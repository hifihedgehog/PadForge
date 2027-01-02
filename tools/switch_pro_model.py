"""Build the 3D model of the first Switch Pro Controller (HAC-013, 2017).

Usage:
    pip install numpy scipy pillow shapely
    python tools/switch_pro_model.py [FOLDER]

It writes the meshes and SwitchPro_Diffuse.jpg into FOLDER, by default
PadForge.App/3DModels/SwitchPro. Nothing is read: every shape, place and
color below is a number, and the picture is painted from them.

Where the numbers come from. Nintendo gives 152 x 106 x 60 mm. The straight
views and sections in Nintendo's patent US 11,400,365 B2 (FIG. 2, 3, 7, 8, 21,
22 and 32) gave the outlines at that size. Four photos by Evan-Amos (Wikimedia
Commons, public domain) were fitted to them: a smooth body was solved together
with the four places of the camera until the outlines in all ten pictures lay
within about 0.1 mm. The photos were then laid flat onto that body, and the
signs, the keys and the seams were measured on them in millimeters. Nintendo's
own front picture, a straight view, agrees with the places within 0.1 mm.

Frame. Millimeters, x to the right, z up, the reader looks from -y. z = 0 is
the middle of the height, y = 0 the middle of the depth.

Body. The outer shape of shell and grips is the zero level of a smooth field,
cubic pieces over nodes 6 mm apart. The text BODY holds its numbers.

Picture. The program lights a model without shadows. What lies in a well, in a
seam or below a key is dark in the picture: 128 lights from all around are
counted at each texel. Every part has places of its own in the picture, and
front plate, back, rim and grips never share a piece of it. What shows through
the clear shell comes from switch_pro_through.py beside this script.
"""
import base64
import math
import os
import sys
import zlib

import numpy as np
import scipy.sparse as sparse
import shapely
from PIL import Image, ImageDraw
from scipy import ndimage
from scipy.interpolate import PchipInterpolator
from scipy.sparse.linalg import factorized
from scipy.spatial import Delaunay, cKDTree
from shapely.geometry import LineString, Point, Polygon, box

import switch2_pro_signs as signs
import switch_pro_through as through

PROJ_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODELS = os.path.join(PROJ_ROOT, "PadForge.App", "3DModels", "SwitchPro")
ATLAS = "SwitchPro_Diffuse.jpg"
SIZE = 2048                 # the picture's side in texels
LIFT = 0.08                 # how far print stands above its part, in mm
STEP = 2.75                 # the usual side of a triangle on the body, in mm

# ----------------------------------------------------------------------
#  Measured numbers, in mm
# ----------------------------------------------------------------------

STICKS = {"Left": (-42.05, 21.10), "Right": (20.00, 0.10)}
WELL = 14.10                # the outer border of the raised collar
COLLAR = 12.05              # the outer border of its flat ring

# Letter, middle, and how far the top stands toward the reader.
BUTTONS = {"B1": ("A", 52.04, 21.10, -23.00), "B2": ("B", 40.12, 10.80, -23.62),
           "B3": ("X", 40.12, 31.30, -23.45), "B4": ("Y", 28.30, 21.10, -23.70)}
KEY, KEYHOLE = 5.25, 5.85
MINUS, PLUS = (-18.90, 32.60), (18.65, 32.60)
HOME, CAPTURE = (10.65, 21.10), (-10.95, 21.10)
PAD = (-23.50, 0.10)

# The rolled edge along the top: its outer line on the body and its inner one,
# from the middle of the front around the side to the middle of the back.
OUTER = np.array([
    (0, -18.35, 46.9), (20, -18.3, 46.8), (30, -18.1, 46.2), (35, -17.9, 45.8), (40, -17.5, 45.2), (45, -17, 44.4),
    (50, -16.5, 43), (55, -15.5, 41), (58, -14.4, 39.4), (60, -13.4, 38), (62, -11.5, 36.9), (63, -9.2, 36.1),
    (63.3, -7, 35.7), (63.2, -5, 35.3), (62.5, -2, 35.1), (61.5, 0.5, 35), (60, 3.2, 35.05), (58, 5.7, 35.15),
    (56, 8.2, 35.5), (54, 10.5, 36), (50, 12.9, 36.8), (45, 14.4, 37.9), (40, 15.3, 38.6), (30, 15.9, 39.6),
    (20, 16.6, 40), (10, 17, 40.2), (0, 17.2, 40.4)], float)
INNER = np.array([
    (0, -15.1, 49.7), (20, -15, 49.6), (30, -14.8, 49.05), (40, -14.35, 48.1), (45, -14.05, 47.05), (50, -13.45, 45.45),
    (54, -12.5, 43.5), (57, -10.95, 41.45), (59, -9.0, 40.05), (59.7, -7.1, 39.7), (59.75, -5, 39.5), (59.3, -2.5, 39.3),
    (58.55, 0, 39.35), (57.6, 2, 39.5), (56.35, 4, 39.7), (55, 5.76, 39.8), (53.5, 7.21, 39.83), (52, 8.46, 39.92),
    (50.5, 9.53, 40.0), (49, 10.38, 40.21), (47.5, 11.12, 40.44), (46, 11.74, 40.66), (44.5, 12.27, 40.9), (43, 12.74, 41.1),
    (41.5, 13.1, 41.29), (40, 13.38, 41.49), (38.5, 13.65, 41.7), (37, 13.8, 41.95), (35, 13.87, 42.25), (30, 14.05, 42.9),
    (20, 14.6, 43.5), (10, 15.0, 43.8), (0, 15.3, 43.9)], float)

# The grips' seam seen from the front and from behind, as x and z.
SEAM_FRONT = [(75, 29.0), (67.6, 19.0), (66.6, 17.1), (65, 14.7), (62.4, 10), (58.5, 5), (55.1, 0), (51.7, -5),
              (48.2, -10), (44.1, -15), (42, -17.5), (40, -20), (38.5, -21.5), (37.5, -22.4), (35.9, -23.9), (30, -30)]
SEAM_BACK = [(80, 19.8), (67.3, 19.3), (63, 18.7), (60, 18.4), (55, 17.6), (50, 16), (47, 14.9), (45, 13.9), (43, 12.5),
             (40.6, 10), (39.2, 7), (38.2, 4.8), (37.3, 2), (36.9, 0), (36.5, -4), (36.1, -8), (36, -14), (36.1, -20),
             (36.3, -22), (36.3, -60)]
# The mold's line around each grip: outside as y and z, inside as x, y and z.
MOLD = np.array([(-6.9, 18), (-6.3, 15), (-5.9, 12), (-5.2, 8.5), (-4.5, 5), (-3.5, 2), (-2.7, 0), (-1.5, -4), (0, -7.5),
                 (1.5, -12), (2.8, -15), (4.2, -18.5), (7.4, -27.2), (12.2, -37), (17.4, -47.1)], float)
RIDGE = np.array([(36.5, -12.4, -22.8), (40, -10.2, -25.1), (42, -6.8, -29.5), (45, -2.5, -35.5), (50, 5.5, -44.5),
                  (55, 11.8, -50.2)], float)
BACK_LINE = [(44.6, 12.2), (51.5, -10.5), (58.8, -33.5)]    # a fine line the mold left on the back

# The dots of the grips: places x and z over the numbers of a skewed grid, in
# powers of tens of steps, front and back. Left is the mirror of right.
DOTS_FRONT = [
    (60.584, -20.316), (4.133, 19.842), (-1.386, 0.179), (-0.482, -0.613), (0.042, 0.177), (-13.771, 10.752),
    (0.289, -1.214), (0.025, -0.672), (-0.604, 0.043), (-0.502, 1.476), (-1.256, -0.344), (-0.989, -0.16),
    (0.357, -0.289), (0.021, 0.361), (-0.524, -0.119)]
DOTS_BACK = [
    (54.271, -11.51), (-5.776, 17.977), (0.071, -0.158), (-0.052, -0.021), (-0.044, -0.017), (13.612, 14.696),
    (-3.029, -0.943), (-0.698, 0.275), (0.937, 0.808), (1.078, -1.962), (-0.521, 0.315), (0.575, -1.138),
    (-2.574, -1.383), (1.816, 0.39), (0.28, 1.062)]

# The black piece along the top: half its width at each depth, its cut through
# the middle (y, z), and how far it falls off to the sides, at x = 24.5.
TOP_SIDE = [(-17, 20.9), (-14.8, 22.0), (-10.8, 24.0), (-8, 25.4), (-6, 26.3), (-3.8, 27.4), (-1.6, 28.35), (1, 29.45), (3.4, 30.4),
            (6.5, 31.75), (9.1, 32.9), (11.8, 34.0), (13.6, 34.7), (16, 35.7), (19, 36.9)]
TOP_LINE = [(-16, 49.85), (-14.9, 50.17), (-10.9, 50.67), (-6.6, 51.1), (-3.1, 50.93), (2.4, 50.28), (8.3, 48.48),
            (12.2, 46.28), (15.15, 43.98), (17, 42.3)]
TOP_BEND = [(-16, 0.4), (-10, 0.45), (-3, 0.6), (2, 0.75), (7.5, 0.9), (11, 1.05), (13.5, 1.13), (16, 1.2)]

# L and ZL seen from above as |x| and y, and their heights along |x|. R and ZR
# are their mirror images. ZL's line runs from its inner front corner along
# the front, around the outer end and back along the rear and the inner side.
L_BACK = [(26, -3.3), (28.4, -3.5), (32.1, -3.9), (36.6, -4.0), (41.2, -4.3), (45.7, -4.5), (50.3, -4.8), (53.3, -5.2), (56.4, -5.6),
          (60, -5.9)]
L_CREASE = [(21, -13.4), (27, -13.0), (30, -12.5), (35, -12.1), (45, -11.6), (50, -11), (54, -9.5), (56, -8.8), (60, -7.6)]
L_CREST = [(21, 53.35), (30, 53.22), (32, 53.14), (34, 52.87), (36, 52.68), (40, 52.2), (45, 51.15), (47, 50.53), (50, 49.4),
           (51, 48.87), (52, 48.35), (53, 47.7), (54, 46.95), (55, 46.1), (56, 45.15), (57, 44.05), (58, 42.8), (59, 41.55), (60, 40.4)]
L_DROP = [(0, 2.75), (1, 2.35), (2, 1.9), (3, 1.45), (4, 1.05), (5, 0.7), (6, 0.42), (8, 0.1), (10, 0), (60, 0)]
STRIP = [(26, 50.2), (28, 50.2), (30.3, 50.05), (32.6, 49.7), (34.9, 49.5), (37.2, 49.2), (39.6, 48.75), (41.9, 48.3), (44.3, 47.85),
         (46.8, 47.2), (49.3, 46.3), (52.1, 44.9), (54.9, 43.25), (57.8, 41.6), (59.4, 40.6), (61, 39.4)]
ZL_FRONT = [(30.9, 0.2), (32.5, 0.05), (34.5, -0.1), (36.6, -0.3), (39.7, -0.6), (42.7, -0.8), (45.7, -1.15), (48.8, -1.4), (51.8, -1.6),
            (54.9, -2.0), (57.6, -2.35)]
ZL_REST = [(58.8, -1.9), (58.9, -0.8), (58.5, 0.5), (58.05, 1.8), (57.5, 3.3), (57.05, 4.8), (56.5, 6.6), (55.9, 8.0), (55.4, 9.1),
           (54.9, 10.2), (54.1, 11.1), (52.6, 12.6), (50.9, 13.6), (49.1, 14.5), (47, 15.2), (43.9, 15.75), (41.6, 16.0),
           (39.7, 16.05), (38.6, 15.95), (37.6, 15.5), (36.9, 14.6)]
ZL_INNER = [(36.1, 13.1), (35.4, 11.6), (34.7, 10), (33.95, 8), (33.2, 6), (32.3, 4), (31.6, 2.6), (31.1, 1.2)]
ZL_HIGH = [(21, 49.5), (30.9, 49.45), (32.5, 49.55), (34.5, 49.6), (36.6, 49.55), (39.7, 49.2), (42.7, 48.8), (45.7, 48.1), (48.8, 47.2),
           (51.8, 46.1), (54.9, 44.7), (57.6, 42.5), (61, 39.5)]
ZL_RIDGE = [(28, 49.2), (34, 48.85), (36, 48.5), (37, 48.43), (39, 48.55), (41.5, 48.8), (44, 48.52), (46, 47.92), (49, 46.9), (51, 46.05),
            (54, 44.4), (56, 42.95), (58, 41.5), (60, 39.9)]
ZL_CREST = [(28, 14.1), (40, 14.1), (43.9, 13.8), (47, 13.2), (49.1, 12.5), (50.9, 11.6), (52.6, 10.4), (54.1, 8.9), (55.5, 6.8), (57, 3.5),
            (58.5, 0), (60, -1)]
ZL_LOW = [(30.9, 47.6), (32.3, 46.4), (33.95, 45.4), (35.2, 44.9), (36.1, 45.2), (37, 45.85), (38.5, 46.3), (40, 46.05), (41.5, 45.75),
          (44.5, 45.35), (47, 44.75), (49, 44.15), (50.9, 43.7), (52.6, 43.1), (54, 42.55), (55.4, 41.95), (56.5, 41.45), (57.5, 41.0),
          (58.5, 40.55), (60, 39.8)]
# The lower edge of ZL behind and outside, up to which its underside runs in over the rim.
ZL_UNDER = np.array([(35.6, 11.4, 45.1), (37, 11.95, 44.5), (38.5, 12.35, 43.7), (40, 12.35, 43.25), (41.5, 12.2, 42.95), (43, 11.95, 42.6),
                     (44.5, 11.62, 42.2), (46, 11.15, 41.8), (47.5, 10.55, 41.4), (49, 9.85, 41.05), (50.5, 9.0, 40.8), (52, 7.9, 40.65),
                     (53.5, 6.65, 40.6), (55, 5.15, 40.55), (56.2, 3.45, 40.5), (57.2, 1.5, 40.4), (57.9, -0.6, 40.3)], float)
ZL_SAG = [(28, 0.5), (34, 0.75), (38, 0.8), (45, 0.6), (52, 0.3), (57, 0), (60, 0)]
ZL_HOLLOW = [(0, 0), (0.06, -0.2), (0.12, -0.32), (0.19, -0.3), (0.31, 0.2), (0.45, 0.75), (0.585, 1), (0.81, 0.7), (1, 0)]      # the sag from front to rear
ZL_DROP = [(0, 0.9), (1, 0.65), (2, 0.42), (4, 0.12), (6, 0), (60, 0)]          # toward the black piece
ZL_DROPS = [(-1, 0.1), (1, 0.12), (2.6, 0.25), (4, 0.6), (6, 0.72), (10, 0.72), (11.6, 0.95), (13.5, 1.35), (17, 1.4)]     # how much of it at each y

# The black window of the lamps in the lower edge, x and y of its right half: its
# border on the shell, and the border of its flat face, which stands out.
WINDOW_EDGE = [(0, -6.04), (4.8, -6.08), (6.9, -6.18), (7.85, -6.36), (8.85, -6.78), (9.95, -7.55), (11.25, -8.95), (12.3, -10.5),
               (13.25, -12.35), (13.45, -13.25)]
WINDOW_FACE = [(0, -6.97), (4.8, -6.97), (6.7, -7.0), (7.9, -7.13), (9.05, -7.55), (10.1, -8.3), (11.2, -9.5), (12.2, -11.1),
               (13.0, -12.6), (13.15, -13.25)]
LAMPS = (-6.1, -2.05, 2.0, 6.0)

# The opening low on the left grip, in the plane of its screw.
SCREW = [(0.47, 4.03), (-0.53, 3.76), (-1.14, 3.3), (-1.64, 2.64), (-2.06, 1.81), (-2.32, 0.83), (-2.55, -0.24), (-2.65, -1.1),
         (-2.26, -1.66), (-1.47, -2.08), (-0.47, -2.25), (0.74, -2.05), (1.95, -1.5), (2.96, -0.93), (3.34, -0.09), (3.04, 1.02),
         (2.5, 2.03), (1.84, 3.0), (1.18, 3.7)]

# A stick: the dark neck with its dome, and the cap, as radius and y.
NECK = [(4.85, -25.7), (4.87, -24), (4.95, -23.2), (5.2, -22.5), (5.7, -21.8), (6.05, -21.2), (7.05, -20.4), (8.05, -19.7),
        (9.05, -18.7), (10.05, -17.55), (11.05, -16.3), (12.05, -15.0), (12.65, -13.5), (12.2, -13.1)]

# The colors as red, green and blue.
COLORS = {
    "plate": (64, 65, 66), "band": (66, 67, 68), "rim": (57, 58, 59), "back": (62, 63, 64), "back rim": (72, 73, 74),
    "grip": (57, 58, 60), "top": (42, 43, 45), "strip": (40, 41, 43), "key": (50, 51, 53), "shoulder": (52, 53, 55),
    "ring": (33, 35, 36), "home ring": (70, 74, 90), "neck": (40, 41, 43), "cap": (50, 51, 53), "window": (38, 39, 41),
    "screw": (76, 77, 79), "metal": (172, 170, 164), "port": (16, 16, 17), "sign": (40, 41, 43), "pressed": (43, 44, 46),
    "circle": (43, 44, 46), "slot": (26, 27, 28), "dark": (13, 13, 14)}

BODY = """
c-qyMc_5VQ+sB`=CUjDgDA_udC_-tG(n66$p+$*A%3gNanh@D5OSU#iCR;eRPAEwXNtWz}?7I<}d46VpX3?qB@}776!^h*E>-)K{x$YZ3!0^TY
HEh(x?DM*<YZx<s(Xs>P3O9*3JE;8z;yr3`l9_+ai6j0s7(C`()BnJ;u()ml%`C3KS6wG7i^t`P@mwh0ftIl^-~w)`8icqw9yeW@sN$CnO0MeZ
o><eQVYhxYVePI^70JAvW-+g_-thD28Y_zta1g8}ua0|<<s%1=;-}Wi(!#{LBet%RU#oK|$Y|fgK5b@h4sx8Ec4wSI&8|f$*M_FmmOxXY;v9TZ
1x2mZt7yY}COPj|!uk(RehNNUhlZE+^p63o^LX~c<-&<LEAXvvR!iU549G5^?dw*G#$#@Abok}B<*m~*z#>tpp?bl!cwD$CQMieFsAF<w2F9%X
4lXK95bKPsk`ld|_^zv?Pq0qWWHVtKfbP(fd$OdAqW(_(o0CONcb^mi2f*se8y6^BM_FBYmV8WFR)Sb}`1ZB(>vdh=r}qT13BVRFB*(dJf7T_;
^s1}+nCX*`pP(sw;vL|z8^m-}duhYN?|E%w<NY0CZ7RB)D~8cC%;?Yal;R|lh&U%8$1SgG0>d;sI{)Bb7Wo5s%({&A`Wa-)0244hI{y$y1<P_g
PFYi^m<gL10x{@rw9#`tVFf&H3zB%aln<U-i)yH0D(1J^yPdH1P`I8lLelJB?&IX%MwyfQw-K;Ethu6+N5d(^$~Nk%^p17X#JX?qSS_>N@QTxk
{cx6Y4%P(}u@07=!Dg3@FYv66E@_6QoQ!jF_BryW@V2G2;r$~*WKeRyO6>866nwp)#=3F>3j=%lSd<asMFgyV<x0w>=Y1GvY<mZ*cA0TXJ035d
2Lv7~K~1uK8ERua%UdwE1do#i-|E~O1*e#%`|HOY9&Q)jipTBYn<5s@_xY=_t*UT1ZQM+2A0GeF9Hz77zJl|U><1C$nVkBXDuhZrSy3e=OU_*L
w>=9t8dsK*C)ORbM^t*}1#g#=doC}6k6^e+arm5^?7VL}n(4bP?f1xf4@s$&{19&E<|xoCszDcCCQkI3-memSD3yXUQj5)yXb?Nq+QqJ#zPy5f
Jzb2WZS(uEFm!#>yp!)w#@FDn5?i~seo^NX>sV(!i{o-cCnp}~t$M7O1+Yvpjd#AA^a~Xc+k(gSnNltSd_Fl%E#;YA_iN7R9m3;bwny7GJXLT>
%YW#f9oS)@t3{~fqWEA&?y~ctw_Q#<Z%N-RO>AV)<;05BI~;HO8mYNqwziDTC&ih7ySRnj^ET3P=PkF1e?>{@`8+=>)W*t<FN^OIUHF}Mc|#n2
kytg(#}r(hQDjy!g8hPS=-|}ITKtlL?}uoIIi+>aV8-7yaG5k|h2ZN>Ne~JzFnHNK1`M>-a9kI=TZezTIpb8q;S9_S8W?Fqf-%>*MDWA(G(TWv
B=Xs_unSe5(i&fUTvr>1g|&3Xw(+>iN0yZ%ydGXIF)`4?;YGIg=9>e3=lNx)`RSSp1u1V<#8*-haW6(`#g?nt4=$=$jIAsmW+4vhytnCrcajPp
oIB#houL<;O-!jbG=}PIuTOEbxWOGV<3$(V;K4i_kKZw4?>3KE7k-+Y`do`zpp(P(h=2{=I20KrHKM1cDn9a9e^U2G;qb;vuh<W!8Fl@@2&#f7
T;dLLY!<I>i3nL<(f*;W4;V$2ai#~%EXSQY>g{M?X`j}RRmteUyJQriR7+EH7MJrWx}PySc1<Fqzq`OS&Z^MN@aQa#*>U`=qfK$<rq|;wj}9B~
dhAfZ4eC3m9qqmD1?UIVf{kt}7lyfBc2CdZ=RSAh!Ya_UV@&K#<{FNi&or(k;&=Y9H-(?YMb}FTc6gt^KF@E+kq}3udve*1L_%y4(8%?7i0xac
oLtd5`uR&k?~*gmS?%!HjH#?!C?U0K_%l$|A?S`)b$&dH*N-7Qi#F)QReZus_Ed``ZM*XlH+tD0?9#pyd3ms75FGDDiqytWFBIShjs<%?d-L+<
kazJI2c{|g%ZE<&T}u4G)0kR}C`Pc7`8JdIl6tR{z&fMDd;YF`U&AK5URCzU&eV1L*CAER<Zel>`V(H!#Uh}7^rUAlYMG{y<h}i7JiNKp9sIyX
;e8j~?29B1>Rh&z4Lk0*s9>jM5I^82cg8m-n^WJ?(fhI#!Y+v2w@qa>&UQ7YhmEWo%v`)1@pEuGix^(2XhKXmlitZ$rpTWl_PoKhk`GP2<LItw
af@Op0`^?9bi>J~`Q@GC==N#Z5Vk!paCl9}zzE-7hx?@+V-tgeJ4-dgGt2k^=~$akM74Hm&TG`@z+ksJZ|?XsF#IAyWsR>l&y^cbYQRMt<8>Q_
*kwgUtbFYh9CL>?O-{jk<TO-R@<z)$6eL8LFI=&C*Dq_La<y!uYlz2$J;FT%1A_I&UWtQ3Duy1T2ZOSa*Lp1c_b!f2&Ye8(my1y{iXAtM&aFX)
Haq#Ps92+6X5biF#(yH=vqoe}UU`vge^@-HZ$%%#5na$N@7bnuD&kQ_eiJ0TtH{~MQz}L`#A%$!guDVbAOG~jVin^uURTz)j*pHlm9;A=AYeAV
)7J2ajMD1y!I4$_?k-Z4$KkjoJkqKM9TSUNy9dE#wynqgqWk#)+m@odjz5mXCuV+ZYZ6=$aU`p@{=;EUbC1Jbjp~81Db-BNmu?ZeZanhk^Kh{!
u!8r++4wj_t$>z;*SYl?=(wSgZuRc26*eoK!s8mn9Wt96v}cdEL%9VnWJb`dUdf#BtKWUI?T?j>D#dRMI8WPnn6NI}kiXKt#VEIBns-6_#*7>}
BzO~;5tdd-Q*G4GL?W9e!D5+Le=l|u0)V#%Oq~XA3b}<oFGM!hno+`+G^-}_o%2q~#85fWmGpYet!jJg{SQxw#nn~i^(~WMz`gtJkVM>j-TlUc
grrwx<J0I%#`ggs2OM_R-@WCi9sFKF?Z}wGv9R8w#<>5}w(<%OVmF<3iF|~dX!AF(mJ3XX{<zZH;c;d@OwHCmrH)rc{+?~kkvIe*5h1}NYFfV6
A)#rhvUyx$sXH8X^j3U~#D}D|ecOUxpe6Le8Wzl?8SV~Qs&5W<{N-=x>emJ;*df4OJGk%ibDU}AO#r}@Z126H5_<O=r^V#>xkG@Sjj^RKfz+xp
tRmt<M$<?)nq@x9>Pz#2irFa9;4-z2Dcxwqhj$-4H<H6A$)3yB8`)(YQCQ4G<>V7jz=)KN$NjdSFnSehI)+&na_i~sC*!<lX=!QcWzEd|Ot(Bj
%KY*8mY1`QgJ*0~b~#q;&!Q)JT&n_RvG0Zr@^Tt>A@}oIBvpKZW6`<>y8-p`>bE6b%QQWbt6&;#7ea4j@b1?R0GK_m$zN^}y->F5?4>KWVxATF
r}1v`1nib`aKQ&mdyhI_jd|11S{!xsQVYjwU?dL-XddU+_Dw8kMDuZ_YpvCNVl#XHiu=$em+ltzs=fm&wrV;|f=%*|*^(<On?#)=eXAQ<2beiP
qz^G%=>U&MXSY)_qNx?t@t7RGMc_!m0d@<wxYuu@shsq)dvhE%@k<Q;IcHiG?`nxRR2cL6#oLCFh1+F3%*+=Maad+ba`dAzWcNbD?a^+buPpIc
*2>D(FYGb05xd1_o$c+W`Rj046DB3O$Np&($7VeXKPBIg4^u}0Ko{{ep=VV6@wCzf2XFrf_m`Gei`LHmD|YURNhHth6%O#wsKEQVVRz1)i>U$t
CuSMTbbT4?@WiC#*Og^AjkfQvoUJ0hce!M9v1xpA`tx_A{V!d82?e{a*vnN>;PN!32KBMyy#pzk!&;*U`59NAJbPbVmH-X^XM=FFwSQt^B(;;<
T$WSE?SjL8)nx&9gY4{`7F1TQf@1#qH^}zpA)%9M<_7X49Fv}q|Ki<f&&1Ztdkt+Pt`V@Rv#VVW61n)WmZ6=xrA^2KJhtahQoB&OLeb=`y}Rp0
KZ7#dBHr;uwU~X?atCb_;pf}}oE)?9Z>Fy4UL_POY7h5y_l=AX?<3X~EPp;jY*f?SIqG3jPAa*xjMZJDSgK5HZ{`;~YlOxT$enC-x)zs{sY;zv
aAUU_JZcwh_+WFip1mUQ3&nm1_U-N+2B%<>hm{~$JSVGZd`d`R%YI!O3U0p=oZP!w`NR<&{bb4_f|6?9{hQQGuU*tFg{=KV;AknIzLkTWO+EB2
%bB#M6tpdT{p+YI@$TKxs%GGECy}PWLkgY8ZC?LJRDB;_w~%{22LR(=e+q)5hK68^_(a7-C1fKhSU;<@on!s314^3}swj*2Sp*bdWe%J)*4jA)
S=&I%=Odr$sq^QKu|wbThJxF$gsP#f)e@>o1cfcS<h9LRXbT)L?NmCw=0{Sp{Tqx02`~H)FcQXMu}}<y;W3ECP+=w}Hp0Ug3>F~qSqj1A)tN{b
z+fq>!zdUFk}(K*np`061;Nl?%+^Ph5=&ehMi(BB|E;R;6pN*pVjvd$FNp>IKZ+$tp%qKSWU&Mc;4zGWSfVQ;#{QF7sH$%f3u7o2S09X_SQsO*
z%LUE(u*a&Bdu5xrWFek#KNds6PQ~p1mhO@N3pOu#FE~U;E23y)M6o+F8uEn3x1<m%$#Cz%YKtsyg&v9=MW1Wu^?0|b}q5t|CLw}_-3&nwOA}e
u^{7)o&A3HaXM8vjAe*%zhJNpjKxAZR4f$+esjnE3$XxWvG_PxQfrbh-U;3ky;v+kAVUn!fvLp8pqL<%EEY>XSE<F44`;I3UoVz+hXK+Y1gQ=$
fMk%mO<-&^Gm|WqK(Vxqj7PXHkaR@jF!eS<FoXh>Qwn-B0Vraj*BgK$7D}naQei4p;I9%()g=JwbOoVa$zrL!60+k}L9W8&dldu|L&C_I&LArl
rN=a4sVLbRJ8^UA!b2icJ0Vp36U9=m4N{L-fcA4q#x(tk&kmzCNW`qPl)zar7%B?VV8Ukxpb-mDFisB<Q*|b;Pw<#Qc&djXPDs1^!xMs$SS+nU
fL1I(5epfOB(VS+Rl_n63($zgkSUCW0Tv=A{Y*4Tz~nzBIbfw=itpLFF%Yqo?qsLz0*tPae~wu4pod~CwQPV^EV+C(IttK;g$Sfz04f$B`G!_U
FbHu1BUxafF-Ua7N_iRvaYZE-pcc!>33>4RoHGrizlG6@1+d`PeFF@9LsS8b#Nse3y;pn>GX4~^GFCOmXP$koQ2>5*6o9|%7DjGlkikU$4&Sts
jUJMmfQ(duj17Ww^dMt{*sl#!fd25JyB7S0TkqFSK>E{_UMzrRBo<(#o45_YH{-AO;D1Eb_hIr(!$L7750>^eLq&<<K^jWs1Z1d+dM{yfojX6=
gZ~3<x=|w
"""


# ----------------------------------------------------------------------
#  Meshes
# ----------------------------------------------------------------------

def unit(a):
    return a / np.maximum(np.linalg.norm(a, axis=-1, keepdims=True), 1e-12)


def table(rows, x):
    """A smooth line without overshoot through rows of x and a value."""
    a = np.array(rows, float)
    return PchipInterpolator(a[:, 0], a[:, 1:])(np.clip(x, a[0, 0], a[-1, 0])).squeeze(-1)


class Mesh:
    """Corners with normals, triangles, and the corners' places in a flat
    layout, in millimeters, once it has one."""

    def __init__(self, v, n, t, uv=None):
        self.v = np.asarray(v, float).reshape(-1, 3)
        self.n = np.asarray(n, float).reshape(-1, 3)
        self.t = np.asarray(t, int).reshape(-1, 3)
        self.uv = uv

    def moved(self, *d):
        return Mesh(self.v + np.array(d, float), self.n, self.t, self.uv)

    def turned(self, r):
        r = np.asarray(r, float)
        return Mesh(self.v @ r.T, self.n @ r.T, self.t, self.uv)

    def wound(self):
        """Turns triangles so that their fronts are where the normals point."""
        a, b, c = (self.v[self.t[:, k]] for k in range(3))
        back = (np.cross(b - a, c - a) * self.n[self.t].sum(1)).sum(1) < 0
        self.t[back] = self.t[back][:, ::-1]
        return self

    def used(self):
        """Without the corners that no triangle has."""
        old, new = np.unique(self.t, return_inverse=True)
        return Mesh(self.v[old], self.n[old], new.reshape(-1, 3), None if self.uv is None else self.uv[old])


def join(meshes):
    meshes = [m for m in meshes if m is not None and len(m.t)]
    first = np.cumsum([0] + [len(m.v) for m in meshes])
    uv = None if any(m.uv is None for m in meshes) else np.concatenate([m.uv for m in meshes])
    return Mesh(np.concatenate([m.v for m in meshes]), np.concatenate([m.n for m in meshes]),
                np.concatenate([m.t + k for m, k in zip(meshes, first)]), uv)


def weld(m, near=1e-4):
    """Makes one of corners that agree in place, normal and place in the picture."""
    keys = [m.v / near, m.n * 500] + ([] if m.uv is None else [m.uv * 2000])
    _, old, new = np.unique(np.round(np.concatenate(keys, 1)).astype(np.int64), axis=0, return_index=True, return_inverse=True)
    t = np.ravel(new)[m.t]
    t = t[(t[:, 0] != t[:, 1]) & (t[:, 1] != t[:, 2]) & (t[:, 0] != t[:, 2])]
    return Mesh(m.v[old], m.n[old], t, None if m.uv is None else m.uv[old]).used()


def rows(places, normals, uv=None, around=False):
    """A band of triangles between rows of points."""
    p = np.asarray(places, float)
    h, w = p.shape[:2]
    at = np.arange(h * w).reshape(h, w)
    j = np.arange(w if around else w - 1)
    a, b, c, d = at[:-1][:, j], at[:-1][:, (j + 1) % w], at[1:][:, (j + 1) % w], at[1:][:, j]
    t = np.concatenate([np.stack([a, b, c], -1).reshape(-1, 3), np.stack([a, c, d], -1).reshape(-1, 3)])
    return Mesh(p, normals, t, None if uv is None else np.asarray(uv, float).reshape(-1, 2)).wound()


def turned(points, seg=48, sharp=35.0):
    """Turns a line of radius and depth about the axis y. The line runs from
    the middle outward. Laid flat it is a disc, as wide as the line is long."""
    p = np.array(points, float)
    d = np.diff(p, axis=0)
    n = unit(np.stack([d[:, 1], -d[:, 0]], 1))
    s = p[0, 0] + np.r_[0, np.cumsum(np.linalg.norm(d, axis=1))]
    flat_enough = math.cos(math.radians(sharp))
    a = np.linspace(0, 2 * np.pi, seg, endpoint=False)
    ring = np.stack([np.cos(a), np.sin(a)], 1)
    parts = []
    for k in range(len(d)):
        before = k > 0 and n[k] @ n[k - 1] > flat_enough
        after = k < len(d) - 1 and n[k] @ n[k + 1] > flat_enough
        ends = (unit(n[k] + n[k - 1]) if before else n[k], unit(n[k] + n[k + 1]) if after else n[k])
        place = [np.c_[ring[:, 0] * q[0], np.full(seg, q[1]), ring[:, 1] * q[0]] for q in (p[k], p[k + 1])]
        normal = [np.c_[ring[:, 0] * q[0], np.full(seg, q[1]), ring[:, 1] * q[0]] for q in ends]
        if p[k][0] == 0:        # all around the middle the corners are one
            normal[0] = np.tile([0, np.sign(ends[0][1]), 0], (seg, 1))
        parts.append(rows(place, normal, [ring * s[k], ring * s[k + 1]], True))
    return weld(join(parts))


def even(line, step):
    """A closed line of points, again in even steps."""
    line = np.asarray(line, float)
    line = np.concatenate([line, line[:1]])
    s = np.r_[0, np.cumsum(np.linalg.norm(np.diff(line, axis=0), axis=1))]
    at = np.linspace(0, s[-1], max(int(s[-1] / step), 8), endpoint=False)
    return np.stack([np.interp(at, s, line[:, k]) for k in range(line.shape[1])], 1)


def soft(line, reach=0.5, step=0.25):
    """The area within a closed line, its corners and its small bends made round."""
    return Polygon(ndimage.gaussian_filter1d(even(line, step), reach / step, axis=0, mode="wrap")).buffer(0)


def cut(m, g):
    """The part of a mesh on which the values g, one for each corner, are below 0."""
    g = np.where(np.abs(g) < 1e-7, 1e-7, np.asarray(g, float))
    out = g > 0
    count = out[m.t].sum(1)
    some = (count == 1) | (count == 2)
    q, one_out = m.t[some], count[some] == 1
    if not some.any():
        return Mesh(m.v, m.n, m.t[count == 0], m.uv).used()
    r = np.arange(len(q))
    i = np.where(one_out[:, None], out[q], ~out[q]).argmax(1)
    a, b, c = q[r, i], q[r, (i + 1) % 3], q[r, (i + 2) % 3]
    side = np.sort(np.concatenate([np.stack([a, b], 1), np.stack([a, c], 1)]), axis=1)
    e, j = np.unique(side, axis=0, return_inverse=True)
    j = np.ravel(j)
    w = (g[e[:, 0]] / (g[e[:, 0]] - g[e[:, 1]]))[:, None]

    def blend(x):
        return np.concatenate([x, x[e[:, 0]] * (1 - w) + x[e[:, 1]] * w])

    ab, ac = len(m.v) + j[:len(q)], len(m.v) + j[len(q):]
    corner = np.stack([a, ab, ac], 1)
    rest = np.concatenate([np.stack([ab, b, c], 1), np.stack([ab, c, ac], 1)])
    t = np.concatenate([m.t[count == 0], corner[~one_out], rest[np.r_[one_out, one_out]]])
    return Mesh(blend(m.v), unit(blend(m.n)), t, None if m.uv is None else blend(m.uv)).used()


def finer(m, size, onto=None, rounds=4):
    """Halves the sides that are longer than size, a function of the place."""
    for _ in range(rounds):
        side = np.sort(np.concatenate([m.t[:, [0, 1]], m.t[:, [1, 2]], m.t[:, [2, 0]]]), 1)
        e, j = np.unique(side, axis=0, return_inverse=True)
        j = np.ravel(j).reshape(3, -1).T
        middle = (m.v[e[:, 0]] + m.v[e[:, 1]]) / 2
        long = np.linalg.norm(m.v[e[:, 0]] - m.v[e[:, 1]], axis=1)
        half = long > size(middle)
        if not half.any():
            break
        for _ in range(6):      # the longest side of a triangle is always among the halved ones
            more = half.copy()
            more[j[np.arange(len(j)), long[j].argmax(1)][half[j].any(1)]] = True
            if (more == half).all():
                break
            half = more
        new = np.cumsum(half) - 1 + len(m.v)
        p, n = middle[half], unit(m.n[e[half, 0]] + m.n[e[half, 1]])
        if onto is not None:
            p, n = onto(p)
        cuts, mid = half[j], new[j]
        t = [m.t[~cuts.any(1)]]
        for r in range(3):
            a, b, c = (m.t[:, (r + k) % 3] for k in range(3))
            x, y = mid[:, r], mid[:, (r + 1) % 3]
            first, second, third = (cuts[:, (r + k) % 3] for k in range(3))
            k = first & ~second & ~third
            t += [np.stack([a[k], x[k], c[k]], 1), np.stack([x[k], b[k], c[k]], 1)]
            k = first & second & ~third
            t += [np.stack([x[k], b[k], y[k]], 1), np.stack([a[k], x[k], y[k]], 1), np.stack([a[k], y[k], c[k]], 1)]
        k = cuts.all(1)
        (a, b, c), (x, y, z) = m.t[k].T, mid[k].T
        t += [np.stack([a, x, z], 1), np.stack([x, b, y], 1), np.stack([z, y, c], 1), np.stack([x, y, z], 1)]
        m = Mesh(np.concatenate([m.v, p]), np.concatenate([m.n, n]), np.concatenate(t)).used()
    return m


def borders(m):
    """The open edges as loops of corner numbers, with the mesh on their left."""
    side = np.concatenate([m.t[:, [0, 1]], m.t[:, [1, 2]], m.t[:, [2, 0]]])
    base = len(m.v) + 1
    free = side[~np.isin(side[:, 0] * base + side[:, 1], side[:, 1] * base + side[:, 0])]
    after = {}
    for a, b in free:
        after.setdefault(int(a), []).append(int(b))
    loops = []
    while after:
        start = next(iter(after))
        loop, at = [], start
        while at in after:
            loop.append(at)
            to = after[at].pop()
            if not after[at]:
                del after[at]
            at = to
            if at == start:
                break
        loops.append(np.array(loop))
    return loops


def flatten(m, right, up, rounds=12, lean=3.0):
    """Lays a piece flat with as little stretch as possible. It starts from the
    view along right and up, widened where the surface turns away, and then
    turns and joins the triangles by turns."""
    right, up = np.array(right, float), np.array(up, float)
    at = np.stack([m.v @ right + lean * (m.n @ right), m.v @ up + lean * (m.n @ up)], 1)
    p = m.v[m.t]
    x, y = p[:, 1] - p[:, 0], p[:, 2] - p[:, 0]
    long = np.maximum(np.linalg.norm(x, axis=1), 1e-9)
    along = (y * x).sum(1) / long
    q = np.zeros((len(m.t), 3, 2))
    q[:, 1, 0], q[:, 2, 0] = long, along
    q[:, 2, 1] = np.linalg.norm(y - (along / long)[:, None] * x, axis=1)
    n, weight = len(m.v), []
    lap = sparse.csr_matrix((n, n))
    for k in range(3):
        a, b, c = q[:, k], q[:, (k + 1) % 3], q[:, (k + 2) % 3]
        area = np.abs((a - c)[:, 0] * (b - c)[:, 1] - (a - c)[:, 1] * (b - c)[:, 0])
        w = np.clip(((a - c) * (b - c)).sum(1) / np.maximum(area, 1e-9), 0.02, 8) / 2
        weight.append(w)
        i, j = m.t[:, k], m.t[:, (k + 1) % 3]
        lap = lap + sparse.coo_matrix((np.r_[w, w, -w, -w], (np.r_[i, j, i, j], np.r_[i, j, j, i])), shape=(n, n)).tocsr()
    solve = factorized((lap + sparse.identity(n) * 1e-7).tocsc())
    for _ in range(rounds):
        now, turn = at[m.t], np.zeros((len(m.t), 2, 2))
        for k in range(3):
            turn += weight[k][:, None, None] * (now[:, k] - now[:, (k + 1) % 3])[:, :, None] * (q[:, k] - q[:, (k + 1) % 3])[:, None]
        c, s = turn[:, 0, 0] + turn[:, 1, 1], turn[:, 1, 0] - turn[:, 0, 1]
        r = np.maximum(np.hypot(c, s), 1e-12)
        c, s, pull = c / r, s / r, at * 1e-7
        for k in range(3):
            d = q[:, k] - q[:, (k + 1) % 3]
            g = weight[k][:, None] * np.stack([c * d[:, 0] - s * d[:, 1], s * d[:, 0] + c * d[:, 1]], 1)
            np.add.at(pull, m.t[:, k], g)
            np.add.at(pull, m.t[:, (k + 1) % 3], -g)
        at = np.stack([solve(pull[:, 0]), solve(pull[:, 1])], 1)
    a, b, c = (at[m.t[:, k]] for k in range(3))
    bad = ((b - a)[:, 0] * (c - a)[:, 1] - (b - a)[:, 1] * (c - a)[:, 0] <= 0).sum()
    if bad:
        print(f"    {bad} folded triangles in a flat piece of {len(m.t)} around", m.v.mean(0).round(1), m.v[m.t][((b - a)[:, 0] * (c - a)[:, 1] - (b - a)[:, 1] * (c - a)[:, 0]) <= 0].mean(1).round(1)[:4].tolist())
    m.uv = at
    return m


# ----------------------------------------------------------------------
#  The body
# ----------------------------------------------------------------------

class Body:
    """A smooth field, below 0 inside. It is the same on both sides of x = 0."""
    STEP, LOW, NODES = 6.0, np.array([0, -42.0, -66.0]), (16, 15, 23)

    def __init__(self):
        raw = np.frombuffer(zlib.decompress(base64.b85decode("".join(BODY.split()))), np.uint8)
        steps = np.frombuffer(raw.reshape(2, -1).T.tobytes(), "<i2").reshape(self.NODES)
        self.c = np.cumsum(steps, 2) * 0.01

    def value(self, p, slope=False):
        p = np.asarray(p, float).reshape(-1, 3)
        if len(p) > 150000:
            return np.concatenate([self.value(p[i:i + 150000], slope) for i in range(0, len(p), 150000)])
        q = (np.c_[np.abs(p[:, 0]), p[:, 1:]] - self.LOW) / self.STEP
        i = np.floor(q).astype(int)
        t = q - i
        w = np.stack([(1 - t) ** 3, 3 * t ** 3 - 6 * t ** 2 + 4, -3 * t ** 3 + 3 * t ** 2 + 3 * t + 1, t ** 3], -1) / 6
        k = i[..., None] + np.arange(-1, 3)
        k[:, 0] = np.abs(k[:, 0])
        k = np.minimum(np.maximum(k, 0), np.array(self.NODES)[:, None] - 1)
        c = self.c[k[:, 0, :, None, None], k[:, 1, None, :, None], k[:, 2, None, None, :]]
        if not slope:
            return np.einsum("nijk,ni,nj,nk->n", c, w[:, 0], w[:, 1], w[:, 2])
        d = np.stack([-(1 - t) ** 2, 3 * t ** 2 - 4 * t, -3 * t ** 2 + 2 * t + 1, t ** 2], -1) / 2 / self.STEP
        sign = np.where(p[:, 0] < 0, -1.0, 1.0)
        return np.stack([np.einsum("nijk,ni,nj,nk->n", c, d[:, 0], w[:, 1], w[:, 2]) * sign,
                         np.einsum("nijk,ni,nj,nk->n", c, w[:, 0], d[:, 1], w[:, 2]),
                         np.einsum("nijk,ni,nj,nk->n", c, w[:, 0], w[:, 1], d[:, 2])], 1)

    def onto(self, p, rounds=4, level=0.0):
        """Moves points straight onto the surface. Gives them and its normals."""
        p = np.array(p, float).reshape(-1, 3)
        for _ in range(rounds):
            g = self.value(p, True)
            p -= g * ((self.value(p) - level) / np.maximum((g * g).sum(1), 0.05))[:, None]
        return p, unit(self.value(p, True))

    def front(self, x, z):
        """The depth y of the front at a place, as seen by the reader."""
        x, z = np.broadcast_arrays(np.asarray(x, float), np.asarray(z, float))
        p = np.stack([x.ravel(), np.full(x.size, -21.0), z.ravel()], 1)
        for _ in range(9):
            g = np.minimum(self.value(p, True)[:, 1], -0.25)
            p[:, 1] -= np.clip(self.value(p) / g, -3, 3)
        return p[:, 1].reshape(x.shape)


def net(f, x, y, z):
    """The surface on which values on a grid pass 0: one corner in each cell it
    runs through, four of them around each grid line it crosses."""
    shape = np.array(f.shape) - 1
    place, count = np.zeros((*shape, 3)), np.zeros(shape)
    quads = []
    axes = (x, y, z)
    number = np.arange(shape.prod()).reshape(shape)
    for a in range(3):
        b, c = (a + 1) % 3, (a + 2) % 3
        g = np.moveaxis(f, (a, b, c), (0, 1, 2))
        i, j, k = np.nonzero((g[:-1] < 0) != (g[1:] < 0))
        ok = (j > 0) & (k > 0) & (j < g.shape[1] - 1) & (k < g.shape[2] - 1)
        i, j, k = i[ok], j[ok], k[ok]
        w = g[i, j, k] / (g[i, j, k] - g[i + 1, j, k])
        p = np.zeros((len(i), 3))
        p[:, a], p[:, b], p[:, c] = axes[a][i] * (1 - w) + axes[a][i + 1] * w, axes[b][j], axes[c][k]
        around = []
        for dj, dk in ((-1, -1), (0, -1), (0, 0), (-1, 0)):
            cell = [None] * 3
            cell[a], cell[b], cell[c] = i, j + dj, k + dk
            np.add.at(place, tuple(cell), p)
            np.add.at(count, tuple(cell), 1)
            around.append(number[tuple(cell)])
        q = np.stack(around, 1)
        q[g[i, j, k] > 0] = q[g[i, j, k] > 0][:, ::-1]
        quads.append(q)
    q = np.concatenate(quads)
    v = place.reshape(-1, 3) / np.maximum(count.reshape(-1, 1), 1)
    return Mesh(v, v, np.concatenate([q[:, [0, 1, 2]], q[:, [0, 2, 3]]])).used()


def grid_of(step, far=(84, 38, 60)):
    return [np.arange(-math.ceil(a / step), math.ceil(a / step) + 1) * step for a in far]


def skin(body, step):
    """The body's surface with even triangles."""
    x, y, z = grid_of(step)
    half = np.stack(np.meshgrid(x[x >= 0], y, z, indexing="ij"), -1)
    f = body.value(half).reshape(half.shape[:3])
    m = net(np.concatenate([f[:0:-1], f]), x, y, z)
    side = np.concatenate([m.t[:, [0, 1]], m.t[:, [1, 2]], m.t[:, [2, 0]]])
    near = sparse.coo_matrix((np.ones(2 * len(side)), (np.r_[side[:, 0], side[:, 1]], np.r_[side[:, 1], side[:, 0]])),
                             shape=(len(m.v),) * 2).tocsr()
    near.data[:] = 1
    for _ in range(4):
        m.v = body.onto((near @ m.v) / np.asarray(near.sum(1)).reshape(-1, 1), 2)[0]
    m.v, m.n = body.onto(m.v, 2)
    return m.wound()


# ----------------------------------------------------------------------
#  Edges, caps and signs
# ----------------------------------------------------------------------

# How a part is looked at: to the right, up, and toward the eye.
FRONT = ((1, 0, 0), (0, 0, 1), (0, -1, 0))
BEHIND = ((-1, 0, 0), (0, 0, 1), (0, 1, 0))
ABOVE = ((1, 0, 0), (0, 1, 0), (0, 0, 1))
BELOW = ((1, 0, 0), (0, -1, 0), (0, 0, -1))
RAMP = (1.2, 1.8)           # the strip of the picture that walls read, in mm


def seen(v, view):
    return np.asarray(v) @ np.array(view[:2], float).T


def ramp(along, depth):
    """Places for a wall on its strip: to and fro along the wall, down with
    the depth, which runs from 0 to 1."""
    zigzag = np.abs(along / RAMP[0] % 2 - 1) * RAMP[0]
    return np.stack([zigzag, np.broadcast_to(-np.asarray(depth, float) * RAMP[1], zigzag.shape)], -1)


def heading(p, reach=0.35):
    """The direction of a closed line at each of its points, measured a little
    way to both sides, so that points close together do not make it jump."""
    s = np.r_[0, np.cumsum(np.linalg.norm(np.roll(p, -1, 0) - p, axis=1))]
    reach = min(reach, s[-1] / 12)
    line = np.concatenate([p, p[:1]])

    def at(x):
        return np.stack([np.interp(x % s[-1], s, line[:, k]) for k in range(3)], 1)

    return unit(at(s[:-1] + reach) - at(s[:-1] - reach))


def frame(m, loop, smooth=True):
    """Along an open edge: the way off the mesh, the same in the flat layout,
    and the length so far."""
    p = m.v[loop]
    way = heading(p) if smooth else unit(np.roll(p, -1, 0) - np.roll(p, 1, 0))
    off = unit(np.cross(way, m.n[loop]))
    flat = None
    if m.uv is not None:
        d = unit(np.roll(m.uv[loop], -1, 0) - np.roll(m.uv[loop], 1, 0))
        flat = np.stack([d[:, 1], -d[:, 0]], 1)
    return off, flat, np.r_[0, np.cumsum(np.linalg.norm(np.diff(p, axis=0), axis=1))]


def hem(m, size=lambda p: np.full(len(p), 0.2), deep=0.9):
    """Rolls open edges at a seam: a small round and a wall down into the dark,
    with half of a narrow gap before it. size gives the round's radius at each
    place, 0 where the edge stays. Gives the mesh with its rounds, and the walls."""
    v, round_, walls = m.v.copy(), [], []
    for loop in borders(m):
        p, n = m.v[loop], m.n[loop]
        r = size(p)[:, None]
        on = r[:, 0] > 0
        if not on.any():
            continue
        t, _, s = frame(m, loop)
        gap = 0.4 * r
        line = [p - t * (gap + r), p - t * (gap + 0.29 * r) - n * 0.29 * r, p - t * gap - n * r, p - t * gap - n * deep]
        v[loop] = line[0]
        a = rows(line[:3], [n, unit(n + t), t], None, True)
        b = rows(line[2:], [t, t], [ramp(s, 0.25), ramp(s, 1)], True)
        keep = on & np.roll(on, -1)
        a.t, b.t = a.t[np.tile(keep, 4)], b.t[np.tile(keep, 2)]
        round_.append(a)
        walls.append(b)
    return weld(join([Mesh(v, m.n, m.t), *round_])), join(walls)


def mouth(m, wanted, down, r=0.2, deep=2.0):
    """The edge of an opening that runs straight down into the part."""
    v, round_, walls, down = m.v.copy(), [], [], np.array(down, float)
    for loop in borders(m):
        p, n = m.v[loop], m.n[loop]
        if not wanted(p).all():
            continue
        t = unit(np.cross(heading(p), -down))
        line = [p - t * r, p - t * 0.29 * r + down * 0.29 * r, p + down * r, p + down * deep]
        s = frame(m, loop)[2]
        v[loop] = line[0]
        round_.append(rows(line[:3], [n, unit(n + t), t], None, True))
        walls.append(rows(line[2:], [t, t], [ramp(s, 0.1), ramp(s, 1)], True))
    return weld(join([Mesh(v, m.n, m.t), *round_])), join(walls)


def outline(area, step):
    """The rings of an area, with the area on their left, in even steps."""
    out = []
    for g in getattr(area, "geoms", [area]):
        g = shapely.geometry.polygon.orient(shapely.segmentize(g, step))
        out.append([np.array(r.coords)[:-1] for r in (g.exterior, *g.interiors)])
    return out


def sheet(area, height, view, edge=0.4, fall=None, step=2.0, deep=3.0, turns=3, hold=None, face=None, lines=(), dark=0.1, lean=3.0):
    """A cap over a flat area. Its top lies at height(p) toward the eye, its
    border is rounded over a width edge and a drop fall. From there a side as
    high as face goes straight down, and below it hang dark walls. Where the
    border stands out of the area hold, they hang at the edge of that area.
    Triangles follow the lines. The walls begin as dark as dark says. All widths may
    be functions of the place."""
    right, up, toward = (np.array(a, float) for a in view)

    def give(f, p):
        return np.maximum(f(p), 0.02) if callable(f) else np.full(len(p), float(f))

    def place(p, h):
        return p[:, :1] * right + p[:, 1:] * up + h[:, None] * toward

    def top_normal(p):
        d = 0.05
        gx, gy = ((height(p + q) - height(p - q)) / (2 * d) for q in (np.array([d, 0]), np.array([0, d])))
        return unit(toward - gx[:, None] * right - gy[:, None] * up)

    parts, walls = [], []
    for g in outline(area, step * 0.55):
        inner = []
        for ring in g:
            side = unit(np.roll(ring, -1, 0) - ring)
            out = np.stack([side[:, 1], -side[:, 0]], 1)
            b = unit(out + np.roll(out, 1, 0))
            k = 1 / np.clip((b * out).sum(1), 0.5, 1)
            e, f = give(edge, ring), give(edge if fall is None else fall, ring)
            b3, line, normal = b[:, :1] * right + b[:, 1:] * up, [], []
            for a in np.linspace(0, np.pi / 2, turns + 1):
                q = ring - b * (k * e * (1 - math.sin(a)))[:, None]
                line.append(place(q, height(q) - f * (1 - math.cos(a))))
                normal.append(unit(top_normal(q) * (math.cos(a) / f)[:, None] + b3 * (math.sin(a) / e)[:, None]))
                if a == 0:
                    inner.append(q)
            if face is not None:
                line.append(line[-1] - toward * give(face, ring)[:, None])
                normal.append(b3)
            parts.append(rows(line, normal, None, True))
            s = np.r_[0, np.cumsum(np.linalg.norm(np.diff(ring, axis=0), axis=1))]
            shelf = line[-1]
            if hold is not None:
                near = shapely.get_coordinates(shapely.shortest_line(hold, shapely.points(ring))).reshape(-1, 2, 2)[:, 0]
                back = (near - ring)[:, :1] * right + (near - ring)[:, 1:] * up
                shelf = shelf + back - toward * 0.25 * np.minimum(np.linalg.norm(back, axis=1, keepdims=True) * 2, 1)
                walls.append(rows([line[-1], shelf], [b3, b3], [ramp(s, 0.5), ramp(s, 0.8)], True))
            walls.append(rows([shelf, shelf - toward * deep], [b3, b3], [ramp(s, dark if hold is None else 0.8), ramp(s, 1)], True))
        top = Polygon(inner[0], inner[1:])
        if not top.is_valid:
            print("    a cap's inner line crosses itself")
            top = top.buffer(0)
        x0, y0, x1, y1 = top.bounds
        xs, ys = np.arange(x0, x1, step), np.arange(y0, y1, step * 0.866)
        p = np.stack(np.meshgrid(xs, ys), -1)
        p[1::2, :, 0] += step / 2
        p = p.reshape(-1, 2)
        near = top.buffer(-0.45 * step)
        p = p[shapely.contains_xy(near, p[:, 0], p[:, 1])] if not near.is_empty else p[:0]
        follow = [shapely.get_coordinates(shapely.segmentize(LineString(line).intersection(near), step * 0.6)) for line in lines]
        if sum(map(len, follow)):
            follow = np.concatenate(follow)
            p = np.concatenate([p[cKDTree(follow).query(p)[0] > step * 0.55], follow])
        p = np.concatenate([*inner, p])
        t = Delaunay(p).simplices
        middle = p[t].mean(1)
        t = t[shapely.contains_xy(top, middle[:, 0], middle[:, 1])]
        parts.append(Mesh(place(p, height(p)), top_normal(p), t).wound())
    return flatten(weld(join(parts)), right, up, lean=lean), join(walls)


def clip(m, t, shapes, flat):
    """Triangles of a mesh, each cut down to its shape in the flat view."""
    parts, at = shapely.get_parts(shapes, return_index=True)
    ok = (shapely.get_type_id(parts) == 3) & (shapely.area(parts) > 1e-7)
    small, again = shapely.get_parts(shapely.constrained_delaunay_triangles(parts[ok]), return_index=True)
    p = shapely.get_coordinates(small).reshape(-1, 4, 2)[:, :3]
    own = t[at[ok][again]]
    a, b, c = (flat[own[:, k]][:, None] for k in range(3))
    size = (b - a)[..., 0] * (c - a)[..., 1] - (b - a)[..., 1] * (c - a)[..., 0]
    wb = ((p - a)[..., 0] * (c - a)[..., 1] - (p - a)[..., 1] * (c - a)[..., 0]) / size
    wc = ((b - a)[..., 0] * (p - a)[..., 1] - (b - a)[..., 1] * (p - a)[..., 0]) / size
    w = np.stack([1 - wb - wc, wb, wc], -1)

    def blend(x):
        return np.einsum("nij,njk->nik", w, x[own]).reshape(-1, x.shape[1])

    out = Mesh(blend(m.v), unit(blend(m.n)), np.arange(3 * len(p)).reshape(-1, 3), None if m.uv is None else blend(m.uv))
    return weld(out.wound())


def under(m, area, view):
    """The triangles that face the eye and touch an area."""
    flat = seen(m.v, view)
    c = flat[m.t]
    x0, y0, x1, y1 = area.bounds
    ok = (m.n[m.t].sum(1) @ np.array(view[2], float) > 0.3) & (c.min(1) < (x1, y1)).all(1) & (c.max(1) > (x0, y0)).all(1)
    at = np.nonzero(ok)[0]
    shapely.prepare(area)
    return flat, at[shapely.intersects(shapely.polygons(c[at]), area)]


def printed(m, area, view, lift=LIFT):
    """A sign cut out of a part's surface and raised along its normals."""
    flat, at = under(m, area, view)
    out = clip(m, m.t[at], shapely.intersection(shapely.polygons(flat[m.t[at]]), area), flat)
    share = shapely.area(shapely.polygons(seen(out.v, view)[out.t])).sum() / area.area
    if abs(share - 1) > 0.01:
        print(f"    a sign's pieces cover {share:.1%} of its outline")
    out.v = out.v + out.n * lift
    out.uv = None
    return out


def sunk(m, area, deep, view):
    """Presses a sign into a part. Gives the part around it, and the floor of
    the sign with its walls, which keep their places in the flat layout."""
    flat, at = under(m, area, view)
    shapes = shapely.polygons(flat[m.t[at]])
    rest = np.ones(len(m.t), bool)
    rest[at] = False
    around = clip(m, m.t[at], shapely.difference(shapes, area), flat)
    floor = clip(m, m.t[at], shapely.intersection(shapes, area), flat)
    walls = []
    for loop in borders(floor):
        off, o, _ = frame(floor, loop, False)
        p, n, q = floor.v[loop], floor.n[loop], floor.uv[loop]
        walls.append(rows([p, p - n * deep], [-off, -off], [q - o * 0.04, q - o * 0.14], True))
    floor.v = floor.v - floor.n * deep
    return join([Mesh(m.v, m.n, m.t[rest], m.uv).used(), around]), join([floor, *walls])


def disc_area(x, y, r):
    return Point(x, y).buffer(r, quad_segs=max(5, int(6 * math.sqrt(r))))


def rounded(area, outside, inside=None):
    """Rounds the corners of an area, those that point out and those that point in."""
    inside = outside if inside is None else inside
    return area.buffer(-outside, quad_segs=6).buffer(outside + inside, quad_segs=6).buffer(-inside, quad_segs=6)


def mirrored(area, side):
    return shapely.transform(area, lambda c: c * (side, 1))


def inside(area, p):
    """How far points lie within an area, below 0 outside it."""
    q = shapely.points(p)
    d = shapely.distance(area.boundary, q)
    return np.where(shapely.contains(area, q), d, -d)


# ----------------------------------------------------------------------
#  The model
# ----------------------------------------------------------------------

class Model:
    """Pieces laid flat with their colors, walls that read the dark strip, and
    parts of one color."""

    def __init__(self):
        self.pieces, self.walls, self.plain = [], {}, {}

    def lay(self, part, *meshes):
        self.pieces.append((part, list(meshes)))

    def wall(self, part, *meshes):
        self.walls.setdefault(part, []).extend(m for m in meshes if m is not None)


def angle(p, half, depth, middle):
    """The direction of a place seen from above, 0 in front, pi behind, the
    same on both sides. The border's two lines are almost ovals in it."""
    return np.arctan2(np.abs(p[:, 0]) / half, -(p[:, 1] - middle) / depth)


def outer_angle(p):
    return angle(p, 63.3, 17.8, -0.6)


OUTER_TOP = PchipInterpolator(outer_angle(OUTER), OUTER[:, 2])
INNER_LINE = PchipInterpolator(angle(INNER, 60, 15.2, 0.1), INNER)
SHOULDER = 0.8              # how far below its outer line the edge begins to round


def below_rim(p):
    """How far a place lies below the start of the rolled edge."""
    return OUTER_TOP(np.clip(outer_angle(p), 0, np.pi)) - SHOULDER - p[:, 2]


def seam_depth(z):
    """Where the front shell ends and the back shell begins."""
    u = np.clip((z + 14) / 20, 0, 1)
    return -13.2 + u * u * (3 - 2 * u) * (13.2 - 7.06)


def half_plane(line, closing):
    return Polygon([*line, *closing])


def eased(line, reach):
    """An open line of points with its bends drawn soft."""
    line = LineString(line)
    p = shapely.get_coordinates(shapely.line_interpolate_point(line, np.arange(0, line.length, 0.5)))
    return ndimage.gaussian_filter1d(p, reach / 0.5, axis=0, mode="nearest")


GRIP_FRONT = half_plane(eased(SEAM_FRONT, 3.0), [(30, -90), (110, -90), (110, 29)])
GRIP_BACK = half_plane(eased(SEAM_BACK, 1.6), [(36.3, -90), (110, -90), (110, 19.8)])


def in_grip(p, n):
    """Above 0 on the grips. The seam is one line seen from the front and
    another seen from behind, and they meet where the surface turns."""
    q = np.c_[np.abs(p[:, 0]), p[:, 2]]
    w = np.clip(0.5 - n[:, 1] / 0.5, 0, 1)
    w = w * w * (3 - 2 * w)
    return w * inside(GRIP_FRONT, q) + (1 - w) * inside(GRIP_BACK, q)


def mold_depth(p):
    """The depth of the mold's line around a grip at a place."""
    far = np.interp(-p[:, 2], -MOLD[:, 1], MOLD[:, 0])
    near = np.interp(-p[:, 2], -RIDGE[:, 2], RIDGE[:, 1])
    a = np.interp(-p[:, 2], -RIDGE[:, 2], RIDGE[:, 0])
    t = np.clip((np.abs(p[:, 0]) - a) / (71.5 - a), 0, 1)
    return near + t * (far - near)


def cross(w, h, arm_h, arm_w, out, in_):
    return rounded(shapely.union_all([box(-w / 2, -arm_h / 2, w / 2, arm_h / 2), box(-arm_w / 2, -h / 2, arm_w / 2, h / 2)]), out, in_)


PAD_HOLE = signs.moved(cross(23.7, 24.0, 8.55, 8.55, 1.1, 0.12), PAD[0], PAD[1])
PAD_KEY = cross(22.1, 22.4, 7.0, 7.0, 0.9, 0.3)
CAPTURE_HOLE = rounded(box(CAPTURE[0] - 3.2, CAPTURE[1] - 3.22, CAPTURE[0] + 3.2, CAPTURE[1] + 3.22), 1.2, 0)


def at_lamps(half):
    """An area at the lower edge around the lamps. Only its front corners are sharp."""
    a = np.array(half, float)
    area = Polygon([*(a[:0:-1] * (-1, 1)), *a])
    return soft(area.exterior.coords, 0.35).union(area.intersection(box(-20, -14, 20, -12)))


WINDOW, WINDOW_FLAT = at_lamps(WINDOW_EDGE), at_lamps(WINDOW_FACE)


def circle(p, place, r):
    return r - np.hypot(p[:, 0] - place[0], p[:, 2] - place[1])


def shell(model, body):
    """Front plate, back, grips and the rolled edge along the top."""
    whole = skin(body, STEP)
    low = cut(whole, -below_rim(whole.v))

    # The rolled edge: from a little below the body's border around a soft
    # corner, up the slope, and around a small one down into the gap before the
    # keys of the top.
    p, n = body.onto(even(low.v[max(borders(low), key=len)], 1.5))
    hidden = body.onto(p - (0, 0, 0.5))[0] - n * 0.05
    corner = body.onto(p + (0, 0, SHOULDER), 3)[0]
    side = np.where(p[:, :1] < 0, -1.0, 1.0)
    end = INNER_LINE(np.clip(outer_angle(p), 0, np.pi)) * np.c_[side, np.ones((len(p), 2))]
    slope = unit(end - corner)
    back_ = np.clip((p[:, 1:2] - 6) / 6, 0, 1)          # behind, the inner edge is rounder
    d, e, f = corner + slope * SHOULDER, end - slope * (0.25 + 0.15 * back_), end - np.array([0, 0, 1]) * (0.3 + 0.05 * back_)
    line, way = [hidden, p], [corner - p, corner - p]
    for a, b, c, steps in ((p, corner, d, 3), (e, end, f, 3)):
        for t in np.linspace(0, 1, steps + 1)[1 if a is p else 0:]:
            line.append((1 - t) ** 2 * a + 2 * t * (1 - t) * b + t * t * c)
            way.append((1 - t) * (b - a) + t * (c - b))
    along = np.roll(p, -1, 0) - np.roll(p, 1, 0)
    normal = [unit(np.cross(along, w)) for w in way]
    flip = np.sign((normal[1] * n).sum(1).mean())
    rim = rows(line, [n, n] + [a * flip for a in normal[2:]], None, True)
    s = np.r_[0, np.cumsum(np.linalg.norm(np.diff(p, axis=0), axis=1))]
    inward = -unit(n * (1, 1, 0))
    model.wall("MainBody", rows([f, f + inward * 1.2 - np.array([0, 0, 3.2])], [inward] * 2, [ramp(s, 0.1), ramp(s, 1)], True))

    grip = in_grip(low.v, low.n)
    case, grips = cut(low, grip), cut(low, -grip)

    # Front and back, with a fine gap at the sides, where the rim goes across.
    def halves(m, sign):
        return cut(m, sign * (m.v[:, 1] - seam_depth(m.v[:, 2])) + 0.07)

    front, back = halves(case, 1), halves(case, -1)
    for m, color, part in ((halves(rim, 1), "rim", "front"), (halves(rim, -1), "back rim", "back")):
        m, w = hem(m, lambda p: np.where(np.abs(np.abs(p[:, 1] - seam_depth(p[:, 2])) - 0.07) < 1e-3, 0.02, 0), 0.25)
        model.lay("MainBody", (flatten(m, *ABOVE[:2]), color))
        model.wall("MainBody", w)

    def seam_round(p):
        top = (np.abs(below_rim(p)) < 0.12) & (p[:, 2] > 30)
        side = (p[:, 2] > 15) & (np.abs(p[:, 1] - seam_depth(p[:, 2])) < 0.08)
        return np.where(top & ~side, 0, np.where(side, 0.02, 0.2))

    # The openings of the front.
    holes = [(STICKS["Left"], WELL), (STICKS["Right"], WELL), (MINUS, 4.3), (PLUS, 4.3), (HOME, 4.47)]
    holes += [((x, z), KEYHOLE) for _, x, z, _ in BUTTONS.values()]

    bends = [c for w, a in ((4.27, 11.85), (11.85, 4.27), (4.27, 4.27)) for c in ((w, a), (-w, a), (w, -a), (-w, -a))]
    bends = cKDTree([*(np.array(bends) + PAD), *(np.array([(a, b) for a in (-3, 3) for b in (-3, 3)]) + CAPTURE)])

    def side(p):
        q = p[:, [0, 2]]
        d = [np.abs(circle(p, c, r)) for c, r in holes] + [np.abs(inside(a, q)) for a in (PAD_HOLE, CAPTURE_HOLE)]
        return np.minimum(np.clip(1.2 + np.min(d, 0) * 0.8, 1.45, 3.2), 0.7 + 0.8 * np.maximum(bends.query(q)[0] - 1.0, 0))

    front = finer(front, side, lambda p: body.onto(p))
    for c, r in holes:
        front = cut(front, circle(front.v, c, r))
    for a in (PAD_HOLE, CAPTURE_HOLE):
        front = cut(front, inside(a, front.v[:, [0, 2]]))

    def below_window(m):
        return np.where(m.v[:, 2] < -10, inside(WINDOW, m.v[:, :2]), -9)

    front, back = cut(front, below_window(front)), cut(back, below_window(back))

    def at_hole(p):
        return (p[:, 2] > -14) & np.logical_or.reduce(
            [circle(p, c, r + 0.3) > 0 for c, r in holes] + [inside(a, p[:, [0, 2]]) > -0.3 for a in (PAD_HOLE, CAPTURE_HOLE)])

    # Around each stick the plate rises to a collar. Around minus and plus it dips.
    extra, v = [], front.v.copy()
    for loop in borders(front):
        p, n = front.v[loop], front.n[loop]
        for c, r, lines in ((STICKS["Left"], WELL, None), (STICKS["Right"], WELL, None), (MINUS, 4.3, 1), (PLUS, 4.3, 1)):
            if (np.abs(circle(p, c, r)) > 0.05).any():
                continue
            out = unit(np.c_[p[:, 0] - c[0], np.zeros(len(p)), p[:, 2] - c[1]])
            axis = np.array([c[0], 0, c[1]])
            depth = np.array([0, 1.0, 0])
            if lines is None:
                a, b = p, axis + out * (COLLAR + 0.12) + depth * -21.40
                last = axis + out * COLLAR + depth * -21.45
                way_ = unit(b - a)
                m = -unit(np.cross(np.cross(out, depth), way_))
                m = m * np.sign(-m[:, 1:2])
                extra.append(rows([a, b, last], [m, m, unit(m - depth)], None, True))
            else:
                last = axis + out * 3.45 + depth * (p[:, 1:2] + 0.55)
                m = unit(-out * 0.55 - depth * 0.85)
                extra.append(rows([p, last], [m, m], None, True))
                model.wall("MainBody", rows([last, last + depth * 2.5], [-out, -out], [ramp(np.arange(len(p)) * 0.3, 0.15),
                                                                                       ramp(np.arange(len(p)) * 0.3, 1)], True))
    open_ = [PAD_HOLE, CAPTURE_HOLE]

    def straight(p):
        return np.logical_or.reduce([np.abs(circle(p, c, r)) < 0.05 for c, r in holes[4:]]
                                    + [np.abs(inside(a, p[:, [0, 2]])) < 0.05 for a in open_])

    front, w = mouth(front, straight, (0, 1, 0))
    model.wall("MainBody", w)
    front, w = hem(front, lambda p: np.where(at_hole(p), 0, seam_round(p)))
    model.wall("MainBody", w)
    front = weld(join([front, *extra]))
    back, w = hem(back, seam_round)
    model.wall("MainBody", w)
    model.lay("MainBody", (flatten(front, *FRONT[:2]), "plate"))
    model.lay("MainBody", (flatten(back, *BEHIND[:2]), "back"))

    for x, z in STICKS.values():
        arc = [(10.1 - 0.6 * math.sin(a), -20.85 - 0.6 * math.cos(a)) for a in np.linspace(np.pi / 2, 0, 4)]
        model.lay("StickRings", (turned([*arc, (12.05, -21.45), (12.2, -21.38)], 60).moved(x, 0, z), "ring"))
        a = np.linspace(0, 2 * np.pi, 48, endpoint=False)
        way = np.stack([np.cos(a), 0 * a, np.sin(a)], 1)
        model.wall("StickRings", rows([way * 9.5 + (x, y, z) for y in (-20.85, -17.6)], [-way] * 2, [ramp(a * 9.5, 0.45), ramp(a * 9.5, 1)], True))

    for sign in (-1, 1):
        g = cut(grips, -sign * grips.v[:, 0])
        g = screw(model, body, g, sign)
        g, w = hem(g, lambda p: np.where(p[:, 2] < -40, 0, 0.2))
        model.wall("MainBody", w)
        f = g.v[:, 1] - mold_depth(g.v)
        model.lay("MainBody", (flatten(cut(g, f), *FRONT[:2]), "grip"))
        model.lay("MainBody", (flatten(cut(g, -f), *BEHIND[:2]), "grip"))
    return front, back


def screw(model, body, g, sign):
    """The opening low on a grip with its screw."""
    at, n = body.onto([[sign * 65.58, 21.62, -50.2]], 6)
    at, n = at[0], n[0]
    r = unit(np.cross((0, 1, 0), n))
    u = np.cross(n, r)
    view = (r, u, n)
    line = np.array(soft(np.array(SCREW) * (-sign, 1), 0.3, 0.1).exterior.coords)[:-1]
    area, near = Polygon(line), cKDTree(line)
    way = np.roll(line, -3, 0) - np.roll(line, 3, 0)
    way = unit(np.stack([-way[:, 1], way[:, 0]], 1))
    way *= np.sign((way * (np.mean(line, 0) - line)).sum(1).mean())     # into the opening

    def far(p):
        return np.linalg.norm(p - at, axis=1)

    def side(p):
        return np.clip(0.7 + 0.8 * np.where(far(p) < 9, np.abs(inside(area, seen(p - at, view))), 9), 0.7, 3.2)

    g = finer(g, side, lambda p: body.onto(p))
    g = cut(g, np.where(far(g.v) < 7, inside(area, seen(g.v - at, view)), -9))
    for loop in borders(g):
        p, m = g.v[loop], g.n[loop]
        if (far(p) > 6).any():
            continue
        t = way[near.query(seen(p - at, view))[1]]
        t = t[:, :1] * r + t[:, 1:] * u
        s = frame(g, loop)[2]
        edge = [p + t * a - n * b for a, b in ((0, 0), (0.12, 0.04), (0.5, 0.36), (0.62, 0.56))]
        slope = unit(t * 0.64 + n * 0.76)
        # the slope around the opening is a strip of its own in the picture
        strip = [np.concatenate([a, a[:1]]) for a in edge]
        long = np.r_[s, s[-1] + np.linalg.norm(p[-1] - p[0])]
        model.lay("MainBody", (rows(strip, [np.concatenate([a, a[:1]]) for a in (unit(m + slope * 0.4), slope, slope, unit(slope + t))],
                                    [np.c_[long, np.full(len(long), -d)] for d in (0, 0.13, 0.62, 0.85)]), "grip"))
        model.wall("MainBody", rows([edge[-1], edge[-1] - n * 1.9], [t, t], [ramp(s, 0.5), ramp(s, 1)], True))
    turn = np.stack([r, -n, u], 1)
    floor = turned([(0, 0), (4.0, 0)], 24)
    floor.uv = ramp(np.hypot(*floor.uv.T), 1)
    model.wall("MainBody", floor.turned(turn).moved(*(at - n * 2.3 + u * 0.8)))
    head = turned([(0, 0), (1.45, 0.03), (1.6, 0.09), (1.68, 0.25), (1.68, 1.1)], 32)
    slot = shapely.union_all([shapely.affinity.rotate(box(-0.9, -0.21, 0.9, 0.21), a) for a in (45, 135)])
    head, hollow = sunk(head, slot, 0.4, FRONT)
    place = at - n * 1.25 + r * 0.2 * -sign + u * 0.55
    head, hollow = head.turned(turn).moved(*place), hollow.turned(turn).moved(*place)
    head.uv, hollow.uv = head.uv * 2, hollow.uv * 2         # twice as many texels for its small cross
    model.lay("MainBody", (head, "screw"), (hollow, "slot"))
    return g


def key(r, top, sag, edge, foot=-18.5, seg=48):
    """A round key: its top is arched by sag (hollow when below 0), and its
    border is rounded."""
    line = [(q, top + sag * (q / (r - edge)) ** 2) for q in np.linspace(0, r - edge, 6)]
    y = line[-1][1]
    line += [(r - edge + edge * math.sin(a), y + edge - edge * math.cos(a)) for a in np.linspace(0, np.pi / 2, 5)[1:]]
    return turned(line + [(r, foot)], seg)


HOUSE = Polygon([(0, 2.13), (-1.97, 0.48), (-1.97, 0.2), (-1.49, 0.2), (-1.49, -1.52), (1.49, -1.52), (1.49, 0.2),
                 (1.97, 0.2), (1.97, 0.48)]).difference(box(-0.60, -0.8, 0.60, 0.2))


def keys(model):
    for part, (_, x, z, y) in BUTTONS.items():
        model.lay(part, (key(KEY, y, 0.45, 0.5).moved(x, 0, z), "key"))
    bar = box(-1.75, -0.36, 1.75, 0.36)
    for part, sign, (x, z), top in (("Back", bar, MINUS, -21.45), ("Start", bar.union(box(-0.36, -1.75, 0.36, 1.75)), PLUS, -21.45)):
        m, hollow = sunk(key(3.075, top, 0.05, 0.25, seg=40), sign, 0.25, FRONT)
        model.lay(part, (m.moved(x, 0, z), "key"), (hollow.moved(x, 0, z), "sign"))
    m, hollow = sunk(key(3.15, -21.35, -0.2, 0.2, seg=40), HOUSE, 0.18, FRONT)
    model.lay("Special", (m.moved(HOME[0], 0, HOME[1]), "key"), (hollow.moved(HOME[0], 0, HOME[1]), "sign"))
    ring = [(3.34, -19.0), (3.34, -21.05), (3.44, -21.15), (4.32, -21.15), (4.42, -21.05), (4.42, -19.5)]
    model.lay("HomeRing", (turned(ring, 56).moved(HOME[0], 0, HOME[1]), "home ring"))

    def hollow_top(p):
        return 21.35 + 0.2 * (np.hypot(*(p - CAPTURE).T) / 2.95) ** 2

    m, w = sheet(CAPTURE_HOLE.buffer(-0.26), hollow_top, FRONT, 0.2, step=1.0, deep=4.0)
    m, hollow = sunk(m, disc_area(CAPTURE[0] + 0.1, CAPTURE[1] + 0.05, 2.05), 0.1, FRONT)
    model.lay("Capture", (m, "key"), (hollow, "circle"))
    model.wall("Capture", w)


def pad(model):
    """The directional pad, cut into four quarters that can each be pressed."""
    def top(p):
        r = np.hypot(*p.T)
        return 23.0 + 0.1 * (r / 10) ** 2 + 0.019 * p[:, 1] - 0.28 * np.exp(-(r / 1.9) ** 2)

    whole, wall = sheet(PAD_KEY, top, FRONT, 0.95, 0.85, step=1.5, deep=5.0, turns=5)
    at = (PAD[0], 0, PAD[1])
    for part, (x, z) in (("DPadUp", (0, 1)), ("DPadDown", (0, -1)), ("DPadLeft", (-1, 0)), ("DPadRight", (1, 0))):
        sides = [np.array(v, float) / 2 ** 0.5 for v in ((x + z, z - x), (x - z, z + x))]
        m, w = whole, wall
        for v in sides:
            m, w = cut(m, -(m.v[:, [0, 2]] @ v)), cut(w, -(w.v[:, [0, 2]] @ v))
        model.lay(part, (m.moved(*at), "key"))
        model.wall(part, w.moved(*at))
        for v, o in (sides, sides[::-1]):    # the inner faces show when one quarter goes down alone
            far = np.array([o[0], 0, o[1]]) * 4.7
            p = [np.array([0, y, 0]) + k * far for y in (-22.68, -17.0) for k in (0, 1)]
            m = rows([p[:2], p[2:]], np.tile([-v[0], 0, -v[1]], (2, 2, 1)), [ramp(np.array([0, 1.0]), d) for d in (0.3, 1)])
            model.wall(part, m.moved(*at))


def side_of_top(y):
    return np.interp(y, *np.array(TOP_SIDE).T)


def top_height(x, y):
    return table(TOP_LINE, y) - table(TOP_BEND, y) * (x / 24.5) ** 2


def inner_line():
    """The edge of the rolled border around the keys of the top, from above."""
    half = INNER_LINE(np.linspace(0, np.pi, 121))[:, :2]
    return Polygon([*half, *(half[-2:0:-1] * (-1, 1))])


def beside_top(gap, first, last):
    """What lies to the right of the black piece between two depths."""
    y = np.linspace(first, last, 60)
    return Polygon([*np.c_[side_of_top(y) + gap, y], (70, last), (70, first)])


L_AREA = soft(inner_line().buffer(-0.3).intersection(beside_top(0.6, -17, 0)).intersection(
    Polygon([*L_BACK, (60, -20), (26, -20), (20, -20), (20, -3.3)])).exterior.coords, 0.4)
ZL_AREA = soft([*ZL_FRONT, *ZL_REST, *ZL_INNER], 0.15)
STROKE = 0.5
TOP_LETTERS = {       # upright for a hand that holds the controller, from the left foot of each
    "L": (1.9, box(0, 0, STROKE, 2.83).union(box(0, 0, 1.73, STROKE))),
    "Z": (2.3, Polygon([(0, 0), (1.92, 0), (1.92, 0.48), (0.66, 0.48), (1.92, 2.35), (1.92, 2.83), (0.06, 2.83), (0.06, 2.35),
                        (1.28, 2.35), (0, 0.46)])),
    "R": (2.4, box(0, 0, STROKE, 2.83).union(LineString([(0.25, 2.58), (1.15, 2.58), (1.6, 2.45), (1.8, 2.2), (1.84, 1.96),
                                                           (1.77, 1.68), (1.55, 1.42), (1.15, 1.3), (0.25, 1.3)]).buffer(0.25, cap_style="flat"))
          .union(Polygon([(1.0, 1.2), (1.6, 1.2), (2.4, 0), (1.8, 0)])))}


def word(text, x, y):
    out = []
    for c in text:
        out.append(signs.moved(TOP_LETTERS[c][1], x, y))
        x += TOP_LETTERS[c][0]
    return shapely.union_all(out)


def l_top(p):
    """L: a slope in front, a soft bend, and a flat upper part that falls off
    toward the black piece."""
    a, y = np.abs(p[:, 0]), p[:, 1]
    bend = table(L_CREASE, a)
    crest = table(L_CREST, a) - table(L_DROP, np.maximum(a - side_of_top(y) - 0.6, 0))
    front, rest = table(INNER[:11, [0, 1]], a) + 0.3, np.minimum(table(INNER[:11, [0, 2]], a) + 0.2, crest - 0.1)    # at the rim
    upper = crest - 0.2 * (y - bend) / np.maximum(-4.3 - bend, 1)
    slope = crest - (crest - rest) * (bend - y) / np.maximum(bend - front, 0.5)
    k = 0.4
    return np.minimum(upper, slope) - np.maximum(k - np.abs(upper - slope), 0) ** 2 / (4 * k)


def l_face(p):
    """How high the side of L stands above what lies behind it."""
    return np.clip(l_top(p) - table(STRIP, np.abs(p[:, 0])), 0.3, 3.6) + 0.3


def zl_rear(p):
    """0 along the front and the inner side of ZL, 1 along its rear and its outer end."""
    a, y = np.abs(p[:, 0]), p[:, 1]
    line = np.array([ZL_INNER[0], *ZL_INNER[1:], ZL_FRONT[0]])[::-1]
    inner = np.clip((a - np.interp(y, line[:, 1], line[:, 0])) / 3.0, 0, 1)
    off = np.clip((y - np.interp(a, *np.array(ZL_FRONT).T) - 0.3) / 3.0, 0, 1)
    return inner * inner * (3 - 2 * inner) * off, off


def zl_edge(p):
    rear, off = zl_rear(p)
    return 0.45 + 1.5 * rear + 0.1 * off


def zl_fall(p):
    """How far the border of ZL comes down: a little in front, to its lower edge behind and inside."""
    _, off = zl_rear(p)
    return 0.45 + off * np.maximum(zl_top(p) - table(ZL_LOW, np.abs(p[:, 0])) - 0.45, 0)


def zl_top(p):
    a, y = np.abs(p[:, 0]), p[:, 1]
    front = np.interp(a, *np.array(ZL_FRONT).T)
    t = np.clip((y - front) / np.maximum(table(ZL_CREST, a) - front, 1.5), 0, 1.1)
    top, ridge, sag = table(ZL_HIGH, a), table(ZL_RIDGE, a), table(ZL_SAG, a)
    inner = np.maximum(a - np.interp(y, [0.95, 2.6, 4, 6, 8, 10, 11.6, 13.1, 16], [30.9, 31.6, 32.3, 33.2, 33.95, 34.7, 35.4, 36.1, 37.5]), 0)
    return top + (ridge - top) * t - sag * table(ZL_HOLLOW, t) - table(ZL_DROP, inner) * table(ZL_DROPS, y)


def shoulders(model):
    a = np.linspace(20, 60, 60)
    bends = [np.c_[a, table(L_CREASE, a) + d] for d in (-0.9, -0.3, 0.3, 0.9)]
    within = inner_line().buffer(-0.7)
    for side, l, zl, names in ((-1, "L1", "Shoulder-Left-Trigger", "L"), (1, "R1", "Shoulder-Right-Trigger", "R")):
        m, w = sheet(mirrored(L_AREA, side), l_top, ABOVE, 0.4, step=2.0, deep=3.0, face=l_face,
                     lines=[k * (side, 1) for k in bends])
        m, hollow = sunk(m, word(names, -42.42 if side < 0 else 40.1, -9.75), 0.14, ABOVE)
        model.lay(l, (m, "shoulder"), (hollow, "pressed"))
        model.wall(l, w)
        m, w = sheet(mirrored(ZL_AREA, side), zl_top, ABOVE, zl_edge, zl_fall, step=1.75, deep=1.5, turns=5, hold=within)
        m, hollow = sunk(m, word("Z" + names, -43.71 if side < 0 else 39.5, 2.17), 0.14, ABOVE)
        model.lay(zl, (m, "shoulder"), (hollow, "pressed"))
        q = w.v * (side, 1, 1)
        ends = table(ZL_LOW, q[:, 0]) - np.interp(q[:, 1], [8.5, 11.4], [2.0, -0.1])
        model.wall(zl, cut(w, np.where(q[:, 0] < 38.5, ends - q[:, 2], -1)))       # up to the rear corner, where the underside begins
        m, w = underside(side)
        model.lay(zl, (m, "shoulder"))
        model.wall(zl, w)


def strip_of(lines, side, toward):
    """A strip through lines of points, which looks toward a direction, and
    lies in the picture as long as it is, as wide as it is in the mean, and
    narrower where it narrows."""
    lines = [np.asarray(a, float) * (side, 1, 1) for a in lines]
    along = np.gradient(np.mean(lines, 0), axis=0)
    normal = []
    for i in range(len(lines)):
        n = unit(np.cross(along, lines[min(i + 1, len(lines) - 1)] - lines[max(i - 1, 0)]))
        normal.append(n * np.sign((n * toward).sum()))
    s = np.r_[0, np.cumsum(np.linalg.norm(np.diff(np.mean(lines, 0), axis=0), axis=1))]
    wide = np.array([np.linalg.norm(b - a, axis=1) for a, b in zip(lines, lines[1:])])
    d = np.concatenate([np.zeros((1, len(s))), np.cumsum(np.minimum(wide, wide.mean(1, keepdims=True)), 0)])
    return rows(lines, normal, [np.c_[s, -x] for x in d])


def underside(side):
    """What one sees of ZL from behind and below: the soft lower end of its
    border, from there a flat face that runs in over the rim, and a dark floor
    that closes the cap."""
    def turn(p):
        return np.arctan2(p[:, 1] - 3, p[:, 0] - 46)

    q = even(np.array(ZL_AREA.exterior.coords)[:-1], 0.8)
    a = np.linspace(turn(ZL_UNDER[:1])[0], turn(np.array([[58.6, -0.9]]))[0], 48)       # from the inner corner, where both lines meet
    order = np.argsort(turn(q))
    q = np.stack([np.interp(a, turn(q)[order], q[order, k]) for k in (0, 1)], 1)
    u = np.argsort(turn(ZL_UNDER))
    end = np.stack([np.interp(a, turn(ZL_UNDER)[u], ZL_UNDER[u, k]) for k in range(3)], 1)
    low = zl_top(q) - zl_fall(q)
    end[:, 2] = np.minimum(end[:, 2], low)
    way = end[:, :2] - q
    near = np.minimum(np.linalg.norm(way, axis=1), 1)           # toward the corner, where the face runs out
    lines = [np.c_[q, low + 0.03 * near]]
    for far, drop in ((0.2, 0.55), (0.75, 1.0)):
        lines.append(np.c_[q + unit(way) * (near * far)[:, None], np.maximum(low - drop * near, end[:, 2] + 0.25 * (1 - far) * near)])
    x = np.linspace(32.5, 57, len(a))
    front = np.c_[x, np.interp(x, *np.array(ZL_FRONT).T) + 0.4, table(ZL_HIGH, x) - 1.8]
    dark = ramp(np.r_[0, np.cumsum(np.linalg.norm(np.diff(end, axis=0), axis=1))], 1)
    floor = rows([end * (side, 1, 1), front * (side, 1, 1)], np.tile([0, 0, -1.0], (2, len(a), 1)), [dark, dark])
    return strip_of([*lines, end], side, (0, 1, -1)), floor


def top_piece(model):
    """The black piece along the top with the port, the sync button and the
    charging lamp, and the frame of it that shows around L and ZL."""
    edge = inner_line()
    wings = Polygon([(s * side_of_top(y), y) for s, y in [(-1, y) for y in np.arange(18, -17.1, -1)] + [(1, y) for y in np.arange(-17, 18.1, 1)]])
    port = signs.slab(-4.9, -6.43, 4.6, -3.25, 1.55, 1.55)
    sync, lamp = (-10.1, -4.95), (9.85, -4.95)
    area = edge.buffer(-0.3).intersection(wings)
    area = area.difference(shapely.union_all([port, disc_area(*sync, 2.0), disc_area(*lamp, 0.65)]))

    def top(p):
        return top_height(p[:, 0], p[:, 1])

    def border(p):
        return np.where((np.abs(p[:, 1] + 5) < 2.6) & (np.abs(p[:, 0]) < 13), 0.09, 0.28)

    m, w = sheet(area, top, ABOVE, border, step=3.0, deep=3.0, dark=0.8, lean=0.3)
    model.lay("TopPiece", (m, "top"))
    model.wall("TopPiece", w)
    height = float(top(np.array([[0, -4.85]]))[0])
    shape = signs.slab(-4.62, -6.48, 4.32, -3.22, 1.63, 1.63)
    m, w = sheet(shape.difference(signs.slab(-4.32, -6.18, 4.02, -3.52, 1.33, 1.33)), lambda p: np.full(len(p), height - 0.35),
                 ABOVE, 0.06, step=1.4, deep=2.0, turns=1, dark=0.5)
    model.lay("TopPiece", (m, "metal"))
    model.wall("TopPiece", w)
    m, w = sheet(box(-3.5, -5.2, 3.2, -4.5), lambda p: np.full(len(p), height - 1.3), ABOVE, 0.1, step=1.4, deep=1.5, turns=1, dark=0.5)
    model.lay("TopPiece", (m, "port"))
    model.wall("TopPiece", w)
    stand = np.array([[1, 0, 0], [0, 0, 1], [0, -1, 0]], float)     # a turned part that looks up
    y = float(top(np.array([sync]))[0])
    model.lay("SyncButton", (key(1.38, 0.25, 0.04, 0.1, 2.0, 32).turned(stand).moved(*sync, y), "top"))
    model.plain["ChargeLamp"] = turned([(0, 0.25), (0.44, 0.25), (0.47, 0.6)], 20).turned(stand).moved(*lamp, float(top(np.array([lamp]))[0]))

    frame_ = edge.buffer(-0.3)
    for side in (-1, 1):
        # the strip between L and ZL
        a = [(x, y + 0.12) for x, y in L_BACK]
        b = [(28, -0.2), (31, -0.4), (33, -0.45), (35, -0.5), (37, -0.52), *[(x, y - 0.06) for x, y in ZL_FRONT[4:]], (62, -2.6)]
        strip = Polygon([*a, *b[::-1]]).buffer(0).intersection(beside_top(0.35, -17, 3)).intersection(frame_)
        m, w = sheet(mirrored(strip, side), lambda p: table(STRIP, np.abs(p[:, 0])), ABOVE, 0.12, step=1.6, deep=3.0, turns=2, dark=0.7)
        model.lay("TopPiece", (m, "strip"))
        model.wall("TopPiece", w)
        # the gap between ZL and the black piece
        y = np.linspace(-0.35, 13.2, 15)
        x = np.interp(y, [0.95, 2.6, 4, 6, 8, 10, 11.6], [30.9, 31.6, 32.3, 33.2, 33.95, 34.7, 35.4])
        gap = Polygon([*np.c_[side_of_top(y) - 0.3, y], *np.c_[x + 1.0, y][::-1]])        # from under the black piece

        def low(p):
            return np.minimum(top_height(side_of_top(p[:, 1]), p[:, 1]), table(ZL_LOW, np.interp(p[:, 1], y, x))) - 1.8 - 0.7 * np.maximum(p[:, 1] - 10, 0)

        m, w = sheet(mirrored(gap, side), low, ABOVE, 0.08, step=1.4, deep=1.5, turns=2, dark=0.7)
        model.lay("TopPiece", (m, "strip"))
        model.wall("TopPiece", w)
        # the frame below ZL, which rises from the rim of the shell toward the strip
        t = np.linspace(0, np.pi, 3000)
        rim = INNER_LINE(t)[t > 1.55][::-1]
        rim = rim[(rim[:, 0] > 35.25) & (rim[:, 1] > 0)]
        s = np.r_[0, np.cumsum(np.linalg.norm(np.diff(rim, axis=0), axis=1))]
        rim = np.stack([np.interp(np.linspace(0, s[-1], 34), s, rim[:, k]) for k in range(3)], 1)
        way = np.gradient(rim[:, :2], axis=0)
        way = unit(np.c_[way[:, 1], -way[:, 0], np.zeros(len(way))])        # into the opening
        foot = rim + way * 0.2 - (0, 0, 1.15)
        rise = [foot + way * d + np.array([0, 0, 0.75 * d]) for d in (0, 1.2, 2.8, 5)]
        model.lay("TopPiece", (strip_of(rise, side, (0, 1, 1)), "strip"))
        end = [np.array([q, q - (0.5, 2.5, 0), q - (1.6, 6, 0)]) * (side, 1, 1) for q in (rise[-1][0], foot[0])]
        model.wall("TopPiece", rows(end, np.tile([-side, 0, 0], (2, 3, 1)), [ramp(np.arange(3), 0.35), ramp(np.arange(3), 1)]))


def window(model, body):
    """The black window of the four player lamps, which stands out below."""
    def flip(area):
        return shapely.transform(area, lambda c: c * (1, -1))

    whole, face = flip(WINDOW), flip(WINDOW_FLAT)
    lamps = [shapely.affinity.translate(rounded(box(-0.79, -1.0, 0.79, 1.0), 0.35, 0), x, 9.8) for x in LAMPS]
    border = whole.boundary.difference(box(-13.2, 13.2, 13.2, 13.3))

    def low(p):
        # from the shell's own surface at the border up to the flat face
        q = np.c_[p[:, 0], -p[:, 1], np.full(len(p), -24.0)]
        for _ in range(8):
            q[:, 2] -= np.clip(body.value(q) / np.minimum(body.value(q, True)[:, 2], -0.25), -3, 3)
        far, near = (shapely.distance(a, shapely.points(p)) for a in (border, face))
        t = np.interp(far / np.maximum(far + near, 1e-6), [0, 0.12, 0.8, 1], [0, 0.08, 0.9, 1])
        return t * (21.62 - 0.055 * (13.25 - p[:, 1])) + (1 - t) * (-q[:, 2] - 0.05)

    follow = [np.array(a.exterior.coords) for a in (face.buffer(-0.5, join_style="mitre"), face, face.buffer(0.2, join_style="mitre"))]
    m, w = sheet(whole.buffer(-0.2, join_style="mitre").difference(shapely.union_all(lamps)), low, BELOW, 0.1, step=1.5, deep=1.4, turns=2,
                 lines=follow, dark=0.4, lean=0.4)
    model.lay("LampWindow", (m, "window"))
    model.wall("LampWindow", w)
    for k, a in enumerate(lamps):
        ts = shapely.constrained_delaunay_triangles(a.buffer(0.05))
        p = shapely.get_coordinates(shapely.get_parts(ts)).reshape(-1, 4, 2)[:, :3].reshape(-1, 2)
        model.plain[f"LED{k + 1}"] = Mesh(np.c_[p[:, 0], -p[:, 1], np.full(len(p), -20.75)], np.tile([0, 0, -1.0], (len(p), 1)),
                                          np.arange(len(p)).reshape(-1, 3)).wound()


def cap_line():
    """The cap of a stick: a flat rim with a step down to the disc, and a side
    with fourteen fine grooves around it."""
    a = np.linspace(0, np.pi / 2, 200)
    side = np.concatenate([np.stack([6.57 + 1.98 * np.sin(a), -27.23 - 2.77 * np.cos(a)], 1),
                           np.stack([7.2 + 1.35 * np.cos(a), -27.23 + 1.63 * np.sin(a)], 1)[1:]])
    s = np.r_[0, np.cumsum(np.linalg.norm(np.diff(side, axis=0), axis=1))]
    at = np.r_[0, 0.25 + 0.175 * np.arange(29), 5.5, s[-1]]
    p = np.stack([np.interp(at, s, side[:, 0]), np.interp(at, s, side[:, 1])], 1)
    way = np.gradient(p, axis=0)
    out = unit(np.stack([way[:, 1], -way[:, 0]], 1))
    p[2:29:2] -= out[2:29:2] * 0.11
    return [(0, -29.62), (3, -29.6), (6.15, -29.51), (6.25, -29.93), (6.35, -30.0), *map(tuple, p), (4.9, -25.35)], p[2:29:2]


def sticks(model):
    for side, (x, z) in STICKS.items():
        model.lay(f"{side}StickClick", (turned([(0, -25.7), *NECK], 48).moved(x, 0, z), "neck"))
        cap = turned(cap_line()[0], 48, 50).moved(x, 0, z)
        cap.uv = cap.uv * 1.8       # more texels for the grooves
        model.lay(f"Joystick-{side}-Ring", (cap, "cap"))


def dark_body(model, body):
    """A black body inside the shell, so that no seam shows the ground."""
    x, y, z = grid_of(5.5)
    p = np.stack(np.meshgrid(x, y, z, indexing="ij"), -1).reshape(-1, 3)
    f = body.value(p) + 2.6
    f = np.maximum(f, p[:, 2] - INNER_LINE(np.clip(outer_angle(p), 0, np.pi))[:, 2] + 1.5)     # below the keys of the top
    for c in STICKS.values():
        f = np.maximum(f, np.minimum(circle(p, c, 13.6), 2.5 - p[:, 1]))
    m = net(f.reshape(len(x), len(y), len(z)), x, y, z)
    m.n = unit(body.value(m.v, True))
    model.plain["InnerLiner"] = m.wound()


# ----------------------------------------------------------------------
#  Print: letters, arrows, the logo, and what the back carries
# ----------------------------------------------------------------------

def letter(part):
    ch, x, z, _ = BUTTONS[part]
    return signs.moved(shapely.affinity.scale(signs.path(signs.LETTERS[ch], 0.001), 0.915, 0.915, origin=(0, 0)), x, z)


def arrow(part):
    """A triangle with slightly round corners that points off the pad's middle."""
    t = np.radians({"DPadRight": 0, "DPadUp": 90, "DPadLeft": 180, "DPadDown": 270}[part])
    q = np.array([[6.63, -0.84], [8.11, 0], [6.63, 0.84]]) @ np.array([[np.cos(t), np.sin(t)], [-np.sin(t), np.cos(t)]])
    return Polygon(q + PAD).buffer(-0.08).buffer(0.08, quad_segs=4)


def logo():
    """The two halves of the console and the words below them."""
    left = signs.slab(-6.00, 33.16, -0.31, 44.89, 3.02, 0.08).difference(
        signs.slab(-5.02, 34.15, -1.29, 43.89, 2.04, 0.01)).union(signs.disc(-3.10, 41.34, 1.07))
    right = signs.slab(0.71, 33.16, 5.70, 44.89, 0.08, 3.02).difference(signs.disc(3.10, 38.41, 1.07))
    words = signs.logo().difference(box(-30, 32.5, 30, 60))
    words = shapely.transform(words, lambda c: np.stack([c[:, 0] * 0.963 - 0.17, np.where(
        c[:, 1] > 29.5, 29.85 + (c[:, 1] - 29.85) * 0.963, 26.33 + (c[:, 1] - 26.21) * 0.963)], 1))
    return shapely.union_all([left, right, words])


# Strokes of the two lines on the back, for capitals 100 high: the width of
# each letter and its lines as in an SVG file.
LINES = {
    "H": (80, "M7 0V100M73 0V100M7 53H73"), "A": (88, "M4 0L44 100L84 0M17 33H71"), "-": (40, "M2 42H38"),
    "C": (88, "M82 82C52 112 7 96 7 50C7 4 52 -12 82 18"), "0": (68, "M34 97C3 97 3 3 34 3C65 3 65 97 34 97"),
    "1": (38, "M6 80L28 97V0"), "3": (66, "M8 84C22 104 58 98 58 75C58 57 40 54 26 54C44 54 61 47 61 27C61 -2 20 -4 5 16"),
    "s": (52, "M46 60C35 74 8 72 8 54C8 32 46 44 46 20C46 -3 14 -2 4 12"), "u": (64, "M7 72V30C7 -6 57 -6 57 30M57 72V0"),
    "p": (72, "M7 72V-36M7 36C7 82 65 82 65 36C65 -10 7 -10 7 36"), "o": (74, "M37 69C-3 69 -3 3 37 3C77 3 77 69 37 69"),
    "r": (42, "M7 72V0M7 40C7 62 22 74 40 68"), "t": (44, "M18 95V18C18 2 30 0 42 5M2 70H40"), ".": (16, "M8 0V15"),
    "n": (64, "M7 72V0M7 42C7 80 57 80 57 42V0"), "i": (16, "M8 72V0M8 86V100"),
    "e": (70, "M8 38H64C64 82 6 80 6 36C6 -8 50 -4 62 14"), "d": (72, "M65 105V0M65 36C65 82 7 82 7 36C7 -10 65 -10 65 36"),
    "c": (62, "M58 58C40 78 7 70 7 36C7 2 40 -6 58 14"), "m": (100, "M7 72V0M7 42C7 80 50 80 50 42V0M50 42C50 80 93 80 93 42V0"),
    "a": (72, "M65 72V0M65 36C65 82 7 82 7 36C7 -10 65 -10 65 36"), "4": (70, "M50 0V97L5 28H66"), ",": (18, "M12 14L6 -14"),
    "6": (68, "M50 97L16 50M34 60C3 60 3 3 34 3C65 3 65 60 34 60"),
    "5": (64, "M56 97H16L12 56C28 68 59 64 59 34C59 0 20 -4 5 14"), "2": (64, "M8 74C8 104 58 104 58 72C58 50 30 32 6 3H60"),
    "8": (66, "M33 55C6 55 6 97 33 97C60 97 60 55 33 55C0 55 0 3 33 3C66 3 66 55 33 55"), "F": (60, "M7 0V97H57M7 52H52"),
    "k": (58, "M7 105V0M54 72L9 28M22 42L56 0"), "f": (42, "M16 0V80C16 100 28 104 41 100M2 70H38"),
    "M": (96, "M7 0V100L48 30L89 100V0"), "G": (92, "M82 82C52 112 7 96 7 50C7 4 50 -12 84 14V46H54"),
    "y": (62, "M4 72L32 4M60 72L32 4L22 -20C18 -32 10 -36 2 -32"), " ": (44, "")}
BACK_LINES = (("HAC-013", -14.95, -8.36, -4.09, 1.05), ("support.nintendo.com", -2.09, 14.95, -4.05, 1.05),
              ("Herriotstrasse 4, 60528 Frankfurt am Main Germany", -14.95, 14.95, -5.96, 0.91))


def stroke(points, wide, closed=False):
    line = LineString([*points, *points[:2]] if closed else points)
    return line.buffer(wide / 2, cap_style="flat", join_style="mitre")


def text_line(text, left, right, low, high, wide=0.13):
    """A line of text that runs from left to right exactly."""
    scale = high / 100
    gap = (right - left - sum(LINES[c][0] for c in text) * scale) / (len(text) - 1)
    out, x = [], left
    for c in text:
        width, strokes = LINES[c]
        out += [stroke(np.array(k) * scale + (x, low), wide) for k in signs.lines(strokes, 1, 2)] if strokes else []
        x += width * scale + gap
    return shapely.union_all(out)


def marks():
    """The marks below the lines, seen from behind, with x to the right."""
    def arc(x, z, r, first, last, wide):
        t = np.radians(np.linspace(first, last, 41))
        return stroke(np.stack([x + r * np.cos(t), z + r * np.sin(t)], 1), wide)

    z = -10.73
    ce = [arc(x, z, 1.775, 60, 300, 0.7).union(arc(x, z, 1.775, 50, 70, 0.7)).intersection(box(-20, -20, cut_, 0))
          for x, cut_ in ((-12.825, -12.15), (-8.605, -7.9))] + [box(-10.0, z - 0.33, -8.45, z + 0.33)]
    corner = [(-5.36 + 0.28, -12.28), (-2.64, -9.0 - 0.5), (0.09 - 0.28, -12.28)]
    tick = Polygon(corner).buffer(0.28, quad_segs=4).difference(Polygon(corner).buffer(-0.18))
    tick = [tick, arc(-2.68, -11.15, 1.08, 65, 340, 0.3), stroke([(-3.25, -11.0), (-2.85, -11.45), (-1.55, -10.1)], 0.3)]
    z0, z1, w = -13.0, -8.55, 0.57
    eac = [box(2.73, z0, 2.73 + w, z1), box(2.73, z1 - 0.52, 3.85, z1), box(2.73, -11.1, 3.75, -10.58), box(2.73, z0, 3.85, z0 + 0.52),
           box(4.4, z0, 4.4 + w, z1), box(6.1 - w, z0, 6.1, z1), box(4.4, z1 - 0.52, 6.1, z1), box(4.4, -11.1, 6.1, -10.58),
           box(6.64, z0, 6.64 + w, z1), box(6.64, z1 - 0.52, 7.82, z1), box(6.64, z0, 7.82, z0 + 0.52)]
    bin_ = [stroke([(10.2, -7.95), (14.7, -12.2)], 0.17), stroke([(14.95, -7.9), (10.3, -12.2)], 0.17),
            stroke([(11.35, -8.95), (13.65, -8.95), (13.2, -11.75), (11.85, -11.75)], 0.17, True), arc(12.5, -10.1, 1.75, 50, 130, 0.17),
            box(12.1, -9.55, 12.9, -9.35), signs.disc(13.35, -11.8, 0.27), box(10.64, -13.65, 14.67, -13.0)]
    return shapely.union_all([*ce, *tick, *eac, *bin_])


def prints(model, front, back):
    flat = {}
    for part, meshes in model.pieces:
        flat.setdefault(part, join([Mesh(m.v, m.n, m.t) for m, color in meshes if color not in ("sign", "pressed")]))
    for part in BUTTONS:
        model.plain[part + "-Symbol"] = printed(flat[part], letter(part), FRONT)
    for part in ("DPadUp", "DPadDown", "DPadLeft", "DPadRight"):
        model.plain[part + "-Symbol"] = printed(flat[part], arrow(part), FRONT)
    model.plain["Logo"] = printed(front, logo(), FRONT)
    oval = shapely.transform(signs.oval(), lambda c: np.stack([c[:, 0] * 0.98, 18.69 + (c[:, 1] - signs.OVAL) * 0.973], 1))
    words = [text_line(*line) for line in BACK_LINES]
    model.plain["BackPrint"] = printed(back, shapely.union_all([oval, *words, marks()]), BEHIND)


# ----------------------------------------------------------------------
#  The picture
# ----------------------------------------------------------------------

GAP = 8                     # texels between two pieces


def packed(sizes):
    """Puts boxes onto the square from the largest down, each as low as it can
    lie. Gives nothing when they do not fit."""
    order, at, high = sorted(range(len(sizes)), key=lambda k: sizes[k][::-1], reverse=True), {}, np.zeros(SIZE, int)
    for k in order:
        w, h = sizes[k][0] + GAP, sizes[k][1] + GAP
        if w > SIZE:
            return None
        under_ = np.lib.stride_tricks.sliding_window_view(high, w).max(1)
        x = int(under_.argmin())
        y = int(under_[x])
        if y + h > SIZE:
            return None
        at[k] = (x + GAP // 2, y + GAP // 2)
        high[x:x + w] = y + h
    return at


def layout(model):
    """Gives every piece its place in the picture. Returns the texels to a millimeter."""
    for part, walls in model.walls.items():
        m = join(walls)
        model.pieces.append((part, [(m, "wall")]))
    boxes = []
    for _, meshes in model.pieces:
        uv = np.concatenate([m.uv for m, _ in meshes])
        # lay long pieces along the picture's sides
        boxes.append((uv.min(0), np.ptp(uv, axis=0)))
    scale = 11.0
    while True:
        at = packed([tuple(np.ceil(b[1] * scale).astype(int) + 1) for b in boxes])
        if at:
            break
        scale *= 0.985
    for k, (_, meshes) in enumerate(model.pieces):
        low, size = boxes[k]
        for m, _ in meshes:
            q = (m.uv - low) * scale
            m.at = np.stack([at[k][0] + 0.5 + q[:, 0], at[k][1] + 0.5 + size[1] * scale - q[:, 1]], 1)
            m.uv = np.stack([m.at[:, 0] / SIZE, 1 - m.at[:, 1] / SIZE], 1)
    return scale


def lights(count):
    """Directions spread evenly over the ball."""
    i = np.arange(count) + 0.5
    z, a = 1 - 2 * i / count, np.pi * (1 + 5 ** 0.5) * i
    r = np.sqrt(1 - z * z)
    return np.stack([np.cos(a) * r, np.sin(a) * r, z], 1)


def open_sky(p, n, more, count=128, texel=0.35):
    """For each place the share of the light around its normal that reaches it.
    The places themselves, close together, stand in the light's way, and so do
    further ones."""
    everything = np.concatenate([p, more])
    share, whole = np.zeros(len(p)), np.zeros(len(p))
    start, chance = p + n * 0.22, np.random.default_rng(7)
    for d in lights(count):
        r = unit(np.cross((0, 0, 1) if abs(d[2]) < 0.9 else (1, 0, 0), d))
        u = np.cross(d, r)
        wide, off = int(190 / texel), 95 + chance.random(2) * texel

        def texels(q):
            return (((q @ r + off[0]) / texel).astype(int).clip(0, wide - 1) * wide + ((q @ u + off[1]) / texel).astype(int).clip(0, wide - 1))

        nearest = np.full(wide * wide, -1e9)
        np.maximum.at(nearest, texels(everything), everything @ d)
        face = n @ d
        on = face > 0.02
        free = start[on] @ d > nearest[texels(start[on])] - 0.4
        share[on] += face[on] * free
        whole[on] += face[on]
    return share / np.maximum(whole, 1e-6)


def grid_places(rows_):
    """The numbers of a grip's dots, their places on the right side, and where the table for them holds."""
    i, j = (a.ravel().astype(float) / 10 for a in np.meshgrid(np.arange(-20, 21), np.arange(-26, 27), indexing="ij"))
    powers = [(a, b) for a in range(5) for b in range(5 - a)]
    c = np.array(rows_)
    place = np.stack([i ** a * j ** b for a, b in powers], 1) @ c
    # a polynomial folds back far from where it was measured
    step = [np.stack([(a * i ** max(a - 1, 0) * j ** b if k == 0 else b * i ** a * j ** max(b - 1, 0)) for a, b in powers], 1) @ c
            for k in (0, 1)]
    turn = step[0][:, 0] * step[1][:, 1] - step[0][:, 1] * step[1][:, 0]
    return np.stack([i, j], 1), place, (np.sign(turn) == np.sign(np.median(turn))) & (np.abs(i) <= 1.6) & (np.abs(j) <= 2.3)


def dots(p, n, at, piece):
    """How far each place of the grips lies from the middle of the nearest dot,
    and how far above it. Where no photo shows the dots, on the inner sides of
    the grips, their rows go on evenly in the flat layout, at in millimeters."""
    far, above, q = np.full(len(p), 9.0), np.zeros(len(p)), np.c_[np.abs(p[:, 0]), p[:, 1:]]
    for k in np.unique(piece):
        on = np.nonzero(piece == k)[0]
        front = (q[on, 1] < mold_depth(p[on])).mean() > 0.5
        index, place, holds = grid_places(DOTS_FRONT if front else DOTS_BACK)
        shown = on[(-n[on, 1] if front else n[on, 1]) > 0.25]
        gap, near = cKDTree(q[shown][:, [0, 2]]).query(place)
        sure = holds & (gap < 0.12)
        power = np.stack([index[:, 0] ** a * index[:, 1] ** b for a in range(3) for b in range(3 - a)], 1)
        known = at[shown[near[sure]]]
        fit = np.linalg.lstsq(power[sure], known, rcond=None)[0]
        guess = power @ fit
        guess += (known - guess[sure])[cKDTree(index[sure]).query(index)[1]]
        gap, near = cKDTree(at[on]).query(guess[~sure])
        more = p[on[near[gap < 0.12]]]
        middle = p[shown[np.ravel(cKDTree(q[shown][:, [0, 2]]).query(place[sure])[1])]]
        more = more[cKDTree(middle).query(more)[0] > 1.55]
        middle = np.concatenate([middle, more])
        far[on], nearest = cKDTree(middle).query(p[on])
        above[on] = p[on, 2] - middle[nearest, 2]
    return far, above


def painted(model, scale, extra):
    """The colors with their shading."""
    number = Image.new("I", (SIZE, SIZE), 0)
    draw = ImageDraw.Draw(number)
    corners, normals, flat, color, piece = [], [], [], [], []
    names = list(COLORS) + ["wall"]
    for i, (_, meshes) in enumerate(model.pieces):
        for m, c in meshes:
            piece.append(np.full(len(m.t), i))
            corners.append(m.v[m.t])
            normals.append(m.n[m.t])
            flat.append(m.at[m.t])
            color.append(np.full(len(m.t), names.index(c)))
    corners, normals, flat, color, piece = (np.concatenate(a) for a in (corners, normals, flat, color, piece))
    size = np.abs((flat[:, 1, 0] - flat[:, 0, 0]) * (flat[:, 2, 1] - flat[:, 0, 1]) - (flat[:, 1, 1] - flat[:, 0, 1]) * (flat[:, 2, 0] - flat[:, 0, 0]))
    sunk_ = [names.index(c) for c in ("sign", "pressed", "circle", "slot")]
    order = np.argsort(np.isin(color, sunk_), kind="stable")
    for border in (True, False):        # first with a border of one texel, then only what lies inside
        for k in order:
            draw.polygon([tuple(q) for q in (flat[k] - 0.5).tolist()], fill=int(k) + 1, outline=int(k) + 1 if border else None)
    number = np.array(number)
    hit = number > 0

    def covered(*which):
        """How much of each texel the sunk signs of these colors cover."""
        fine_ = Image.new("L", (SIZE * 4, SIZE * 4), 0)
        draw_ = ImageDraw.Draw(fine_)
        for k in np.nonzero(np.isin(color, [names.index(c) for c in which]))[0]:
            draw_.polygon([tuple(q) for q in (flat[k] * 4 - 0.5).tolist()], fill=255, outline=255)
        return np.asarray(fine_.reduce(4), float)[hit] / 255

    y, x = np.nonzero(hit)
    k = number[hit] - 1
    a, b, c = (flat[k, i] for i in range(3))
    q = np.stack([x + 0.5, y + 0.5], 1)
    whole = (b - a)[:, 0] * (c - a)[:, 1] - (b - a)[:, 1] * (c - a)[:, 0]
    whole = np.where(np.abs(whole) < 1e-6, 1e-6, whole)
    wb = ((q - a)[:, 0] * (c - a)[:, 1] - (q - a)[:, 1] * (c - a)[:, 0]) / whole
    wc = ((b - a)[:, 0] * (q - a)[:, 1] - (b - a)[:, 1] * (q - a)[:, 0]) / whole
    w = np.stack([1 - wb - wc, wb, wc], 1)
    out_ = np.nonzero((w < 0).any(1))[0]        # texels beside their triangle take the nearest place on it
    best = np.full(len(out_), np.inf)
    for i in range(3):
        d, e = flat[k[out_], i], flat[k[out_], (i + 1) % 3]
        t = np.clip(((q[out_] - d) * (e - d)).sum(1) / np.maximum(((e - d) ** 2).sum(1), 1e-9), 0, 1)
        far = ((d + (e - d) * t[:, None] - q[out_]) ** 2).sum(1)
        near = far < best
        best[near] = far[near]
        w[out_[near]] = 0
        w[out_[near], i], w[out_[near], (i + 1) % 3] = 1 - t[near], t[near]
    p = np.einsum("ni,nij->nj", w, corners[k])
    n = unit(np.einsum("ni,nij->nj", w, normals[k]))
    kind = color[k]
    wall = kind == names.index("wall")
    sky = np.ones(len(p))
    sky[~wall] = open_sky(p[~wall], n[~wall], extra)
    flat_sign = np.isin(kind, [names.index(c) for c in ("pressed", "sign", "slot", "circle")])
    sky[flat_sign] = 1
    spread, weight = np.zeros((SIZE, SIZE)), np.zeros((SIZE, SIZE))
    free = ~wall & ~flat_sign
    spread[y[free], x[free]], weight[y[free], x[free]] = sky[free], 1
    spread, weight = (ndimage.gaussian_filter(a, 2.0) for a in (spread, weight))
    sky[free] = (spread / np.maximum(weight, 1e-6))[y[free], x[free]]
    shade = 0.30 + 0.70 * np.clip(sky * 1.06, 0, 1) ** 0.85
    base = np.array([COLORS[c] for c in names[:-1]] + [(40, 41, 43)], float)[kind]
    for signs_, around in (("sign", "key"), ("circle", "key"), ("pressed", "shoulder"), ("slot", "screw")):    # with soft borders
        share = covered(signs_)[:, None]
        m = np.isin(kind, [names.index(signs_), names.index(around)]) & ((share[:, 0] > 0) | (kind == names.index(signs_)))
        base[m] = np.array(COLORS[around]) * (1 - share[m]) + np.array(COLORS[signs_]) * share[m]
    far = np.clip(0.5 - below_rim(p) / 2.4, 0, 1)[:, None]      # the rolled edge takes its own shade little by little
    for shell_, edge in (("plate", "rim"), ("back", "back rim")):
        m = kind == names.index(edge)
        base[m] = np.array(COLORS[shell_]) * (1 - far[m]) + np.array(COLORS[edge]) * far[m]
    rng = np.random.default_rng(13)
    fine = ndimage.gaussian_filter(rng.standard_normal((SIZE, SIZE)), 0.7)[hit]
    rough = ndimage.gaussian_filter(rng.standard_normal((SIZE, SIZE)), 1.5)[hit]
    fine, rough = fine / fine.std(), rough / rough.std()
    look = np.ones(len(p))

    def on(*which):
        return np.isin(kind, [names.index(c) for c in which])

    look += np.where(on("plate", "back", "rim", "back rim", "key", "neck"), 0.012 * fine, 0)
    look += np.where(on("shoulder", "pressed"), 0.008 * fine, 0) + np.where(on("grip"), 0.012 * rough + 0.012 * fine, 0)
    m = on("grip")
    wide = np.bincount(piece[k][m], minlength=len(model.pieces))[piece[k]] > 20000      # not the slopes around the screws
    d, above = np.full(len(p), 9.0), np.zeros(len(p))
    d[m & wide], above[m & wide] = dots(p[m & wide], n[m & wide], q[m & wide] / scale, piece[k][m & wide])
    # a small dome, lit from above, with a dark foot
    look += 0.24 * np.clip(1.5 - np.hypot(d, 0.4 * (above - 0.05)) / 0.19, 0, 1) * (d < 1)
    look -= 0.17 * np.exp(-((d - 0.33) / 0.1) ** 2) * np.clip(0.55 - above / 0.5, 0, 1)
    seam = p[:, 1] - mold_depth(p)
    look += np.where(m, 0.07 * np.exp(-((seam - 0.28) / 0.12) ** 2) - 0.2 * np.exp(-(seam / 0.13) ** 2), 0)
    line = np.array(BACK_LINE, float)
    far = np.abs(np.abs(p[:, 0]) - np.interp(-p[:, 2], -line[:, 1], line[:, 0]))
    look += np.where(m & (n[:, 1] > 0.3) & (p[:, 2] > -33.5) & (far < 0.1), 0.10, 0)
    m = on("plate")
    d = np.min([np.hypot(p[m][:, 0] - x_, p[m][:, 2] - z_) for x_, z_ in STICKS.values()], 0)
    # the slope around each stick catches the light, and the plate before it lies in its shade
    look[m] += 0.17 * np.clip((WELL - 0.05 - d) / 0.35, 0, 1) - 0.07 * np.exp(-((d - WELL - 0.15) / 0.7) ** 2) * (d > WELL)
    m = on("cap")
    d = np.stack([np.hypot(p[m][:, 0] - x_, p[m][:, 2] - z_) for x_, z_ in STICKS.values()], 1).min(1)
    look[m] -= 0.3 * np.exp(-(cKDTree(cap_line()[1]).query(np.c_[d, p[m][:, 1]])[0] / 0.075) ** 2)
    m = on("ring")
    d = np.min([np.hypot(p[m][:, 0] - x_, p[m][:, 2] - z_) for x_, z_ in STICKS.values()], 0)
    look[m] += 0.7 * np.exp(-((d - 9.85) / 0.16) ** 2)
    m = on("shoulder") & (p[:, 1] < -4.3) & (n[:, 2] > 0.4)     # the ridge of L and R
    look[m] += 0.12 * np.exp(-((p[m][:, 1] - table(L_CREASE, np.abs(p[m][:, 0]))) / 0.28) ** 2)
    beside = np.sign(p[:, 0]) * n[:, 0]
    m = on("shoulder") & (np.abs(n[:, 2]) < 0.9) & (beside < -0.1) & (np.abs(p[:, 0]) < 40)      # the sides of the keys toward the black piece
    d = np.where(p[m][:, 1] < -3, l_top(p[m]), zl_top(p[m])) - p[m][:, 2]
    full = np.clip((40 - np.abs(p[m][:, 0])) / 4, 0, 1) * np.clip((-beside[m] - 0.1) / 0.5, 0, 1)
    look[m] *= 1 - 0.68 * full * (1 - np.exp(-np.maximum(d - 0.15, 0) / 0.8))
    m = on("strip") & (p[:, 1] > -0.4) & (np.abs(p[:, 0]) < side_of_top(p[:, 1]) + 1.2) & (p[:, 2] < 48)       # the floor between them
    look[m] *= 0.45
    m = on("top") & (p[:, 1] > 11)      # its glossy back edge
    d = inside(inner_line().buffer(-0.3), p[m][:, :2])
    look[m] += 0.9 * np.exp(-((d - 0.17) / 0.12) ** 2)
    m = on("window")
    d = inside(WINDOW_FLAT, p[m][:, :2])
    look[m] += 0.35 * np.clip((-d - 0.15) / 0.2, 0, 1) - 0.45 * np.exp(-(d / 0.17) ** 2)
    # what shows through the clear shell
    for side, which in ((through.front, ("plate", "rim")), (through.back, ("back", "back rim"))):
        m = on(*which)
        look[m] *= side(p[m][:, 0], p[m][:, 2])
    image = np.zeros((SIZE, SIZE, 3))
    out = base * (shade * look)[:, None]
    # walls run from the light at their edge into the dark
    lowest = flat[:, :, 1].max(1)
    image[hit] = out
    if wall.any():
        at = np.zeros((SIZE, SIZE), bool)
        at[y[wall], x[wall]] = True
        part, count = ndimage.label(at, np.ones((3, 3)))
        for i, where in enumerate(ndimage.find_objects(part)):
            h = where[0].stop - where[0].start
            t = np.clip((np.arange(h) + 0.5) / h, 0, 1)[:, None, None]
            strip = np.array(COLORS["dark"], float) + (np.array((46, 47, 49), float) - COLORS["dark"]) * (1 - t) ** 2.2
            image[where] = np.where((part[where] == i + 1)[..., None], strip, image[where])
    far, (iy, ix) = ndimage.distance_transform_edt(~hit, return_indices=True)
    edge = (far > 0) & (far < 5)
    image[edge] = image[iy[edge], ix[edge]]
    image[far >= 5] = (40, 41, 42)
    return Image.fromarray(np.clip(image + 0.5, 0, 255).astype(np.uint8)), sky


# ----------------------------------------------------------------------
#  Writing
# ----------------------------------------------------------------------

def save(folder, name, m):
    """One part. Only what is painted from the picture has places in it."""
    m = weld(m)
    kinds = [("v", m.v, 4), ("vn", m.n, 4)] + ([("vt", m.uv, 5)] if m.uv is not None else [])
    lists, at = {}, {}
    for key_, values, digits in kinds:
        lists[key_], k = np.unique(np.round(values, digits) + 0.0, axis=0, return_inverse=True)
        at[key_] = np.ravel(k)[m.t] + 1
    ok = (at["v"][:, 0] != at["v"][:, 1]) & (at["v"][:, 1] != at["v"][:, 2]) & (at["v"][:, 0] != at["v"][:, 2])
    with open(os.path.join(folder, name + ".obj"), "w", encoding="utf-8", newline="\n") as fh:
        fh.write(f"# {name}\n# Switch Pro Controller, by tools/switch_pro_model.py\no {name}\n")
        for key_, digits in (("v", 4), ("vt", 5), ("vn", 4)):
            for row in lists.get(key_, ()):
                fh.write(key_ + " " + " ".join(f"{x:.{digits}f}" for x in row) + "\n")
        for v, t, n in zip(at["v"][ok], at.get("vt", at["v"])[ok], at["vn"][ok]):
            fh.write("f " + " ".join(f"{a}/{b}/{c}" if "vt" in at else f"{a}//{c}" for a, b, c in zip(v, t, n)) + "\n")
    return int(ok.sum())


def main():
    folder = sys.argv[1] if len(sys.argv) > 1 else MODELS
    os.makedirs(folder, exist_ok=True)
    body, model = Body(), Model()
    front, back = shell(model, body)
    keys(model)
    pad(model)
    shoulders(model)
    top_piece(model)
    window(model, body)
    sticks(model)
    dark_body(model, body)
    prints(model, front, back)
    scale = layout(model)
    dark = model.plain["InnerLiner"]
    a, b, c = (dark.v[dark.t[:, i]] for i in range(3))
    inner = np.concatenate([a + (b - a) * i / 12 + (c - a) * j / 12 for i in range(13) for j in range(13 - i)])
    picture, _ = painted(model, scale, inner)
    picture.save(os.path.join(folder, ATLAS), quality=93, subsampling=0)
    parts = {}
    for part, meshes in model.pieces:
        parts.setdefault(part, []).extend(m for m, _ in meshes)
    count = {name: save(folder, name, join(m)) for name, m in parts.items()}
    for m in model.plain.values():
        m.uv = None
    count |= {name: save(folder, name, m) for name, m in model.plain.items()}
    print(f"{len(count)} parts, {sum(count.values())} triangles, {scale:.2f} texels a millimeter, in {folder}")
    print(", ".join(f"{k} {v}" for k, v in sorted(count.items(), key=lambda kv: -kv[1])))


if __name__ == "__main__":
    main()
