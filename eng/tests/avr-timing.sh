#!/bin/sh
set -eu
test "$#" -eq 1 || { echo 'Usage: sh eng/tests/avr-timing.sh filter.hex' >&2; exit 2; }
here=$(dirname "$0")
work=$(mktemp -d)
trap 'rm -f "$work/tick.o" "$work/tick.elf" "$work/tick.bin" "$work/check"; rmdir "$work"' EXIT
avr-as -mmcu=atmega2560 -o "$work/tick.o" "$here/atmega2560.S"
avr-ld -m avr6 -Ttext=0 -o "$work/tick.elf" "$work/tick.o"
avr-objcopy -O binary -j .text "$work/tick.elf" "$work/tick.bin"
cc -O2 -Wall -Wextra -Werror "$here/avr-timing.c" -lsimavr -o "$work/check"
"$work/check" "$1" "$work/tick.bin"
