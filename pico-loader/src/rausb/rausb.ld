/* Flat image for the DSPicoRA stock-firmware stub, plus its hot path (.hot) as a second image that the loader
   places separately (arm7 wram when there is room). Linked three times with different RAUSB_BASE and
   RAUSB_HOT_BASE values; pack.py diffs the images to find the words the loader has to relocate, and against
   which of the two bases. */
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

    .hot RAUSB_HOT_BASE :
    {
        __hot_start = .;
        *(.hot .hot.*)
        . = ALIGN(4);
        __hot_end = .;
    }

    /DISCARD/ : { *(.ARM.exidx*) *(.ARM.extab*) *(.comment) *(.note*) *(.ARM.attributes) }
}
