#include "portable-control.h"
#include <stdio.h>
#include <limits.h>

static double adjusted(double price, int32_t count) { return price * count - 1.0; }

typedef struct {
    VelaBinding_invoice *binding;
    int calls;
    int releases;
    double discount;
} Client;

static double charge(void *context, double price, int32_t quantity) {
    Client *client = (Client *)context;
    if (VelaRelease_invoice(client->binding)) return -1.0;
    ++client->calls;
    return price * quantity - client->discount;
}

static void release_client(void *context) {
    ++((Client *)context)->releases;
}

int main(void) {
    if (vela_mixed(-8, 0.25, 1) != -2.0 || vela_mixed(-8, 0.25, 0) != -8.0) return 20;
    const Vela_Line item = {2, 19.50};
    const Vela_Order order = {item, 2.50};
    VelaBinding_invoice binding = VelaEmpty_invoice();
    Client client = {&binding, 0, 0, 1.0};
    Vela_Invoice out;
    if (VelaInvoke_invoice(&binding, order, &out)) return 10;
    if (!VelaBind_invoice(&binding, &client, release_client, charge)) return 11;
    if (VelaBind_invoice(&binding, &client, release_client, charge)) return 12;
    for (int i = 0; i < 10000; ++i) {
        if (!VelaInvoke_invoice(&binding, order, &out) || out.field_total != 40.50 ||
            out.field_order.field_line.field_quantity != 2 || !out.field_valid) return 13;
    }
    if (!VelaRelease_invoice(&binding) || VelaRelease_invoice(&binding)) return 14;
    if (client.calls != 10000 || client.releases != 1 || VelaInvoke_invoice(&binding, order, &out)) return 15;
    if (VelaCall_invoice(order, adjusted).field_total != 40.50) return 16;
    if (VelaCall_restock(order, 5).field_line.field_quantity != 7 || vela_units(1) != 5) return 17;
    if (VelaCall_quote_order(order, adjusted) != 40.50) return 6;
    const Vela_Order empty = {{0, 1.0}, 10.0};
    if (VelaCall_quote_order(empty, adjusted) != 0.0) return 7;
    if (!VelaCall_active(item, 10.0) || VelaCall_active(item, 20.0)) return 1;
    if (vela_valid(1, 0) || !vela_valid(6, 2)) return 2;
    if (vela_remainder(INT32_MIN, -1) != 0 || vela_subtotal(1000) != 5046) return 3;
    if (vela_twice(2000000000LL) != 4000000000LL || vela_mask(UINT32_MAX, 31) != 1) return 4;
    if (vela_ratio(8.0f, 2.0f) != 4.0f || vela_scale(4.5, 2.0) != 9.0) return 5;
    if (vela_classify(1) != 20 || vela_classify(-1) != 40) return 8;
    puts("C ABI passed nested returns, persistent callbacks, loops and six scalar types.");
    return vela_main();
}
