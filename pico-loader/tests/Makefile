# Unit tests of the in-game stub (src/rausb/rausb.c), against the simulated DSpico and PC of ds-testkit.
# rausb_tests.c includes rausb.c built with RAUSB_HOST_TEST: its registers are simulated (rausb_host_regs.h,
# simregs.c), so its own card bus code runs. Usage: see ds-testkit/testkit.mk (make, make run FILTER=…).

KIT       := ../../ds-testkit
STUB      := ../src/rausb
TEST_OBJS := simregs.o rausb_tests.o
INC       := -I. -I$(KIT) -I$(STUB) -I../src/common

include $(KIT)/testkit.mk

HEADERS := $(wildcard *.h) $(KIT_HEADERS) ../src/common/ra_protocol.h

$(BUILD)/rausb_tests.o: rausb_tests.c $(STUB)/rausb.c $(HEADERS) | $(BUILD)
	$(HOSTCC) $(CFLAGS) -DRAUSB_HOST_TEST $(INC) -c $< -o $@

$(BUILD)/simregs.o: simregs.c $(HEADERS) | $(BUILD)
	$(HOSTCC) $(CFLAGS) $(INC) -c $< -o $@
