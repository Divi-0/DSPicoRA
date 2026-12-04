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

- Keep frame packets at **≤ 128 bytes** (payload ≤ 96) for one packet per frame (60/s). Longer payloads still arrive, just not every frame.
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
| `0x0F000000` | 80 | Window statistics, diagnostics |

Info block (`RA_INFO_*`):

| Offset | Type | Field |
|---|---|---|
| 0x00 | u32 | magic `RAI1` (`0x31494152`) |
| 0x04 | u16 | stub protocol version (`RA_STOCK_PROTOCOL_VERSION` = 2) |
| 0x06 | u16 | features: bit 0 hash valid, bit 1 pointer chains, bit 2 short blocks, bit 3 statistics block |
| 0x08 | u32 | game code from the ROM header |
| 0x0C | u8[16] | **RetroAchievements game hash** (MD5 bytes) |
| 0x1C | u32 | **DS-side build version** `RA_STUB_VERSION`: `major << 16 \| minor << 8 \| patch` (0 = older stub, field was reserved) |

The companion reads the info block first (a one-entry short list), identifies the game from the hash, then sends the real list. It sends the build version as the "core" part of its User-Agent, `dspicora-stub/major.minor.patch`, from the first game info block on. dspicora.nds reports the same number in its Connect App info block (the companion only logs it there).

### Game hash

The hash is what rcheevos computes for DS ROMs (`rc_hash_nintendo_ds`): MD5 over the first `0x160` header bytes, the ARM9 binary (offset `0x20`, size `0x2C`), the ARM7 binary (offset `0x30`, size `0x3C`), and `0xA00` bytes of icon and title at the offset in `0x68` (zero-padded if the file ends early). The loader's ARM7 half (`picoLoader7.bin` from the RASTOCK build) hashes each piece right after reading it, before the secure area is decrypted or anything is patched, and passes the digest to the ARM9 with the ARM7-patch IPC command. **The RASTOCK `picoLoader7.bin` and `picoLoader9.bin` must be deployed together.** Verified on hardware 2026-12-02 (Anno 1701 EUR: `1b828754cdf0d8a78ed23fa68f7e46dc`).

### Tune blocks (diagnostics)

A 12-byte block `RAT1` (`0x31544152`), key, value changes stub settings at runtime: 1 = card latency (`0x40`–`0x1FFF`; never lower: `0x020` kills the card bus), 2 = idle polls, 3 = timing on/off, 4 = reset statistics, 5 = black box interval, 6 = stop the event loop on the firmware's "queue empty" flag.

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
