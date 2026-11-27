"""Refill logo options: family squircle tile (radius 0.24), diagonal gradient, white glyph, 8x supersampled.
python refill_logos.py <fonts_dir> sheet.png"""
import math, os, sys
import numpy as np
from PIL import Image, ImageDraw, ImageFont

SS = 8
FONTS = sys.argv[1] if len(sys.argv) > 1 else '.'

def hexc(h):
    h = h.lstrip('#'); return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4))

def gradient(n, a, b):
    a, b = np.array(hexc(a), float), np.array(hexc(b), float)
    y, x = np.mgrid[0:n, 0:n]
    t = ((x + y) / (2.0 * (n - 1)))[..., None]
    rgb = a * (1 - t) + b * t
    return Image.fromarray(np.concatenate([rgb, np.full((n, n, 1), 255.0)], 2).astype(np.uint8), 'RGBA')

def disc(d, cx, cy, r, fill=255):
    d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=fill)

def arc_band(d, cx, cy, r_out, r_in, a0, a1, fill=255):
    pts = []
    for i in range(161):
        t = math.radians(a0 + (a1 - a0) * i / 160); pts.append((cx + math.cos(t) * r_out, cy + math.sin(t) * r_out))
    for i in range(160, -1, -1):
        t = math.radians(a0 + (a1 - a0) * i / 160); pts.append((cx + math.cos(t) * r_in, cy + math.sin(t) * r_in))
    d.polygon(pts, fill=fill)

def tumbler(d, n, x0, x1, top, bottom, taper, wall, fill_to, small):
    """glass outline (open top) with liquid up to fill_to"""
    P = lambda u, v: (u * n, v * n)
    outer = [P(x0, top), P(x1, top), P(x1 - taper, bottom), P(x0 + taper, bottom)]
    d.polygon(outer, fill=255)
    w = wall
    tb = taper * (1 - w / (bottom - top))
    inner = [P(x0 + w, top - 0.01), P(x1 - w, top - 0.01), P(x1 - taper - w * 0.6, bottom - w * 1.3), P(x0 + taper + w * 0.6, bottom - w * 1.3)]
    d.polygon(inner, fill=0)
    # liquid
    f = (fill_to - top) / (bottom - top)
    lx0 = x0 + w + (taper) * f; lx1 = x1 - w - taper * f
    d.polygon([P(lx0 + 0.012, fill_to), P(lx1 - 0.012, fill_to), P(x1 - taper - w * 0.6 - 0.012, bottom - w * 1.3 - 0.012),
               P(x0 + taper + w * 0.6 + 0.012, bottom - w * 1.3 - 0.012)], fill=255)

# ---------------------------------------------------------------- A: Pour-in (a stream refilling the glass)
def glyph_pour(n, small=False):
    m = Image.new('L', (n, n), 0); d = ImageDraw.Draw(m)
    P = lambda u, v: (u * n, v * n)
    wall = 0.06 if small else 0.045
    tumbler(d, n, 0.27, 0.73, 0.40, 0.84, 0.05, wall, 0.60, small)
    sw = 0.085 if small else 0.06
    # stream falling from top into the liquid, with a rounded spout lip at the top
    d.rounded_rectangle([*P(0.5 - sw / 2, 0.10), *P(0.5 + sw / 2, 0.62)], radius=sw * n / 2, fill=255)
    return m

# ---------------------------------------------------------------- B: Refill loop (glass inside a circular refresh arrow)
def glyph_loop(n, small=False):
    m = Image.new('L', (n, n), 0); d = ImageDraw.Draw(m)
    P = lambda u, v: (u * n, v * n)
    cx, cy = 0.5 * n, 0.52 * n
    ro, ri = (0.37, 0.29) if small else (0.37, 0.31)
    arc_band(d, cx, cy, ro * n, ri * n, -60, 230)
    # arrow head at the -60 deg end, pointing clockwise
    a = math.radians(-60); rm = (ro + ri) / 2 * n
    tip_len = (0.15 if small else 0.13) * n; half = (0.11 if small else 0.095) * n
    bx, by = cx + math.cos(a) * rm, cy + math.sin(a) * rm
    tx, ty = -math.sin(a), math.cos(a)          # tangent (clockwise direction)
    nx, ny = math.cos(a), math.sin(a)
    d.polygon([(bx + nx * half, by + ny * half), (bx - nx * half, by - ny * half), (bx + tx * tip_len * -1 + 0, by + ty * tip_len * -1)], fill=255)
    tumbler(d, n, 0.37, 0.63, 0.36, 0.70, 0.03, 0.05 if small else 0.038, 0.50, small)
    return m

# ---------------------------------------------------------------- C: Layered glass (three sorted layers + a drop going in)
def glyph_layers(n, small=False):
    m = Image.new('L', (n, n), 0); d = ImageDraw.Draw(m)
    P = lambda u, v: (u * n, v * n)
    wall = 0.06 if small else 0.045
    x0, x1, top, bottom, taper = 0.25, 0.75, 0.36, 0.86, 0.06
    tumbler(d, n, x0, x1, top, bottom, taper, wall, 0.50, small)
    # cut two gaps into the liquid = three layers
    gap = 0.04 if small else 0.028
    for y in ((0.615, 0.735) if not small else (0.66,)):
        d.rectangle([*P(0.2, y), *P(0.8, y + gap)], fill=0)
    # drop above the glass
    cx, cy, r = 0.5, 0.21, (0.075 if small else 0.06)
    disc(d, cx * n, cy * n, r * n)
    d.polygon([P(cx - r * 0.97, cy - r * 0.25), P(cx + r * 0.97, cy - r * 0.25), P(cx, cy - r * 2.3)], fill=255)
    return m

# ---------------------------------------------------------------- round 2: folder style
def folder(d, n, x0, y0, x1, y1, tab_w, tab_h, r, small):
    """folder: back panel with a tab on the left, front panel slightly lower"""
    P = lambda u, v: (u * n, v * n)
    d.rounded_rectangle([*P(x0, y0), *P(x0 + tab_w, y0 + tab_h * 2)], radius=r * n, fill=255)   # tab
    d.polygon([P(x0 + tab_w - 0.02, y0), P(x0 + tab_w + 0.06, y0 + tab_h), P(x0 + tab_w - 0.02, y0 + tab_h)], fill=255)
    d.rounded_rectangle([*P(x0, y0 + tab_h), *P(x1, y1)], radius=r * n, fill=255)              # body

def glyph_folder_glass(n, small=False):
    """F1: folder with a glass cut out of its front, liquid in the glass"""
    m = Image.new('L', (n, n), 0); d = ImageDraw.Draw(m)
    P = lambda u, v: (u * n, v * n)
    folder(d, n, 0.16, 0.22, 0.84, 0.80, 0.26, 0.07, 0.05, small)
    # glass cut out (open top), then liquid put back in
    gx0, gx1, gt, gb, tp = (0.39, 0.61, 0.37, 0.70, 0.03) if not small else (0.37, 0.63, 0.36, 0.71, 0.035)
    d.polygon([P(gx0, gt), P(gx1, gt), P(gx1 - tp, gb), P(gx0 + tp, gb)], fill=0)
    w = 0.035 if not small else 0.05
    lt = gt + (gb - gt) * 0.42
    f = (lt - gt) / (gb - gt)
    d.polygon([P(gx0 + w + tp * f, lt), P(gx1 - w - tp * f, lt), P(gx1 - tp - w * 0.7, gb - w), P(gx0 + tp + w * 0.7, gb - w)], fill=255)
    return m

def glyph_folder_drop(n, small=False):
    """F2: a drop falling into an open folder"""
    m = Image.new('L', (n, n), 0); d = ImageDraw.Draw(m)
    P = lambda u, v: (u * n, v * n)
    # back panel + tab
    folder(d, n, 0.15, 0.36, 0.85, 0.84, 0.26, 0.07, 0.05, small)
    # gap line between back and the tilted front panel
    g = 0.035 if small else 0.025
    d.polygon([P(0.15, 0.53 - g), P(0.85, 0.53 - g), P(0.85, 0.53), P(0.15, 0.53)], fill=0)
    # drop above, overlapping the opening
    cx, cy, r = 0.5, 0.30, (0.10 if small else 0.085)
    # cut a ring around the drop so it reads on top of the folder
    disc(d, cx * n, cy * n, (r + g) * n, 0)
    d.polygon([P(cx - (r + g) * 0.97, cy - r * 0.25), P(cx + (r + g) * 0.97, cy - r * 0.25), P(cx, cy - r * 2.3 - g * 1.6)], fill=0)
    disc(d, cx * n, cy * n, r * n)
    d.polygon([P(cx - r * 0.97, cy - r * 0.25), P(cx + r * 0.97, cy - r * 0.25), P(cx, cy - r * 2.3)], fill=255)
    return m

def glyph_folder_fill(n, small=False):
    """F3: the folder itself is the glass: outlined folder, filled about 60% with a wavy liquid line"""
    m = Image.new('L', (n, n), 0); d = ImageDraw.Draw(m)
    P = lambda u, v: (u * n, v * n)
    folder(d, n, 0.15, 0.20, 0.85, 0.82, 0.27, 0.07, 0.06, small)
    w = 0.065 if small else 0.05
    d.rounded_rectangle([*P(0.15 + w, 0.27 + w), *P(0.85 - w, 0.82 - w)], radius=0.03 * n, fill=0)   # hollow body
    # liquid with a gentle wave
    top = 0.50
    pts = []
    for i in range(41):
        u = 0.15 + w + (0.70 - 2 * w) * i / 40
        pts.append(P(u, top + (0.0 if small else 0.018) * math.sin(i / 40 * 2 * math.pi)))
    pts += [P(0.85 - w, 0.82 - w), P(0.15 + w, 0.82 - w)]
    gap = 0.03 if small else 0.022
    inner = [(x, y) for x, y in pts]
    d.polygon(inner, fill=255)
    d.rounded_rectangle([*P(0.15 + w, 0.82 - w - 0.001), *P(0.85 - w, 0.82 - w)], radius=0, fill=255)
    # small gap between liquid and walls so it reads as liquid inside
    d.rectangle([*P(0.15 + w, top - 0.03), *P(0.15 + w + gap, 0.82 - w)], fill=0)
    d.rectangle([*P(0.85 - w - gap, top - 0.03), *P(0.85 - w, 0.82 - w)], fill=0)
    d.rectangle([*P(0.15 + w, 0.82 - w - gap), *P(0.85 - w, 0.82 - w)], fill=0)
    return m

def tile(size, a, b, glyph):
    n = size * SS
    out = Image.new('RGBA', (n, n), (0, 0, 0, 0))
    mask = Image.new('L', (n, n), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, n - 1, n - 1], radius=0.24 * n, fill=255)
    out.paste(gradient(n, a, b), (0, 0), mask)
    out.paste(Image.new('RGBA', (n, n), (255, 255, 255, 255)), (0, 0), glyph(n, size < 40))
    return out.resize((size, size), Image.LANCZOS)

OPTIONS = [
    dict(key='A', name='Pour-in', sub='a stream refilling the glass', a='#7A3E0A', b='#F2C14E', glyph=glyph_pour),
    dict(key='B', name='Refill loop', sub='glass inside a refresh arrow', a='#6B2E0C', b='#F0A63A', glyph=glyph_loop),
    dict(key='C', name='Layers', sub='a drop going into sorted layers', a='#5C3208', b='#E8B84A', glyph=glyph_layers),
]
ROUND2 = [
    dict(key='D', name='Folder glass', sub='a glass cut into the folder', a='#7A3E0A', b='#F2C14E', glyph=glyph_folder_glass),
    dict(key='E', name='Folder drop', sub='a drop falling into a folder', a='#6B2E0C', b='#F0A63A', glyph=glyph_folder_drop),
    dict(key='F', name='Folder fill', sub='the folder is the glass, refilled', a='#5C3208', b='#E8B84A', glyph=glyph_folder_fill),
]
ACCENT = '#F2C14E'

def font(sz, bold=False):
    try: return ImageFont.truetype(os.path.join(FONTS, 'Lexend-Bold.ttf' if bold else 'Lexend-Medium.ttf'), sz)
    except Exception: return ImageFont.load_default()

def sheet(path, options=None):
    options = options or OPTIONS
    W, colw, H = 1260, 420, 640
    img = Image.new('RGBA', (W, H), (32, 32, 32, 255)); d = ImageDraw.Draw(img)
    for i, o in enumerate(options):
        x0 = i * colw
        if i: d.line([x0, 30, x0, H - 30], fill=(52, 52, 52), width=1)
        img.alpha_composite(tile(200, o['a'], o['b'], o['glyph']), (x0 + 110, 36))
        d.text((x0 + 210, 262), f"{o['key']}  ·  {o['name']}", font=font(24, True), fill=(242, 242, 242), anchor='mm')
        d.text((x0 + 210, 292), o['sub'], font=font(14), fill=(170, 170, 170), anchor='mm')
        xx = x0 + 60
        for s in (64, 32, 24, 16):
            img.alpha_composite(tile(s, o['a'], o['b'], o['glyph']), (xx, 326 + (64 - s) // 2)); xx += s + 24
        d.text((xx + 4, 358), 'exe / taskbar', font=font(12), fill=(120, 120, 120), anchor='lm')
        z = tile(16, o['a'], o['b'], o['glyph']).resize((64, 64), Image.NEAREST)
        img.alpha_composite(z, (x0 + 40, 410))
        d.text((x0 + 40, 480), '16 px zoomed', font=font(11), fill=(120, 120, 120))
        # nav header sample (176 px nav, Minibar style)
        nx = x0 + 130
        d.rounded_rectangle([nx, 410, nx + 176, 470], radius=6, fill=(27, 27, 27))
        img.alpha_composite(tile(28, o['a'], o['b'], o['glyph']), (nx + 14, 426))
        d.text((nx + 52, 440), 'Refill', font=font(18, True), fill=(242, 242, 242), anchor='lm')
        # popup sample
        px, py = x0 + 40, 516
        d.rounded_rectangle([px, py, px + 340, py + 64], radius=8, fill=(45, 45, 45), outline=(62, 62, 62))
        img.alpha_composite(tile(24, o['a'], o['b'], o['glyph']), (px + 14, py + 20))
        d.text((px + 50, py + 24), 'Moved logo.png to Logos', font=font(14), fill=(242, 242, 242), anchor='lm')
        d.text((px + 50, py + 44), 'Logos & Icons', font=font(11), fill=(170, 170, 170), anchor='lm')
        d.rounded_rectangle([px + 262, py + 18, px + 326, py + 46], radius=6, fill=hexc(ACCENT))
        d.text((px + 294, py + 32), 'Undo', font=font(13, True), fill=(20, 20, 20), anchor='mm')
    img.save(path)

if __name__ == '__main__':
    out = sys.argv[2] if len(sys.argv) > 2 else 'refill_logo_options.png'
    sheet(out, ROUND2 if len(sys.argv) > 3 and sys.argv[3] == '2' else OPTIONS)
