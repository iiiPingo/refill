"""Writes refill.ico from the picked logo (F Folder fill): 16..256 (32-bit DIB below 256, PNG at 256).
python make_ico.py <fonts_dir_unused> ../src/refill.ico"""
import io, os, struct, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from refill_logos import tile, glyph_folder_fill

A, B = '#5C3208', '#E8B84A'
sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
entries = []
for s in sizes:
    im = tile(s, A, B, glyph_folder_fill).convert('RGBA')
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
dst = sys.argv[2] if len(sys.argv) > 2 else 'refill.ico'
open(dst, 'wb').write(out.getvalue())
tile(256, A, B, glyph_folder_fill).save(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'logo256.png'))
print('ok', len(out.getvalue()))
