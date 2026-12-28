#ifdef _WIN32
#define API __declspec(dllexport)
int _fltused;
#else
#define API __attribute__((visibility("default")))
#endif
typedef struct { int x, y; } Point;
typedef struct { unsigned char flag; Point origin; unsigned short items[3]; Point *link; } Block;
typedef struct { double a; int b; } Mixed;
#pragma pack(push,1)
typedef struct { unsigned char prefix; int value; } Packed;
#pragma pack(pop)
API int exported_count = 73;
API int twice(int x) { return 2*x; }
API unsigned long long numbers(signed char a, unsigned char b, short c, unsigned short d, unsigned e,
                                unsigned long long f, __INTPTR_TYPE__ g, __UINTPTR_TYPE__ h) {
    return a==-7 && b==255 && c==-300 && d==65535 && e==4294967295U && g==-4 && h==8 ? f:0;
}
API double add_real(float a, double b) {return a+b;}
API void output(int *p, int **address) { *p = 93; *address=p; }
API Point translate(Point point, int delta) {point.x+=delta;point.y-=delta;return point;}
API Mixed adjust(Mixed m) {m.b++;m.a*=2;return m;}
API Block edit(Block b) {b.origin.x+=b.items[1];b.flag=99;return b;}
API Packed invert(Packed p){p.value=-p.value;return p;}
API int layout(int size,int alignment,int offset,int packed){
    return size==sizeof(Block) && alignment==__alignof__(Block) && offset==__builtin_offsetof(Block,link) && packed==sizeof(Packed);
}
API void change(Point *p){p->x=81;}
static int (*saved)(int);
API void remember(int (*fn)(int)){ saved=fn; }
API int invoke_saved(int value){return saved(value);}
