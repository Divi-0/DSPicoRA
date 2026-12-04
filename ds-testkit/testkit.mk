# Shared build of the DS apps' unit tests (pico-loader/tests, dspicora-app/tests): the test runner (unit.c), the
# simulated DSpico with stock firmware (simcart.c) and the simulated PC (simhost.c). The tests build for and run
# on a Linux PC as 32-bit code (pointers fit 32-bit words, as on the DS; needs gcc-multilib).
#
# A tests Makefile sets KIT (this folder), TEST_OBJS (its own objects) and INC, includes this file, then adds its
# rules. Targets:
#   make                      build and run every test
#   make run FILTER=Watch     only tests whose name (or file) contains "Watch"
#   make run VERBOSE=1        list every test

HOSTCC  ?= gcc
BUILD   ?= build
CFLAGS  := -m32 -std=gnu17 -O1 -g -Wall -Wextra -Wno-unused-parameter -Werror -fno-strict-aliasing
LDFLAGS := -m32

KIT_HEADERS := $(wildcard $(KIT)/*.h)
OBJS        := $(addprefix $(BUILD)/,unit.o simcart.o simhost.o $(TEST_OBJS))

all: run

$(BUILD):
	mkdir -p $@

$(BUILD)/%.o: $(KIT)/%.c $(KIT_HEADERS) | $(BUILD)
	$(HOSTCC) $(CFLAGS) -I$(KIT) -c $< -o $@

$(BUILD)/tests: $(OBJS)
	$(HOSTCC) $(LDFLAGS) -o $@ $^

run: $(BUILD)/tests
	$(abspath $(BUILD))/tests $(if $(VERBOSE),-v) $(FILTER)

clean:
	rm -rf $(BUILD)

.PHONY: all run clean
