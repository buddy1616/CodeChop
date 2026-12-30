#include "MathTools.h"
static int32_t increment(int32_t x) { return x + 1; }
int main(void) {
    MathTools_Pair in = { 20, 22 };
    MathTools_Pair out = flip(in);
    return add(20,22) != 42 || out.first != 22 || out.second != 20 || apply(increment,41) != 42;
}
