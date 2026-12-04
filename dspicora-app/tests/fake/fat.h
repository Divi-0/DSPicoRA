// libfat for the Connect App's unit tests (fake_nds.c).
#pragma once
#include <stdbool.h>

bool fatInitDefault(void);

extern bool gFakeFatMounts; // what fatInitDefault returns (default true)
