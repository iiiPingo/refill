"""Draws the Refill logo (folder cup: white tab, gold cup on a black tile) and writes src/refill.ico
(16..256, 32-bit DIB below 256, PNG at 256), docs/logo.png and logo/logo256.png.
python logo/make_ico.py   (needs Pillow). Theme.cs draws the same shapes in code."""
import io, os, struct
from PIL import Image, ImageDraw

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..')
TILE, TAB, CUP = (0x11, 0x11, 0x11, 255), (255, 255, 255, 255), (0xF7, 0xC9, 0x48, 255)

# the mark on a 100-unit square, as ('L', point) and ('Q', control, point) steps
TAB_PATH = [(10.5, 16), ('Q', (10, 8), (18, 8)), ('L', (41, 8)), ('Q', (46, 8), (48.5, 12)), ('L', (52, 18)), ('L', (84, 18)),
            ('Q', (91.5, 18), (91, 25)), ('L', (90, 35)), ('Q', (75, 42), (60, 36)), ('Q', (38, 27), (13, 37))]
CUP_PATH = [(14.2, 47), ('Q', (38, 37), (57, 45)), ('Q', (74, 52), (88.7, 46)), ('L', (83, 88)), ('Q', (82, 95), (75, 95)),
            ('L', (28, 95)), ('Q', (21, 95), (20, 88))]

def points(path):
    pts = [path[0]]
    for step in path[1:]:
        if step[0] == 'L':
            pts.append(step[1])
        else:
            (x0, y0), (cx, cy), (x1, y1) = pts[-1], step[1], step[2]
            for i in range(1, 25):
                t = i / 24.0
                pts.append(((1 - t) ** 2 * x0 + 2 * (1 - t) * t * cx + t * t * x1, (1 - t) ** 2 * y0 + 2 * (1 - t) * t * cy + t * t * y1))
    return pts

def logo(size):
    n = size * 8
    im = Image.new('RGBA', (n, n), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    d.rounded_rectangle([0, 0, n - 1, n - 1], radius=n * 0.24, fill=TILE)
    # small sizes: a bigger mark so it stays clear in the title bar and the tray
    dx, dy, k = (8, 7, .83) if size <= 24 else (17, 16, .66)
    for path, colour in ((TAB_PATH, TAB), (CUP_PATH, CUP)):
        d.polygon([((dx + x * k) * n / 100, (dy + y * k) * n / 100) for x, y in points(path)], fill=colour)
    return im.resize((size, size), Image.LANCZOS)

entries = []
for s in [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]:
    im = logo(s)
    if s >= 256:
        b = io.BytesIO(); im.save(b, 'PNG'); data = b.getvalue()
    else:
        px = im.tobytes('raw', 'BGRA')
        rows = [px[y * s * 4:(y + 1) * s * 4] for y in range(s)][::-1]
        mask_row = ((s + 31) // 32) * 4
        hdr = struct.pack('<IiiHHIIiiII', 40, s, s * 2, 1, 32, 0, s * s * 4 + mask_row * s, 0, 0, 0, 0)
        data = hdr + b''.join(rows) + b'\x00' * (mask_row * s)
    entries.append((s, data))
out = io.BytesIO()
out.write(struct.pack('<HHH', 0, 1, len(entries)))
off = 6 + 16 * len(entries)
for s, d in entries:
    out.write(struct.pack('<BBBBHHII', s % 256, s % 256, 0, 0, 1, 32, len(d), off)); off += len(d)
for s, d in entries:
    out.write(d)
open(os.path.join(ROOT, 'src', 'refill.ico'), 'wb').write(out.getvalue())
logo(256).save(os.path.join(ROOT, 'logo', 'logo256.png'))
logo(256).save(os.path.join(ROOT, 'docs', 'logo.png'))
print('ok', len(out.getvalue()))
