// The Connect App's screens in its unit tests: fake_ui.c draws nothing and records the text of each screen,
// so a test can check what the DS shows.
#pragma once

typedef struct
{
    char pill[64];          // top screen: the header's label
    char heading[128];
    char note[256];         // ui_bottomNote
    char dialog[128];       // the open dialog's title, "" if none
    char topText[2048];     // all text drawn on the top screen since it was last cleared, one per line
    char bottomTitle[64];   // bottom screen: ui_textPage / ui_fileList title
} FakeUi;

extern FakeUi gUi;
