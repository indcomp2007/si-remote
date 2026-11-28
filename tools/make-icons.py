#!/usr/bin/env python3
"""Draws the SI Remote program icons (User, Admin and Server) with Pillow.

Output (committed):  src/ClientSetup/Assets/user.ico, admin.ico   (16,24,32,48,64,128,256)
                     src/ServerSetup/Assets/server.ico             (2.3: the server program and its desktop shortcut)
                     docs/icon-user.png, docs/icon-admin.png, docs/icon-server.png   (256 px previews)
Run:  python3 tools/make-icons.py
Every size is drawn on its own at 8x and scaled down (not shrunk from the 256 one), so the small sizes stay crisp;
at 32 px and below the glyph is simplified (heavier strokes, bigger badge).
"""
import os
import sys
from PIL import Image, ImageDraw, ImageFilter, ImageChops

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ASSETS = os.path.join(ROOT, "src", "ClientSetup", "Assets")
SERVER_ASSETS = os.path.join(ROOT, "src", "ServerSetup", "Assets")
DOCS = os.path.join(ROOT, "docs")
SIZES = [16, 24, 32, 48, 64, 128, 256]


def lerp(a, b, t):
    return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(len(a)))


def vgradient(size, top, bottom):
    """Vertical gradient image (RGBA)."""
    w, h = size
    col = Image.new("RGBA", (1, h))
    px = col.load()
    for y in range(h):
        px[0, y] = lerp(top, bottom, y / max(1, h - 1)) + (255,)
    return col.resize((w, h))


def rounded_mask(size, box, radius):
    m = Image.new("L", size, 0)
    ImageDraw.Draw(m).rounded_rectangle(box, radius=radius, fill=255)
    return m


def paste_gradient(img, box, radius, top, bottom):
    m = rounded_mask(img.size, box, radius)
    img.paste(vgradient(img.size, top, bottom), (0, 0), m)
    return m


def shadow(img, mask, offset, blur, alpha):
    """Soft drop shadow of the given mask."""
    sh = Image.new("RGBA", img.size, (0, 0, 0, 0))
    black = Image.new("RGBA", img.size, (0, 10, 40, alpha))
    moved = ImageChops.offset(mask, 0, offset)
    sh.paste(black, (0, 0), moved)
    sh = sh.filter(ImageFilter.GaussianBlur(blur))
    img.alpha_composite(sh)


def shield_points(cx, cy, w, h, n=40):
    """Outline of a shield: flat top with small shoulders, curving down to a point."""
    pts = []
    top = cy - h / 2
    left, right = cx - w / 2, cx + w / 2
    # top edge with a slight dip in the middle
    pts += [(left, top + h * 0.10), (cx - w * 0.22, top + h * 0.05), (cx, top), (cx + w * 0.22, top + h * 0.05), (right, top + h * 0.10)]
    # right side down to the tip (quadratic curve)
    p0, p1, p2 = (right, top + h * 0.10), (right, top + h * 0.72), (cx, top + h)
    for i in range(1, n + 1):
        t = i / n
        x = (1 - t) ** 2 * p0[0] + 2 * (1 - t) * t * p1[0] + t * t * p2[0]
        y = (1 - t) ** 2 * p0[1] + 2 * (1 - t) * t * p1[1] + t * t * p2[1]
        pts.append((x, y))
    # left side back up
    p0, p1, p2 = (cx, top + h), (left, top + h * 0.72), (left, top + h * 0.10)
    for i in range(1, n + 1):
        t = i / n
        x = (1 - t) ** 2 * p0[0] + 2 * (1 - t) * t * p1[0] + t * t * p2[0]
        y = (1 - t) ** 2 * p0[1] + 2 * (1 - t) * t * p1[1] + t * t * p2[1]
        pts.append((x, y))
    return pts


def draw_icon(px, kind):
    """Draws one icon at px x px (already the supersampled size) and returns it."""
    S = px
    small = (S // SS) <= 32
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    if kind == "user":
        top, bottom = (0x4F, 0x8F, 0xF7), (0x1B, 0x4B, 0xC4)
        screen_top, screen_bot = (0x1E, 0x4F, 0xB8), (0x16, 0x3C, 0x93)
        ring = (0x25, 0x62, 0xDD)
    else:
        top, bottom = (0x25, 0x40, 0x6E), (0x0A, 0x17, 0x2E)
        screen_top, screen_bot = (0x1A, 0x31, 0x58), (0x10, 0x20, 0x3C)
        ring = (0x13, 0x25, 0x45)

    pad = S * (0.03 if small else 0.04)
    box = (pad, pad, S - pad, S - pad)
    radius = (S - 2 * pad) * 0.225
    tile = paste_gradient(img, box, radius, top, bottom)

    # soft light along the top edge of the tile
    hl = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    hd = ImageDraw.Draw(hl)
    hd.ellipse((-S * 0.2, -S * 0.75, S * 1.2, S * 0.38), fill=(255, 255, 255, 22))
    hl2 = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    hl2.paste(hl, (0, 0), tile)
    img.alpha_composite(hl2)

    # monitor
    if small:
        mx0, my0, mx1, my1 = 0.13, 0.17, 0.87, 0.64
        bez = 0.065
    else:
        mx0, my0, mx1, my1 = 0.16, 0.20, 0.84, 0.62
        bez = 0.052
    mon = (S * mx0, S * my0, S * mx1, S * my1)
    mr = S * 0.055
    body_mask = rounded_mask((S, S), mon, mr)
    shadow(img, body_mask, int(S * 0.025), S * 0.022, 90)
    d = ImageDraw.Draw(img)
    # stand: neck + base
    neck_w = S * 0.10
    cx = S * 0.5
    d.rectangle((cx - neck_w / 2, S * my1 - 1, cx + neck_w / 2, S * (my1 + 0.095)), fill=(255, 255, 255, 255))
    base_h = S * 0.045
    base_y = S * (my1 + 0.075)
    d.rounded_rectangle((cx - S * 0.18, base_y, cx + S * 0.18, base_y + base_h), radius=base_h / 2, fill=(255, 255, 255, 255))
    # bezel
    d.rounded_rectangle(mon, radius=mr, fill=(255, 255, 255, 255))
    # screen
    sb = (S * mx0 + S * bez, S * my0 + S * bez, S * mx1 - S * bez, S * my1 - S * bez)
    sr = mr * 0.55
    sm = rounded_mask((S, S), sb, sr)
    img.paste(vgradient((S, S), screen_top, screen_bot), (0, 0), sm)
    if not small:
        # a faint prompt on the screen: ">_"
        ds = ImageDraw.Draw(img)
        sw = S * 0.028
        c = (255, 255, 255, 215) if kind == "user" else (244, 196, 80, 235)
        sx0, sy0, sx1, sy1 = sb
        gx = sx0 + (sx1 - sx0) * 0.22
        gy = sy0 + (sy1 - sy0) * 0.50
        gh = (sy1 - sy0) * 0.17
        gw = (sx1 - sx0) * 0.12
        ds.line([(gx, gy - gh), (gx + gw, gy), (gx, gy + gh)], fill=c, width=int(sw), joint="curve")
        for p in ((gx, gy - gh), (gx + gw, gy), (gx, gy + gh)):
            ds.ellipse((p[0] - sw / 2, p[1] - sw / 2, p[0] + sw / 2, p[1] + sw / 2), fill=c)
        ly = gy + gh
        ds.rounded_rectangle((gx + gw * 1.45, ly - sw, gx + gw * 1.45 + (sx1 - sx0) * 0.20, ly), radius=sw / 2, fill=c)

    # badge (bottom right)
    bcx, bcy = (S * 0.755, S * 0.745) if kind == "user" else (S * 0.745, S * 0.725)
    if kind == "user":
        r = S * (0.15 if small else 0.125)
        ring_r = r + S * (0.035 if small else 0.030)
        d = ImageDraw.Draw(img)
        d.ellipse((bcx - ring_r, bcy - ring_r, bcx + ring_r, bcy + ring_r), fill=ring + (255,))
        gm = Image.new("L", (S, S), 0)
        ImageDraw.Draw(gm).ellipse((bcx - r, bcy - r, bcx + r, bcy + r), fill=255)
        img.paste(vgradient((S, S), (0x4A, 0xDE, 0x80), (0x16, 0xA3, 0x4A)), (0, 0), gm)
        # a white check inside the dot would be too small to read below 48 px: the plain green dot says "connected"
    else:
        w = S * (0.36 if small else 0.31)
        h = w * 1.14
        outline = shield_points(bcx, bcy, w + S * 0.06, h + S * 0.06)
        d = ImageDraw.Draw(img)
        d.polygon(outline, fill=ring + (255,))
        pts = shield_points(bcx, bcy, w, h)
        gm = Image.new("L", (S, S), 0)
        ImageDraw.Draw(gm).polygon(pts, fill=255)
        img.paste(vgradient((S, S), (0xFB, 0xD3, 0x5D), (0xD9, 0x92, 0x14)), (0, 0), gm)
        d = ImageDraw.Draw(img)
        lw = max(2, int(S * (0.040 if small else 0.034)))
        navy = (0x0F, 0x1E, 0x3A, 255)
        ck = [(bcx - w * 0.22, bcy - h * 0.02), (bcx - w * 0.05, bcy + h * 0.16), (bcx + w * 0.25, bcy - h * 0.16)]
        d.line(ck, fill=navy, width=lw, joint="curve")
        for p in (ck[0], ck[2]):
            d.ellipse((p[0] - lw / 2, p[1] - lw / 2, p[0] + lw / 2, p[1] + lw / 2), fill=navy)
    return img


def draw_server(px):
    """2.3: the server program's icon. A navy-green tile with a white server rack (three units) and a green status light on each;
    the rack reads as 'server' even at 16 px, where it is reduced to two heavier units."""
    S = px
    small = (S // SS) <= 32
    tiny = (S // SS) <= 16
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    top, bottom = (0x1C, 0x6E, 0x66), (0x0B, 0x2F, 0x44)   # navy-green: teal at the top into deep navy

    pad = S * (0.03 if small else 0.04)
    box = (pad, pad, S - pad, S - pad)
    radius = (S - 2 * pad) * 0.225
    tile = paste_gradient(img, box, radius, top, bottom)

    hl = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(hl).ellipse((-S * 0.2, -S * 0.75, S * 1.2, S * 0.38), fill=(255, 255, 255, 22))
    hl2 = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    hl2.paste(hl, (0, 0), tile)
    img.alpha_composite(hl2)

    # the rack: n units stacked, each a white rounded bar with a dark slot line and a green light at the right
    n = 2 if tiny else 3
    rx0, rx1 = (0.16, 0.84) if small else (0.20, 0.80)
    gap = S * (0.05 if small else 0.045)
    top_y = S * (0.19 if small else 0.21)
    bottom_y = S * (0.81 if small else 0.79)
    unit_h = (bottom_y - top_y - gap * (n - 1)) / n
    # soft shadow under the whole rack
    rack_mask = rounded_mask((S, S), (S * rx0, top_y, S * rx1, bottom_y), unit_h * 0.22)
    shadow(img, rack_mask, int(S * 0.025), S * 0.022, 80)
    d = ImageDraw.Draw(img)
    for i in range(n):
        y0 = top_y + i * (unit_h + gap)
        y1 = y0 + unit_h
        r = unit_h * 0.22
        d.rounded_rectangle((S * rx0, y0, S * rx1, y1), radius=r, fill=(255, 255, 255, 255))
        # ventilation slots at the left: two short dark lines (one when small)
        slot_c = (0x0E, 0x3A, 0x4A, 255)
        lw = max(2, int(unit_h * (0.16 if small else 0.11)))
        sx0 = S * rx0 + unit_h * 0.38
        sx1 = sx0 + (S * (rx1 - rx0)) * (0.34 if small else 0.40)
        if small:
            cy = (y0 + y1) / 2
            d.rounded_rectangle((sx0, cy - lw / 2, sx1, cy + lw / 2), radius=lw / 2, fill=slot_c)
        else:
            for k, f in enumerate((0.36, 0.64)):
                cy = y0 + unit_h * f
                d.rounded_rectangle((sx0, cy - lw / 2, sx1, cy + lw / 2), radius=lw / 2, fill=slot_c)
        # status light at the right end
        lr = unit_h * (0.19 if small else 0.15)
        lcx = S * rx1 - unit_h * 0.42
        lcy = (y0 + y1) / 2
        d.ellipse((lcx - lr * 1.45, lcy - lr * 1.45, lcx + lr * 1.45, lcy + lr * 1.45), fill=(0x0E, 0x3A, 0x4A, 255))
        gm = Image.new("L", (S, S), 0)
        ImageDraw.Draw(gm).ellipse((lcx - lr, lcy - lr, lcx + lr, lcy + lr), fill=255)
        img.paste(vgradient((S, S), (0x5F, 0xE8, 0x8E), (0x1E, 0xA8, 0x52)), (0, 0), gm)
        d = ImageDraw.Draw(img)
    return img


SS = 8


def render(kind, size):
    big = draw_server(size * SS) if kind == "server" else draw_icon(size * SS, kind)
    return big.resize((size, size), Image.LANCZOS)


def main():
    os.makedirs(ASSETS, exist_ok=True)
    os.makedirs(SERVER_ASSETS, exist_ok=True)
    os.makedirs(DOCS, exist_ok=True)
    for kind in ("user", "admin", "server"):
        imgs = {s: render(kind, s) for s in SIZES}
        imgs[256].save(os.path.join(DOCS, f"icon-{kind}.png"))
        ico = os.path.join(SERVER_ASSETS if kind == "server" else ASSETS, f"{kind}.ico")
        # Pillow writes every size listed in `sizes` from the base image only when it is the largest: give the 256 one and the list,
        # but with append_images so each size keeps its own hand-scaled picture.
        base = imgs[256]
        others = [imgs[s] for s in SIZES if s != 256]
        base.save(ico, format="ICO", sizes=[(s, s) for s in SIZES], append_images=others)
        print("wrote", ico)
        # contact sheet for looking at the small sizes
        sheet = Image.new("RGBA", (sum(SIZES) + 20 * (len(SIZES) + 1), 256 + 40), (240, 242, 246, 255))
        x = 20
        for s in SIZES:
            sheet.alpha_composite(imgs[s], (x, 20))
            x += s + 20
        zoom = sheet.resize((sheet.width * 2, sheet.height * 2), Image.NEAREST)
        zoom.save(os.path.join("/tmp" if len(sys.argv) < 2 else sys.argv[1], f"sheet-{kind}.png"))


if __name__ == "__main__":
    main()
