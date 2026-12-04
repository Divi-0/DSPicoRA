// Stands in for the header BlocksDS generates for the embedded loader9.bin; the install tests define the data.
#pragma once
#include <stdint.h>

#define loader9_bin_size (600)
extern const uint8_t loader9_bin[600];
