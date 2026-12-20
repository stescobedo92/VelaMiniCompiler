#include "arithmetic.h"
#include <cstdio>

int main() {
    const auto result = vela_total(10, 4, 3);
    std::printf("%d\n", static_cast<int>(result));
    return result == 37 && vela_main() == 0 ? 0 : 1;
}
