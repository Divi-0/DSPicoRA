// Small trampoline in the arm7 patch space (wram), between the OSi_IrqVBlank hook and the rausb stub
// in main memory. It jumps to the stub only when the stub still looks intact (two known words);
// otherwise it counts the frame and returns like the cheat engine with no cheats. The stub reports
// the counter in its black box.
.cpu arm7tdmi
.section "patch_rausbtramp", "ax"
.syntax unified
.arm

.global rausbtramp_entry
.type rausbtramp_entry, %function
rausbtramp_entry:
    ldr r12, rausbtramp_checkPtr1
    ldr r12, [r12]
    ldr r2, rausbtramp_check1
    cmp r12, r2
    bne skip
    ldr r12, rausbtramp_checkPtr2
    ldr r12, [r12]
    ldr r2, rausbtramp_check2
    cmp r12, r2
    bne skip
    ldr r12, rausbtramp_target
    bx r12                          // the stub pops the handler's two saved words itself

skip:
    adr r2, rausbtramp_skips
    ldr r3, [r2]
    add r3, r3, #1
    str r3, [r2]
    ldmia sp!, {r0, r1}             // the words OSi_IrqVBlank saved: {r3 or pad, lr}
    bx r1

.balign 4
.global rausbtramp_checkPtr1
rausbtramp_checkPtr1:
    .word 0
.global rausbtramp_check1
rausbtramp_check1:
    .word 0
.global rausbtramp_checkPtr2
rausbtramp_checkPtr2:
    .word 0
.global rausbtramp_check2
rausbtramp_check2:
    .word 0
.global rausbtramp_target
rausbtramp_target:
    .word 0
.global rausbtramp_skips
rausbtramp_skips:
    .word 0

.pool
.end
