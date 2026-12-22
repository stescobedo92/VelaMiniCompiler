# Multiboot 1 (i386 protected mode, paging off). No firmware stack is assumed.
.section .multiboot,"a"
.balign 4
.long 0x1badb002, 3, -(0x1badb002 + 3)

.section .bss,"aw",@nobits
.balign 16
.skip 65536
stack_top:

.section .text.boot,"ax"
.global _start
_start:
    cli
    cld
    cmpl $0x2badb002, %eax
    jne 1f
    movl $stack_top, %esp
    xorl %ebp, %ebp
    call vela_start
1:  hlt
    jmp 1b
