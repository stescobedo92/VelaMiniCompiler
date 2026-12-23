/* Four threads call through one binding while the main thread changes its callbacks. Run it with ThreadSanitizer. */
#include "callbacks.h"
#include <pthread.h>
#include <stdio.h>
#include <stdlib.h>

enum { THREADS = 4, CHANGES = 20000 };

typedef struct {
    double price;
} Shop;

typedef struct {
    int answered, wrong;
} Buyer;

static VelaBinding_quote binding;
static int stop;

/* ThreadSanitizer reports a call that still reads the shop after its release. */
static Vela_Offer ask(void *context, Vela_Line line, double discount) {
    const Vela_Offer offer = {((const Shop *)context)->price * (1.0 - discount), line.field_product == 1};
    return offer;
}

static void close_shop(void *context) { free(context); }

static void *buy(void *argument) {
    const Vela_Line line = {1, 1};
    Buyer *buyer = (Buyer *)argument;
    while (!__atomic_load_n(&stop, __ATOMIC_ACQUIRE)) {
        Vela_Quote quote;
        if (!VelaInvoke_quote(&binding, line, line, &quote)) continue;
        ++buyer->answered;
        if (quote.field_total != 6.0 || quote.field_served != 2) ++buyer->wrong;
    }
    return 0;
}

int main(void) {
    pthread_t threads[THREADS];
    Buyer buyers[THREADS] = {{0, 0}};
    int changes = 0, answered = 0, wrong = 0;
    binding = VelaEmpty_quote();
    for (int i = 0; i < THREADS; ++i) if (pthread_create(&threads[i], 0, buy, &buyers[i])) return 1;
    while (changes < CHANGES) {
        Shop *shop = (Shop *)malloc(sizeof *shop);
        if (!shop) return 2;
        shop->price = 3.0;
        while (!VelaBind_quote(&binding, shop, close_shop, ask)) { }
        while (!VelaRelease_quote(&binding)) { }
        ++changes;
    }
    __atomic_store_n(&stop, 1, __ATOMIC_RELEASE);
    for (int i = 0; i < THREADS; ++i) {
        pthread_join(threads[i], 0);
        answered += buyers[i].answered;
        wrong += buyers[i].wrong;
    }
    printf("%d releases, %d calls answered between them, %d wrong results.\n", changes, answered, wrong);
    return wrong || !answered || binding.state;
}
