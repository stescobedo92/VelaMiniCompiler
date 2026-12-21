#include "portable-control.h"
#include <stdio.h>
#include <limits.h>

int main(void) {
    const Vela_Line item = {2, 19.50};
    if (!VelaCall_active(item, 10.0) || VelaCall_active(item, 20.0)) return 1;
    if (vela_valid(1, 0) || !vela_valid(6, 2)) return 2;
    if (vela_remainder(INT32_MIN, -1) != 0 || vela_subtotal(1000) != 5046) return 3;
    if (vela_twice(2000000000LL) != 4000000000LL || vela_mask(UINT32_MAX, 31) != 1) return 4;
    if (vela_ratio(8.0f, 2.0f) != 4.0f || vela_scale(4.5, 2.0) != 9.0) return 5;
    puts("C ABI: records, loops and six scalar types passed.");
    return vela_main();
}
