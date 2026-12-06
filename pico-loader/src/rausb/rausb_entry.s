// DSPicoRA stock-firmware stub: entry from the arm7 OSi_IrqVBlank hook (see Arm7VBlankHook).
// Runs with IRQs disabled, in IRQ mode, once per VBlank.
//
// 1. Pops the two words the handler saved ({r3 or pad, lr}) and switches to the stub's own stack
//    (the game's IRQ stack is small).
// 2. Checks slot-1 ownership and takes the SDK card lock with swp (thumb has no swp), as the
//    firmware-channel stub does.
// 3. Calls rausb_frame(status) in C: 0 = bus is ours, 1 = slot-1 mapped to the arm9, 2 = lock busy,
//    3 = the loader's DSpico SD routine was interrupted (params.sdBusy). That routine writes the
//    command registers and starts the transfer in separate steps, without the SDK card lock on the
//    arm7 save path, so any card command from us in between would replace its command.
// 4. Releases the lock and returns to the handler's caller.

.cpu arm7tdmi
.syntax unified
.section .entry, "ax"
.arm

#define REG_EXMEMSTAT   0x04000204
#define LOCK_ID         0xBF

// Diagnostic entry (loader test mode 1): returns at once, exactly like the cheat engine with no cheats.
.global rausb_entry_min
.type rausb_entry_min, %function
rausb_entry_min:
    ldmia sp!, {r0, r1}
    bx r1

.global rausb_entry
.type rausb_entry, %function
rausb_entry:
    ldmia sp!, {r0, r1}
    mov lr, r1
    stmdb sp!, {r4-r11, lr}

    mov r4, sp
    ldr sp, =rausb_stack_top
    str r4, [sp, #-8]!              // old sp, keeps sp 8 byte aligned

    mov r6, #0                      // r6 = 1 while we hold the card lock
    ldr r0, =REG_EXMEMSTAT
    ldrh r0, [r0]
    tst r0, #0x800                  // set when the arm7 has slot-1
    moveq r0, #1
    beq call_frame

    ldr r5, =rausb_params
    ldr r0, [r5, #28]               // params.sdBusy
    cmp r0, #0
    movne r0, #3
    bne call_frame
    ldr r5, [r5, #4]                // params.cardLock
    ldr r0, [r5]
    cmp r0, #0
    movne r0, #2
    bne call_frame
    mov r1, #LOCK_ID
    swp r0, r1, [r5]
    cmp r0, #0
    movne r0, #2
    bne call_frame                  // someone else got it first; the flag stays set for them
    strh r1, [r5, #4]
    mov r6, #1
    mov r0, #0

call_frame:
    ldr r12, =rausb_frame
    mov lr, pc
    bx r12

    cmp r6, #0
    beq restore
    mov r0, #0
    strh r0, [r5, #4]
    str r0, [r5]

restore:
    ldr sp, [sp]
    ldmia sp!, {r4-r11, lr}
    bx lr

.pool

// In the hot path's part (arm7 wram when it fits): main RAM accesses from the arm7 during VBlank slow the arm9's
// own VBlank work, and the C code pushes, pops and spills on this stack all through the window.
.section .hot.stack, "aw"
.balign 8
rausb_stack:
    .space 512
.global rausb_stack_top
rausb_stack_top:
