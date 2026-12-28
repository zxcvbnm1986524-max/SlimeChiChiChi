"""Turn the supplied slime illustration into the app's multi-resolution icon.

Windows reads the 256x256 frame from PNG most reliably, while the small frames
(16-128) are stored as classic 32-bit BMP/DIB images. A PNG-only .ico can show
up as a generic/blank icon in Explorer, taskbar corners, shortcuts and archive
previews on some Windows versions or shell extensions, especially after the
folder is zipped and moved to another PC. Keeping the small frames uncompressed
is the most portable layout.

The illustration itself is kept intact; only rounded outer corners are applied
so the picture sits cleanly among the other Windows taskbar icons.
"""
from __future__ import annotations

import struct
from io import BytesIO
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "assets"

source = Image.open(ASSETS / "slime-source.png").convert("RGBA")

# Supersample the rounded mask for clean antialiased corners, then downsample.
work_size = 1024
work = source.resize((work_size, work_size), Image.Resampling.LANCZOS)
mask = Image.new("L", (work_size, work_size), 0)
ImageDraw.Draw(mask).rounded_rectangle((0, 0, work_size - 1, work_size - 1), radius=224, fill=255)
rounded = Image.new("RGBA", (work_size, work_size), (0, 0, 0, 0))
rounded.paste(work, (0, 0), mask)
icon = rounded.resize((256, 256), Image.Resampling.LANCZOS)
icon.save(ASSETS / "app-icon-256.png")

sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]


def png_frame(size: int) -> bytes:
    frame = rounded.resize((size, size), Image.Resampling.LANCZOS)
    buffer = BytesIO()
    frame.save(buffer, "PNG", optimize=True)
    return buffer.getvalue()


def bmp_frame(size: int) -> bytes:
    # Pillow writes a correct 32-bit DIB (BITMAPINFOHEADER with doubled height and
    # an AND mask) when asked to save an ICO frame in BMP format. Extract the image
    # payload from a single-frame ICO so the directory entry stays consistent.
    frame = rounded.resize((size, size), Image.Resampling.LANCZOS)
    buffer = BytesIO()
    frame.save(buffer, format="ICO", sizes=[(size, size)], bitmap_format="bmp")
    single = buffer.getvalue()
    count = struct.unpack_from("<H", single, 4)[0]
    if count != 1:
        raise RuntimeError(f"expected one BMP icon frame for size {size}, got {count}")
    length, offset = struct.unpack_from("<II", single, 6 + 8)
    return single[offset:offset + length]


frames = []
for size in sizes:
    data = png_frame(size) if size == 256 else bmp_frame(size)
    frames.append((size, data, "PNG" if size == 256 else "BMP"))

# Build the ICO container: ICONDIR + ICONDIRENTRY[] + payloads (4-byte aligned).
offset = 6 + 16 * len(frames)
directory = bytearray()
payload = bytearray()
for size, data, _kind in frames:
    directory += struct.pack(
        "<BBBBHHII",
        0 if size >= 256 else size,
        0 if size >= 256 else size,
        0,              # color count (0 = true color)
        0,              # reserved
        1,              # planes
        32,             # bits per pixel
        len(data),
        offset,
    )
    payload += data
    offset += len(data)
    pad = (-len(data)) % 4
    if pad:
        payload += b"\0" * pad
        offset += pad

with open(ASSETS / "app.ico", "wb") as handle:
    handle.write(struct.pack("<HHH", 0, 1, len(frames)))
    handle.write(directory)
    handle.write(payload)

summary = ", ".join(f"{size}:{kind}" for size, _data, kind in frames)
print(f"Slime icon written to {ASSETS / 'app.ico'} ({len(frames)} sizes; {summary})")
