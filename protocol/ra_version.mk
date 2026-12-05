# Version of the DS-side build (RA_STUB_VERSION in ra_protocol.h), included by the stub's and the Connect App's
# Makefiles. Release builds pass the release tag's version: make DSPICORA_VERSION=X.Y.Z (minor and patch 0-255).
# Without it, RA_VERSION_DEFINES stays empty and the build reports 0, i.e. no version.
RA_VERSION_DEFINES :=
ifneq ($(strip $(DSPICORA_VERSION)),)
RA_VERSION_PARTS := $(subst ., ,$(DSPICORA_VERSION))
# The same rules as the release tag: decimal parts without leading zeros (C reads 010 as octal 8 and fails on 08),
# not 0.0.0 (a build without a version), major at most 65535, minor and patch at most 255 (packed into one u32).
RA_VERSION_CHECK := $(shell v='$(DSPICORA_VERSION)'; \
    echo "$$v" | grep -Eqx '(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)' && [ "$$v" != 0.0.0 ] && \
    IFS=. && set -- $$v && [ "$$1" -le 65535 ] && [ "$$2" -le 255 ] && [ "$$3" -le 255 ] && echo ok)
ifneq ($(RA_VERSION_CHECK),ok)
$(error DSPICORA_VERSION must be X.Y.Z without leading zeros, not 0.0.0, with X <= 65535 and Y, Z <= 255; got '$(DSPICORA_VERSION)')
endif
RA_VERSION_DEFINES := -DRA_STUB_VERSION_MAJOR=$(word 1,$(RA_VERSION_PARTS)) \
                      -DRA_STUB_VERSION_MINOR=$(word 2,$(RA_VERSION_PARTS)) \
                      -DRA_STUB_VERSION_PATCH=$(word 3,$(RA_VERSION_PARTS))
endif

# RA_VERSION_STAMP (set before the include): a file holding RA_VERSION_DEFINES, rewritten only when they change.
# Objects built with the defines depend on it, so a build with another DSPICORA_VERSION (or none) rebuilds them.
ifneq ($(RA_VERSION_STAMP),)
# x marks that the file exists: a missing one differs from empty defines too
ifneq ($(if $(wildcard $(RA_VERSION_STAMP)),x$(file <$(RA_VERSION_STAMP))),x$(RA_VERSION_DEFINES))
$(shell mkdir -p $(dir $(RA_VERSION_STAMP)))
$(file >$(RA_VERSION_STAMP),$(RA_VERSION_DEFINES))
endif
endif
