#pragma once
// DSPicoRA: small MD5 (RFC 1321) for the RetroAchievements game hash, computed while the rom loads.

#include <nds/ndstypes.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct
{
    u32 state[4];
    u32 lengthLo, lengthHi; // bytes hashed so far
    u8 buffer[64];
} ra_md5_t;

void ra_md5Init(ra_md5_t* md5);
void ra_md5Append(ra_md5_t* md5, const void* data, u32 length);
void ra_md5Finish(ra_md5_t* md5, u8 digest[16]);

#ifdef __cplusplus
}
#endif
