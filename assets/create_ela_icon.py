from pathlib import Path
from PIL import Image, ImageDraw, ImageFont, ImageFilter
import math


ROOT = Path(__file__).resolve().parent
SIZE = 1024
ORANGE = (255, 112, 24)
BRIGHT = (255, 153, 45)


def font(size: int, bold: bool = False):
    choices = [
        Path(r"C:\Windows\Fonts\bahnschrift.ttf"),
        Path(r"C:\Windows\Fonts\seguisb.ttf" if bold else r"C:\Windows\Fonts\segoeui.ttf"),
        Path(r"C:\Windows\Fonts\arialbd.ttf" if bold else r"C:\Windows\Fonts\arial.ttf"),
    ]
    for candidate in choices:
        if candidate.exists():
            return ImageFont.truetype(str(candidate), size)
    return ImageFont.load_default()


def make_icon() -> Image.Image:
    image = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))

    # Deep black, slightly warm rounded tile.
    tile = Image.new("RGBA", image.size, (0, 0, 0, 0))
    td = ImageDraw.Draw(tile)
    td.rounded_rectangle((44, 44, 980, 980), radius=222, fill=(8, 8, 9, 255), outline=(93, 42, 17, 255), width=8)
    image.alpha_composite(tile)

    # A subdued orange bloom behind the holographic core.
    glow = Image.new("RGBA", image.size, (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow)
    gd.ellipse((197, 149, 827, 781), fill=(255, 92, 9, 128))
    gd.ellipse((284, 237, 740, 693), fill=(255, 145, 35, 112))
    glow = glow.filter(ImageFilter.GaussianBlur(92))
    image.alpha_composite(glow)

    # Fine orbital rings, tilted to echo ELA's animated HUD globe.
    orbit = Image.new("RGBA", image.size, (0, 0, 0, 0))
    od = ImageDraw.Draw(orbit)
    od.ellipse((126, 374, 898, 650), outline=(255, 114, 28, 175), width=8)
    od.arc((140, 393, 884, 631), start=192, end=348, fill=(255, 178, 67, 230), width=7)
    od.arc((140, 393, 884, 631), start=12, end=168, fill=(255, 102, 15, 180), width=5)
    orbit = orbit.rotate(-17, resample=Image.Resampling.BICUBIC, center=(512, 512))
    image.alpha_composite(orbit)

    d = ImageDraw.Draw(image)
    # Central wireframe sphere.
    sphere_box = (277, 193, 747, 663)
    d.ellipse(sphere_box, outline=(255, 146, 46, 235), width=8)
    for factor, alpha, width in [
        (0.82, 185, 6), (0.60, 160, 5), (0.36, 135, 4),
    ]:
        half_h = int(235 * factor)
        y = 428
        d.ellipse((286, y-half_h, 738, y+half_h), outline=(255, 132, 33, alpha), width=width)
    for factor, alpha, width in [
        (0.70, 150, 5), (0.39, 180, 6),
    ]:
        half_w = int(235 * factor)
        d.ellipse((512-half_w, 193, 512+half_w, 663), outline=(255, 139, 39, alpha), width=width)

    # Holographic nodes and a brighter central point.
    for x, y, r in [(333, 295, 8), (681, 352, 7), (366, 565, 7), (649, 566, 8), (512, 207, 6)]:
        d.ellipse((x-r, y-r, x+r, y+r), fill=(255, 190, 94, 245))
    d.ellipse((493, 409, 531, 447), fill=(255, 190, 83, 255))
    core_glow = Image.new("RGBA", image.size, (0, 0, 0, 0))
    ImageDraw.Draw(core_glow).ellipse((464, 380, 560, 476), fill=(255, 119, 21, 220))
    core_glow = core_glow.filter(ImageFilter.GaussianBlur(35))
    image.alpha_composite(core_glow)
    d = ImageDraw.Draw(image)
    d.ellipse((501, 417, 523, 439), fill=(255, 221, 155, 255))

    # Brand label at the base, legible on desktop-sized icons.
    label = "E L A"
    f = font(92, bold=True)
    box = d.textbbox((0, 0), label, font=f)
    text_w = box[2] - box[0]
    d.text(((SIZE - text_w) // 2, 746), label, font=f, fill=(255, 151, 52, 255), stroke_width=1, stroke_fill=(255, 182, 96, 210))
    d.rounded_rectangle((371, 865, 653, 875), radius=5, fill=(255, 116, 26, 175))

    # A restrained final bloom around the tile's edge.
    edge = Image.new("RGBA", image.size, (0, 0, 0, 0))
    ImageDraw.Draw(edge).rounded_rectangle((47, 47, 977, 977), radius=220, outline=(255, 97, 18, 125), width=9)
    edge = edge.filter(ImageFilter.GaussianBlur(16))
    image.alpha_composite(edge)
    return image


icon = make_icon()
preview = icon.resize((512, 512), Image.Resampling.LANCZOS)
preview.save(ROOT / "ELA-icon-preview.png")
icon.save(ROOT / "ELA.ico", format="ICO", sizes=[(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (16, 16)])
print(f"Created {ROOT / 'ELA.ico'} and {ROOT / 'ELA-icon-preview.png'}")
