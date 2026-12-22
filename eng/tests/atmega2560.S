/* Audit source for the fixed realtime-avr reset routine. ATmega2560 at 16 MHz.
   avr-as -mmcu=atmega2560 -o tick.o atmega2560.S
   avr-ld -m avr6 -Ttext=0 -o tick.elf tick.o
   avr-objcopy -O binary -j .text tick.elf tick.bin */
.text
.global __start
__start:
    cli
    ldi r16, 255
    out 0x07, r16       /* DDRC */
    ldi r16, 1
    out 0x3b, r16       /* RAMPZ = 1 for lookup addresses 0x10000..0x1ffff */
    ldi r31, 0          /* ZH = initial state */
sample:
    in r30, 0           /* ZL = PINA */
    elpm r16, Z
    out 0x08, r16       /* PORTC */
    mov r31, r16
    ldi r24, lo8(39997)
    ldi r25, hi8(39997)
delay:
    sbiw r24, 1
    brne delay
    nop
    nop
    nop
    rjmp sample
