#pragma once
#include <nds/ndstypes.h>

typedef enum
{
    INSTALL_OK,
    INSTALL_ERR_SD_READ,     // the SD card can't be opened
    INSTALL_ERR_SD_WRITE,    // a file couldn't be written (the path is filled in)
    INSTALL_ERR_NO_LAUNCHER, // RA_LAUNCHER_PATH missing
    INSTALL_ERR_LAUNCHER,    // RA_LAUNCHER_PATH without the loader paths the RA loader redirects
} InstallResult;

typedef enum
{
    INSTALL_FILE_CHECKING,
    INSTALL_FILE_SAME,
    INSTALL_FILE_WRITTEN,
} InstallFileStatus;

#define INSTALL_FILE_COUNT 5

// The name (without folder) of file `index` that install_files manages.
const char* install_fileName(u32 index);

// Writes the built-in RA loader files to RA_LOADER_DIR where they are missing or differ. `written` counts the
// files written; `progress` (may be NULL) is called as each file is checked and done. On INSTALL_ERR_SD_WRITE the
// file's path goes to `path`.
InstallResult install_files(u32* written, char* path, u32 pathSize, void (*progress)(u32 index, InstallFileStatus status));

// Checks that RA_LAUNCHER_PATH contains the loader paths the RA loader redirects.
InstallResult install_checkLauncher(void);
