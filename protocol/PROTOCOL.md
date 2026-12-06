# DSPicoRA protocol

Two paths share the frame header. Version 1 (below) is the RA-firmware channel (`EC`-`EE`, needs a firmware flash). **Protocol 2, the stock-firmware path, is the one in use**: see the last section.

## RA-firmware channel, version 1

Constants live in `ra_protocol.h`, the single source for all three parts. `pico-loader/src/common/` holds an identical copy. All fields are little-endian.

```
 DS (ARM7 stub)  --RA_STATUS / RA_PUSH / RA_PULL-->  DSpico firmware  --USB CDC-ACM-->  PC
```

## Card commands

They're valid only in unscrambled game mode, which Pico Loader uses during gameplay. The first command byte selects the command and the other seven are zero. Bus settings are the same ones the DSpico SD patches use.

| Cmd | Name | Data | ROMCTRL settings |
|---|---|---|---|
| `EC` | RA_STATUS | 4 bytes, cart → DS | `0xA7446000` |
| `ED` | RA_PUSH | 512 bytes, DS → cart (a frame packet) | `0xE1486000` (8 latency cycles) |
| `EE` | RA_PULL | 512 bytes, cart → DS (a control block, or zeros when none is waiting) | `0xA1444000` |

**Warning:** older firmware disables the card bus until the next reset when it sees an unknown command. A loader built with `PICO_RA=1` must only run on DSPicoRA firmware.

### RA_STATUS word

| Bits | Meaning |
|---|---|
| 0 | Host ready: USB is configured, the PC has the port open (DTR is set), and the bus isn't suspended |
| 1 | A control block is waiting for RA_PULL |
| 8–15 | Free frame packet slots in the firmware (8 in total). Reported only when the host is ready |
| 16–31 | `RA_PROTOCOL_VERSION` of the firmware. The stub sends nothing if this differs from its own version |

The first RA_STATUS after power-on also tells the firmware to start USB. From then on the firmware keeps the USB port up across card resets, until the cart loses power or a homebrew app takes USB over with `E8 01`.

## Frame packet (DS → PC), 512 bytes

| Offset | Type | Field |
|---|---|---|
| 0x00 | u32 | magic `RAF1` (`0x31464152`) |
| 0x04 | u32 | VBlank counter of the stub, counting every VBlank including skipped ones |
| 0x08 | u32 | packet sequence number, starting at 1. A gap means packets were dropped |
| 0x0C | u16 | version of the watch list used for this payload |
| 0x0E | u16 | payload bytes used |
| 0x10 | u32 | VBlanks skipped because the ARM9 had slot-1 mapped |
| 0x14 | u32 | VBlanks skipped because the SDK card lock was taken or the bus was busy |
| 0x18 | u32 | VBlanks skipped because no PC was listening or the firmware had no free slot |
| 0x1C | u32 | game code from the ROM header |
| 0x20 | | payload: the watched values back to back, in list order |

An entry outside main RAM (`0x02000000`–`0x02FFFFFF`) is sent as zeros of its size, so every entry keeps a fixed offset in the payload. The payload holds at most 480 bytes, and the last entry is cut off if the total would exceed that.

On the USB side the packets are a plain byte stream. The PC cuts it into 512-byte blocks and resyncs on the magic.

## Control block (PC → DS), 512 bytes

The PC writes whole 512-byte blocks. The firmware holds one complete block for RA_PULL and accumulates the next one. Until the DS has taken the held block, USB flow control (NAK) holds back further data.

Version 1 has a single block type, the flat watch list:

| Offset | Type | Field |
|---|---|---|
| 0x00 | u32 | magic `RAW1` (`0x31574152`) |
| 0x04 | u16 | list version, echoed back in every frame packet |
| 0x06 | u16 | entry count, at most 63 |
| 0x08 | 63 × {u32 address, u32 size} | entries |

The stub adopts a block only if the magic matches, so a zero block or garbage is ignored.

## USB identity

USB is CDC-ACM with an interface association descriptor, so Windows 10/11 use the built-in `usbser` driver. The device uses VID `0x1209` / PID `0x0001`, a pid.codes *test* ID, with product name "DSpico RA channel". **Before any release, request a real PID from pid.codes.** The line coding is accepted and ignored.

## How the stub gets the card bus

The stub runs on the ARM7 at the end of `OSi_IrqVBlank`, using the same hook as Pico Loader's cheat engine. On each VBlank it:

1. Skips the frame if `EXMEMSTAT` bit 11 is clear, meaning slot-1 is mapped to the ARM9 because the game is reading the card.
2. Skips the frame if the SDK card lock word is non-zero. Otherwise it takes the lock with `swp`, using owner ID `0xBF`.
   - The lock word is at `0x027FFFE0`, or `0x02FFFFE0` for DSi-enhanced and DSi-only games.
   - These addresses come from the SDK memory map as I remember it and are still **to be verified**.
3. Skips the frame if `ROMCTRL` still shows the card busy.
4. Saves the game's `AUXSPICNT` mode byte, runs its commands with card interrupts off, then restores the byte and releases the lock.
## Stock-firmware path (protocol 2, the rausb stub)

This is the path in use since 2026-12-01: the cart runs its **unmodified LNH firmware**, and the stub in Pico Loader (`pico-loader/src/rausb/`) drives the cart's USB controller itself through the stock commands `E8`–`EB`, inside a short window once per VBlank. The PC sees the same CDC port (`1209:0001`) and the same frame header as above. What differs:

### Frame packets: `RAF2`, variable length

Magic `RAF2` (`0x32464152`), same 32-byte header as `RAF1`, but the packet is only `32 + payload length` bytes. The PC resyncs on either magic.

The controller sends at most two 64-byte USB packets per transfer on its own; anything longer needs the controller IRQ, which only runs inside the stub's window. Measured rules (2026-12-02):

- Keep frame packets at **≤ 128 bytes** (payload ≤ 96) for one packet per frame (60/s) on stubs without info feature bit 4. With it the window waits for a longer packet to go out (up to the wait limit in scanlines), so longer payloads go out every frame too, as far as that wait allows.
- Keep the packet length **off multiples of 64**: without a short packet at the end, Windows holds the data until its read buffer fills (~0.5 s). 88-byte chunks, for example, avoid that.

### Watch blocks: short blocks and pointer chains

The block format is the `RAW1` list above, with two additions:

- **Short blocks.** The PC may send only `8 + 8 × count` bytes. A block under 64 bytes is one USB packet and is adopted within a frame; a full 512-byte block takes ~25 frames. Keep watch blocks **≤ 56 bytes (≤ 6 entries)** where possible, and never send a length that is a multiple of 64 (pad by 8).
- **Flags in the size word.** Bits 0–15 are the size. Bit 30 `RA_WATCH_FLAG_SET_BASE`: a 4-byte entry whose value becomes the *base* after it is copied. Bit 31 `RA_WATCH_FLAG_RELATIVE`: the entry's address is an offset added to the base (mod 2³²; negative offsets wrap).
  - The base starts invalid in every frame. A `SET_BASE` entry with an invalid address, a size other than 4, or a truncated copy makes the base invalid; relative entries read while it is invalid are sent as zeros.
  - Every entry, including `SET_BASE`, is copied into the payload, so the PC also sees the pointer values.
  - The DS resolves the chain inside one frame, so the pointer and the value it leads to are one snapshot.
  - Example, two levels (Anno 1701 EUR, money): `*0x02100450:4` → `0x0212E708`, `*+0xAC:4` → `0x02286168`, `+0x20:4` → money (same as `0x02286188`).
  - RetroAchievements `AddAddress` chains map onto this: the companion turns RA's 0-based DS addresses into `0x02000000 + address` for absolute entries. With the usual `& 0x1FFFFFF` mask on a pointer, `ptr & 0x1FFFFFF` + `0x02000000` equals the pointer itself, so the RA offset is the stub offset. Other pointer arithmetic needs the companion to evaluate it itself from the pointer value it receives.

**List versions:** the stub echoes the version of the last block it adopted. Never reuse a version across sessions: packets built with the previous session's list may still be queued in the controller or the host buffer. The tools start at a time-based version.

### Virtual watch addresses

Addresses the stub serves from its own data instead of RAM. Older stubs send zeros for them, because they lie outside main RAM.

| Address | Size | Content |
|---|---|---|
| `0x0F000100` (`RA_INFO_VADDR`) | 32 | **Info block**, see below |
| `0x0F000120` (`RA_INFO2_VADDR`) | 16 | **Second info block** (long lists), see below |
| `0x0F000000` | 144 | Window statistics, diagnostics (80, 120 or 136 bytes in older stubs) |

Info block (`RA_INFO_*`):

| Offset | Type | Field |
|---|---|---|
| 0x00 | u32 | magic `RAI1` (`0x31494152`) |
| 0x04 | u16 | stub protocol version (`RA_STOCK_PROTOCOL_VERSION` = 2) |
| 0x06 | u16 | features: bit 0 hash valid, bit 1 pointer chains, bit 2 short blocks, bit 3 statistics block, bit 4 the window waits for long frame packets, bit 5 Connect App, bit 6 cheats left out, bit 7 long lists (RAW2, below), bit 8 indexed pointers (below), bit 9 delta packets (below), bit 10 masked bases (below), bit 11 backlog (below) |
| 0x08 | u32 | game code from the ROM header |
| 0x0C | u8[16] | **RetroAchievements game hash** (MD5 bytes) |
| 0x1C | u32 | **DS-side build version** `RA_STUB_VERSION`: `major << 16 \| minor << 8 \| patch` (0 = older stub, field was reserved) |

A **second info block** (`RA_INFO2_*`, 16 bytes) follows at `0x0F000120`; stubs without long lists send zeros for it. With feature bit 7 it says what a RAW2 list may hold:

| Offset | Type | Field |
|---|---|---|
| 0x00 | u16 | entries a RAW2 list may hold (620 in the current stub, 496 in earlier ones) |
| 0x02 | u16 | groups it may have (128) |
| 0x04 | u16 | payload bytes of one group (480); more is cut off |
| 0x06 | u16 | scanlines after which a window starts no further group packet |
| 0x08 | u16 | scanlines a window waits at most for one frame packet to go out |
| 0x0A | u16 | bytes the stub keeps to tell what changed in groups (delta packets; 1024: a 4-byte hash per 32 payload bytes); 0 in older stubs |
| 0x0C | u16 | bytes of the backlog queue (1536); 0 in older stubs |
| 0x0E | 2 bytes | zero |

The companion reads both info blocks first (a two-entry short list), identifies the game from the hash, then sends the real list. It sends the build version as the "core" part of its User-Agent, `dspicora-stub/major.minor.patch`, from the first game info block on. dspicora.nds reports the same number in its Connect App info block (the companion only logs it there).

### Game hash

The hash is what rcheevos computes for DS ROMs (`rc_hash_nintendo_ds`): MD5 over the first `0x160` header bytes, the ARM9 binary (offset `0x20`, size `0x2C`), the ARM7 binary (offset `0x30`, size `0x3C`), and `0xA00` bytes of icon and title at the offset in `0x68` (zero-padded if the file ends early). The loader's ARM7 half (`picoLoader7.bin` from the RASTOCK build) hashes each piece right after reading it, before the secure area is decrypted or anything is patched, and passes the digest to the ARM9 with the ARM7-patch IPC command. **The RASTOCK `picoLoader7.bin` and `picoLoader9.bin` must be deployed together.** Verified on hardware 2026-12-02 (Anno 1701 EUR: `1b828754cdf0d8a78ed23fa68f7e46dc`).

### Long watch lists: RAW2 blocks, groups, RAF3 frames

Stubs with info feature bit 7 take lists longer than one block (63 entries) and payloads longer than one frame packet (480 bytes). A RAW1 block still works as before and is answered with RAF2 packets, so older PCs keep working.

**RAW2 blocks** (`RA_WATCH2_*`): the list is sent as several blocks, each with a 16-byte header:

| Offset | Type | Field |
|---|---|---|
| 0x00 | u32 | magic `RAW2` (`0x32574152`) |
| 0x04 | u16 | list version (not 0) |
| 0x06 | u16 | entries in this block |
| 0x08 | u8 | index of this block |
| 0x09 | u8 | blocks in the list |
| 0x0A | u16 | entries in the whole list |
| 0x0C | u32 | flags: bit 0 `RA_WATCH2_FLAG_DELTA`, the PC decodes delta packets (below); bit 1 `RA_WATCH2_FLAG_BACKLOG`, the PC takes RAF4 backlog packets (below); zero from older PCs |
| 0x10 | n × {u32 address, u32 size word} | entries, as in RAW1 |

Every block but the last holds 62 entries and is exactly 512 bytes. Then its 8 USB packets end on the transfer's full length, and the packets of one block never run into the next even when the PC's writes run together. The last block is `16 + 8 × n` bytes, padded by 8 if that is a multiple of 64. Block i holds the entries from `62 × i` on. The stub checks every block: a block that isn't the last but holds fewer than 62 entries, or a list longer than the stub holds, is ignored.

The stub keeps one list, so the first block of a new list (another version, block count or length) overwrites the list in use. From then on until every block of that list has arrived, frame packets carry no payload and list version 0, and they report how far the list has come (below). Every OUT packet after the first two needs the controller IRQ, which only runs inside the window, so while a list arrives the window stays open a few scanlines longer for its next packets.

**Groups.** Bit 29 of the size word, `RA_WATCH_FLAG_GROUP`, starts the next group: group 0 begins at entry 0, and each flagged entry begins the group after it (a flag on entry 0 leaves group 0 empty). Each group is built on its own:

- The base of pointer chains starts invalid in every group, so a chain must set its base again in each group it reads in.
- Each group's payload is cut at the group payload limit of the second info block (480 bytes).

Every window sends group 0. If the packet went out and the window is still younger than its limit (second info block, `0x06`), it sends the next group whose turn it is, and so on, each group at most once per window. A packet must have gone out before the next one starts, so the window waits for each one. The groups after group 0 take turns across windows. The PC evaluates once per window, when group 0 arrives; the other groups keep their last values until they come again.

**Indexed pointers** (info feature bit 8). Some games keep a table of pointers and a separate value that picks one, so the pointer a chain follows is `[table + scale × index]`. Two more size-word flags cover that:

- Bit 27 `RA_WATCH_FLAG_KEEP_INDEX`: a 1-, 2- or 4-byte entry whose value (little-endian, zero-extended) becomes the *index* after it is copied. It is read and sent like any other entry. If it is sent as zeros (an invalid address, or relative to an invalid base) or cut short, the index is invalid.
- Bit 26 `RA_WATCH_FLAG_ADD_INDEX`: an entry of size 0 that reads nothing and adds nothing to the payload. It adds `index × address` (mod 2³²) to the base. If the index is invalid, the base becomes invalid.
- Like the base, the index starts invalid in every group (and every frame), and one `KEEP_INDEX` entry replaces the last one.
- Example (Pokémon SoulSilver, the party slot a menu points at): `*0x02000BA8:4`, `*+0xBFD34:4`, `+0x5:1` with `KEEP_INDEX` (the slot), then `*0x02000BA8:4`, `*+0xBFD24:4` (the table), `ADD_INDEX` with address 4, `*+0x0:4` (the slot's pointer), and the reads behind it.
- RetroAchievements writes this with `Remember`/`AddSource`: `I:…_A:0xH0005*4_I:…_K:0xW0bfd24_I:{recall}`. The companion plans it for stubs with feature bit 8 only.

**Masked bases** (info feature bit 10). RetroAchievements reads a pointer through a mask: a 24-bit read keeps 24 bits, `& 0x1FFFFFF` keeps 25, and a plain 32-bit read keeps all of them. It then reads at RA address `(pointer & mask) + offset`, which is DS address `0x02000000` plus that. A `SET_BASE` entry may carry the mask's width:

- Bits 16–21 of a `SET_BASE` entry's size word (`RA_WATCH_BASE_BITS_MASK`, shift `RA_WATCH_BASE_BITS_SHIFT`) hold the width n, 1 to 32. The base is then `0x02000000 + (value & (2ⁿ − 1))` (mod 2³²), not the value itself. 0 keeps the old rule (the base is the value), and stubs without the feature ignore the bits.
- For every pointer into main RAM this is the same base as before. It differs where it matters for achievements: a **null pointer** gives base `0x02000000`, so the entries behind it read the start of main RAM, live, in every frame, as an emulator reads them (the game's own code there; the first 8 bytes are `E7FFDEFF E7FFDEFF` once the secure area is decrypted). A second pointer read from there is followed the same way. Where `(value & mask) + offset` lands outside main RAM (`0x02000000`–`0x02FFFFFF`), the entry is zeros, and an emulator reads 0 there too.
- Each entry keeps its slot and size in the payload, so the frame packets don't grow: a slot that was zeros behind a null pointer now carries the bytes there.
- The ARM7 can't read the ARM9's data TCM, which rcheevos maps at RA `0x1000000`–`0x1003FFF`: reads there are zeros (an emulator would see the TCM).

**RAF3 frame packets** (`RA_FRAME3_*`) answer a RAW2 list. Each one carries the payload of one group. The 32-byte header is RAF2's except bytes 0x10–0x1B:

| Offset | Type | Field |
|---|---|---|
| 0x10 | u8 | group whose payload this is (bits 0–6); bit 7 `RA_FRAME3_GROUP_DELTA`: the payload is a delta (below) |
| 0x11 | u8 | groups in the list (0 = no list yet) |
| 0x12 | u16 | VBlanks skipped: slot-1 mapped to the ARM9 (low 16 bits) |
| 0x14 | u16 | VBlanks skipped: card lock or bus busy (low 16 bits) |
| 0x16 | u16 | VBlanks skipped: no PC, or the last packet not out yet (low 16 bits) |
| 0x18 | u16 | version of a RAW2 list still arriving (0 = none) |
| 0x1A | u8 | blocks of it received |
| 0x1B | u8 | blocks in it |

**Delta packets** (info feature bit 9, only for a RAW2 list with flag bit 0). Most of the time most watched bytes are the same as in the last frame, and a long window is mostly the PC taking the packet (about 1 µs per byte). So a group's packet may carry only what changed since the last packet of that group:

- The group's *payload* is what a full packet of the group carries, zero-padded to a whole number of 4-byte words. A delta packet's payload is a 16-byte mask (`RA_DELTA_MASK_SIZE`), bit i (byte i / 8, bit i % 8) set if word i is sent, then the sent words in order. Its length field counts mask and words. Every changed word is sent, and unchanged ones may be: the stub works in chunks of 8 words (the last one shorter) and sends a chunk whole when it changed.
- A delta is relative to the last packet of the same group (full or delta) with the same list version. The PC keeps each group's last payload and applies the words.
- Only groups whose payload is over 96 bytes (`RA_DELTA_MIN_PAYLOAD`) get delta packets: a smaller packet goes out without the window waiting for it. The stub keeps a 32-bit hash of each chunk of such groups as last sent, in group order while its store lasts (second info block, `0x0A`; 1024 bytes hold 17 groups of 480 bytes); the others are always full. A chunk with one changed word always gets a new hash; with several changed words two hashes can match by chance (about 1 in 2^32), and the next full packet puts that right.
- The stub sends a full packet when it has no copy the PC is known to have (the first packet of the list, after a bus reset, a change of the port's DTR line, or a packet it built but didn't send), every 64th packet of a group, when a delta wouldn't be shorter, and after the keyframe tune (key 11, below).
- The PC asks for full packets (key 11) when it can't apply a delta: no packet of the group since the list, or a gap in the sequence numbers (a lost packet may have been a delta's base). It skips such deltas until the full packet arrives.

**Backlog** (info feature bit 11, only for a RAW2 list with flag bit 1 whose group 0 has at most 472 payload bytes, `RA_BACKLOG_GROUP0_MAX`). An emulator evaluates every frame, but the stub can send only in a VBlank in which it has the card bus and the packet before is out. During loads the game's ARM9 often holds slot-1 (Super Monkey Ball, 2026-12-06: 31 VBlanks in one match load, up to 15 in a row), and a condition that is true in just those frames would never be seen. Reading main RAM doesn't need the bus, so the stub reads group 0 in such a VBlank anyway and queues it:

- The stub records group 0 in every VBlank it skips (slot-1 mapped to the ARM9, card lock or bus busy, the packet before not out yet) while the port is open. It never touches the card bus for that.
- The next window sends the queue, oldest first, in **RAF4** packets (`RA_FRAME4_MAGIC`, `0x34464152`), before its RAF3 packets. A window that can't send all of it in its time sends no RAF3 packet and queues its own VBlank too. So the PC gets group 0 of every VBlank, in VBlank order, each exactly once.
- RAF4 header: RAF3's up to 0x17 (group 0, no delta flag, the group count and the skip counters), then u16 at 0x18 = VBlanks not recorded because the queue was full (low 16 bits, `RA_FRAME4_OFS_DROPPED`), u8 at 0x1A = records in this packet. A RAF4 packet counts in the sequence numbers like any other.
- The payload is whole records, each a multiple of 4 bytes: u32 VBlank (as in the header's frame field), u16 data bytes, u8 flags (bit 0 `RA_BACKLOG_REC_FULL`), u8 zero, then the data. A full record's data is group 0's payload, zero-padded to a whole word. Any other record is a delta against the record before it, laid out like a delta packet's payload (mask, then words). The stub sends a full record first, after a VBlank it couldn't record, after the keyframe tune, and when a delta wouldn't be shorter. Records are a chain of their own: a RAF3 packet in between doesn't change their base, so the PC keeps the last record's payload apart from the group's.
- The queue (second info block, `0x0C`) is emptied when the list changes and when the port's DTR line changes or the bus resets. When it is full, VBlanks go unrecorded; the PC sees the gap in the VBlank numbers and the count in the header.
- The PC evaluates each record as one frame: group 0's bytes from the record, the other groups as last received.

### Tune blocks (diagnostics)

A 12-byte block `RAT1` (`0x31544152`, `RA_TUNE_*`), key, value changes stub settings at runtime: 1 = card latency (`0x40`–`0x1FFF`; never lower: `0x020` kills the card bus), 2 = idle polls, 3 = timing on/off, 4 = reset statistics, 5 = black box interval, 6 = stop the event loop on the firmware's "queue empty" flag, 7 = scanlines the window waits for one frame packet to go out (0–32, 0 = off), 8 = scanlines after which a window starts no further group packet (0–64, 0 = group 0 only), 9 = scanlines a window waits for the blocks of a list that is arriving (0–64, 0 = off), 10 = no longer used (ignored), 11 = every group's next packet is full (the companion sends this one), 12 = 1: delta packets also carry the group's whole payload behind the changed words, to check a decoder on hardware (0 = off; diagnostics only), 13 = windows a frame packet may stay unsent while the port is open before the stub drops off the bus and comes back (0–65535, default 120, 0 = never; see below), 14 = drop off the bus and come back now (diagnostics; the value is ignored).

**A frame packet the host never takes.** When the PC closes its port while a frame packet is going out, the packet can stay unsent for good after the port reopens: the PC reads, the setup requests on EP0 still work, but nothing more comes out of `0x82` (reproduced on Windows by opening and closing the port at random moments, ~1 in 200 opens). The stub can't end the transfer itself, because a second transfer on a busy endpoint makes the firmware panic. So after 120 windows (~2 s) with the port open (DTR) and the packet still unsent, the stub drops off the bus (`E8 05`, pull-up off), comes back 30 windows later (`E8 04`), and the PC resets the bus and enumerates it again. That costs no USB init. The serial port goes away for ~1–7 s and comes back under the same name, and the PC opens it again and sends its watch list as after any reconnect. The game kept running, and the packets say so: the same game code, and sequence and VBlank numbers that carry on from the last packet before the port went away (a restarted DS starts both over). The companion then keeps the game's achievement progress instead of resetting it as for a restart. The stub doesn't do it while the bus is suspended (the PC asleep), and the statistics block counts it (`reconnects` at `0x88`; `0x8C` holds the windows the current packet has been waiting).

### Limits of the stock firmware that affect every session

- `E8 01` (USB init) takes a shared IRQ handler slot in the firmware (Pico SDK pool of 4) and never frees it, and `E8 0F` (deinit) hangs the firmware. So only **3 USB inits per cart power cycle** work (the firmware's GPIO callback holds the 4th slot): each start of `dspicora.nds` (or of the USB test ROM) uses one; a game started after the Connect App takes its device over and uses none (see below). With the cable plugged in, the cart stays powered across DS reboots.
- **Init counter** (`RA_USB_INITS_*`, added 2026-12-02): everything that sends `E8 01` (`dspicora.nds`, the USB test ROM, the stub) first reads a 16-byte record from the firmware buffer of the unused endpoint `0x0E` (`EA`), refuses the init if 3 are used, else writes the count + 1 (`E9`, no transfer), reads it back, and only then sends `E8 01`. The buffer is zeroed when the cart powers up, like the IRQ slots. At the limit, `dspicora.nds` shows a "USB limit reached" screen (replug the cart's USB for achievements, B back to Pico Launcher), the test ROM logs it and keeps USB off, and the stub goes dormant (black box stage 6). Inits by programs that don't count (older builds, other homebrew) are invisible to it.

### Connect App and hand-over (dspicora.nds, the DSPicoRA Connect App, added 2026-12-02)

**`dspicora.nds`, the DSPicoRA Connect App, is the only file a user installs** (`dspicora-app/src/`, build target `app`). It carries the RA loader (RASTOCK `picoLoader9/7.bin` plus `aplist`/`patchlist`/`savelist`) and writes it to `/_pico/ra/` (`RA_LOADER_*_PATH`) where a file is missing or differs. **The stock files in `/_pico` and Pico Launcher are never modified.** The RA loader reads its own files from `/_pico/ra/`; only `biosnds7.rom` is shared.

RA mode = Pico Launcher started by the app through the RA loader (`boot.c`, same handover as Pico Launcher's own `picoLoaderBootstrap`, with the app's DLDI driver and its own ARM7 that jumps into the loader). When the RA loader boots a homebrew, it replaces the strings `/_pico/picoLoader9.bin` / `...7.bin` in the loaded ARM9 binary with the `/_pico/ra/` paths (`NdsLoader.cpp` `RedirectLauncherLoaderPaths`; the app checks first that `/_picoboot.nds` has them). So that launcher copy starts every game through the RA loader; a DS restart loads the stock launcher and loader again. Neither the app nor the loader contain the stock path as one string (put together at runtime), so starting `dspicora.nds` from RA mode doesn't rewrite its embedded loader.

The RA loader installs the stub only for a game started while a hand-over record is there; without one it behaves like the stock loader.

1. The user starts `dspicora.nds` from Pico Launcher. It sets up the USB device (`E8 01`, one of the ~3 inits per cart power cycle) and answers like a stub: frame packets with game code `DSRA`, and an info block with feature bit 5 `RA_INFO_FEATURE_CONNECT_APP` (no hash).
2. The companion reads that info block and answers with a **hello block** `RAC1` (`RA_HELLO_*`, 32 bytes: magic, u16 version, u16 flags with bit 0 = logged in, char[24] user name). The app echoes the version in its frames' list version; the companion re-sends the hello after 1 s if not, and again when the user logs in or out. Companion state: `ConnectAppRunning`.
3. The app waits 2 s (or A), lets the bus go quiet (no IN transfer pending, no control transfer half done), closes the event window (`E8 12`) and writes a **hand-over record** `RAH1` (`RA_HANDOFF_*`, 32 bytes) into the firmware buffer of the unused endpoint `0x0F` with `E9` without starting a transfer. Contents: configured / DTR / OUT armed / IN busy flags and the CDC line coding, protected by `~magic` and a word sum. Then it starts Pico Launcher in RA mode (see above). The PC keeps the port open; the controller just NAKs.
4. The next **retail** game: the loader's ARM9 (`Arm7Patcher`, `RaUsbStubPatch::TakeHandoff`) reads the record with `EA`, clears it (one record serves one start), and installs the stub with the flags in its parameters (`rausb_params_t` v3, magic `RUP3`). The stub **takes the device over without `E8 01`**: it restores its state from the flags and starts sending frames. Its sequence numbers start again and the game code changes, so the companion treats it as a stub restart and reads the info block (hash) as usual.
5. If the launcher asked for **cheats**, a connected start (a game started after the Connect App) leaves them out (no cheat engine, no cheat data) and sets info feature bit 6 `RA_INFO_FEATURE_CHEATS_OFF`. RetroAchievements requires cheats off, and the stub uses the cheat engine's VBlank hook.

Why it works: the cart firmware only stops the USB controller on a card reset (`resetNtrCard` → `ntrc_resetUsb`), which happens when the DS is switched on or restarted, not when Pico Launcher or Pico Loader start a program. The endpoint buffers keep their contents as long as the cart has power.

Stale records: a record survives a DS restart (cart powered over USB), but the controller doesn't. If the stub takes over a record whose device is gone, it sees no USB event at all and goes **dormant after 600 windows (10 s)**: no more card commands, the game runs as without the stub (black box stage 5; stage 4 = taken over; stage 6 = USB init limit reached, see the init counter above). `dspicora.nds` started again with a record present first tries the old device for 4 s (no new init if the companion answers), then does a fresh `E8 01`.

Cost: one USB init per RA session (`dspicora.nds`) instead of one per game start; the game itself uses none.
