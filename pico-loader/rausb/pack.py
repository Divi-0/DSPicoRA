#!/usr/bin/env python3
"""Packs the rausb stub into a relocatable blob for Pico Loader (RaUsbStubPatch).

    pack.py <image at base 0> <image at base DELTA> <nm output of the base-0 elf> <delta> <out>

The two images differ exactly in the words that hold absolute addresses; every such word must differ
by DELTA. Blob layout (little-endian u32s):
    magic "RUSB", version 2, imageSize, bssSize, entryOffset, paramsOffset, relocCount, entryMinOffset,
    image bytes, relocCount offsets (each: a word in the image that gets the load address added)
"""
import struct
import sys

MAGIC = 0x42535552  # "RUSB"


def main():
    img0_path, img1_path, nm_path, delta, out_path = sys.argv[1:6]
    delta = int(delta, 0)
    img0 = open(img0_path, "rb").read()
    img1 = open(img1_path, "rb").read()
    if len(img0) != len(img1) or len(img0) % 4:
        sys.exit(f"pack.py: image sizes differ or are unaligned ({len(img0)}, {len(img1)})")

    syms = {}
    for line in open(nm_path):
        parts = line.split()
        if len(parts) == 3:
            syms[parts[2]] = int(parts[0], 16)

    relocs = []
    for ofs in range(0, len(img0), 4):
        a, = struct.unpack_from("<I", img0, ofs)
        b, = struct.unpack_from("<I", img1, ofs)
        if a != b:
            if (b - a) & 0xFFFFFFFF != delta:
                sys.exit(f"pack.py: word at 0x{ofs:x} differs by 0x{(b - a) & 0xFFFFFFFF:x}, not by the base delta")
            relocs.append(ofs)

    image_size = syms["__image_end"]
    if image_size != len(img0):
        sys.exit(f"pack.py: __image_end 0x{image_size:x} != image size 0x{len(img0):x}")
    bss_size = syms["__bss_end"] - image_size
    entry = syms["rausb_entry"]
    params = syms["rausb_params"]
    entry_min = syms["rausb_entry_min"]
    header = struct.pack("<8I", MAGIC, 2, image_size, bss_size, entry, params, len(relocs), entry_min)
    with open(out_path, "wb") as f:
        f.write(header + img0 + struct.pack(f"<{len(relocs)}I", *relocs))
    print(f"rausb blob: image {image_size} B, bss {bss_size} B, {len(relocs)} relocations, "
          f"entry 0x{entry:x}, params 0x{params:x}")


if __name__ == "__main__":
    main()
