// Installs the RA loader files built into the app into their own folder (RA_LOADER_DIR), and checks that the
// SD card's Pico Launcher can be started in RA mode. The stock files in /_pico are only read, never written.

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <fat.h>
#include <nds.h>
#include <nds/arm9/dldi.h>
#include "ra_protocol.h"
#include "install.h"

#include "loader9_bin.h"
#include "loader7_bin.h"
#include "aplist_bin.h"
#include "patchlist_bin.h"
#include "savelist_bin.h"

typedef struct
{
    const char* path;
    const u8* data;
    size_t size;
} embedded_file_t;

// Fills `error` and returns false on failure.
static bool sameContent(const char* path, const u8* data, size_t size)
{
    FILE* f = fopen(path, "rb");
    if (!f)
        return false;
    static u8 buffer[4096];
    size_t offset = 0;
    bool same = true;
    for (;;)
    {
        size_t n = fread(buffer, 1, sizeof(buffer), f);
        if (n == 0)
            break;
        if (offset + n > size || memcmp(buffer, data + offset, n) != 0)
        {
            same = false;
            break;
        }
        offset += n;
    }
    fclose(f);
    return same && offset == size;
}

static bool writeFile(const char* path, const u8* data, size_t size)
{
    FILE* f = fopen(path, "wb");
    if (!f)
        return false;
    bool ok = fwrite(data, 1, size, f) == size;
    ok = (fclose(f) == 0) && ok;
    return ok && sameContent(path, data, size);
}

static const char* const sPaths[INSTALL_FILE_COUNT] =
{
    RA_LOADER_9_PATH, RA_LOADER_7_PATH, RA_APLIST_PATH, RA_PATCHLIST_PATH, RA_SAVELIST_PATH,
};

const char* install_fileName(u32 index)
{
    const char* slash = strrchr(sPaths[index], '/');
    return slash ? slash + 1 : sPaths[index];
}

InstallResult install_files(u32* written, char* path, u32 pathSize, void (*progress)(u32 index, InstallFileStatus status))
{
    const embedded_file_t files[INSTALL_FILE_COUNT] =
    {
        { RA_LOADER_9_PATH, loader9_bin, loader9_bin_size },
        { RA_LOADER_7_PATH, loader7_bin, loader7_bin_size },
        { RA_APLIST_PATH, aplist_bin, aplist_bin_size },
        { RA_PATCHLIST_PATH, patchlist_bin, patchlist_bin_size },
        { RA_SAVELIST_PATH, savelist_bin, savelist_bin_size },
    };
    *written = 0;

    dldiSetMode(DLDI_MODE_ARM9); // the card bus stays with the ARM9, where the USB commands run too
    if (!fatInitDefault())
        return INSTALL_ERR_SD_READ;
    mkdir(RA_LOADER_DIR, 0777); // fails harmlessly if it exists
    for (u32 i = 0; i < INSTALL_FILE_COUNT; i++)
    {
        if (progress)
            progress(i, INSTALL_FILE_CHECKING);
        if (sameContent(files[i].path, files[i].data, files[i].size))
        {
            if (progress)
                progress(i, INSTALL_FILE_SAME);
            continue;
        }
        if (!writeFile(files[i].path, files[i].data, files[i].size))
        {
            snprintf(path, pathSize, "%s", files[i].path);
            return INSTALL_ERR_SD_WRITE;
        }
        (*written)++;
        if (progress)
            progress(i, INSTALL_FILE_WRITTEN);
    }
    return INSTALL_OK;
}

static bool contains(const u8* data, u32 size, const char* text)
{
    u32 length = strlen(text) + 1;
    for (u32 i = 0; i + length <= size; i++)
    {
        if (data[i] == (u8)text[0] && memcmp(data + i, text, length) == 0)
            return true;
    }
    return false;
}

InstallResult install_checkLauncher(void)
{
    FILE* f = fopen(RA_LAUNCHER_PATH, "rb");
    if (!f)
        return INSTALL_ERR_NO_LAUNCHER;
    u32 header[0x40 / 4];
    bool ok = fread(header, 1, sizeof(header), f) == sizeof(header);
    u32 arm9Offset = header[0x20 / 4], arm9Size = header[0x2C / 4];
    u8* arm9 = ok && arm9Size > 0 && arm9Size <= 0x3BFE00 ? malloc(arm9Size) : NULL;
    ok = arm9 && fseek(f, arm9Offset, SEEK_SET) == 0 && fread(arm9, 1, arm9Size, f) == arm9Size;
    fclose(f);
    // The RA loader redirects exactly these strings in the launcher's memory copy (NdsLoader.cpp). Put together
    // at runtime, so this app doesn't contain them itself (it would be redirected when started from RA mode).
    char path9[32], path7[32];
    strcpy(path9, "/_pico/");
    strcat(path9, "picoLoader9.bin");
    strcpy(path7, "/_pico/");
    strcat(path7, "picoLoader7.bin");
    bool found = ok && contains(arm9, arm9Size, path9) && contains(arm9, arm9Size, path7);
    free(arm9);
    return found ? INSTALL_OK : INSTALL_ERR_LAUNCHER;
}
