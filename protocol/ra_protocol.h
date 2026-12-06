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
#define RA_INFO_FEATURE_LONG_LISTS  (1 << 7)    // RAW2 lists (several blocks, groups) and RAF3 frames; see RA_INFO2_*
#define RA_INFO_FEATURE_INDEX       (1 << 8)    // RA_WATCH_FLAG_KEEP_INDEX / _ADD_INDEX are understood
#define RA_INFO_FEATURE_DELTA       (1 << 9)    // delta packets (RA_WATCH2_FLAG_DELTA, RA_FRAME3_GROUP_DELTA)
#define RA_INFO_FEATURE_MASKED_BASE (1 << 10)   // SET_BASE entries may carry a pointer mask (RA_WATCH_BASE_BITS_MASK)
#define RA_INFO_FEATURE_BACKLOG     (1 << 11)   // group 0 of VBlanks it can't send, later (RA_WATCH2_FLAG_BACKLOG, RAF4)

// Second info block, right behind the first (older stubs send zeros for it). Valid with RA_INFO_FEATURE_LONG_LISTS.
#define RA_INFO2_VADDR              (RA_INFO_VADDR + RA_INFO_SIZE)
#define RA_INFO2_SIZE               16
#define RA_INFO2_OFS_MAX_ENTRIES    0x00    // u16 entries a RAW2 list may hold
#define RA_INFO2_OFS_MAX_GROUPS     0x02    // u16 groups a RAW2 list may have
#define RA_INFO2_OFS_GROUP_PAYLOAD  0x04    // u16 payload bytes of one group (more is cut off)
#define RA_INFO2_OFS_WINDOW_LINES   0x06    // u16 scanlines after which a window starts no further group packet
#define RA_INFO2_OFS_TX_WAIT        0x08    // u16 scanlines a window waits at most for one frame packet to go out
#define RA_INFO2_OFS_DELTA_BYTES    0x0A    // u16 bytes the stub keeps to tell what changed (0: no delta packets)
#define RA_INFO2_OFS_BACKLOG_BYTES  0x0C    // u16 bytes of the backlog queue (0 from stubs without RA_INFO_FEATURE_BACKLOG)
#define RA_INFO2_OFS_RESERVED       0x0E    // 2 bytes, zero

// ---- Long watch lists: RAW2 blocks, groups, RAF3 frames (stock path, RA_INFO_FEATURE_LONG_LISTS) ----
// A list sent in several blocks. Every block but the last is exactly RA_BLOCK_SIZE bytes (RA_WATCH2_BLOCK_ENTRIES
// entries), so USB packet boundaries match block boundaries even when the PC's writes run together; the last one
// is 16 + 8 * count bytes, padded by 8 if that is a multiple of 64. Block i holds entries from
// i * RA_WATCH2_BLOCK_ENTRIES on. The stub adopts the list when every block of one version has arrived; from the
// first block of a new version on it sends no payload (list version 0) and reports the loading in RA_FRAME3_*.
#define RA_WATCH2_MAGIC             0x32574152 // "RAW2"
#define RA_WATCH2_OFS_MAGIC         0x00    // u32 RA_WATCH2_MAGIC
#define RA_WATCH2_OFS_VERSION       0x04    // u16 list version
#define RA_WATCH2_OFS_COUNT         0x06    // u16 entries in this block
#define RA_WATCH2_OFS_BLOCK         0x08    // u8 index of this block
#define RA_WATCH2_OFS_BLOCKS        0x09    // u8 blocks in the list
#define RA_WATCH2_OFS_TOTAL         0x0A    // u16 entries in the whole list
#define RA_WATCH2_OFS_FLAGS         0x0C    // u32 RA_WATCH2_FLAG_* (zero from PCs before delta packets)
#define RA_WATCH2_FLAG_DELTA        (1 << 0)    // the PC decodes delta packets (stubs with RA_INFO_FEATURE_DELTA)
#define RA_WATCH2_FLAG_BACKLOG      (1 << 1)    // the PC takes RAF4 backlog packets (stubs with RA_INFO_FEATURE_BACKLOG)
#define RA_WATCH2_OFS_ENTRIES       0x10
#define RA_WATCH2_BLOCK_ENTRIES     ((RA_BLOCK_SIZE - RA_WATCH2_OFS_ENTRIES) / RA_WATCH_ENTRY_SIZE) // 62
// Groups: the list is cut into groups by this flag in the size word, on the first entry of every group but group 0
// (on entry 0 it leaves group 0 empty). Each group's payload is built on its own: the base of pointer chains starts
// invalid in every group, and the payload is cut at RA_INFO2_OFS_GROUP_PAYLOAD bytes per group. Group 0 goes out
// in every window; the others take turns after it, as many per window as the window's time allows.
#define RA_WATCH_FLAG_GROUP         0x20000000

// Indexed pointers (RA_INFO_FEATURE_INDEX): a pointer picked from a table by a value the game keeps elsewhere, e.g.
// base = [table] + 4 * [slot]. The stub keeps one index next to the base; like the base it starts invalid in every
// group. Lists without these flags work as before.
#define RA_WATCH_FLAG_KEEP_INDEX    0x08000000  // a 1-, 2- or 4-byte entry: after copying, its value (zero-extended)
                                                // becomes the index; sent as zeros or truncated: the index is invalid
#define RA_WATCH_FLAG_ADD_INDEX     0x04000000  // size 0, reads nothing: base += index * entry address (mod 2^32);
                                                // an invalid index makes the base invalid

// Masked bases (RA_INFO_FEATURE_MASKED_BASE): pointers resolved the way RetroAchievements resolves them. A SET_BASE
// entry may carry the width n (1-32) of the mask the achievement set applies to the pointer (a 24-bit read is n = 24,
// an "& 0x1FFFFFF" n = 25, a plain 32-bit read n = 32). Its base is then 0x02000000 + (value & (2^n - 1)) (mod 2^32),
// the DS address of the RA address the set computes, so relative entries read what an emulator reads at
// (value & mask) + offset: the start of main RAM behind a null pointer, and zeros where that lands outside main RAM
// (0x02000000-0x02FFFFFF, where a DS repeats its 4 MiB). n = 0: the base is the value itself (lists without masks).
#define RA_WATCH_BASE_BITS_SHIFT    16
#define RA_WATCH_BASE_BITS_MASK     0x003F0000  // n, in bits 16-21 of a SET_BASE entry's size word

// RAF3: frame packets for a RAW2 list. Same 32-byte header as RAF2 except bytes 0x10-0x1B; the payload holds one
// group. The skip counters are the low 16 bits of RAF2's.
#define RA_FRAME3_MAGIC             0x33464152 // "RAF3"
#define RA_FRAME3_OFS_GROUP         0x10    // u8 group whose payload this packet carries
#define RA_FRAME3_OFS_GROUPS        0x11    // u8 groups in the list (0 = no list)
#define RA_FRAME3_OFS_SKIP_OWNER    0x12    // u16 VBlanks skipped: slot-1 mapped to the ARM9
#define RA_FRAME3_OFS_SKIP_LOCK     0x14    // u16 VBlanks skipped: SDK card lock held, or bus busy
#define RA_FRAME3_OFS_SKIP_HOST     0x16    // u16 VBlanks skipped: no PC, or the last packet not out yet
#define RA_FRAME3_OFS_LOADING       0x18    // u16 version of a RAW2 list still arriving (0 = none)
#define RA_FRAME3_OFS_LOADED        0x1A    // u8 blocks of it received
#define RA_FRAME3_OFS_LOAD_BLOCKS   0x1B    // u8 blocks in it

// Delta packets (RA_INFO_FEATURE_DELTA, only for a RAW2 list with RA_WATCH2_FLAG_DELTA). A RAF3 packet whose group
// byte has RA_FRAME3_GROUP_DELTA set carries, instead of the group's payload, what changed since the last packet of
// that group in the same list: a RA_DELTA_MASK_SIZE-byte mask, bit i (byte i / 8, bit i % 8) set if word i of the
// payload is sent, then the sent words in order. Every changed word is sent; so may unchanged ones (the stub sends
// whole 8-word chunks). The payload is what a full packet of the group would carry,
// zero-padded to a whole word. Only groups whose payload is over RA_DELTA_MIN_PAYLOAD bytes get delta packets (a
// smaller packet goes out without the window waiting for it); the stub sends a full packet now and then, and when the
// PC sends the keyframe tune.
#define RA_FRAME3_GROUP_DELTA       0x80
#define RA_FRAME3_GROUP_MASK        0x7F
#define RA_DELTA_MASK_SIZE          16      // bits for RA_FRAME_PAYLOAD_MAX / 4 words
#define RA_DELTA_MIN_PAYLOAD        96

// Backlog (RA_INFO_FEATURE_BACKLOG, only for a RAW2 list with RA_WATCH2_FLAG_BACKLOG whose group 0 has at most
// RA_BACKLOG_GROUP0_MAX payload bytes). In a VBlank in which the stub can't send (slot-1 mapped to the ARM9, the card
// lock or bus busy, the packet before not out yet) it still reads group 0, without touching the card bus, and queues
// it as a record. The next window sends the queue, oldest first, in RAF4 packets before its RAF3 packets; a window
// that can't send all of it sends no RAF3 packet and queues its own VBlank too. So the PC gets group 0 of every VBlank,
// in order. When the queue is full, VBlanks aren't recorded (counted in RA_FRAME4_OFS_DROPPED).
// RAF4 header: as RAF3 up to 0x17 (group 0, no delta flag), then the two fields below.
#define RA_FRAME4_MAGIC             0x34464152 // "RAF4"
#define RA_FRAME4_OFS_DROPPED       0x18    // u16 VBlanks not recorded because the queue was full (low 16 bits)
#define RA_FRAME4_OFS_RECORDS       0x1A    // u8 records in this packet
// The payload is whole records, each word aligned: u32 VBlank (as RA_FRAME_OFS_FRAME), u16 data bytes (a multiple of
// 4), u8 RA_BACKLOG_REC_*, u8 0, then the data. A full record's data is group 0's payload, zero-padded to a whole word.
// Any other record's data is a delta against the record before it, laid out like a RAF3 delta packet's payload
// (RA_DELTA_MASK_SIZE-byte mask, then the words it names). The first record of a list is full, and so is the first
// after a VBlank that wasn't recorded, a keyframe tune (RA_TUNE_KEY_KEYFRAME) or a change of the port.
#define RA_BACKLOG_REC_HEADER_SIZE  8
#define RA_BACKLOG_REC_OFS_VBLANK   0x00
#define RA_BACKLOG_REC_OFS_LENGTH   0x04
#define RA_BACKLOG_REC_OFS_FLAGS    0x06
#define RA_BACKLOG_REC_FULL         (1 << 0)
#define RA_BACKLOG_GROUP0_MAX       (RA_FRAME_PAYLOAD_MAX - RA_BACKLOG_REC_HEADER_SIZE) // 472: a full record fits a packet

// Tune blocks (PC -> DS, stock path): u32 RA_TUNE_MAGIC, u32 key, u32 value. Keys the companion uses; the others are
// diagnostics (PROTOCOL.md).
#define RA_TUNE_MAGIC               0x31544152 // "RAT1"
#define RA_TUNE_SIZE                12
#define RA_TUNE_KEY_KEYFRAME        11      // every group's next packet is full (the PC lost track of a group)
#define RA_TUNE_KEY_DELTA_CHECK     12      // diagnostic, 1 = delta packets also carry the full payload behind the words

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
