// Stands in for the header BlocksDS generates for the embedded loader7.bin; the install tests define the data.
#pragma once
#include <stdint.h>

#define loader7_bin_size (300)
extern const uint8_t loader7_bin[300];
