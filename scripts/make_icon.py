#!/usr/bin/env python3
"""Generates Assets/app.png and Assets/app.ico - the GPUScout icon."""
from PIL import Image, ImageDraw

def rounded(draw, box, radius, fill, outline=None, width=1):
    draw.rounded_rectangle(box, radius=radius, fill=fill, outline=outline, width=width)

def make_icon(size: int) -> Image.Image:
    S = size
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # background rounded square (dark slate)
    pad = int(S * 0.04)
    rounded(d, [pad, pad, S - pad, S - pad], int(S * 0.18), (30, 32, 40, 255))

    # graphics card body (teal-green PCB)
    m = int(S * 0.16)
    card_top, card_bottom = int(S * 0.24), int(S * 0.72)
    rounded(d, [m, card_top, S - m, card_bottom], int(S * 0.07), (38, 160, 110, 255))

    # two fans
    r = int((card_bottom - card_top) * 0.30)
    cy = (card_top + card_bottom) // 2
    for cx in (int(m + (S - 2 * m) * 0.30), int(m + (S - 2 * m) * 0.70)):
        d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=(24, 26, 32, 255), outline=(190, 255, 220, 255), width=max(1, S // 128))
        # fan blades hint (cross)
        bl = int(r * 0.55)
        d.line([cx - bl, cy, cx + bl, cy], fill=(120, 200, 165, 255), width=max(1, S // 110))
        d.line([cx, cy - bl, cx, cy + bl], fill=(120, 200, 165, 255), width=max(1, S // 110))

    # gold PCIe fingers under the card
    fin = int(S * 0.075)
    fy1, fy2 = card_bottom + int(S * 0.02), card_bottom + int(S * 0.02) + fin
    n = 9
    w = (S - 2 * m) / n
    for i in range(n):
        x0 = m + int(i * w) + int(w * 0.18)
        x1 = m + int((i + 1) * w) - int(w * 0.18)
        d.rectangle([x0, fy1, x1, fy2], fill=(255, 191, 64, 255))

    # price tag ($ badge, bottom-right)
    br = int(S * 0.24)
    bx, by = S - int(S * 0.08) - br, S - int(S * 0.08) - br
    d.ellipse([bx, by, bx + 2 * br, by + 2 * br], fill=(79, 156, 249, 255), outline=(255, 255, 255, 235), width=max(1, S // 96))
    # draw $
    lw = max(2, int(S * 0.045))
    ccx, ccy = bx + br, by + br
    hh = int(br * 0.72)
    vv = int(br * 0.9)
    # S curve approximated with two arcs + vertical strokes
    d.line([ccx, ccy - vv, ccx, ccy + vv], fill=(255, 255, 255, 255), width=lw)
    d.arc([ccx - hh, ccy - int(vv * 1.05), ccx + hh, ccy + int(vv * 0.05)], 90, 300, fill=(255, 255, 255, 255), width=lw)
    d.arc([ccx - hh, ccy - int(vv * 0.05), ccx + hh, ccy + int(vv * 1.05)], 270, 480, fill=(255, 255, 255, 255), width=lw)
    return img

if __name__ == "__main__":
    import os
    out_dir = os.path.join(os.path.dirname(__file__), "..", "src", "GPUScout", "Assets")
    os.makedirs(out_dir, exist_ok=True)
    big = make_icon(256)
    big.save(os.path.join(out_dir, "app.png"))
    sizes = [(s, s) for s in (16, 24, 32, 48, 64, 128, 256)]
    big.save(os.path.join(out_dir, "app.ico"), sizes=sizes)
    print("icon written:", os.path.abspath(out_dir))
