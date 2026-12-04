<div align="center">

<h1>DSPicoRA</h1>

[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)
![Status: in development](https://img.shields.io/badge/status-in%20development-yellow)

RetroAchievements for retail Nintendo DS games on real hardware, with a stock DSpico flash cart.

[How it works](#how-it-works) • [Getting started](#getting-started) • [Building](#building) • [Repository layout](#repository-layout)

<img src="docs/screenshot.png" alt="The DSPicoRA companion app during a live Mario Party DS session: set progress and the next achievements with their unlock rates" width="800">

<sub>The companion app while Mario Party DS runs on a real DS Lite.</sub>

</div>

DSPicoRA lets you earn [RetroAchievements](https://retroachievements.org/) while playing your own DS cartridge dumps on a
real Nintendo DS. Nothing gets flashed: the DSpico keeps its stock firmware, and Pico Launcher and the stock `/_pico` files
on the SD card are never modified.

## How it works

```
    Nintendo DS + DSpico                                 PC
┌───────────────────────────┐   micro-USB   ┌──────────────────────────┐        ┌──────────────────────┐
│ game ── VBlank hook ──────┼──────────────►│ DSPicoRA companion app   │◄──────►│ retroachievements.org│
│         (RA stub reads    │  RAM values,  │ rcheevos: evaluates sets │  HTTPS │                      │
│          watched RAM)     │  every frame  │ shows unlocks, submits   │        │                      │
└───────────────────────────┘               └──────────────────────────┘        └──────────────────────┘
```

1. **Connect App** (`dspicora.nds`): you start it from Pico Launcher like a game. It installs the RA loader into its own
   folder `/_pico/ra/`, brings up the cart's USB port, waits for the companion, then starts Pico Launcher through the RA
   loader.
2. **RA loader and stub**: a modified [Pico Loader](https://github.com/LNH-team/pico-loader) computes the game's
   RetroAchievements hash while loading, and installs a small stub into the game's ARM7 VBlank handler. The stub takes
   over the running USB device and, once per frame, sends the RAM addresses the achievement set needs (pointer chains
   included).
3. **Companion app**: runs [rcheevos](https://github.com/RetroAchievements/rcheevos) on that data, tells the stub which
   addresses to watch, and submits unlocks to RetroAchievements.

The wire protocol is documented in [`protocol/PROTOCOL.md`](protocol/PROTOCOL.md).

## Features

- **Stock hardware**: works with the DSpico's stock firmware and stock Pico Launcher. One `.nds` file on the SD card.
- **Live game view**: progress, the last unlock, achievements in progress with their measured values, Rich Presence.
- **Achievement list**: sort and filter by locked or unlocked, with unlock rates and Missable / Progression tags.
- **Notifications**: unlock popups with sound, and a clear message when an unlock wasn't accepted or is still waiting to be sent.
- **Leaderboards**: the list and each board's entries, with your rank.

## Getting started

### What you need

- A Nintendo DS, DSi or 3DS and a [DSpico](https://github.com/LNH-team/dspico) with its stock firmware and Pico Launcher
- At least a USB 2.0 **data** cable
- A PC and a [RetroAchievements](https://retroachievements.org/) account, (Android planned)
- Game dumps that have an achievement set on RetroAchievements

### Playing

1. Copy `dspicora.nds` to the DSpico's SD card.
2. Connect the DSpico's USB port to your PC, start the PC DSPicoRA companion app and log in.
3. On the DS, start `dspicora.nds` from Pico Launcher. The first start installs the RA loader into `/_pico/ra/`.
4. Once the companion app is connected, the Connect App opens Pico Launcher in RA mode. Start a game: the companion app identifies it, loads its achievement set and shows your unlocks as you play.

RA mode lasts until the DS restarts: a restart loads the stock Pico Launcher again. Start `dspicora.nds` once more to
come back.

> [!IMPORTANT]
> The stock DSpico firmware allows **3 USB starts per power-up of the cart**, and each start of the Connect App uses
> one. With the USB cable plugged in, the cart stays powered across DS restarts. To get the starts back, switch the DS
> off, unplug the DSpico's USB cable and plug it back in.

> [!NOTE]
> The companion has a Casual / Hardcore switch, and Casual is the default. Until RetroAchievements approves DSPicoRA
> for Hardcore, Hardcore unlocks don't count. Leaderboards only run in Hardcore.

## Building

Clone with submodules (rcheevos and libtwl):

```bash
git clone --recursive <repo-url>
# or, in an existing clone:
git submodule update --init
```

### Companion App (Windows)

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Visual Studio 2022 with the C++ tools, for the
rcheevos shim and the native linker.

```bat
companion\native\build-win.cmd
dotnet build companion/DSPicoRA.slnx
dotnet test companion/tests/DSPicoRA.Companion.Tests
dotnet test companion/tests/DSPicoRA.Companion.IntegrationTests
dotnet run --project companion/src/DSPicoRA.Companion
```

On Linux, build the shim with CMake instead (see `companion/native/CMakeLists.txt`).

```bat
dotnet publish companion/src/DSPicoRA.Companion -c Release -r win-x64 -o out/companion
```

### DS side (RA loader and `dspicora.nds`)

Needs [BlocksDS](https://blocksds.skylyrac.net/) and the .NET SDK that Pico Loader's data tools use.

```bash
make -C pico-loader/src/rausb
touch pico-loader/src/arm9/source/patches/arm7/ra/RaUsbBlob.s   # make doesn't see the stub blob change
make -C pico-loader/src PICO_PLATFORM=DSPICO PICO_RA_STOCK=1

mkdir -p dspicora-app/src/arm9/data
cp pico-loader/src/picoLoader7_RASTOCK.bin        dspicora-app/src/arm9/data/loader7.bin
cp pico-loader/src/picoLoader9_DSPICO_RASTOCK.bin dspicora-app/src/arm9/data/loader9.bin
cp pico-loader/src/data/aplist.bin pico-loader/src/data/patchlist.bin pico-loader/src/data/savelist.bin dspicora-app/src/arm9/data/
make -C dspicora-app/src
```

Unit tests of the stub and the Connect App run on Linux as 32-bit code (needs `gcc-multilib`), against a simulated
DSpico and PC (`ds-testkit/`):

```bash
make -C pico-loader/tests
make -C dspicora-app/tests
```

## Repository layout

| Folder | What it is |
|---|---|
| [`companion/`](companion) | PC companion app: C#, .NET 10, Avalonia. `src/DSPicoRA.Companion` is organised by feature (`Features/`, `Shared/`, `Shell/`); `tests/` holds unit tests and headless UI tests against a simulated DS and a mock RetroAchievements server. `native/` holds the rcheevos shim (`dspra_rc`) and rcheevos as a submodule, pinned at v12.5.0. |
| [`pico-loader/`](pico-loader) | `src/`: modified Pico Loader that builds the RA loader. `src/rausb/` is the in-game stub; `src/arm9/source/patches/arm7/ra/` installs it. `tests/`: unit tests of the stub. |
| [`dspicora-app/`](dspicora-app) | `src/`: the Connect App, `dspicora.nds`, the one file users put on the SD card. `tests/`: its unit tests. |
| [`ds-testkit/`](ds-testkit) | What both DS test suites share: the test runner, a simulated DSpico with stock firmware and a simulated PC. |
| [`protocol/`](protocol) | Wire protocol (`PROTOCOL.md`) and the shared header `ra_protocol.h`. `pico-loader/src/common/ra_protocol.h` is a copy and must stay identical. |

## Acknowledgments

- [Pico Loader](https://github.com/LNH-team/pico-loader) by the LNH team (zlib). `pico-loader/` is an altered version,
  see the note at the top of its [README](pico-loader/src/README.md); it is not supported by the LNH team.
- [rcheevos](https://github.com/RetroAchievements/rcheevos) by RetroAchievements (MIT).
- [libtwl](https://github.com/Gericom/libtwl) by Gericom, the DS/DSi hardware library Pico Loader is built on.

DSPicoRA itself is licensed under the [GNU General Public License v3.0](LICENSE).
