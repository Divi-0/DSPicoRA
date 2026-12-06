// DSPicoRA stock-firmware stub: the payload word loops (long watch entries, delta packets), in the hot path (.hot,
// arm7 wram when it fits).
// The payload sits in main RAM, where the arm7 pays a full access per ldr/str but much less per word of an ldm/stm
// burst; GCC doesn't emit those for these loops (rausb.c keeps the C versions for the host tests).
// All are called from Thumb through a register (long_call) and return with bx lr.

.cpu arm7tdmi
.syntax unified
.section .hot, "ax"
.arm

// void rausbCopyWords(u32* dst, const u32* src, u32 count)
.global rausbCopyWords
.type rausbCopyWords, %function
rausbCopyWords:
    push {r4, r5}
1:  cmp r2, #4
    blo 2f
    ldmia r1!, {r3, r4, r5, r12}
    stmia r0!, {r3, r4, r5, r12}
    sub r2, r2, #4
    b 1b
2:  subs r2, r2, #1
    ldrhs r3, [r1], #4
    strhs r3, [r0], #4
    bhi 2b
    pop {r4, r5}
    bx lr

// void rausbCopyShifted(u32* dst, const u32* src, u32 count, u32 shift)
// copyShifted in rausb.c: dst[i] = src[i] >> shift | src[i + 1] << (32 - shift) for `count` words, shift 8, 16 or 24
// (a long watch entry whose source sits at another offset within its word than its payload). Reads count + 1 words.
// r12 = 32 - shift, lr = the source word carried over, r5-r8 = four source words, r4-r7 = four output words.
.global rausbCopyShifted
.type rausbCopyShifted, %function
rausbCopyShifted:
    push {r4-r8, lr}
    rsb r12, r3, #32
    ldr lr, [r1], #4
1:  cmp r2, #4
    blo 2f
    ldmia r1!, {r5-r8}
    mov r4, lr, lsr r3
    orr r4, r4, r5, lsl r12
    mov r5, r5, lsr r3
    orr r5, r5, r6, lsl r12
    mov r6, r6, lsr r3
    orr r6, r6, r7, lsl r12
    mov r7, r7, lsr r3
    orr r7, r7, r8, lsl r12
    mov lr, r8
    stmia r0!, {r4-r7}
    sub r2, r2, #4
    b 1b
2:  subs r2, r2, #1
    blo 3f
    ldr r5, [r1], #4
    mov r4, lr, lsr r3
    orr r4, r4, r5, lsl r12
    str r4, [r0], #4
    mov lr, r5
    b 2b
3:  pop {r4-r8, lr}
    bx lr

// u32 rausbHashChunks(u32* mask, const u32* words, u32* hashes, u32 count)
// hashChunks in rausb.c: hashes `count` payload words (count <= 128) in chunks of 8 (the last one shorter), stores each
// chunk's hash and, if mask isn't 0, writes the 16-byte mask of the words of the chunks whose hash changed. Returns how
// many words those chunks hold. Per word h = (ror(h, 17) ^ word) * MUL, from SEED for each chunk.
//
// r0 = next mask word (a scratch area on the stack without a mask), r1 = next payload word, r2 = next chunk hash,
// r3 = words left, r4-r7 = words being hashed, r8 = hash, r9 = MUL, r10 = mask bits being collected, r11 = changed
// words, r12 = the chunk's first bit in the mask word, lr = the chunk's bits (from bit 0), r6 = its words once hashed.
// mul is Rd, Rm, Rs with Rd != Rm (ARMv4).
.global rausbHashChunks
.type rausbHashChunks, %function
rausbHashChunks:
    push {r4-r11, lr}
    sub sp, sp, #16
    cmp r0, #0
    moveq r0, sp
    mov r4, #0                      // the mask starts all zero
    str r4, [r0]
    str r4, [r0, #4]
    str r4, [r0, #8]
    str r4, [r0, #12]
    ldr r9, =0x9E3779B1             // RAUSB_HASH_MUL
    mov r10, #0
    mov r11, #0
    mov r12, #0
1:  cmp r3, #8                      // a whole chunk: two bursts of four words
    blo 3f
    ldr r8, =0x6A09E667             // RAUSB_HASH_SEED
    ldmia r1!, {r4-r7}
    eor r8, r4, r8, ror #17
    mul r8, r9, r8
    eor r8, r5, r8, ror #17
    mul r8, r9, r8
    eor r8, r6, r8, ror #17
    mul r8, r9, r8
    eor r8, r7, r8, ror #17
    mul r8, r9, r8
    ldmia r1!, {r4-r7}
    eor r8, r4, r8, ror #17
    mul r8, r9, r8
    eor r8, r5, r8, ror #17
    mul r8, r9, r8
    eor r8, r6, r8, ror #17
    mul r8, r9, r8
    eor r8, r7, r8, ror #17
    mul r8, r9, r8
    sub r3, r3, #8
    mov r6, #8
    mov lr, #0xFF
    b 5f
3:  cmp r3, #0                      // the last 1-7 words, one at a time
    beq 7f
    ldr r8, =0x6A09E667
    mov r6, #0
    mov lr, #0
4:  ldr r4, [r1], #4
    eor r8, r4, r8, ror #17
    mul r8, r9, r8
    mov lr, lr, lsl #1
    orr lr, lr, #1
    add r6, r6, #1
    subs r3, r3, #1
    bne 4b
5:  ldr r4, [r2]                    // compare with the stored hash, keep the new one
    cmp r4, r8
    strne r8, [r2]
    orrne r10, r10, lr, lsl r12
    addne r11, r11, r6
    add r2, r2, #4
    add r12, r12, r6
    cmp r12, #32                    // 32 words: one mask word done
    streq r10, [r0], #4
    moveq r10, #0
    moveq r12, #0
    b 1b
7:  cmp r12, #0                     // a partial last mask word
    strne r10, [r0]
    mov r0, r11
    add sp, sp, #16
    pop {r4-r11, lr}
    bx lr
.ltorg

