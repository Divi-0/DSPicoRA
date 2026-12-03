// The DS screens: see ui.h.
#include <string.h>
#include <stdio.h>
#include <nds.h>
#include "ui.h"

#define RIGHT (UI_W - UI_MARGIN)
#define TEXT_W (RIGHT - UI_MARGIN)
#define HEADER_H 27
#define FOOTER_Y 168
#define SPACE_W 3
#define MAX_LINES 12
#define MAX_LINE_CHARS 80

static u16 sTop[UI_W * UI_H] ALIGN(32);
static u16 sBottom[UI_W * UI_H] ALIGN(32);
static u16* sTopVram;
static u16* sBottomVram;
static bool sTopDirty, sBottomDirty;

void ui_init(void)
{
    videoSetMode(MODE_5_2D);
    videoSetModeSub(MODE_5_2D);
    vramSetBankA(VRAM_A_MAIN_BG);
    vramSetBankC(VRAM_C_SUB_BG);
    lcdMainOnTop();
    sTopVram = bgGetGfxPtr(bgInit(3, BgType_Bmp16, BgSize_B16_256x256, 0, 0));
    sBottomVram = bgGetGfxPtr(bgInitSub(3, BgType_Bmp16, BgSize_B16_256x256, 0, 0));
    ui_clear(sTop, C_GROUND);
    ui_clear(sBottom, C_GROUND);
    ui_markDirty(true, true);
    ui_present();
}

u16* ui_top(void) { return sTop; }
u16* ui_bottom(void) { return sBottom; }

void ui_markDirty(bool top, bool bottom)
{
    sTopDirty |= top;
    sBottomDirty |= bottom;
}

static void copyScreen(u16* vram, const u16* buffer)
{
    // word copies by the CPU: the DMA channels stay free for the card and USB code
    u32* d = (u32*)vram;
    const u32* s = (const u32*)buffer;
    for (u32 i = 0; i < UI_W * UI_H / 2; i++)
        d[i] = s[i];
}

void ui_present(void)
{
    if (sTopDirty)
        copyScreen(sTopVram, sTop);
    if (sBottomDirty)
        copyScreen(sBottomVram, sBottom);
    sTopDirty = sBottomDirty = false;
}

// ------------------------------------------------------------------------------------------------------ primitives

static inline void setPixel(u16* s, int x, int y, u8 color)
{
    if ((unsigned)x < UI_W && (unsigned)y < UI_H)
        s[y * UI_W + x] = uiPalette[color];
}

void ui_clear(u16* s, u8 color)
{
    u32 c = uiPalette[color] | ((u32)uiPalette[color] << 16);
    u32* p = (u32*)s;
    for (u32 i = 0; i < UI_W * UI_H / 2; i++)
        p[i] = c;
}

void ui_rect(u16* s, int x, int y, int w, int h, u8 color)
{
    for (int j = y; j < y + h; j++)
        for (int i = x; i < x + w; i++)
            setPixel(s, i, j, color);
}

static void hline(u16* s, int x, int y, int w, u8 color)
{
    ui_rect(s, x, y, w, 1, color);
}

static const UiGlyph* glyph(char ch, bool bold)
{
    const UiGlyph* table = bold ? uiFontBold : uiFontRegular;
    if (ch < 32 || ch > 126 || (table[ch - 32].w == 0 && ch != ' '))
        ch = '?';
    return &table[ch - 32];
}

int ui_text(u16* s, int x, int y, const char* text, u8 color, bool bold)
{
    int cx = x;
    for (; *text; text++)
    {
        const UiGlyph* g = glyph(*text, bold);
        if (s)
        {
            for (int j = 0; j < g->h; j++)
                for (int i = 0; i < 8; i++)
                    if (g->rows[j] & (1 << i))
                        setPixel(s, cx + i, y + g->top + j, color);
        }
        cx += (*text == ' ' ? SPACE_W : g->w) + 1;
    }
    return cx > x ? cx - x - 1 : 0;
}

int ui_textWidth(const char* text, bool bold)
{
    return ui_text(NULL, 0, 0, text, 0, bold);
}

// Greedy word wrap: '\n' starts a new paragraph.
static int wrap(const char* text, int width, char lines[MAX_LINES][MAX_LINE_CHARS])
{
    int n = 0;
    char cur[MAX_LINE_CHARS] = "";
    const char* p = text;
    while (n < MAX_LINES)
    {
        // the next word
        const char* end = p;
        while (*end && *end != ' ' && *end != '\n')
            end++;
        char word[MAX_LINE_CHARS];
        int len = end - p < MAX_LINE_CHARS - 1 ? end - p : MAX_LINE_CHARS - 1;
        memcpy(word, p, len);
        word[len] = 0;

        char test[MAX_LINE_CHARS * 2];
        snprintf(test, sizeof(test), cur[0] ? "%s %s" : "%s%s", cur, word);
        if (ui_textWidth(test, false) <= width || !cur[0])
        {
            test[MAX_LINE_CHARS - 1] = 0; // a line never gets that long: the width limit comes first
            memcpy(cur, test, MAX_LINE_CHARS);
        }
        else
        {
            snprintf(lines[n++], MAX_LINE_CHARS, "%s", cur);
            snprintf(cur, sizeof(cur), "%s", word);
        }
        if (*end == ' ')
        {
            p = end + 1;
            continue;
        }
        if (n < MAX_LINES)
            snprintf(lines[n++], MAX_LINE_CHARS, "%s", cur);
        cur[0] = 0;
        if (!*end)
            break;
        p = end + 1; // '\n'
    }
    return n;
}

void ui_dim(u16* s)
{
    // 25% of each channel, rounded via 8 bits
    for (u32 i = 0; i < UI_W * UI_H; i++)
    {
        u16 c = s[i];
        u16 out = 0x8000;
        for (int sh = 0; sh < 15; sh += 5)
        {
            u32 v5 = (c >> sh) & 31;
            u32 v8 = (v5 << 3) | (v5 >> 2);
            out |= (((v8 / 4) >> 3) & 31) << sh;
        }
        s[i] = out;
    }
}

static void disc(u16* s, int x, int y, u8 color)
{
    // an 11 px disc at (x, y): pixel centres within 5.5 px of (x + 5.5, y + 5.5)
    for (int j = 0; j < 11; j++)
        for (int i = 0; i < 11; i++)
            if ((i - 5) * (i - 5) * 4 + (j - 5) * (j - 5) * 4 <= 121)
                setPixel(s, x + i, y + j, color);
}

static void button(u16* s, int x, int y, const char* letter)
{
    disc(s, x, y, C_MUTED);
    ui_text(s, x + 3, y + 2, letter, C_GROUND, false);
}

// ------------------------------------------------------------------------------------------------------ top screen

static const u8 sPills[4][3] =
{
    { C_PILL_INFO_BG, C_COMPLETION, C_PILL_INFO_TEXT },
    { C_PILL_OK_BG, C_PILL_OK_BORDER, C_LIVE },
    { C_PILL_WARN_BG, C_PILL_WARN_BORDER, C_PILL_WARN_TEXT },
    { C_PILL_ERROR_BG, C_PILL_ERROR_BORDER, C_DANGER },
};

static void pill(u16* s, UiPill kind, const char* label, int right, int y)
{
    int w = ui_textWidth(label, false) + 10;
    int x = right - w;
    ui_rect(s, x + 1, y, w - 2, 13, sPills[kind][1]);
    ui_rect(s, x, y + 1, w, 11, sPills[kind][1]);
    ui_rect(s, x + 1, y + 1, w - 2, 11, sPills[kind][0]);
    ui_text(s, x + 5, y + 3, label, sPills[kind][2], false);
}

void ui_header(u16* s, UiPill kind, const char* label)
{
    ui_rect(s, 0, 0, UI_W, HEADER_H - 1, C_WELL);
    hline(s, 0, HEADER_H - 1, UI_W, C_DIVIDER);
    ui_text(s, UI_MARGIN, 10, "DSPicoRA", C_BRIGHT, true);
    if (label)
        pill(s, kind, label, RIGHT, 7);
}

void ui_heading(u16* s, const char* text)
{
    ui_text(s, UI_MARGIN, 40, text, C_RA_BLUE, true);
    hline(s, UI_MARGIN, 52, TEXT_W, C_RA_BLUE);
}

int ui_body(u16* s, const char* text, int y, u8 color)
{
    char lines[MAX_LINES][MAX_LINE_CHARS];
    int n = wrap(text, TEXT_W, lines);
    for (int i = 0; i < n; i++)
        ui_text(s, UI_MARGIN, y + i * UI_LINE, lines[i], color, false);
    return y + n * UI_LINE;
}

void ui_bottomNote(u16* s, const char* text, u8 color)
{
    char lines[MAX_LINES][MAX_LINE_CHARS];
    int n = wrap(text, TEXT_W, lines);
    ui_body(s, text, FOOTER_Y - 10 - n * UI_LINE, color);
}

void ui_footer(u16* s, const char* a, const char* b)
{
    hline(s, 0, FOOTER_Y, UI_W, C_DIVIDER);
    ui_rect(s, 0, FOOTER_Y + 1, UI_W, UI_H - FOOTER_Y - 1, C_WELL);
    int x = UI_MARGIN;
    const char* labels[2] = { a, b };
    const char* letters[2] = { "A", "B" };
    for (int i = 0; i < 2; i++)
    {
        if (!labels[i])
            continue;
        button(s, x, FOOTER_Y + 6, letters[i]);
        x += 15 + ui_text(s, x + 15, FOOTER_Y + 8, labels[i], C_MUTED, false) + 14;
    }
}

void ui_countdown(u16* s, int y, int secondsLeft, int elapsed, int total)
{
    char text[48];
    snprintf(text, sizeof(text), "Returning to Pico Launcher in %d", secondsLeft);
    ui_text(s, UI_MARGIN, y, text, C_TEXT, false);
    ui_rect(s, UI_MARGIN, y + 13, TEXT_W, 8, C_DIVIDER);
    ui_rect(s, UI_MARGIN + 1, y + 14, TEXT_W - 2, 6, C_WELL);
    if (elapsed > total)
        elapsed = total;
    ui_rect(s, UI_MARGIN + 1, y + 14, (TEXT_W - 2) * elapsed / total, 6, C_COMPLETION);
}

void ui_dialog(u16* s, const char* title, const char* text, const char* a, const char* b)
{
    int x0 = 16, w = UI_W - 32;
    char lines[MAX_LINES][MAX_LINE_CHARS];
    int n = wrap(text, w - 20, lines);
    int h = 30 + n * UI_LINE + 8 + 25;
    int y0 = HEADER_H + (FOOTER_Y - HEADER_H - h) / 2;
    ui_rect(s, x0, y0, w, h, C_DIVIDER);
    ui_rect(s, x0 + 1, y0 + 1, w - 2, h - 2, C_BOX);
    ui_text(s, x0 + 10, y0 + 12, title, C_BRIGHT, true);
    for (int i = 0; i < n; i++)
        ui_text(s, x0 + 10, y0 + 30 + i * UI_LINE, lines[i], C_TEXT, false);
    hline(s, x0 + 1, y0 + h - 25, w - 2, C_DIVIDER);
    int x = x0 + 10;
    const char* labels[2] = { a, b };
    const char* letters[2] = { "A", "B" };
    for (int i = 0; i < 2; i++)
    {
        if (!labels[i])
            continue;
        button(s, x, y0 + h - 18, letters[i]);
        x += 15 + ui_text(s, x + 15, y0 + h - 16, labels[i], C_TEXT, false) + 14;
    }
}

// --------------------------------------------------------------------------------------------------- bottom screen

static void layer(u16* s, const UiLayer* l, int dy)
{
    const u8* p = l->px;
    for (int j = 0; j < l->h; j++)
    {
        int y = l->y + j + dy;
        for (int i = 0; i < l->w; i++, p++)
            if (*p != 0xFF)
                setPixel(s, l->x + i, y, *p);
    }
}

void ui_art(u16* s, int lift)
{
    ui_clear(s, C_GROUND);
    layer(s, &uiArtBack, 0);
    layer(s, &uiArtPlug, -lift);
    layer(s, &uiArtFront, 0);
}

static void pageHeading(u16* s, const char* title)
{
    ui_text(s, UI_MARGIN, 16, title, C_RA_BLUE, true);
    hline(s, UI_MARGIN, 28, TEXT_W, C_RA_BLUE);
}

void ui_textPage(u16* s, const char* title, const char* const* lines, int count, bool numbered)
{
    ui_clear(s, C_GROUND);
    pageHeading(s, title);
    int y = 40;
    for (int i = 0; i < count; i++)
    {
        if (!numbered)
        {
            y = ui_body(s, lines[i], y, C_TEXT) + 6;
            continue;
        }
        char number[12];
        snprintf(number, sizeof(number), "%d", i + 1);
        ui_text(s, UI_MARGIN, y, number, C_RA_BLUE, true);
        char wrapped[MAX_LINES][MAX_LINE_CHARS];
        int n = wrap(lines[i], TEXT_W - 14, wrapped);
        for (int k = 0; k < n; k++)
            ui_text(s, UI_MARGIN + 14, y + k * UI_LINE, wrapped[k], C_TEXT, false);
        y += n * UI_LINE + 6;
    }
}

void ui_fileList(u16* s, const char* title, const UiFileRow* rows, int count)
{
    ui_clear(s, C_GROUND);
    pageHeading(s, title);
    ui_rect(s, UI_MARGIN, 38, TEXT_W, count * 18 + 6, C_BOX);
    for (int i = 0; i < count; i++)
    {
        int y = 44 + i * 18;
        if (i)
            hline(s, UI_MARGIN + 6, y - 6, TEXT_W - 12, C_DIVIDER);
        ui_text(s, UI_MARGIN + 8, y, rows[i].name, C_TEXT, false);
        if (rows[i].status)
            ui_text(s, RIGHT - 8 - ui_textWidth(rows[i].status, false), y, rows[i].status, rows[i].color, false);
    }
}
