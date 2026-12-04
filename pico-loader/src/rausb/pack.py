#!/usr/bin/env python3
"""Packs the rausb stub into a relocatable blob for Pico Loader (RaUsbStubPatch).

    pack.py <link 0> <link 1> <link h> <nm output of link 0> <delta> <hot base> <out>

Each link is a path prefix with a .bin (the image, section .image) and a .hot (the hot path, section .hot).
Link 0 has the image at 0 and the hot path at <hot base>; link 1 moves the image by <delta>, link h moves the
hot path by <delta>. A word that differs between link 0 and link 1 holds an image address, one that differs
between link 0 and link h holds a hot path address; either must differ by exactly <delta>.

Blob layout (little-endian u32s):
    magic "RUSB", version 3, imageSize, bssSize, entryOffset, paramsOffset, relocCount, entryMinOffset, hotSize,
    image bytes, hot path bytes,
    relocCount relocations, each: bit 31 = the word is in the hot path (else the image), bit 30 = add the hot
    path's load address (else the image's), bits 0-29 = the word's byte offset in its part.
The hot path's words that hold hot path addresses are stored relative to its start (hot base subtracted).
"""
import struct
import sys

MAGIC = 0x42535552  # "RUSB"
VERSION = 3
RELOC_IN_HOT = 0x80000000
RELOC_HOT_BASE = 0x40000000


def read(path):
    data = open(path, "rb").read()
    if len(data) % 4:
        sys.exit(f"pack.py: {path} is not a multiple of 4 bytes ({len(data)})")
    return data


def words(data):
    return list(struct.unpack(f"<{len(data) // 4}I", data))


def relocate(part, base0, moved_image, moved_hot, delta, flag, hot_base):
    """Finds the relocations of one part; returns them and the part with hot addresses made relative."""
    w0, w1, wh = words(base0), words(moved_image), words(moved_hot)
    if not (len(w0) == len(w1) == len(wh)):
        sys.exit(f"pack.py: the {part} differs in size between the links")
    relocs = []
    for i, (a, b, h) in enumerate(zip(w0, w1, wh)):
        image_ref, hot_ref = a != b, a != h
        if image_ref and hot_ref:
            sys.exit(f"pack.py: {part} word at 0x{i * 4:x} moves with both bases")
        if image_ref:
            if (b - a) & 0xFFFFFFFF != delta:
                sys.exit(f"pack.py: {part} word at 0x{i * 4:x} differs by 0x{(b - a) & 0xFFFFFFFF:x}, not by the delta")
            relocs.append(flag | i * 4)
        elif hot_ref:
            if (h - a) & 0xFFFFFFFF != delta:
                sys.exit(f"pack.py: {part} word at 0x{i * 4:x} differs by 0x{(h - a) & 0xFFFFFFFF:x}, not by the delta")
            relocs.append(flag | RELOC_HOT_BASE | i * 4)
            w0[i] = (a - hot_base) & 0xFFFFFFFF
    return relocs, struct.pack(f"<{len(w0)}I", *w0)


def main():
    link0, link1, linkh, nm_path, delta, hot_base, out_path = sys.argv[1:8]
    delta = int(delta, 0)
    hot_base = int(hot_base, 0)

    syms = {}
    for line in open(nm_path):
        parts = line.split()
        if len(parts) == 3:
            syms[parts[2]] = int(parts[0], 16)

    image_relocs, image = relocate("image", read(link0 + ".bin"), read(link1 + ".bin"), read(linkh + ".bin"),
                                   delta, 0, hot_base)
    hot_relocs, hot = relocate("hot path", read(link0 + ".hot"), read(link1 + ".hot"), read(linkh + ".hot"),
                               delta, RELOC_IN_HOT, hot_base)
    relocs = image_relocs + hot_relocs

    image_size = syms["__image_end"]
    if image_size != len(image):
        sys.exit(f"pack.py: __image_end 0x{image_size:x} != image size 0x{len(image):x}")
    hot_size = syms["__hot_end"] - syms["__hot_start"]
    if syms["__hot_start"] != hot_base or hot_size != len(hot):
        sys.exit(f"pack.py: hot path at 0x{syms['__hot_start']:x}, 0x{hot_size:x} bytes; "
                 f"expected 0x{hot_base:x}, 0x{len(hot):x} bytes")
    bss_size = syms["__bss_end"] - image_size
    entry = syms["rausb_entry"]
    params = syms["rausb_params"]
    entry_min = syms["rausb_entry_min"]
    header = struct.pack("<9I", MAGIC, VERSION, image_size, bss_size, entry, params, len(relocs), entry_min, hot_size)
    with open(out_path, "wb") as f:
        f.write(header + image + hot + struct.pack(f"<{len(relocs)}I", *relocs))
    print(f"rausb blob: image {image_size} B, bss {bss_size} B, hot path {hot_size} B, "
          f"{len(image_relocs)} + {len(hot_relocs)} relocations ({sum(1 for r in relocs if r & RELOC_HOT_BASE)} "
          f"to the hot path), entry 0x{entry:x}, params 0x{params:x}")


if __name__ == "__main__":
    main()
