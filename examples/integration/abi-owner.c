#include "vela_math.h"
#include <string.h>

#ifdef __cplusplus
#define VELA_CHECK_LAYOUT(condition) static_assert(condition, #condition)
#else
#define VELA_CHECK_LAYOUT(condition) _Static_assert(condition, #condition)
#endif

VELA_CHECK_LAYOUT(sizeof(vela_status) == 4);
VELA_CHECK_LAYOUT(sizeof(vela_decimal) == 16);
VELA_CHECK_LAYOUT(offsetof(vela_decimal, flags) == 12);
VELA_CHECK_LAYOUT(sizeof(vela_text) == 2 * sizeof(size_t));
VELA_CHECK_LAYOUT(offsetof(vela_buffer, data) == 0);
VELA_CHECK_LAYOUT(offsetof(vela_buffer, length) == sizeof(size_t));
VELA_CHECK_LAYOUT(offsetof(vela_buffer, capacity) == 2 * sizeof(size_t));
VELA_CHECK_LAYOUT(offsetof(vela_buffer, allocator_id) == 3 * sizeof(size_t));
VELA_CHECK_LAYOUT(sizeof(vela_buffer) == 3 * sizeof(size_t) + sizeof(uint64_t));

int main(void) {
    for (int i = 0; i < 10000; ++i) {
        vela_buffer label;
        if (vela_vela_math_label(&label) != 0) return 1;
        int valid = label.data && label.length == 9 && label.capacity >= 9
            && memcmp(label.data, "vela.math", 9) == 0;
        vela_buffer_drop(&label);
        vela_buffer_drop(&label);
        if (!valid || label.data || label.length || label.capacity) return 2;
    }
    return 0;
}
