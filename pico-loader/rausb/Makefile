# DSPicoRA stock-firmware stub blob, embedded into Pico Loader built with PICO_RA_STOCK=1.
# Build: make -C pico-loader/rausb  (needs BlocksDS; see Building in the README)

PREFIX  ?= /opt/wonderful/toolchain/gcc-arm-none-eabi/bin/arm-none-eabi-
CC      := $(PREFIX)gcc
OBJCOPY := $(PREFIX)objcopy
NM      := $(PREFIX)nm
SIZE    := $(PREFIX)size

DELTA   := 0x00100000
CFLAGS  := -mthumb -mthumb-interwork -mcpu=arm7tdmi -Os -std=gnu17 \
           -ffreestanding -fno-common -ffunction-sections -fdata-sections -fno-jump-tables \
           -Wall -Wextra -Wno-unused-parameter -Werror -I../common
ASFLAGS := -mcpu=arm7tdmi -x assembler-with-cpp
LDFLAGS := -nostdlib -nostartfiles -Wl,-T,rausb.ld -Wl,--gc-sections -Wl,--no-warn-rwx-segments

BUILD   := build
OBJS    := $(BUILD)/rausb_entry.o $(BUILD)/rausb.o

all: $(BUILD)/rausb.blob

$(BUILD):
	mkdir -p $@

$(BUILD)/rausb.o: rausb.c ../common/ra_protocol.h Makefile | $(BUILD)
	$(CC) $(CFLAGS) -c -o $@ $<

$(BUILD)/rausb_entry.o: rausb_entry.s Makefile | $(BUILD)
	$(CC) $(ASFLAGS) -c -o $@ $<

$(BUILD)/rausb_0.elf: $(OBJS) rausb.ld
	$(CC) $(CFLAGS) $(LDFLAGS) -Wl,--defsym=RAUSB_BASE=0 -o $@ $(OBJS)

$(BUILD)/rausb_1.elf: $(OBJS) rausb.ld
	$(CC) $(CFLAGS) $(LDFLAGS) -Wl,--defsym=RAUSB_BASE=$(DELTA) -o $@ $(OBJS)

$(BUILD)/%.bin: $(BUILD)/%.elf
	$(OBJCOPY) -O binary -j .image $< $@

$(BUILD)/rausb.blob: $(BUILD)/rausb_0.bin $(BUILD)/rausb_1.bin pack.py
	$(NM) $(BUILD)/rausb_0.elf > $(BUILD)/rausb_0.nm
	python3 pack.py $(BUILD)/rausb_0.bin $(BUILD)/rausb_1.bin $(BUILD)/rausb_0.nm $(DELTA) $@
	$(SIZE) $(BUILD)/rausb_0.elf

clean:
	rm -rf $(BUILD)

.PHONY: all clean
