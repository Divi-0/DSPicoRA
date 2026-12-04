// The DSPicoRA stock-firmware stub (pico-loader/rausb), embedded as a relocatable blob.
// Only in loaders built with PICO_RA_STOCK=1; build the blob first (make -C pico-loader/rausb).
#ifdef PICO_RA_STOCK

.section .rodata.rausb_blob, "a"
.balign 4
.global rausb_blob
rausb_blob:
    .incbin "rausb/build/rausb.blob"
.global rausb_blob_end
rausb_blob_end:

#endif
