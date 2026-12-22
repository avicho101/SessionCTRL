"""Regenerates the app icon, logo images and installer artwork from branding/SessionCTRL-logo.jpg.
Usage (from the repository root, needs Python 3 + Pillow):  python tools/make-branding.py

The source logo is a square image on a white background: the symbol on top and the wordmark below.
This script turns the white into transparency, cuts out the symbol for the compact mark, and wraps both
in white rounded tiles so they stay readable on light, dark and navy surfaces (title bar, taskbar,
start page and installer)."""
import io, os, struct, tempfile
from PIL import Image, ImageDraw

root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
tmp = tempfile.mkdtemp()
src, out = os.path.join(root, "branding", "SessionCTRL-logo.jpg"), tmp
im = Image.open(src).convert("RGB")
W, H = im.size


def cutout_white(img, threshold=14):
    """White background -> transparency with clean anti-aliased edges (colour un-premultiplied from white)."""
    img = img.convert("RGB")
    w, h = img.size
    data = img.load()
    res = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    rd = res.load()
    for y in range(h):
        for x in range(w):
            r, g, b = data[x, y]
            d = max(255 - r, 255 - g, 255 - b)
            if d <= threshold:
                continue
            a = min(255, d)
            rd[x, y] = (
                255 - ((255 - r) * 255 + a // 2) // a,
                255 - ((255 - g) * 255 + a // 2) // a,
                255 - ((255 - b) * 255 + a // 2) // a,
                a,
            )
    return res


def row_bands(mask, min_gap=24):
    """Vertical bands of non-empty rows; a gap larger than min_gap starts a new band."""
    w, h = mask.size
    runs, start, last = [], None, None
    for y in range(h):
        filled = mask.crop((0, y, w, y + 1)).getbbox() is not None
        if filled:
            if start is None:
                start = y
            last = y
        elif start is not None and y - last > min_gap:
            runs.append((start, last + 1))
            start = None
    if start is not None:
        runs.append((start, last + 1))
    return runs


def band_bbox(mask, band):
    box = mask.crop((0, band[0], mask.size[0], band[1])).getbbox()
    return None if box is None else (box[0], box[1] + band[0], box[2], box[3] + band[0])


def white_tile(content, canvas=1024, fill=0.80, radius=0.215, border=(213, 220, 232, 255)):
    """A white rounded square with the RGBA content centred inside it."""
    tile = Image.new("RGBA", (canvas, canvas), (0, 0, 0, 0))
    s = 2
    mask = Image.new("L", (canvas * s, canvas * s), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, canvas * s - 1, canvas * s - 1], int(canvas * s * radius), fill=255)
    mask = mask.resize((canvas, canvas), Image.LANCZOS)
    tile.paste(Image.new("RGBA", (canvas, canvas), (255, 255, 255, 255)), (0, 0), mask)
    if border:
        ImageDraw.Draw(tile).rounded_rectangle([1, 1, canvas - 2, canvas - 2], int(canvas * radius), outline=border, width=max(2, canvas // 160))
    cw, ch = content.size
    scale = min(canvas * fill / cw, canvas * fill / ch)
    nw, nh = max(1, round(cw * scale)), max(1, round(ch * scale))
    resized = content.resize((nw, nh), Image.LANCZOS)
    tile.alpha_composite(resized, ((canvas - nw) // 2, (canvas - nh) // 2))
    return tile


cut = cutout_white(im)
alpha_bin = cut.getchannel("A").point(lambda v: 255 if v > 24 else 0)
bands = row_bands(alpha_bin, min_gap=30)
if len(bands) < 2:
    raise SystemExit(f"Expected a symbol and a wordmark band in {src}, found {bands}")

# The symbol is the top band (everything above the wordmark, in case an internal gap splits it further).
symbol_bottom = bands[-2][1] if len(bands) > 2 else bands[0][1]
sym_bbox = band_bbox(alpha_bin, (bands[0][0], symbol_bottom))
full_bbox = alpha_bin.getbbox()
if not sym_bbox or not full_bbox:
    raise SystemExit("Could not find the logo artwork")

mark_tile = white_tile(cut.crop(sym_bbox), fill=0.78)
full_tile = white_tile(cut.crop(full_bbox), fill=0.82)
mark_tile.save(out + "/mark.png")
full_tile.save(out + "/full.png")

app, inst = os.path.join(root, "src", "SessionCTRL.App", "Assets"), os.path.join(root, "installer")


def rs(img, n):
    return img.resize((n, n), Image.LANCZOS)


# Multi-resolution .ico (PNG entries): compact symbol up to 64 px so it stays legible, full logo above.
sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
blobs = []
for n in sizes:
    b = io.BytesIO()
    rs(mark_tile if n <= 64 else full_tile, n).save(b, "PNG")
    blobs.append(b.getvalue())
off = 6 + 16 * len(sizes)
with open(app + "/SessionCTRL.ico", "wb") as f:
    f.write(struct.pack("<HHH", 0, 1, len(sizes)))
    for n, b in zip(sizes, blobs):
        f.write(struct.pack("<BBBBHHII", n % 256, n % 256, 0, 0, 1, 32, len(b), off))
        off += len(b)
    for b in blobs:
        f.write(b)

rs(full_tile, 512).save(app + "/Logo.png")
rs(mark_tile, 128).save(app + "/LogoMark.png")

# Installer artwork (WiX UI): 493x312 dialog (art panel is the left 164 px) and 493x58 banner.
dlg = Image.new("RGB", (493, 312), (255, 255, 255))
panel = Image.new("RGB", (164, 312), (3, 12, 32))
pd = ImageDraw.Draw(panel)
for y in range(312):
    t = y / 311
    pd.line([(0, y), (163, y)], fill=(int(3 + 6 * t), int(12 + 30 * t), int(32 + 70 * t)))
lg = rs(full_tile, 140)
panel.paste(lg, (12, 86), lg)
dlg.paste(panel, (0, 0))
dlg.save(inst + "/WixUIDialog.bmp")

ban = Image.new("RGB", (493, 58), (255, 255, 255))
m = rs(mark_tile, 48)
ban.paste(m, (493 - 48 - 8, 5), m)
ban.save(inst + "/WixUIBanner.bmp")
print("ok", "bands:", bands, "symbol:", sym_bbox, "full:", full_bbox)
