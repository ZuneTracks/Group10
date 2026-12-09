"""Generates every tile, icon, store and splash image for Group10.

Run from the repository root:  python tools\\make_assets.py
Requires Pillow (pip install pillow). Output goes to Group10\\Assets.
"""
import math
import os
from PIL import Image, ImageDraw, ImageFont

BLUE = (0x14, 0x79, 0xB8, 255)
WHITE = (255, 255, 255, 255)
FONT = r"C:\Windows\Fonts\segoeuib.ttf"
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Group10", "Assets")
SS = 4  # supersampling factor for smooth edges

SCALES = [100, 125, 150, 200, 400]
TARGET_SIZES = [16, 24, 32, 48, 256]


def px(v):
    """Rounds half up, matching the sizes Windows requires (e.g. 71 at 150% = 107)."""
    return int(math.floor(v + 0.5))


def draw_mark(size, bubble, text):
    """Speech bubble with "10" inside, rendered into a size x size transparent square."""
    s = size * SS
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    left, top, right, bottom = s * 0.04, s * 0.06, s * 0.96, s * 0.78
    d.rounded_rectangle([left, top, right, bottom], radius=s * 0.2, fill=bubble)
    d.polygon([(s * 0.22, bottom - s * 0.05), (s * 0.46, bottom - s * 0.05), (s * 0.16, s * 0.97)], fill=bubble)
    font = ImageFont.truetype(FONT, int(s * 0.5))
    box = d.textbbox((0, 0), "10", font=font)
    tw, th = box[2] - box[0], box[3] - box[1]
    cx, cy = (left + right) / 2, (top + bottom) / 2
    d.text((cx - tw / 2 - box[0], cy - th / 2 - box[1]), "10", font=font, fill=text)
    return img.resize((size, size), Image.LANCZOS)


def canvas(w, h, mark_size, background=(0, 0, 0, 0), bubble=WHITE, text=BLUE):
    img = Image.new("RGBA", (w, h), background)
    m = draw_mark(max(1, int(mark_size)), bubble, text)
    img.alpha_composite(m, ((w - m.width) // 2, (h - m.height) // 2))
    return img


def save(img, name):
    img.save(os.path.join(OUT, name))
    return name


def main():
    os.makedirs(OUT, exist_ok=True)
    for f in os.listdir(OUT):
        if f.lower().endswith(".png"):
            os.remove(os.path.join(OUT, f))
    names = []
    for scale in SCALES:
        k = scale / 100.0
        sfx = ".scale-%d.png" % scale
        # Tiles are transparent and drawn on the manifest BackgroundColor plate.
        names.append(save(canvas(px(71 * k), px(71 * k), 71 * k * 0.6), "Square71x71Logo" + sfx))
        names.append(save(canvas(px(150 * k), px(150 * k), 150 * k * 0.5), "Square150x150Logo" + sfx))
        names.append(save(canvas(px(310 * k), px(150 * k), 150 * k * 0.5), "Wide310x150Logo" + sfx))
        names.append(save(canvas(px(310 * k), px(310 * k), 310 * k * 0.45), "Square310x310Logo" + sfx))
        names.append(save(canvas(px(44 * k), px(44 * k), 44 * k * 0.75), "Square44x44Logo" + sfx))
        # The store logo is shown without a plate, so it carries its own background.
        names.append(save(canvas(px(50 * k), px(50 * k), 50 * k * 0.7, background=BLUE), "StoreLogo" + sfx))
        names.append(save(canvas(px(620 * k), px(300 * k), 300 * k * 0.55), "SplashScreen" + sfx))
    for t in TARGET_SIZES:
        names.append(save(canvas(t, t, t * 0.9), "Square44x44Logo.targetsize-%d.png" % t))
        # Unplated icons sit on arbitrary backgrounds, so they use a blue bubble.
        names.append(save(canvas(t, t, t, bubble=BLUE, text=WHITE),
                          "Square44x44Logo.targetsize-%d_altform-unplated.png" % t))
    for n in sorted(names):
        print(n)


if __name__ == "__main__":
    main()
