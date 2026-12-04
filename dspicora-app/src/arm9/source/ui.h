#pragma once
// The DS screens of dspicora.nds: a 16-bit bitmap background on each screen, drawn in RAM and copied in VBlank.
// Palette, font and art are in ui_assets.c (generated).
#include <nds/ndstypes.h>
#include "ui_assets.h"

#define UI_W 256
#define UI_H 192

typedef enum
{
    UI_PILL_INFO,
    UI_PILL_OK,
    UI_PILL_WARN,
    UI_PILL_ERROR,
} UiPill;

typedef struct
{
    const char* name;
    const char* status;
    u8 color;
} UiFileRow;

void ui_init(void);

// the screens' buffers; ui_present copies the ones marked dirty (call right after the VBlank)
u16* ui_top(void);
u16* ui_bottom(void);
void ui_markDirty(bool top, bool bottom);
void ui_present(void);

// primitives
void ui_clear(u16* s, u8 color);
void ui_rect(u16* s, int x, int y, int w, int h, u8 color);
int ui_text(u16* s, int x, int y, const char* text, u8 color, bool bold); // y = cap top; returns the width
int ui_textWidth(const char* text, bool bold);
void ui_dim(u16* s); // darkens what's drawn (75%, as under a dialog)

// the top screen's parts
void ui_header(u16* s, UiPill kind, const char* label);
void ui_heading(u16* s, const char* text);
int ui_body(u16* s, const char* text, int y, u8 color); // wrapped; returns the y below it
void ui_bottomNote(u16* s, const char* text, u8 color);
// a: label for A or NULL; b: label for B or NULL
void ui_footer(u16* s, const char* a, const char* b);
void ui_countdown(u16* s, int y, int secondsLeft, int elapsed, int total);
void ui_dialog(u16* s, const char* title, const char* text, const char* a, const char* b);

// the bottom screen's parts
void ui_art(u16* s, int lift); // cart and plug, the plug `lift` px above fully in
void ui_textPage(u16* s, const char* title, const char* const* lines, int count, bool numbered);
void ui_fileList(u16* s, const char* title, const UiFileRow* rows, int count);

#define UI_MARGIN 12
#define UI_BODY_Y 62
#define UI_LINE 12
