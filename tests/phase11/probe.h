#define MAGIC 73
typedef union Word { unsigned bits; float value; } Word;
typedef struct Flags { unsigned mode:3; signed int delta:5; unsigned category:12; unsigned char end; } Flags;
typedef struct Pair { double x; double y; } Pair;
typedef union Packet { Word word; Pair pair; unsigned char data[16]; void *address; } Packet;
typedef struct Triple { double x; double y; double z; } Triple;
typedef int (*Callback)(int);
enum Status { Idle, Ready = 9 };
extern unsigned marker;
int checkLayout(int flags, int end, int packet, int alignment);
Word exchangeWord(Word inWord);
Flags alter(Flags f);
Packet changePacket(Packet p);
Triple changeTriple(Triple t);
int mixed(int base, ...);
int apply(Callback f, int x);
#pragma pack(push,1)
typedef union PackedWord { unsigned short halves[2]; unsigned whole; } PackedWord;
typedef struct PackedBits { unsigned char prefix; unsigned low:7; signed int high:8; } PackedBits;
#pragma pack(pop)
int packedLayout(int wordSize, int wordAlign, int flagsSize, int flagsAlign, PackedWord word, PackedBits bits);
