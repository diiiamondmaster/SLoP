#!/usr/bin/env python3
"""Generates Assets/app.png and Assets/app.ico - the GPUScout icon.

v1.5.0: flat geometric mark (rounded tile + magnifier + rising price line)
that stays readable at 16px in the nav rail, instead of the detailed
graphics-card illustration that blurred into mush at small sizes.
"""
from PIL import Image, ImageDraw

def rounded(draw, box, radius, fill, outline=None, width=1):
    draw.rounded_rectangle(box, radius=radius, fill=fill, outline=outline, width=width)

def make_icon(size: int) -> Image.Image:
    S = size
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    # tile: deep slate with a blue accent ring
    pad = int(S * 0.03)
    radius = int(S * 0.22)
    rounded(d, [pad, pad, S - pad, S - pad], radius, (23, 25, 32, 255))
    rounded(d, [pad, pad, S - pad, S - pad], radius, None, (91, 157, 255, 255), max(2, S // 42))

    # magnifier lens (white ring, darker glass)
    cx, cy = int(S * 0.44), int(S * 0.42)
    r = int(S * 0.30)
    d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=(28, 43, 69, 255),
              outline=(237, 238, 242, 255), width=max(4, S // 13))

    # rising price line inside the lens (clipped to the glass)
    lens = Image.new("L", (S, S), 0)
    ld = ImageDraw.Draw(lens)
    ld.ellipse([cx - r + S // 18, cy - r + S // 18, cx + r - S // 18, cy + r - S // 18], fill=255)
    line = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ldraw = ImageDraw.Draw(line)
    w = max(4, S // 20)
    x0, y0 = cx - int(r * 0.62), cy + int(r * 0.42)
    x1, y1 = cx - int(r * 0.08), cy - int(r * 0.18)
    x2, y2 = cx + int(r * 0.30), cy + int(r * 0.10)
    x3, y3 = cx + int(r * 0.66), cy - int(r * 0.52)
    ldraw.line([x0, y0, x1, y1], fill=(74, 222, 128, 255), width=w)
    ldraw.line([x1, y1, x2, y2], fill=(74, 222, 128, 255), width=w)
    ldraw.line([x2, y2, x3, y3], fill=(74, 222, 128, 255), width=w)
    # endpoint dot + tiny arrow head
    ar = max(2, S // 60)
    ldraw.ellipse([x3 - ar, y3 - ar, x3 + ar, y3 + ar], fill=(74, 222, 128, 255))
    ah = int(r * 0.22)
    ldraw.line([x3, y3, x3 - ah, y3 + ah // 3], fill=(74, 222, 128, 255), width=max(2, w // 2))
    ldraw.line([x3, y3, x3 - ah // 3, y3 + ah], fill=(74, 222, 128, 255), width=max(2, w // 2))
    img.paste(line, (0, 0), Image.composite(line, Image.new("RGBA", (S, S), (0, 0, 0, 0)), lens))

    # magnifier handle (45 degrees, white, from lens edge toward bottom-right)
    hw = max(5, S // 11)
    hx0 = cx + int(r * 0.72)
    hy0 = cy + int(r * 0.72)
    hx1 = int(S * 0.88)
    hy1 = int(S * 0.88)
    d.line([hx0, hy0, hx1, hy1], fill=(237, 238, 242, 255), width=hw)
    d.ellipse([hx1 - hw // 2, hy1 - hw // 2, hx1 + hw // 2, hy1 + hw // 2], fill=(237, 238, 242, 255))

    return img

def make_icon_small(size: int) -> Image.Image:
    """16-24px variant: just the tile, ring and handle - the price line turns to
    noise at that scale, and a bolder ring reads better than the full mark."""
    S = size
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    pad = int(S * 0.02)
    d.rounded_rectangle([pad, pad, S - pad, S - pad], radius=int(S * 0.24),
                        fill=(23, 25, 32, 255))
    cx, cy = int(S * 0.42), int(S * 0.40)
    r = int(S * 0.26)
    w = max(2, S // 7)
    d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=(28, 43, 69, 255),
              outline=(237, 238, 242, 255), width=w)
    hw = max(2, S // 6)
    d.line([cx + int(r * 0.74), cy + int(r * 0.74), int(S * 0.90), int(S * 0.90)],
           fill=(237, 238, 242, 255), width=hw)
    d.ellipse([int(S * 0.90) - hw // 2, int(S * 0.90) - hw // 2,
               int(S * 0.90) + hw // 2, int(S * 0.90) + hw // 2], fill=(237, 238, 242, 255))
    return img

def main():
    icon = make_icon(256)
    icon.save("src/GPUScout/Assets/app.png")
    icon.save("src/GPUScout/Assets/app-embed.png")
    icon.resize((48, 48), Image.LANCZOS).save(
        "src/GPUScout/Assets/app.ico",
        format="ICO",
        sizes=[(48, 48)],
        append_images=[make_icon_small(32), make_icon_small(24), make_icon_small(16)])
    print("wrote app.png / app-embed.png / app.ico")

    # small-size preview strip for quick eyeballing
    strip = Image.new("RGBA", (16 * 12 + 4 * 5, 48), (0, 0, 0, 0))
    for i, sz in enumerate((16, 20, 24, 32, 48)):
        small = icon.resize((sz, sz), Image.LANCZOS)
        strip.paste(small, (i * 64, (48 - sz) // 2), small)
    strip.save("/tmp/icon_strip.png")
    print("preview: /tmp/icon_strip.png")

if __name__ == "__main__":
    main()
