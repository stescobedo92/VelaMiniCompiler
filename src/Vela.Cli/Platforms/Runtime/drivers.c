// Freestanding i386 guest. No libc, interrupts, heap, host device access or OS services.
typedef unsigned char byte;
enum { COM1 = 0x3f8, STATUS = COM1 + 5, TX_READY = 0x20 };

static inline void output(unsigned short port, byte value) {
    __asm__ volatile ("outb %0, %1" :: "a"(value), "Nd"(port) : "memory");
}

static inline byte input(unsigned short port) {
    byte value;
    __asm__ volatile ("inb %1, %0" : "=a"(value) : "Nd"(port) : "memory");
    return value;
}

static void serial_init(void) {
    output(COM1 + 1, 0);    // Poll instead of taking UART interrupts.
    output(COM1 + 3, 0x80);
    output(COM1, 1);        // 115200 baud
    output(COM1 + 1, 0);
    output(COM1 + 3, 3);    // 8N1
    output(COM1 + 2, 7);    // Enable and clear both FIFOs.
    output(COM1 + 4, 3);
}

__attribute__((noreturn)) static void stop(byte code) {
    // QEMU isa-debug-exit is optional. Otherwise remain in the halted state.
    __asm__ volatile ("outl %0, %1" :: "a"((unsigned)code), "Nd"((unsigned short)0xf4) : "memory");
    for (;;) __asm__ volatile ("hlt");
}

// PIT channel 2, mode 0, speaker disconnected. OUT stays high after expiration,
// even if the guest misses more than one period. Re-arm only at a release.
static void arm_timer(void) {
    byte gate = input(0x61) & 0xfc;
    output(0x61, gate);
    output(0x43, 0xb0);
    output(0x42, VELA_PERIOD_COUNTS & 255);
    output(0x42, VELA_PERIOD_COUNTS >> 8);
    output(0x61, gate | 1);
}

static int expired(void) { return input(0x61) & 0x20; }

#ifdef VELA_REALTIME
extern int vela_tick(int state, int sample);

void vela_start(void) {
    serial_init();
    byte state = 0, sample = 0;
    for (;;) {
        arm_timer();
        byte status = input(STATUS);
        if (status & 0x1e) stop(2);
        if (status & 1) sample = input(COM1);
        int next = vela_tick(state, sample);
        if ((unsigned)next > 255 || !(input(STATUS) & TX_READY)) stop(2);
        if (expired()) stop(3);
        state = (byte)next;
        output(COM1, state);
        if (expired()) stop(3);
        while (!expired()) __asm__ volatile ("pause");
    }
}
#else
// A Vela record is returned through one output pointer per field.
extern void vela_handle(int state, int device, int value, int *next, int *serial, int *screen);
enum { BOOT, UART, KEYBOARD, TIMER, COLS = 80, ROWS = 25 };
static volatile unsigned short *const video = (unsigned short *)0xb8000;
static unsigned cursor;

static void display(int value) {
    if (value == 10) {
        cursor += COLS - cursor % COLS;
    } else if (value == 8) {
        if (cursor) video[--cursor] = 0x0720;
    } else {
        video[cursor++] = 0x0f00 | value;
    }
    if (cursor >= COLS * ROWS) {
        for (unsigned i = 0; i < COLS * (ROWS - 1); ++i) video[i] = video[i + COLS];
        for (unsigned i = COLS * (ROWS - 1); i < COLS * ROWS; ++i) video[i] = 0x0720;
        cursor = COLS * (ROWS - 1);
    }
}

static int dispatch(int state, int device, int value) {
    int next, serial, screen;
    vela_handle(state, device, value, &next, &serial, &screen);
    if (serial == -1) stop(0);
    if (serial < -2 || serial > 255 || screen < -1 || screen > 255) stop(1);
    if (screen >= 0) display(screen);
    if (serial >= 0) {
        while (!(input(STATUS) & TX_READY)) __asm__ volatile ("pause");
        output(COM1, (byte)serial);
    }
    return next;
}

void vela_start(void) {
    serial_init();
    for (unsigned i = 0; i < COLS * ROWS; ++i) video[i] = 0x0720;
    int state = dispatch(0, BOOT, 0);
    arm_timer();
    for (;;) {
        byte status = input(STATUS);
        if (status & 0x1e) stop(2);
        if (status & 1) state = dispatch(state, UART, input(COM1));
        byte ps2 = input(0x64);
        if (ps2 & 1) {
            byte code = input(0x60);
            if (!(ps2 & 0xe0)) state = dispatch(state, KEYBOARD, code);
        }
        if (expired()) {
            arm_timer();
            state = dispatch(state, TIMER, 0);
        }
        __asm__ volatile ("pause");
    }
}
#endif
