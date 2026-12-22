// Integration test for examples/platforms/filter.vela. Run with eng/tests/avr-timing.sh.
#include <simavr/sim_avr.h>
#include <simavr/avr_ioport.h>
#include <simavr/sim_hex.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define CHECK(x) do { if (!(x)) { fprintf(stderr, "Failed at line %d: %s\n", __LINE__, #x); return 1; } } while (0)

int main(int argc, char **argv) {
    CHECK(argc == 3);
    avr_t *cpu = avr_make_mcu_by_name("atmega2560");
    CHECK(cpu && avr_init(cpu) == 0);
    cpu->frequency = 16000000;
    cpu->run_cycle_limit = 1;
    ihex_chunk_p chunks = NULL;
    int count = read_ihex_chunks(argv[1], &chunks);
    CHECK(count == 2);
    CHECK(chunks[0].baseaddr == 0 && chunks[0].size == 36);
    CHECK(chunks[1].baseaddr == 65536 && chunks[1].size == 65536);
    FILE *expected = fopen(argv[2], "rb");
    CHECK(expected);
    unsigned char code[36];
    CHECK(fread(code, 1, sizeof(code), expected) == sizeof(code) && fgetc(expected) == EOF);
    fclose(expected);
    CHECK(memcmp(code, chunks[0].data, sizeof(code)) == 0);
    for (int i = 0; i < count; i++)
        avr_loadcode(cpu, chunks[i].data, chunks[i].size, chunks[i].baseaddr);
    free_ihex_chunks(chunks);
    for (unsigned i = 0; i < 65536; i++)
        CHECK(cpu->flash[65536 + i] == ((i >> 8) + (i & 255)) / 2);

    uint64_t last = 0;
    unsigned state = 0;
    for (unsigned step = 0; step < 32; step++) {
        while (cpu->pc != 12) {
            CHECK(cpu->cycle <= last + 160000);
            CHECK(avr_run(cpu) == cpu_Running);
        }
        uint64_t start = cpu->cycle;
        if (step) CHECK(start - last == 160000);
        unsigned sample = (step * 73 + 255) & 255;
        for (int pin = 0; pin < 8; pin++)
            avr_raise_irq(avr_io_getirq(cpu, AVR_IOCTL_IOPORT_GETIRQ('A'), pin), (sample >> pin) & 1);
        state = (state + sample) / 2;
        while (cpu->pc != 18) {
            CHECK(cpu->cycle < start + 5);
            CHECK(avr_run(cpu) == cpu_Running);
        }
        CHECK(cpu->cycle - start == 5);
        avr_ioport_state_t port = {0};
        CHECK(avr_ioctl(cpu, AVR_IOCTL_IOPORT_GETSTATE('C'), &port) == 0);
        CHECK(port.ddr == 255 && port.port == state);
        last = start;
    }
    avr_terminate(cpu);
    free(cpu);
    puts("ATmega2560: assembler match, 65536 transitions, 32 samples, 160000 cycles/period, 5 cycles IN through OUT");
    return 0;
}
