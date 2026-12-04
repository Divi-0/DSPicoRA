// Unit tests of the Connect App's RA loader install (dspicora-app install.c), on a temporary folder that stands in
// for the SD card: install.c is included with its file paths redirected into it.
#define _GNU_SOURCE
#include <ftw.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>
#include "unit.h"

static const char* sdPath(const char* path);

#define fopen(path, mode) fopen(sdPath(path), mode)
#define mkdir(path, mode) mkdir(sdPath(path), mode)
#include "install.c"
#undef fopen
#undef mkdir

// The embedded files (fake/*_bin.h): patterns, and an empty savelist.bin like the real one.
const uint8_t loader9_bin[loader9_bin_size] = { 0x09, 1, 2, 3 };
const uint8_t loader7_bin[loader7_bin_size] = { 0x07, 1, 2, 3 };
const uint8_t aplist_bin[aplist_bin_size] = { 'A', 'P' };
const uint8_t patchlist_bin[patchlist_bin_size] = { 'P', 'L' };
const uint8_t savelist_bin[1];

#define LAUNCHER_PATH9 "/_pico/picoLoader9.bin"
#define LAUNCHER_PATH7 "/_pico/picoLoader7.bin"

static char sRoot[256];
static InstallFileStatus sProgress[INSTALL_FILE_COUNT * 2];
static u32 sProgressIndex[INSTALL_FILE_COUNT * 2];
static int sProgressCount;

static void makeSdCard(void);
static void removeSdCard(void);
static void writeSdFile(const char* path, const void* data, size_t length);
static long readSdFile(const char* path, uint8_t* buffer, size_t size);
static void writeLauncher(const char* text1, const char* text2, uint32_t headerBytes);
static void recordProgress(u32 index, InstallFileStatus status);

// ============================================================================================ RA loader files

TEST(GivenAnSdCardWithoutRaFolder_WhenInstalling_ThenAllFiveFilesAreWritten)
{
    // Arrange
    makeSdCard();
    u32 written = 0;
    char path[64] = "";
    // Act
    InstallResult result = install_files(&written, path, sizeof(path), NULL);
    // Assert
    uint8_t buffer[1024];
    CHECK_EQ(result, INSTALL_OK);
    CHECK_EQ(written, 5);
    CHECK_EQ(readSdFile(RA_LOADER_9_PATH, buffer, sizeof(buffer)), loader9_bin_size);
    CHECK_MEM(buffer, loader9_bin, loader9_bin_size);
    CHECK_EQ(readSdFile(RA_LOADER_7_PATH, buffer, sizeof(buffer)), loader7_bin_size);
    CHECK_EQ(readSdFile(RA_APLIST_PATH, buffer, sizeof(buffer)), aplist_bin_size);
    CHECK_EQ(readSdFile(RA_PATCHLIST_PATH, buffer, sizeof(buffer)), patchlist_bin_size);
    CHECK_EQ(readSdFile(RA_SAVELIST_PATH, buffer, sizeof(buffer)), 0);
}

TEST(GivenAnSdCardWithoutRaFolder_WhenInstalling_ThenEachFileIsReportedCheckedThenWritten)
{
    // Arrange
    makeSdCard();
    u32 written = 0;
    char path[64] = "";
    // Act
    install_files(&written, path, sizeof(path), recordProgress);
    // Assert
    CHECK_EQ(sProgressCount, 10);
    for (int i = 0; i < INSTALL_FILE_COUNT; i++)
    {
        CHECK_EQ(sProgressIndex[2 * i], i);
        CHECK_EQ(sProgress[2 * i], INSTALL_FILE_CHECKING);
        CHECK_EQ(sProgress[2 * i + 1], INSTALL_FILE_WRITTEN);
    }
}

TEST(GivenTheFilesAreInstalled_WhenInstallingAgain_ThenNothingIsWritten)
{
    // Arrange
    makeSdCard();
    u32 written = 0;
    char path[64] = "";
    install_files(&written, path, sizeof(path), NULL);
    // Act
    InstallResult result = install_files(&written, path, sizeof(path), recordProgress);
    // Assert
    CHECK_EQ(result, INSTALL_OK);
    CHECK_EQ(written, 0);
    for (int i = 0; i < INSTALL_FILE_COUNT; i++)
        CHECK_EQ(sProgress[2 * i + 1], INSTALL_FILE_SAME);
}

TEST(GivenOneFileDiffers_WhenInstalling_ThenOnlyItIsWritten)
{
    // Arrange
    makeSdCard();
    u32 written = 0;
    char path[64] = "";
    install_files(&written, path, sizeof(path), NULL);
    uint8_t changed[loader7_bin_size];
    memcpy(changed, loader7_bin, sizeof(changed));
    changed[100] ^= 0xFF;
    writeSdFile(RA_LOADER_7_PATH, changed, sizeof(changed));
    // Act
    install_files(&written, path, sizeof(path), NULL);
    // Assert
    uint8_t buffer[1024];
    CHECK_EQ(written, 1);
    CHECK_EQ(readSdFile(RA_LOADER_7_PATH, buffer, sizeof(buffer)), loader7_bin_size);
    CHECK_MEM(buffer, loader7_bin, loader7_bin_size);
}

TEST(GivenALongerFileOnTheCard_WhenInstalling_ThenItIsReplaced)
{
    // Arrange
    makeSdCard();
    u32 written = 0;
    char path[64] = "";
    install_files(&written, path, sizeof(path), NULL);
    uint8_t longer[aplist_bin_size + 1] = { 0 };
    memcpy(longer, aplist_bin, aplist_bin_size);
    writeSdFile(RA_APLIST_PATH, longer, sizeof(longer));
    // Act
    install_files(&written, path, sizeof(path), NULL);
    // Assert
    uint8_t buffer[1024];
    CHECK_EQ(written, 1);
    CHECK_EQ(readSdFile(RA_APLIST_PATH, buffer, sizeof(buffer)), aplist_bin_size);
}

TEST(GivenAShorterFileOnTheCard_WhenInstalling_ThenItIsReplaced)
{
    // Arrange
    makeSdCard();
    u32 written = 0;
    char path[64] = "";
    install_files(&written, path, sizeof(path), NULL);
    writeSdFile(RA_LOADER_9_PATH, loader9_bin, 10);
    // Act
    install_files(&written, path, sizeof(path), NULL);
    // Assert
    uint8_t buffer[1024];
    CHECK_EQ(written, 1);
    CHECK_EQ(readSdFile(RA_LOADER_9_PATH, buffer, sizeof(buffer)), loader9_bin_size);
}

TEST(GivenAFileThatCantBeWritten_WhenInstalling_ThenTheErrorNamesItsPath)
{
    // Arrange: a folder where patchlist.bin should go
    makeSdCard();
    mkdir(sdPath(RA_LOADER_DIR), 0777);
    mkdir(sdPath(RA_PATCHLIST_PATH), 0777);
    u32 written = 0;
    char path[64] = "";
    // Act
    InstallResult result = install_files(&written, path, sizeof(path), NULL);
    // Assert
    CHECK_EQ(result, INSTALL_ERR_SD_WRITE);
    CHECK_STR(path, RA_PATCHLIST_PATH);
    CHECK_EQ(written, 3);
}

TEST(GivenAnSdCardThatDoesntMount_WhenInstalling_ThenItReportsAReadError)
{
    // Arrange
    makeSdCard();
    gFakeFatMounts = false;
    u32 written = 7;
    char path[64] = "";
    // Act
    InstallResult result = install_files(&written, path, sizeof(path), NULL);
    // Assert
    uint8_t buffer[16];
    CHECK_EQ(result, INSTALL_ERR_SD_READ);
    CHECK_EQ(written, 0);
    CHECK_EQ(readSdFile(RA_LOADER_9_PATH, buffer, sizeof(buffer)), -1);
}

TEST(GivenTheFirstFile_WhenAskedForItsName_ThenItIsTheArm9Loader)
{
    // Arrange: the list install_files manages
    // Act
    const char* name = install_fileName(0);
    // Assert
    CHECK_STR(name, "loader9.bin");
}

TEST(GivenTheLastFile_WhenAskedForItsName_ThenItIsTheSaveList)
{
    // Arrange: the list install_files manages
    // Act
    const char* name = install_fileName(INSTALL_FILE_COUNT - 1);
    // Assert
    CHECK_STR(name, "savelist.bin");
}

// ============================================================================================ Pico Launcher

TEST(GivenNoPicoLauncherOnTheCard_WhenChecked_ThenItIsReportedMissing)
{
    // Arrange
    makeSdCard();
    // Act
    InstallResult result = install_checkLauncher();
    // Assert
    CHECK_EQ(result, INSTALL_ERR_NO_LAUNCHER);
}

TEST(GivenAPicoLauncherWithBothLoaderPaths_WhenChecked_ThenItCanBeStartedInRaMode)
{
    // Arrange
    makeSdCard();
    writeLauncher(LAUNCHER_PATH9, LAUNCHER_PATH7, 0x40);
    // Act
    InstallResult result = install_checkLauncher();
    // Assert
    CHECK_EQ(result, INSTALL_OK);
}

TEST(GivenAPicoLauncherWithOnlyTheArm9LoaderPath_WhenChecked_ThenItIsNotSupported)
{
    // Arrange
    makeSdCard();
    writeLauncher(LAUNCHER_PATH9, "/_pico/other.bin", 0x40);
    // Act
    InstallResult result = install_checkLauncher();
    // Assert
    CHECK_EQ(result, INSTALL_ERR_LAUNCHER);
}

TEST(GivenAPicoLauncherWhosePathsRunOn_WhenChecked_ThenItIsNotSupported)
{
    // Arrange: the redirect replaces whole strings, so the paths must end there
    makeSdCard();
    writeLauncher(LAUNCHER_PATH9 "x", LAUNCHER_PATH7 "x", 0x40);
    // Act
    InstallResult result = install_checkLauncher();
    // Assert
    CHECK_EQ(result, INSTALL_ERR_LAUNCHER);
}

TEST(GivenAPicoLauncherShorterThanItsHeader_WhenChecked_ThenItIsNotSupported)
{
    // Arrange
    makeSdCard();
    writeLauncher(LAUNCHER_PATH9, LAUNCHER_PATH7, 0x20);
    // Act
    InstallResult result = install_checkLauncher();
    // Assert
    CHECK_EQ(result, INSTALL_ERR_LAUNCHER);
}

TEST(GivenAPicoLauncherWithAnEmptyArm9_WhenChecked_ThenItIsNotSupported)
{
    // Arrange
    uint8_t header[0x40] = { 0 };
    makeSdCard();
    writeSdFile(RA_LAUNCHER_PATH, header, sizeof(header));
    // Act
    InstallResult result = install_checkLauncher();
    // Assert
    CHECK_EQ(result, INSTALL_ERR_LAUNCHER);
}

// ============================================================================================ helpers

// Maps a path on the SD card into the test's folder (two buffers: install.c may hold one path while making another).
static const char* sdPath(const char* path)
{
    static char buffers[2][512];
    static int next;
    char* buffer = buffers[next];
    next ^= 1;
    snprintf(buffer, sizeof(buffers[0]), "%s%s", sRoot, path);
    return buffer;
}

// An SD card as Pico Launcher leaves it: /_pico exists, no RA folder yet.
static void makeSdCard(void)
{
    const char* tmp = getenv("TMPDIR");
    snprintf(sRoot, sizeof(sRoot), "%s/dsunit-sd-XXXXXX", tmp && *tmp ? tmp : "/tmp");
    if (!mkdtemp(sRoot))
        FAIL("can't make a temporary folder");
    unit_atEnd(removeSdCard);
    mkdir(sdPath("/_pico"), 0777);
}

static int removeEntry(const char* path, const struct stat* info, int type, struct FTW* ftw)
{
    return remove(path);
}

static void removeSdCard(void)
{
    nftw(sRoot, removeEntry, 16, FTW_DEPTH | FTW_PHYS);
}

static void writeSdFile(const char* path, const void* data, size_t length)
{
    FILE* f = fopen(sdPath(path), "wb");
    if (!f || fwrite(data, 1, length, f) != length || fclose(f) != 0)
        FAIL("can't write %s", path);
}

// The file's length, -1 if it doesn't exist.
static long readSdFile(const char* path, uint8_t* buffer, size_t size)
{
    FILE* f = fopen(sdPath(path), "rb");
    if (!f)
        return -1;
    long length = (long)fread(buffer, 1, size, f);
    fclose(f);
    return length;
}

// A Pico Launcher rom whose arm9 binary contains the two texts (with their NULs); cut after `headerBytes`
// if that is less than the 0x40 bytes install_checkLauncher reads.
static void writeLauncher(const char* text1, const char* text2, uint32_t headerBytes)
{
    static uint8_t rom[0x200 + 0x100];
    memset(rom, 0, sizeof(rom));
    uint32_t arm9Offset = 0x200, arm9Size = 0x100;
    memcpy(rom + 0x20, &arm9Offset, 4);
    memcpy(rom + 0x2C, &arm9Size, 4);
    memset(rom + arm9Offset, 0xEE, arm9Size);
    strcpy((char*)rom + arm9Offset + 0x10, text1);
    strcpy((char*)rom + arm9Offset + 0x80, text2);
    writeSdFile(RA_LAUNCHER_PATH, rom, headerBytes < 0x40 ? headerBytes : sizeof(rom));
}

static void recordProgress(u32 index, InstallFileStatus status)
{
    if (sProgressCount < INSTALL_FILE_COUNT * 2)
    {
        sProgressIndex[sProgressCount] = index;
        sProgress[sProgressCount] = status;
        sProgressCount++;
    }
}
