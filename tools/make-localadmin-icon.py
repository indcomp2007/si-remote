#!/usr/bin/env python3
"""2.8: draws src/ClientSetup/Assets/localadmin.ico (SI Remote Local Admin) from admin.ico: the same picture in the Local Admin's green,
so the two admin programs are told apart at a glance. Run after tools/make-icons.py:  python3 tools/make-localadmin-icon.py"""
import colorsys, os
from PIL import Image
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
src = os.path.join(ROOT, "src", "ClientSetup", "Assets", "admin.ico")
dst = os.path.join(ROOT, "src", "ClientSetup", "Assets", "localadmin.ico")
ico = Image.open(src)
sizes = sorted(ico.info.get("sizes", {(256, 256)}))
frames = []
for size in sizes:
    ico.size = size
    im = ico.copy().convert("RGBA")
    px = im.load()
    for y in range(im.height):
        for x in range(im.width):
            r, g, b, a = px[x, y]
            if a == 0: continue
            hh, s, v = colorsys.rgb_to_hsv(r / 255, g / 255, b / 255)
            if s > 0.18 and 0.5 < hh < 0.75:          # the blues become the Local Admin's green-teal
                hh = (hh - 0.145) % 1.0
                r2, g2, b2 = colorsys.hsv_to_rgb(hh, s, v * 0.92)
                px[x, y] = (int(r2 * 255), int(g2 * 255), int(b2 * 255), a)
    frames.append(im)
frames[-1].save(dst, format="ICO", sizes=[f.size for f in frames], append_images=frames[:-1])
print("wrote", dst, [f.size for f in frames])
