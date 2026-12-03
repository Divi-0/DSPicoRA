#pragma once

// Starts Pico Launcher (RA_LAUNCHER_PATH) through the RA loader built into the app, the way Pico Launcher itself
// starts its loader (pico-launcher picoLoaderBootstrap.cpp). The loader redirects the launcher's memory copy to
// the RA loader files, so every game started from it gets the RA loader. Doesn't return.
void boot_launcherInRaMode(void);
