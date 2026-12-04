/* Flat image for the DSPicoRA stock-firmware stub. Linked twice at different RAUSB_BASE values;
   pack.py diffs the two images to find the words the loader has to relocate. */
ENTRY(rausb_entry)

SECTIONS
{
    . = RAUSB_BASE;

    .image :
    {
        KEEP(*(.entry))
        *(.text .text.*)
        *(.glue_7 .glue_7t .v4_bx .vfp11_veneer)
        *(.rodata .rodata.*)
        KEEP(*(.data .data.*))
        . = ALIGN(4);
        __image_end = .;
    }

    .bss (NOLOAD) :
    {
        *(.bss .bss.*)
        *(COMMON)
        . = ALIGN(4);
        __bss_end = .;
    }

    /DISCARD/ : { *(.ARM.exidx*) *(.ARM.extab*) *(.comment) *(.note*) *(.ARM.attributes) }
}
