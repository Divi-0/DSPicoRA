// The registers the in-game stub (rausb.c) uses, for its unit tests on a PC: rausb.c includes this header in
// place of its register addresses when RAUSB_HOST_TEST is defined. The card registers drive the simulated cart
// (simregs.c), so the stub's own card bus code runs unchanged.
#pragma once
#include <stdint.h>

volatile uint32_t* simregs_romctrl(void);
volatile uint32_t* simregs_cardData(void);
uint16_t simregs_vcount(void); // every read is one scanline later

extern volatile uint32_t gSimCardCommand[2]; // the 8 command bytes, byte 0 in the low bits of word 0
extern volatile uint8_t gSimAuxSpiCntHi;
extern volatile uint32_t gSimIf;           // what was last written to REG_IF
extern volatile uint16_t gSimTimerL[4];
extern volatile uint16_t gSimTimerH[4];
extern int gSimGameCardBusy;               // a card transfer of the game is running (ROMCTRL busy)

#define REG_VCOUNT          (simregs_vcount())
#define REG_IF              (gSimIf)
#define REG_AUXSPICNT_HI    (gSimAuxSpiCntHi)
#define REG_ROMCTRL         (*simregs_romctrl())
#define REG_CARD_CMD_LO     (gSimCardCommand[0])
#define REG_CARD_CMD_HI     (gSimCardCommand[1])
#define REG_CARD_DATA       (*simregs_cardData())
#define TM_CNT_L(n)         (gSimTimerL[n])
#define TM_CNT_H(n)         (gSimTimerH[n])
