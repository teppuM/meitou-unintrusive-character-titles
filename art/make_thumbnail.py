"""Builds the Steam Workshop thumbnail for Unintrusive Character Titles in the style of Fiefdom's icon: an in-game backdrop cropped
square to 1024, the title in large cream Georgia Bold with "[ MeitouClient ]" in gold under it, and the mod's real effect
from a test screenshot: the character panel's name bar enlarged as the centrepiece, and the panel itself framed below it.
Usage: python make_thumbnail.py <backdrop.png> <screenshot.png> <out.png> <out.img>"""
import sys

from PIL import Image, ImageDraw, ImageEnhance, ImageFilter, ImageFont

S = 1024
FONT = r'C:\Windows\Fonts\georgiab.ttf'
CREAM, GOLD, INK = (236, 228, 208), (232, 186, 92), (22, 12, 6)
RUST = (112, 58, 30)

# Regions of the 1920x1080 test screenshot (13-embedded-also-apply-ticked.png).
NAME_BAR = (20, 798, 476, 838)          # "Lord Doc Steady of the Hub  Nameless  Hungry"
PANEL = (16, 796, 478, 1060)            # name bar, stats and health bars
PORTRAIT = (872, 893, 1048, 1032)       # the portrait with its label, which keeps the plain name


def backdrop(path):
    im = Image.open(path).convert('RGB')
    w, h = im.size
    im = im.crop((w - h, 0, w, h)).resize((S, S), Image.LANCZOS)
    im = ImageEnhance.Color(im).enhance(1.05)
    im = Image.blend(im, Image.new('RGB', (S, S), (255, 150, 80)), 0.10)
    shade = Image.new('L', (S, S), 0)
    g = ImageDraw.Draw(shade)
    for y in range(S):
        top = 140 * max(0, 1 - y / 380) ** 1.5
        foot = 170 * max(0, (y - 520) / 504) ** 1.1
        g.line([(0, y), (S, y)], fill=int(max(top, foot)))
    return Image.composite(Image.new('RGB', (S, S), (8, 5, 4)), im, shade)


def framed(img, border=8):
    """The crop on a rust frame with a dark inner line and a soft shadow, returned as RGBA with the shadow's margin."""
    w, h = img.size
    m = 30
    out = Image.new('RGBA', (w + 2 * border + 2 * m, h + 2 * border + 2 * m), (0, 0, 0, 0))
    sh = Image.new('L', out.size, 0)
    ImageDraw.Draw(sh).rectangle([m + 6, m + 10, m + w + 2 * border + 6, m + h + 2 * border + 10], fill=200)
    out.paste((0, 0, 0, 255), (0, 0), sh.filter(ImageFilter.GaussianBlur(14)))
    d = ImageDraw.Draw(out)
    d.rectangle([m, m, m + w + 2 * border - 1, m + h + 2 * border - 1], fill=RUST + (255,))
    d.rectangle([m + border - 2, m + border - 2, m + w + border + 1, m + h + border + 1], fill=(14, 9, 6, 255))
    out.paste(img, (m + border, m + border))
    return out, m


def text_centred(d, text, size, y, fill, stroke, width=940):
    font = ImageFont.truetype(FONT, size)
    while d.textlength(text, font=font) > width:
        size -= 2
        font = ImageFont.truetype(FONT, size)
    x = (S - d.textlength(text, font=font)) / 2
    for dx, dy in [(5, 6), (3, 4)]:
        d.text((x + dx, y + dy), text, font=font, fill=(10, 6, 4))
    d.text((x, y), text, font=font, fill=fill, stroke_width=stroke, stroke_fill=INK)


back, shot, out_png, out_img = sys.argv[1:5]
im = backdrop(back).convert('RGBA')
d = ImageDraw.Draw(im)
text_centred(d, 'UNINTRUSIVE', 132, 26, CREAM, 6)
text_centred(d, 'CHARACTER TITLES', 132, 170, CREAM, 6)
text_centred(d, '[ MeitouClient ]', 60, 318, GOLD, 4)

src = Image.open(shot).convert('RGB')

# The centrepiece: the name bar at twice its size.
bar = src.crop(NAME_BAR)
bar = bar.resize((bar.width * 2, bar.height * 2), Image.LANCZOS)
bar = ImageEnhance.Sharpness(bar).enhance(1.6)
card, m = framed(bar, 6)
glow = Image.new('L', (S, S), 0)
bx, by = (S - card.width) // 2, 410
ImageDraw.Draw(glow).rectangle([bx + m - 10, by + m - 10, bx + card.width - m + 10, by + card.height - m + 10], fill=170)
glow = glow.filter(ImageFilter.GaussianBlur(26))
im = Image.composite(Image.new('RGBA', (S, S), GOLD + (255,)), im, glow.point(lambda v: v // 2))
im.alpha_composite(card, (bx, by))

# The panel it came from, framed below on the left, and the portrait, still under its plain name, on the right.
panel = src.crop(PANEL)
panel = panel.resize((round(panel.width * 1.2), round(panel.height * 1.2)), Image.LANCZOS)
card, m = framed(panel, 6)
im.alpha_composite(card, (40 - m, S - card.height + m - 34))
por = src.crop(PORTRAIT)
por = por.resize((por.width * 2, por.height * 2), Image.LANCZOS)
card, m = framed(por, 6)
im.alpha_composite(card, (S - 40 - card.width + m, S - card.height + m - 34))

im = im.convert('RGB')
im.save(out_png)
q = 92
while True:
    im.save(out_img, 'JPEG', quality=q)
    import os
    if os.path.getsize(out_img) < 1_000_000 or q <= 60:
        break
    q -= 4
print(out_png, out_img, im.size, 'jpeg quality', q)
