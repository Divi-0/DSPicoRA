// DSPicoRA shared protocol definitions.
// Canonical copy: protocol/ra_protocol.h
// The copy in pico-loader/src/common must stay identical. Do not edit the copies.
//
// Used by: the in-game stub (Pico Loader, ARM7 assembly: only the #defines),
//          the DSpico firmware (C/C++), and the PC side (C++/Python).
// All multi-byte fields are little-endian. See PROTOCOL.md for the full description.
#pragma once

#define RA_PROTOCOL_VERSION         1

// ---- Card commands (unscrambled game mode). First command byte; the other 7 are zero. ----
#define RA_CMD_STATUS               0xEC    // cart -> DS, 4 bytes
#define RA_CMD_PUSH                 0xED    // DS -> cart, 512 bytes (one frame packet)
#define RA_CMD_PULL                 0xEE    // cart -> DS, 512 bytes (one control block)

#define RA_BLOCK_SIZE               512

// ---- RA_STATUS response word ----
#define RA_STATUS_HOST_READY        (1 << 0)   // USB configured and the PC has the port open (DTR)
#define RA_STATUS_PULL_PENDING      (1 << 1)   // a control block is waiting for RA_PULL
#define RA_STATUS_TX_FREE_SHIFT     8           // bits 8-15: free frame packet slots in the firmware
#define RA_STATUS_TX_FREE_MASK      0xFF
#define RA_STATUS_VERSION_SHIFT     16          // bits 16-31: RA_PROTOCOL_VERSION of the firmware

// ---- Frame packet (DS -> PC), exactly RA_BLOCK_SIZE bytes ----
#define RA_FRAME_MAGIC              0x31464152 // "RAF1"
#define RA_FRAME_HEADER_SIZE        32
#define RA_FRAME_PAYLOAD_MAX        (RA_BLOCK_SIZE - RA_FRAME_HEADER_SIZE)

// Stock-firmware path (the DS drives USB itself): same header, but the packet is only
// RA_FRAME_HEADER_SIZE + payload length bytes long, so small packets need no help from the DS to go out.
#define RA_FRAME2_MAGIC             0x32464152 // "RAF2"

// Byte offsets inside the frame packet header (the stub is assembly, so offsets are explicit).
#define RA_FRAME_OFS_MAGIC          0x00    // u32 RA_FRAME_MAGIC
#define RA_FRAME_OFS_FRAME          0x04    // u32 VBlank counter of the stub (counts every VBlank)
#define RA_FRAME_OFS_SEQ            0x08    // u32 number of packets sent so far (gaps = lost packets)
#define RA_FRAME_OFS_LIST_VERSION   0x0C    // u16 version of the watch list the payload was read with
#define RA_FRAME_OFS_PAYLOAD_LEN    0x0E    // u16 payload bytes used
#define RA_FRAME_OFS_SKIP_OWNER     0x10    // u32 VBlanks skipped: slot-1 mapped to the ARM9
#define RA_FRAME_OFS_SKIP_LOCK      0x14    // u32 VBlanks skipped: SDK card lock held, or bus busy
#define RA_FRAME_OFS_SKIP_HOST      0x18    // u32 VBlanks skipped: no PC, or no free slot in the firmware
#define RA_FRAME_OFS_GAMECODE       0x1C    // u32 game code from the rom header
#define RA_FRAME_OFS_PAYLOAD        0x20

// ---- Control block (PC -> DS), exactly RA_BLOCK_SIZE bytes ----
// Version 1 knows one block type: a flat watch list. Pointer chains come in protocol version 2.
#define RA_WATCH_MAGIC              0x31574152 // "RAW1"
#define RA_WATCH_OFS_MAGIC          0x00    // u32 RA_WATCH_MAGIC
#define RA_WATCH_OFS_VERSION        0x04    // u16 list version, echoed in RA_FRAME_OFS_LIST_VERSION
#define RA_WATCH_OFS_COUNT          0x06    // u16 number of entries
#define RA_WATCH_OFS_ENTRIES        0x08
#define RA_WATCH_ENTRY_SIZE         8       // u32 address, u32 size in bytes
#define RA_WATCH_MAX_ENTRIES        ((RA_BLOCK_SIZE - RA_WATCH_OFS_ENTRIES) / RA_WATCH_ENTRY_SIZE)

// Entries outside main RAM are sent as zeros of their size; the copy stops at RA_FRAME_PAYLOAD_MAX bytes.
#define RA_WATCH_ADDR_MIN           0x02000000
#define RA_WATCH_ADDR_END           0x03000000

// ---- Stock-firmware path, protocol 2 (the rausb stub; PROTOCOL.md "Stock-firmware path") ----
#define RA_STOCK_PROTOCOL_VERSION   2

// Version of the DS-side build (stub, RA loader, dspicora.nds), reported in the info block. The companion sends it
// as the "core" part of its User-Agent (dspicora-stub/MAJOR.MINOR.PATCH). Not set here: release builds take it from
// the release tag (make DSPICORA_VERSION=X.Y.Z, see ra_version.mk). A build without it reports 0, i.e. no version.
#ifndef RA_STUB_VERSION_MAJOR
#define RA_STUB_VERSION_MAJOR       0
#endif
#ifndef RA_STUB_VERSION_MINOR
#define RA_STUB_VERSION_MINOR       0
#endif
#ifndef RA_STUB_VERSION_PATCH
#define RA_STUB_VERSION_PATCH       0
#endif
#define RA_STUB_VERSION            ((RA_STUB_VERSION_MAJOR << 16) | (RA_STUB_VERSION_MINOR << 8) | RA_STUB_VERSION_PATCH)

// Watch blocks may be short: 8 + 8 * count bytes (under 64 bytes = one USB packet, adopted within a frame).
// The size word of an entry carries flags in its upper bits. Lists without flags work as in version 1.
#define RA_WATCH_SIZE_MASK          0x0000FFFF  // bytes to copy
#define RA_WATCH_FLAG_SET_BASE      0x40000000  // 4-byte entry: after copying, its value becomes the base
#define RA_WATCH_FLAG_RELATIVE      0x80000000  // address = base + entry address (mod 2^32)
// The base starts invalid in each frame. A SET_BASE entry whose address is invalid (outside main RAM,
// or relative to an invalid base) or whose size isn't 4 makes the base invalid; relative entries
// read while it is invalid are sent as zeros. Chains of any depth: several SET_BASE entries in a row.

// Virtual watch addresses served by the stub instead of RAM (outside main RAM, so older stubs send zeros).
#define RA_INFO_VADDR               0x0F000100  // rausb info block, RA_INFO_SIZE bytes
#define RA_INFO_MAGIC               0x31494152  // "RAI1"
#define RA_INFO_SIZE                32
#define RA_INFO_OFS_MAGIC           0x00    // u32 RA_INFO_MAGIC
#define RA_INFO_OFS_PROTOCOL        0x04    // u16 RA_STOCK_PROTOCOL_VERSION of the stub
#define RA_INFO_OFS_FEATURES        0x06    // u16 RA_INFO_FEATURE_*
#define RA_INFO_OFS_GAMECODE        0x08    // u32 game code from the rom header
#define RA_INFO_OFS_HASH            0x0C    // u8[16] RetroAchievements game hash (MD5, rc_hash_nintendo_ds)
#define RA_INFO_OFS_STUB_VERSION    0x1C    // u32 RA_STUB_VERSION of the build (0 = older stub without one)
#define RA_INFO_FEATURE_HASH        (1 << 0)    // the hash field is valid (the loader computed it)
#define RA_INFO_FEATURE_CHAINS      (1 << 1)    // RA_WATCH_FLAG_* are understood
#define RA_INFO_FEATURE_SHORT_BLOCK (1 << 2)    // short watch blocks are accepted
#define RA_INFO_FEATURE_STATS       (1 << 3)    // window statistics at 0x0F000000
#define RA_INFO_FEATURE_TX_WAIT     (1 << 4)    // the window waits for long frame packets: 60/s up to ~273 B payload
#define RA_INFO_FEATURE_CONNECT_APP (1 << 5)    // not a game: the Connect App (dspicora.nds), see RA_HELLO_*
#define RA_INFO_FEATURE_CHEATS_OFF  (1 << 6)    // the launcher asked for cheats; the loader left them out for RA

// ---- Connect App (stock-firmware path, PROTOCOL.md "Connect App and hand-over") ----
// The Connect App (dspicora.nds) sets up USB and waits for the companion. The companion answers its info
// block (RA_INFO_FEATURE_CONNECT_APP) with a hello block; the app then leaves a hand-over record in the
// firmware's buffer of an unused endpoint (E9 without starting a transfer) and exits to Pico Launcher.
// The RASTOCK loader installs the stub only for a game started while a valid record is there, consumes
// it, and the stub takes over the running USB device instead of initializing it again (E8 01).
// Files dspicora.nds installs (copies built into the app; written when missing or different). The stock files
// in /_pico are never touched. The loader paths replace "/_pico/picoLoader9.bin" / "...7.bin" in the memory copy
// of Pico Launcher, so they must not be longer than those (22 characters).
#define RA_LOADER_DIR               "/_pico/ra"
#define RA_LOADER_9_PATH            "/_pico/ra/loader9.bin"
#define RA_LOADER_7_PATH            "/_pico/ra/loader7.bin"
#define RA_APLIST_PATH              "/_pico/ra/aplist.bin"
#define RA_PATCHLIST_PATH           "/_pico/ra/patchlist.bin"
#define RA_SAVELIST_PATH            "/_pico/ra/savelist.bin"
#define RA_LAUNCHER_PATH            "/_picoboot.nds" // what the DSpico boots; started in RA mode by the app

#define RA_HELLO_MAGIC              0x31434152 // "RAC1": companion -> Connect App, one short USB packet
#define RA_HELLO_SIZE               32
#define RA_HELLO_OFS_MAGIC          0x00    // u32 RA_HELLO_MAGIC
#define RA_HELLO_OFS_VERSION        0x04    // u16 echoed in RA_FRAME_OFS_LIST_VERSION (like a watch list)
#define RA_HELLO_OFS_FLAGS          0x06    // u16 RA_HELLO_FLAG_*
#define RA_HELLO_OFS_USER           0x08    // char[24] RetroAchievements user name, NUL padded
#define RA_HELLO_FLAG_LOGGED_IN     (1 << 0)

#define RA_HANDOFF_EP               0x0F    // firmware buffer of OUT endpoint 15 (unused by the CDC device)
#define RA_HANDOFF_MAGIC            0x31484152 // "RAH1"
#define RA_HANDOFF_SIZE             32
#define RA_HANDOFF_OFS_MAGIC        0x00    // u32 RA_HANDOFF_MAGIC
#define RA_HANDOFF_OFS_CHECK        0x04    // u32 ~RA_HANDOFF_MAGIC
#define RA_HANDOFF_OFS_VERSION      0x08    // u16 1
#define RA_HANDOFF_OFS_FLAGS        0x0A    // u16 RA_HANDOFF_FLAG_*
#define RA_HANDOFF_OFS_LINE_CODING  0x0C    // u8[7] CDC line coding, u8 pad
#define RA_HANDOFF_OFS_SEQ          0x14    // u32 frame packets the Connect App sent (diagnostics)
#define RA_HANDOFF_OFS_RESERVED     0x18    // u32 zero
#define RA_HANDOFF_OFS_SUM          0x1C    // u32 sum of the words 0x00..0x18
#define RA_HANDOFF_FLAG_CONFIGURED  (1 << 0)    // SET_CONFIGURATION(1) done, endpoints open
#define RA_HANDOFF_FLAG_DTR         (1 << 1)    // the PC has the port open
#define RA_HANDOFF_FLAG_RX_ARMED    (1 << 2)    // a 512-byte OUT transfer is pending on 0x02
#define RA_HANDOFF_FLAG_TX_BUSY     (1 << 3)    // an IN transfer on 0x82 hasn't completed yet

// ---- USB init counter (stock firmware) ----
// Every E8 01 (USB init) takes one of the firmware's shared IRQ handler slots for good (dcd_init ->
// irq_add_shared_handler; a card reset doesn't free it). The Pico SDK has 4 and the firmware's GPIO callback
// holds one, so the 4th init hits a hard_assert and the firmware hangs until the cart loses power.
// Everything that sends E8 01 (dspicora.nds, the USB test ROM, the stub) counts its inits in this record,
// in the firmware buffer of another unused endpoint, and refuses an init past the limit. The buffer is
// zeroed when the cart powers up, like the slots; all zero = no init yet. Write it with E9 (no transfer)
// before the E8 01 and read it back: if it didn't stick, don't init.
#define RA_USB_INITS_EP             0x0E    // firmware buffer of OUT endpoint 14 (unused by the CDC device)
#define RA_USB_INITS_MAGIC          0x31494152 // "RAI1"
#define RA_USB_INITS_SIZE           16
#define RA_USB_INITS_OFS_MAGIC      0x00    // u32 RA_USB_INITS_MAGIC
#define RA_USB_INITS_OFS_CHECK      0x04    // u32 ~RA_USB_INITS_MAGIC
#define RA_USB_INITS_OFS_COUNT      0x08    // u32 E8 01 sent since the cart powered up
#define RA_USB_INITS_OFS_COUNT_INV  0x0C    // u32 ~count
#define RA_USB_INITS_LIMIT          3

// ---- USB identity (CDC-ACM) ----
// pid.codes test PID: fine for development, must be replaced by an allocated PID before any release.
#define RA_USB_VID                  0x1209
#define RA_USB_PID                  0x0001
