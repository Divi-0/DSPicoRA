// DSPicoRA in-game stub. Runs at the end of the arm7 VBlank interrupt handler, once per frame.
//
// Each frame:
//  1. Skip when slot-1 is mapped to the arm9 (the game is reading the card).
//  2. Take the SDK card lock word; skip when anyone holds it.
//  3. RA_STATUS. If a control block is waiting, RA_PULL it and adopt it as the new watch list.
//  4. When the PC is listening and the firmware has room: copy the watched bytes into a frame
//     packet and send it with RA_PUSH.
//  5. Restore the card mode byte and release the lock.
//
// Protocol: protocol/PROTOCOL.md. Shared constants: common/ra_protocol.h.

#include "ra_protocol.h"

.cpu arm7tdmi
.section "patch_rastub", "ax"
.syntax unified
.arm

#define REG_EXMEMSTAT       0x04000204
#define CARD_BASE           0x040001A0  // +1 AUXSPICNT high byte, +4 ROMCTRL, +8 command
#define CARD_DATA           0x04100010
#define ROMCTRL_DATA_READY  0x00800000
#define ROMCTRL_BUSY        0x80000000

// Card settings, the same values the DSpico SD patches use.
#define SETTINGS_READ_4     0xA7446000  // 4 byte reply
#define SETTINGS_READ_512   0xA1444000  // 512 byte reply, 4 latency cycles
#define SETTINGS_WRITE_512  0xE1486000  // 512 byte payload, 8 latency cycles

#define RA_LOCK_ID          0xBF

// Offsets in rastub_vars
#define V_FRAME             0x00
#define V_SEQ               0x04
#define V_SKIP_OWNER        0x08
#define V_SKIP_LOCK         0x0C
#define V_SKIP_HOST         0x10
#define V_LIST_VERSION      0x14
#define V_LIST_COUNT        0x18
#define V_STATUS            0x1C

.balign 4
.global rastub_entry
.type rastub_entry, %function
rastub_entry:
    ldmia sp!, {r0, r1}             // the words OSi_IrqVBlank saved: {r3 or pad, lr}
    mov lr, r1
    stmdb sp!, {r4-r11, lr}
    adr r8, rastub_vars

    ldr r0, [r8, #V_FRAME]
    add r0, r0, #1
    str r0, [r8, #V_FRAME]

    // 1. slot-1 owner: EXMEMSTAT bit 11 is set when the arm7 has the slot
    ldr r0, =REG_EXMEMSTAT
    ldrh r0, [r0]
    tst r0, #0x800
    moveq r1, #V_SKIP_OWNER
    beq count_and_exit

    // 2. SDK card lock: lockFlag (u32) followed by ownerID (u16)
    ldr r4, rastub_lockPtr
    ldr r0, [r4]
    cmp r0, #0
    movne r1, #V_SKIP_LOCK
    bne count_and_exit
    mov r1, #RA_LOCK_ID
    swp r0, r1, [r4]
    cmp r0, #0
    movne r1, #V_SKIP_LOCK
    bne count_and_exit              // someone else got it first; the flag stays set for them
    strh r1, [r4, #4]

    ldr r5, =CARD_BASE
    ldr r0, [r5, #4]
    tst r0, #ROMCTRL_BUSY
    movne r1, #V_SKIP_LOCK
    bne count_and_unlock

    ldrb r7, [r5, #1]               // the game's card mode byte, restored at the end
    mov r0, #0x80                   // rom mode, no card interrupt
    strb r0, [r5, #1]
    ldr r6, =CARD_DATA

    // 3. RA_STATUS
    mov r0, #RA_CMD_STATUS
    bl send_command
    ldr r0, =SETTINGS_READ_4
    add r1, r8, #V_STATUS
    bl transfer_in
    ldr r2, [r8, #V_STATUS]
    mov r0, r2, lsr #RA_STATUS_VERSION_SHIFT
    cmp r0, #RA_PROTOCOL_VERSION
    bne host_not_ready

    tst r2, #RA_STATUS_PULL_PENDING
    beq status_checked
    mov r0, #RA_CMD_PULL
    bl send_command
    ldr r0, =SETTINGS_READ_512
    ldr r1, rastub_packetPtr        // read into the packet buffer first, adopt only when valid
    bl transfer_in
    ldr r3, rastub_packetPtr
    ldr r0, [r3, #RA_WATCH_OFS_MAGIC]
    ldr r1, =RA_WATCH_MAGIC
    cmp r0, r1
    bne status_checked
    ldrh r0, [r3, #RA_WATCH_OFS_VERSION]
    str r0, [r8, #V_LIST_VERSION]
    ldrh r0, [r3, #RA_WATCH_OFS_COUNT]
    cmp r0, #RA_WATCH_MAX_ENTRIES
    movhi r0, #RA_WATCH_MAX_ENTRIES
    str r0, [r8, #V_LIST_COUNT]
    ldr r1, rastub_watchPtr
    mov r0, #(RA_BLOCK_SIZE / 4)
1:
    ldr r9, [r3], #4
    str r9, [r1], #4
    subs r0, r0, #1
    bne 1b

status_checked:
    tst r2, #RA_STATUS_HOST_READY
    beq host_not_ready
    tst r2, #(RA_STATUS_TX_FREE_MASK << RA_STATUS_TX_FREE_SHIFT)
    beq host_not_ready

    // 4. frame packet header
    ldr r3, rastub_packetPtr
    ldr r0, =RA_FRAME_MAGIC
    str r0, [r3, #RA_FRAME_OFS_MAGIC]
    ldr r0, [r8, #V_FRAME]
    str r0, [r3, #RA_FRAME_OFS_FRAME]
    ldr r0, [r8, #V_SEQ]
    add r0, r0, #1
    str r0, [r8, #V_SEQ]
    str r0, [r3, #RA_FRAME_OFS_SEQ]
    ldr r0, [r8, #V_LIST_VERSION]
    strh r0, [r3, #RA_FRAME_OFS_LIST_VERSION]
    ldr r0, [r8, #V_SKIP_OWNER]
    str r0, [r3, #RA_FRAME_OFS_SKIP_OWNER]
    ldr r0, [r8, #V_SKIP_LOCK]
    str r0, [r3, #RA_FRAME_OFS_SKIP_LOCK]
    ldr r0, [r8, #V_SKIP_HOST]
    str r0, [r3, #RA_FRAME_OFS_SKIP_HOST]
    ldr r0, rastub_gameCode
    str r0, [r3, #RA_FRAME_OFS_GAMECODE]

    // payload: the watched bytes back to back, in list order. An entry outside main RAM is
    // sent as zeros of its size, so every entry keeps a fixed offset in the payload.
    ldr r9, rastub_watchPtr
    add r9, r9, #RA_WATCH_OFS_ENTRIES   // entry pointer
    ldr r10, [r8, #V_LIST_COUNT]        // entries left
    add r1, r3, #RA_FRAME_OFS_PAYLOAD   // destination
    mov r12, #RA_FRAME_PAYLOAD_MAX      // bytes left
entry_loop:
    cmp r12, #0
    beq entries_done
    subs r10, r10, #1
    bmi entries_done
    ldmia r9!, {r0, r2}                 // r0 = address, r2 = size
    cmp r2, r12
    movhi r2, r12
    sub r12, r12, r2
    cmp r0, #RA_WATCH_ADDR_MIN
    blo entry_invalid
    cmp r0, #RA_WATCH_ADDR_END
    bhs entry_invalid
    add r11, r0, r2
    cmp r11, #RA_WATCH_ADDR_END
    bhi entry_invalid
1:
    subs r2, r2, #1
    ldrbpl r11, [r0], #1
    strbpl r11, [r1], #1
    bpl 1b
    b entry_loop
entry_invalid:
    mov r11, #0
1:
    subs r2, r2, #1
    strbpl r11, [r1], #1
    bpl 1b
    b entry_loop
entries_done:
    sub r0, r1, r3
    sub r0, r0, #RA_FRAME_OFS_PAYLOAD
    strh r0, [r3, #RA_FRAME_OFS_PAYLOAD_LEN]

    // RA_PUSH
    mov r0, #RA_CMD_PUSH
    bl send_command
    ldr r0, =SETTINGS_WRITE_512
    mov r1, r3
    bl transfer_out
    b restore_card

host_not_ready:
    ldr r0, [r8, #V_SKIP_HOST]
    add r0, r0, #1
    str r0, [r8, #V_SKIP_HOST]

restore_card:
    strb r7, [r5, #1]
unlock:
    mov r0, #0
    strh r0, [r4, #4]
    str r0, [r4]
exit:
    ldmia sp!, {r4-r11, lr}
    bx lr

count_and_unlock:
    ldr r0, [r8, r1]
    add r0, r0, #1
    str r0, [r8, r1]
    b unlock

count_and_exit:
    ldr r0, [r8, r1]
    add r0, r0, #1
    str r0, [r8, r1]
    b exit

// r0 = command byte; the other seven command bytes are zero
send_command:
    str r0, [r5, #8]
    mov r0, #0
    str r0, [r5, #12]
    bx lr

// r0 = settings, r1 = destination (word aligned). Reads until the card is no longer busy.
transfer_in:
    str r0, [r5, #4]
1:
    ldr r0, [r5, #4]
    tst r0, #ROMCTRL_DATA_READY
    ldrne r12, [r6]
    strne r12, [r1], #4
    tst r0, #ROMCTRL_BUSY
    bne 1b
    bx lr

// r0 = settings, r1 = source (word aligned). Writes until the card is no longer busy.
transfer_out:
    str r0, [r5, #4]
1:
    ldr r0, [r5, #4]
    tst r0, #ROMCTRL_DATA_READY
    ldrne r12, [r1], #4
    strne r12, [r6]
    tst r0, #ROMCTRL_BUSY
    bne 1b
    bx lr

.balign 4
rastub_vars:
    .space 0x20

.global rastub_lockPtr
rastub_lockPtr:
    .word 0

.global rastub_packetPtr
rastub_packetPtr:
    .word 0

.global rastub_watchPtr
rastub_watchPtr:
    .word 0

.global rastub_gameCode
rastub_gameCode:
    .word 0

.pool
.end
