#include "callbacks.h"
#include <stdio.h>

#ifdef _WIN32
#include <windows.h>
typedef HANDLE Thread;
#define THREAD(name) static DWORD WINAPI name(void *argument)
static Thread start(LPTHREAD_START_ROUTINE run, void *argument) { return CreateThread(0, 0, run, argument, 0, 0); }
static void join(Thread thread) { WaitForSingleObject(thread, INFINITE); CloseHandle(thread); }
#else
#include <pthread.h>
typedef pthread_t Thread;
#define THREAD(name) static void *name(void *argument)
static Thread start(void *(*run)(void *), void *argument) { Thread thread; pthread_create(&thread, 0, run, argument); return thread; }
static void join(Thread thread) { pthread_join(thread, 0); }
#endif

enum { THREADS = 8, CALLS = 100000, SOLD_OUT = 13 };

/* The threads only read the shop, so the callback needs no lock. */
typedef struct {
    VelaBinding_quote *binding;
    double tax;
    int releases;
} Shop;

/* The generated header gives and returns complete records. */
static Vela_Offer ask(void *context, Vela_Line line, double discount) {
    const Shop *shop = (const Shop *)context;
    const Vela_Offer offer = {line.field_product * shop->tax * (1.0 - discount), line.field_product != SOLD_OUT};
    return offer;
}

/* A binding cannot be released by one of its own calls. */
static Vela_Offer ask_and_release(void *context, Vela_Line line, double discount) {
    const Shop *shop = (const Shop *)context;
    const Vela_Offer refused = {0.0, false};
    return VelaRelease_quote(shop->binding) ? refused : ask(context, line, discount);
}

static void release_shop(void *context) { ++((Shop *)context)->releases; }

typedef struct {
    VelaBinding_quote *binding;
    int product;
    int done;
} Buyer;

THREAD(buy) {
    Buyer *buyer = (Buyer *)argument;
    const Vela_Line first = {buyer->product, 4}, second = {SOLD_OUT, 6};
    const double expected = buyer->product * 2.0 * (1.0 - 0.1) * 4;
    for (int i = 0; i < CALLS; ++i) {
        Vela_Quote quote;
        if (VelaInvoke_quote(buyer->binding, first, second, &quote) && quote.field_total == expected && quote.field_served == 1) ++buyer->done;
    }
    return 0;
}

int main(void) {
    VelaBinding_quote binding = VelaEmpty_quote();
    Shop shop = {&binding, 2.0, 0};
    const Vela_Line line = {5, 1};
    Vela_Quote quote;
    if (VelaInvoke_quote(&binding, line, line, &quote) || VelaRelease_quote(&binding)) return 1;
    if (VelaBind_quote(&binding, &shop, release_shop, 0)) return 2;

    if (!VelaBind_quote(&binding, &shop, release_shop, ask_and_release) || VelaBind_quote(&binding, &shop, release_shop, ask)) return 3;
    if (!VelaInvoke_quote(&binding, line, line, &quote) || quote.field_total != 20.0 || quote.field_served != 2) return 4;
    if (!VelaRelease_quote(&binding) || VelaRelease_quote(&binding) || shop.releases != 1) return 5;

    /* The same binding serves all the threads at the same time. */
    if (!VelaBind_quote(&binding, &shop, release_shop, ask)) return 6;
    Thread threads[THREADS];
    Buyer buyers[THREADS];
    for (int i = 0; i < THREADS; ++i) {
        const Buyer buyer = {&binding, i + 1, 0};
        buyers[i] = buyer;
        threads[i] = start(buy, &buyers[i]);
    }
    int done = 0;
    for (int i = 0; i < THREADS; ++i) {
        join(threads[i]);
        done += buyers[i].done;
    }
    if (done != THREADS * CALLS) return 7;
    if (!VelaRelease_quote(&binding) || shop.releases != 2 || VelaInvoke_quote(&binding, line, line, &quote)) return 8;
    printf("%d calls from %d threads used records in both directions.\n", done, THREADS);
    return 0;
}
