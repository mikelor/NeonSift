"""Makes the two icon files that hold the small mark, from the drawings in this folder.

    python docs/brand/make-icons.py <folder with the full mark at 256 px>

Writes:
  src/NeonSift.Windows/appicon.ico                  the small mark at 16 to 40 px, the full
                                                    mark at 48, 64 and 256 px
  site/assets/favicon.png                           the small mark at 32 px
  site/assets/favicon.svg                           a copy of neonsift-mark-small.svg
  src/NeonSift.UI/wwwroot/favicon.png, favicon.svg  the same two, for the engine's own pages

The small mark is drawn here with Pillow from the same numbers as neonsift-mark-small.svg
(change both together). The full mark is not redrawn: it is read from
appiconLogo.targetsize-256.png in the folder passed, a 256 px picture of neonsift-icon.svg.
Until v0.2 the MAUI build of the Windows app made that file; the native Windows app's build
makes no pictures, so render the drawing to that name with any SVG tool first.
Needs Python with Pillow. Run it from the repository root.
"""
import io, shutil, struct, sys
from pathlib import Path
from PIL import Image, ImageDraw

NIGHT = (0x0B, 0x12, 0x20)
NEON = [(0x5F, 0xD8, 0xE8), (0x7A, 0xA6, 0xDC), (0xB0, 0x7C, 0xF0)]   # at x = 2, 8, 14
HEXAGON = [(8, 2), (13.2, 5), (13.2, 11), (8, 14), (2.8, 11), (2.8, 5)]
STROKE = 1.6
PRISM_LEFT, PRISM_RIGHT = [(8, 5), (5.5, 9.5), (8, 11)], [(8, 5), (10.5, 9.5), (8, 11)]


def small_mark(size: int) -> Image.Image:
    k = 16                      # draw sixteen times too large, then shrink: smooth edges
    u = size * k / 16           # one unit of the 16-unit grid, in drawing pixels
    n = size * k
    at = lambda points: [(x * u, y * u) for x, y in points]

    tile = Image.new("L", (n, n), 0)
    ImageDraw.Draw(tile).rounded_rectangle((0, 0, n - 1, n - 1), radius=3 * u, fill=255)

    ring = Image.new("L", (n, n), 0)
    draw = ImageDraw.Draw(ring)
    corners = at(HEXAGON)
    draw.line(corners + corners[:2], fill=255, width=round(STROKE * u))
    r = STROKE * u / 2
    for x, y in corners:        # round joins, as in the SVG
        draw.ellipse((x - r, y - r, x + r, y + r), fill=255)

    gradient = Image.new("RGB", (n, 1))
    for x in range(n):
        t = min(max((x / u - 2) / 12, 0), 1) * 2
        a, b = NEON[min(int(t), 1)], NEON[min(int(t), 1) + 1]
        f = t - min(int(t), 1)
        gradient.putpixel((x, 0), tuple(round(a[i] + (b[i] - a[i]) * f) for i in range(3)))
    gradient = gradient.resize((n, n))

    picture = Image.new("RGB", (n, n), NIGHT)
    picture.paste(gradient, (0, 0), ring)
    draw = ImageDraw.Draw(picture)
    draw.polygon(at(PRISM_LEFT), fill=(0xBD, 0xF1, 0xF8))
    draw.polygon(at(PRISM_RIGHT), fill=(0xDC, 0xC6, 0xFB))
    picture.putalpha(tile)
    return picture.resize((size, size), Image.LANCZOS)


def write_ico(path: Path, pictures: list[Image.Image]) -> None:
    """An .ico whose entries are PNGs, one per size, each exactly the picture given."""
    blobs = []
    for picture in pictures:
        data = io.BytesIO()
        picture.save(data, "PNG", optimize=True)
        blobs.append(data.getvalue())
    offset = 6 + 16 * len(pictures)
    out = struct.pack("<HHH", 0, 1, len(pictures))
    for picture, blob in zip(pictures, blobs):
        side = picture.width % 256          # 256 is written as 0
        out += struct.pack("<BBBBHHII", side, side, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
    path.write_bytes(out + b"".join(blobs))


def main() -> None:
    if len(sys.argv) != 2 or not Path("docs/brand/neonsift-mark-small.svg").is_file():
        sys.exit("Run from the repository root: python docs/brand/make-icons.py <folder with the full mark at 256 px>")
    generated = Path(sys.argv[1])
    if not (generated / "appiconLogo.targetsize-256.png").is_file():
        sys.exit(f"No appiconLogo.targetsize-256.png in {generated}: render docs/brand/neonsift-icon.svg at 256 px to that name first.")
    full = Image.open(generated / "appiconLogo.targetsize-256.png").convert("RGBA")
    pictures = [small_mark(size) for size in (16, 20, 24, 32, 40)]
    pictures += [full.resize((size, size), Image.LANCZOS) for size in (48, 64)] + [full]
    write_ico(Path("src/NeonSift.Windows/appicon.ico"), pictures)
    for folder in ("site/assets", "src/NeonSift.UI/wwwroot"):
        small_mark(32).save(f"{folder}/favicon.png", optimize=True)
        shutil.copyfile("docs/brand/neonsift-mark-small.svg", f"{folder}/favicon.svg")


main()
