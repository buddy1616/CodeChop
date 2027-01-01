#include "probe.h"
#ifdef _WIN32
int _fltused;
#define EXPORT __declspec(dllexport)
#else
#define EXPORT
#endif
EXPORT unsigned marker = 83;
EXPORT int checkLayout(int flags, int end, int packet, int alignment) {
    return flags == sizeof(Flags) && end == __builtin_offsetof(Flags,end) &&
        packet == sizeof(Packet) && alignment == _Alignof(Packet);
}
EXPORT Word exchangeWord(Word w) { w.value += 2.5f; return w; }
EXPORT Flags alter(Flags f) {
    if (f.mode != 3 || f.delta != -6 || f.category != 1023 || f.end != 71) f.mode = 0;
    f.delta = -13;
    return f;
}
EXPORT Packet changePacket(Packet p) { p.pair.y += p.pair.x; return p; }
EXPORT Triple changeTriple(Triple t) { t.z += t.x - t.y; return t; }
EXPORT int mixed(int base, ...) {
    __builtin_va_list list;
    __builtin_va_start(list,base);
    int a = __builtin_va_arg(list,int);
    double b = __builtin_va_arg(list,double);
    int c = __builtin_va_arg(list,int);
    double d = __builtin_va_arg(list,double);
    __builtin_va_end(list);
    return base + a + (int)(b*10) + c + (int)(d*4);
}
EXPORT int apply(Callback f,int x) { return f(x); }
EXPORT int packedLayout(int ws,int wa,int fs,int fa,PackedWord w,PackedBits b) {
    return ws == sizeof(w) && wa == _Alignof(PackedWord) &&
        fs == sizeof(b) && fa == _Alignof(PackedBits) && w.halves[1] == 1234 &&
        b.prefix == 27 && b.low == 98 && b.high == -48;
}
