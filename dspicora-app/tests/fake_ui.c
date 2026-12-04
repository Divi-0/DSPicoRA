// The Connect App's ui.h for its unit tests: no drawing, the text of each screen is recorded (fake_ui.h).
#include <stdio.h>
#include <string.h>
#include "ui.h"
#include "fake_ui.h"

FakeUi gUi;

static u16 sTop[4], sBottom[4]; // stand-ins: only their addresses tell the screens apart

static void copy(char* dst, size_t size, const char* text)
{
    snprintf(dst, size, "%s", text ? text : "");
}

static void addText(u16* s, const char* text)
{
    if (s != sTop || !text)
        return;
    size_t used = strlen(gUi.topText);
    snprintf(gUi.topText + used, sizeof(gUi.topText) - used, "%s\n", text);
}

void ui_init(void) {}
u16* ui_top(void) { return sTop; }
u16* ui_bottom(void) { return sBottom; }
void ui_markDirty(bool top, bool bottom) {}
void ui_present(void) {}

void ui_clear(u16* s, u8 color)
{
    if (s == sTop)
    {
        gUi.pill[0] = gUi.heading[0] = gUi.note[0] = gUi.dialog[0] = gUi.topText[0] = 0;
    }
    else
        gUi.bottomTitle[0] = 0;
}

void ui_rect(u16* s, int x, int y, int w, int h, u8 color) {}

int ui_text(u16* s, int x, int y, const char* text, u8 color, bool bold)
{
    addText(s, text);
    return (int)strlen(text) * 6;
}

int ui_textWidth(const char* text, bool bold)
{
    return (int)strlen(text) * 6;
}

void ui_dim(u16* s) {}

void ui_header(u16* s, UiPill kind, const char* label)
{
    copy(gUi.pill, sizeof(gUi.pill), label);
    addText(s, label);
}

void ui_heading(u16* s, const char* text)
{
    copy(gUi.heading, sizeof(gUi.heading), text);
    addText(s, text);
}

int ui_body(u16* s, const char* text, int y, u8 color)
{
    addText(s, text);
    return y + UI_LINE;
}

void ui_bottomNote(u16* s, const char* text, u8 color)
{
    copy(gUi.note, sizeof(gUi.note), text);
    addText(s, text);
}

void ui_footer(u16* s, const char* a, const char* b) {}
void ui_countdown(u16* s, int y, int secondsLeft, int elapsed, int total) {}

void ui_dialog(u16* s, const char* title, const char* text, const char* a, const char* b)
{
    copy(gUi.dialog, sizeof(gUi.dialog), title);
}

void ui_art(u16* s, int lift) {}

void ui_textPage(u16* s, const char* title, const char* const* lines, int count, bool numbered)
{
    copy(gUi.bottomTitle, sizeof(gUi.bottomTitle), title);
}

void ui_fileList(u16* s, const char* title, const UiFileRow* rows, int count)
{
    copy(gUi.bottomTitle, sizeof(gUi.bottomTitle), title);
}
