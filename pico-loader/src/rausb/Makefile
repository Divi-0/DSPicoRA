# DSPicoRA stock-firmware stub blob, embedded into Pico Loader built with PICO_RA_STOCK=1.
# Build: make -C pico-loader/rausb  (needs BlocksDS; see Building in the README)

PREFIX  ?= /opt/wonderful/toolchain/gcc-arm-none-eabi/bin/arm-none-eabi-
CC      := $(PREFIX)gcc
OBJCOPY := $(PREFIX)objcopy
NM      := $(PREFIX)nm
SIZE    := $(PREFIX)size

# The image is linked at 0 and at DELTA, the hot path (.hot) at HOT_BASE and at HOT_BASE + DELTA; pack.py diffs
# the links to find the relocations. HOT_BASE is out of BL range of the image, so a direct call between the two
# fails to link instead of breaking once the loader puts them far apart.
DELTA    := 0x00100000
HOT_BASE := 0x01000000
HOT_BASE_MOVED := 0x01100000
# DSPICORA_VERSION=X.Y.Z (release builds) -> RA_VERSION_DEFINES, the version the stub reports in its info block
RA_VERSION_STAMP := build/ra_version.stamp
include ../../../protocol/ra_version.mk

CFLAGS  := -mthumb -mthumb-interwork -mcpu=arm7tdmi -Os -std=gnu17 \
           -ffreestanding -fno-common -ffunction-sections -fdata-sections -fno-jump-tables \
           -Wall -Wextra -Wno-unused-parameter -Werror -I../common $(RA_VERSION_DEFINES)
ASFLAGS := -mcpu=arm7tdmi -x assembler-with-cpp
LDFLAGS := -nostdlib -nostartfiles -Wl,-T,rausb.ld -Wl,--gc-sections -Wl,--no-warn-rwx-segments

BUILD   := build
OBJS    := $(BUILD)/rausb_entry.o $(BUILD)/rausb_hot.o $(BUILD)/rausb.o

all: $(BUILD)/rausb.blob

$(BUILD):
	mkdir -p $@

$(BUILD)/rausb.o: rausb.c ../common/ra_protocol.h Makefile $(RA_VERSION_STAMP) | $(BUILD)
	$(CC) $(CFLAGS) -c -o $@ $<

$(BUILD)/rausb_entry.o: rausb_entry.s Makefile | $(BUILD)
	$(CC) $(ASFLAGS) -c -o $@ $<

$(BUILD)/rausb_hot.o: rausb_hot.s Makefile | $(BUILD)
	$(CC) $(ASFLAGS) -c -o $@ $<

$(BUILD)/rausb_0.elf: $(OBJS) rausb.ld
	$(CC) $(CFLAGS) $(LDFLAGS) -Wl,--defsym=RAUSB_BASE=0 -Wl,--defsym=RAUSB_HOT_BASE=$(HOT_BASE) -o $@ $(OBJS)

$(BUILD)/rausb_1.elf: $(OBJS) rausb.ld
	$(CC) $(CFLAGS) $(LDFLAGS) -Wl,--defsym=RAUSB_BASE=$(DELTA) -Wl,--defsym=RAUSB_HOT_BASE=$(HOT_BASE) -o $@ $(OBJS)

$(BUILD)/rausb_h.elf: $(OBJS) rausb.ld
	$(CC) $(CFLAGS) $(LDFLAGS) -Wl,--defsym=RAUSB_BASE=0 -Wl,--defsym=RAUSB_HOT_BASE=$(HOT_BASE_MOVED) -o $@ $(OBJS)

$(BUILD)/%.bin: $(BUILD)/%.elf
	$(OBJCOPY) -O binary -j .image $< $@

$(BUILD)/%.hot: $(BUILD)/%.elf
	$(OBJCOPY) -O binary -j .hot $< $@

LINKS := 0 1 h
$(BUILD)/rausb.blob: $(foreach n,$(LINKS),$(BUILD)/rausb_$(n).bin $(BUILD)/rausb_$(n).hot) pack.py
	$(NM) $(BUILD)/rausb_0.elf > $(BUILD)/rausb_0.nm
	python3 pack.py $(BUILD)/rausb_0 $(BUILD)/rausb_1 $(BUILD)/rausb_h $(BUILD)/rausb_0.nm $(DELTA) $(HOT_BASE) $@
	$(SIZE) -A $(BUILD)/rausb_0.elf

clean:
	rm -rf $(BUILD)

.PHONY: all clean
