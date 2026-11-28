"""Draw the app's custom pointer shapes and pack them into resource-only DLLs.

WinUI takes a custom pointer only as a cursor resource of a loaded module
(InputDesktopResourceCursor), so the shapes ship as a DLL holding nothing but an .rsrc
section, one file per process architecture.

Usage: python tools/gen_cursors.py src/BiliNative.App/Assets/Cursors
Requires Pillow.
"""
import struct
import sys
from pathlib import Path

from PIL import Image, ImageDraw

# Resource id of the zoom-in cursor group; ZoomCursor.cs loads it by this id.
ZOOM_IN_ID = 101
SIZES = (32, 48, 64)
MACHINES = {"x64": 0x8664, "arm64": 0xAA64}
RT_CURSOR, RT_GROUP_CURSOR = 1, 12
LANG_EN_US = 0x0409
SUPERSAMPLE = 8


def draw_zoom_in(size):
    """Magnifier with a plus: white lens, black rim and handle, white halo. Returns (image, hotspot)."""
    s = SUPERSAMPLE * size / 32
    canvas = Image.new("RGBA", (size * SUPERSAMPLE,) * 2, (0, 0, 0, 0))
    draw = ImageDraw.Draw(canvas)
    cx = cy = 13
    black, white = (0, 0, 0, 255), (255, 255, 255, 255)

    def circle(radius, fill):
        draw.ellipse([(cx - radius) * s, (cy - radius) * s, (cx + radius) * s, (cy + radius) * s], fill=fill)

    def handle(width, start, end, fill):
        draw.line([(start * s, start * s), (end * s, end * s)], fill=fill, width=round(width * s))
        for point in (start, end):
            r = width / 2
            draw.ellipse([(point - r) * s, (point - r) * s, (point + r) * s, (point + r) * s], fill=fill)

    handle(6.5, 20.5, 27.5, white)
    circle(11.5, white)
    handle(4, 20.5, 27.5, black)
    circle(10, black)
    circle(8, white)
    draw.rectangle([(cx - 4.5) * s, (cy - 1) * s, (cx + 4.5) * s, (cy + 1) * s], fill=black)
    draw.rectangle([(cx - 1) * s, (cy - 4.5) * s, (cx + 1) * s, (cy + 4.5) * s], fill=black)

    hotspot = (round(cx * size / 32), round(cy * size / 32))
    return canvas.resize((size, size), Image.LANCZOS), hotspot


def cursor_resource(image, hotspot):
    """RT_CURSOR body: hotspot, BITMAPINFOHEADER, bottom-up BGRA pixels, 1-bit AND mask."""
    width, height = image.size
    pixels = image.load()
    color = bytearray()
    mask = bytearray()
    mask_stride = (width + 31) // 32 * 4
    for y in range(height - 1, -1, -1):
        row = bytearray(mask_stride)
        for x in range(width):
            r, g, b, a = pixels[x, y]
            color += bytes((b, g, r, a))
            if a == 0:
                row[x // 8] |= 0x80 >> (x % 8)
        mask += row
    header = struct.pack("<IiiHHIIiiII", 40, width, height * 2, 1, 32, 0, len(color) + len(mask), 0, 0, 0, 0)
    return struct.pack("<HH", *hotspot) + header + bytes(color) + bytes(mask)


def resource_section(resources, rva):
    """.rsrc contents for {(type, id): data}: type -> id -> language directories, then the data."""
    types = {}
    for (kind, ident), data in sorted(resources.items()):
        types.setdefault(kind, []).append((ident, data))

    def directory(count):
        return struct.pack("<IIHHHH", 0, 0, 0, 0, 0, count)

    count = len(resources)
    dir_size = 16 + 8 * len(types) + sum(16 + 8 * len(v) for v in types.values()) + count * 24
    entries_at = dir_size
    data_at = entries_at + 16 * count

    root = directory(len(types))
    type_dirs = b""
    lang_dirs = b""
    data_entries = b""
    blobs = b""
    type_dir_at = 16 + 8 * len(types)
    lang_dir_at = type_dir_at + sum(16 + 8 * len(v) for v in types.values())
    for kind, items in types.items():
        root += struct.pack("<II", kind, 0x80000000 | (type_dir_at + len(type_dirs)))
        type_dir = directory(len(items))
        for ident, data in items:
            type_dir += struct.pack("<II", ident, 0x80000000 | (lang_dir_at + len(lang_dirs)))
            lang_dirs += directory(1) + struct.pack("<II", LANG_EN_US, entries_at + len(data_entries))
            data_entries += struct.pack("<IIII", rva + data_at + len(blobs), len(data), 0, 0)
            blobs += data + b"\0" * (-len(data) % 8)
        type_dirs += type_dir
    return root + type_dirs + lang_dirs + data_entries + blobs


def resource_dll(resources, machine):
    """A PE32+ DLL with no code: headers and a single .rsrc section."""
    file_align, section_align, rva = 0x200, 0x1000, 0x1000
    rsrc = resource_section(resources, rva)
    raw_size = -(-len(rsrc) // file_align) * file_align
    image_size = rva + -(-len(rsrc) // section_align) * section_align

    dos = bytearray(64)
    dos[0:2] = b"MZ"
    struct.pack_into("<I", dos, 0x3C, 64)
    # EXECUTABLE_IMAGE | LARGE_ADDRESS_AWARE | DLL
    coff = struct.pack("<HHIIIHH", machine, 1, 0, 0, 0, 240, 0x2022)
    optional = struct.pack(
        "<HBBIIIIIQIIHHHHHHIIIIHHQQQQII",
        0x20B, 14, 0, 0, raw_size, 0, 0, 0,
        0x180000000, section_align, file_align,
        6, 0, 0, 0, 6, 0, 0,
        image_size, file_align, 0,
        2, 0x0160,  # GUI subsystem; HIGH_ENTROPY_VA | DYNAMIC_BASE | NX_COMPAT
        0x100000, 0x1000, 0x100000, 0x1000, 0, 16)
    directories = bytearray(16 * 8)
    struct.pack_into("<II", directories, 2 * 8, rva, len(rsrc))
    # INITIALIZED_DATA | MEM_READ
    section = struct.pack("<8sIIIIIIHHI", b".rsrc", len(rsrc), rva, raw_size, file_align, 0, 0, 0, 0, 0x40000040)
    headers = bytes(dos) + b"PE\0\0" + coff + optional + bytes(directories) + section
    return headers.ljust(file_align, b"\0") + rsrc.ljust(raw_size, b"\0")


def main(out_dir):
    resources = {}
    group = struct.pack("<HHH", 0, 2, len(SIZES))
    for index, size in enumerate(SIZES, start=1):
        image, hotspot = draw_zoom_in(size)
        body = cursor_resource(image, hotspot)
        resources[(RT_CURSOR, index)] = body
        group += struct.pack("<HHHHIH", size, size * 2, 1, 32, len(body), index)
    resources[(RT_GROUP_CURSOR, ZOOM_IN_ID)] = group

    out = Path(out_dir)
    out.mkdir(parents=True, exist_ok=True)
    for name, machine in MACHINES.items():
        (out / f"BiliCursors.{name}.dll").write_bytes(resource_dll(resources, machine))


if __name__ == "__main__":
    main(sys.argv[1])
