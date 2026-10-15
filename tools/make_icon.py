"""Build src/Assets/app.ico: a black rounded square with a light steering wheel, Taelo style."""
import math
import os
import sys
from PIL import Image, ImageDraw

S = 1024
out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), "..", "src", "Assets", "app.ico")

img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(img)
d.rounded_rectangle((0, 0, S - 1, S - 1), radius=int(S * 0.22), fill=(20, 20, 20, 255))
fg = (237, 237, 234, 255)
c = S / 2
r = S * 0.30
w = int(S * 0.062)
d.ellipse((c - r, c - r, c + r, c + r), outline=fg, width=w)
hub = S * 0.085
d.ellipse((c - hub, c - hub, c + hub, c + hub), outline=fg, width=w)
# spokes: left, right, down
def line(a, b):
    d.line((a, b), fill=fg, width=w)
    for p in (a, b)[:0]:
        d.ellipse((p[0] - w / 2, p[1] - w / 2, p[0] + w / 2, p[1] + w / 2), fill=fg)
line((c - r, c), (c - hub, c))
line((c + hub, c), (c + r, c))
line((c, c + hub), (c, c + r))

sizes = [256, 128, 64, 48, 32, 24, 20, 16]
img.save(out, sizes=[(s, s) for s in sizes])
img.resize((256, 256), Image.LANCZOS).save(out.replace(".ico", "-256.png"))
print("wrote", out)
