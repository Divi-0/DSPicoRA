// Stands in for the header BlocksDS generates for the embedded patchlist.bin; the install tests define the data.
#pragma once
#include <stdint.h>

#define patchlist_bin_size (50)
extern const uint8_t patchlist_bin[50];
