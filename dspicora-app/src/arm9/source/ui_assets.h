// Generated file: don't edit. The DS screens' palette, font and art.
#pragma once
#include <nds/ndstypes.h>

enum
{
    C_GROUND,
    C_WELL,
    C_BOX,
    C_DIVIDER,
    C_TEXT,
    C_BRIGHT,
    C_MUTED,
    C_RA_BLUE,
    C_RA_GOLD,
    C_COMPLETION,
    C_LIVE,
    C_DANGER,
    C_PILL_INFO_BG,
    C_PILL_INFO_TEXT,
    C_PILL_OK_BG,
    C_PILL_OK_BORDER,
    C_PILL_WARN_BG,
    C_PILL_WARN_BORDER,
    C_PILL_WARN_TEXT,
    C_PILL_ERROR_BG,
    C_PILL_ERROR_BORDER,
    C_ART_SHADOW,
    C_CART_TOP,
    C_CART_TOP_LIT,
    C_CART_FACE,
    C_CART_FACE_LIT,
    C_CART_FACE_DARK,
    C_CART_LABEL,
    C_PORT_HOLE,
    C_PORT_TONGUE,
    C_RUBBER,
    C_RUBBER_LIT,
    C_RUBBER_RIM,
    C_RUBBER_DARK,
    C_NICKEL,
    C_NICKEL_LIT,
    C_NICKEL_DARK,
    C_COUNT,
};

// RGB555 with bit 15 set (an opaque pixel of a 16-bit bitmap background)
extern const u16 uiPalette[C_COUNT];

typedef struct
{
    u8 w, top, h;  // advance without the 1 px gap, first row (0 = cap top), rows
    u8 rows[9];    // bit i = column i
} UiGlyph;

// ASCII 32..126; w == 0 && h == 0: no glyph (space has w set)
extern const UiGlyph uiFontRegular[95];
extern const UiGlyph uiFontBold[95];

typedef struct
{
    s16 x, y;      // where it sits on the bottom screen (the plug: fully in)
    u16 w, h;
    const u8* px;  // colour indices, 0xFF = transparent
} UiLayer;

extern const UiLayer uiArtBack;   // cart top face and port: behind the plug
extern const UiLayer uiArtPlug;   // drawn `lift` px higher; reaches above the screen
extern const UiLayer uiArtFront;  // cart front face: over the plug

#define UI_PLUG_LIFT_UP   36
#define UI_PLUG_LIFT_MID  18
