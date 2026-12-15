"""Generate the original compass/planet app icon using only Python's standard library."""
from pathlib import Path
import math
import struct
import zlib

SIZE = 256
SAMPLES = 3
POLYGON = [(63, 174), (125, 49), (194, 174), (129, 139)]

def inside(x, y):
    hit = False
    last = POLYGON[-1]
    for point in POLYGON:
        x1, y1 = last
        x2, y2 = point
        if (y1 > y) != (y2 > y) and x < (x2-x1)*(y-y1)/(y2-y1)+x1:
            hit = not hit
        last = point
    return hit

def pixel(x, y):
    dx = max(43-x, 0, x-213)
    dy = max(43-y, 0, y-213)
    if dx*dx + dy*dy > 43*43:
        return (0, 0, 0, 0)
    color = (21, 37, 48, 255)
    if 79 <= math.hypot(x-128, y-128) <= 89 or inside(x, y):
        color = (118, 222, 206, 255)
    return color

raw = bytearray()
for y in range(SIZE):
    raw.append(0)
    for x in range(SIZE):
        samples = [pixel(x+(sx+.5)/SAMPLES, y+(sy+.5)/SAMPLES) for sy in range(SAMPLES) for sx in range(SAMPLES)]
        raw.extend(round(sum(p[c] for p in samples)/len(samples)) for c in range(4))

def chunk(tag, data):
    return struct.pack('>I', len(data)) + tag + data + struct.pack('>I', zlib.crc32(tag + data))

png = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', SIZE, SIZE, 8, 6, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(raw, 9)) + chunk(b'IEND', b'')
icon = struct.pack('<HHH', 0, 1, 1) + struct.pack('<BBBBHHII', 0, 0, 0, 0, 1, 32, len(png), 22) + png
target = Path(__file__).resolve().parents[1] / 'App' / 'Assets' / 'RimLaunch.ico'
target.parent.mkdir(parents=True, exist_ok=True)
target.write_bytes(icon)
print(target)
