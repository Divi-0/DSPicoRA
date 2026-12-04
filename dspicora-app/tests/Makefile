# Unit tests of the Connect App (src/arm9/source: dsusb.c, main.c, install.c), against the simulated DSpico and PC
# of ds-testkit. The app's sources see a fake libnds (fake/); app_tests.c and install_tests.c include main.c and
# install.c. Usage: see ds-testkit/testkit.mk (make, make run FILTER=…).

KIT       := ../../ds-testkit
APP       := ../src/arm9/source
TEST_OBJS := card_sim.o fake_nds.o fake_ui.o dsusb.o dsusb_tests.o app_tests.o install_tests.o
INC       := -I. -Ifake -I$(KIT) -I$(APP) -I../../protocol

include $(KIT)/testkit.mk

HEADERS := $(wildcard *.h fake/*.h fake/nds/*.h fake/nds/arm9/*.h $(APP)/*.h) $(KIT_HEADERS) ../../protocol/ra_protocol.h

$(BUILD)/dsusb.o: $(APP)/dsusb.c $(HEADERS) | $(BUILD)
	$(HOSTCC) $(CFLAGS) $(INC) -c $< -o $@

$(BUILD)/app_tests.o: app_tests.c $(APP)/main.c $(HEADERS) | $(BUILD)
	$(HOSTCC) $(CFLAGS) $(INC) -c $< -o $@

$(BUILD)/install_tests.o: install_tests.c $(APP)/install.c $(HEADERS) | $(BUILD)
	$(HOSTCC) $(CFLAGS) $(INC) -c $< -o $@

$(BUILD)/%.o: %.c $(HEADERS) | $(BUILD)
	$(HOSTCC) $(CFLAGS) $(INC) -c $< -o $@
