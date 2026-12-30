// Simulated loader ownership and page tables. No privileged instructions.
#include <assert.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
typedef uint64_t U;
typedef struct { U start, bytes; } Range;
typedef struct { U kind, start, virtualAddress, pages, flags, padding; } Descriptor;
typedef struct {
    uint32_t version, size;
    U framebuffer, fbBytes, display[4];
    Descriptor *map;
    U bytes, stride;
    uint32_t descriptorVersion, count;
    U entry;
    Range image, stack, metadata;
    U rsdp, root;
    Range reserved[8];
} Boot;
extern int exercise(Boot *);
extern int verifyLayout(void);
extern int inspect(void *, U);
static _Alignas(4096) U tables[4][512];
static _Alignas(4096) unsigned char state[1048576];
int main(int argc, char **argv) {
    assert(argc == 2 && sizeof(Boot) == 288 && verifyLayout());
    Descriptor map[] = {
        {.kind=7,.pages=10}, {.kind=2,.start=(U)state,.pages=256},
        {.kind=4,.start=(U)tables,.pages=4}, {.kind=7,.start=40960,.pages=1,.flags=1ULL<<63},
        {.kind=11,.start=45056,.pages=1}
    };
    Boot b = {.version=1,.size=sizeof b,.map=map,.bytes=sizeof map,.stride=48,.descriptorVersion=1,
        .image={4096,4096},.stack={8192,4096},.metadata={(U)state,sizeof state},
        .framebuffer=12288,.fbBytes=4096,.rsdp=16384,.root=(U)tables,.count=1,.reserved={{20481,4}}};
    for (int i=0;i<3;i++) tables[i][0]=(U)tables[i+1]+3;
    for (int i=0;i<12;i++) tables[3][i]=i*4096+3;
    tables[3][8]=0; // absent
    tables[3][9]=4096+3; // alias
    assert(exercise(&b)==1);
    map[4].start=4096; assert(exercise(&b)==0);
    map[4].start=45056; map[4].pages=UINT64_MAX; assert(exercise(&b)==0);
    map[4].pages=1; map[1].pages=255; assert(exercise(&b)==0);
    map[1].pages=256; b.stride=32; assert(exercise(&b)==0);
    b.stride=48; b.version=0; assert(exercise(&b)==0);
    puts("PASS handoff layout, reserved pages, mapping checks, exhaustion, reuse and invalid maps");
    FILE *f=fopen(argv[1],"rb"); assert(f);
    fseek(f,0,SEEK_END);
    long length=ftell(f);
    rewind(f);
    unsigned char *elf=malloc(length);
    assert(elf && fread(elf,1,length,f)==(size_t)length);
    fclose(f);
    assert(inspect(elf,length) && !inspect(elf,175));
    int offsets[]={0,4,16,18,26,32,42,56,64,72,88,105,120,136};
    for(unsigned i=0;i<sizeof offsets/sizeof *offsets;i++){
        elf[offsets[i]]^=127;
        assert(!inspect(elf,length));
        elf[offsets[i]]^=127;
    }
    U sections; memcpy(&sections,elf+40,8);
    elf[sections+68]=4; // SHT_RELA
    assert(!inspect(elf,length));
    free(elf);
    puts("PASS CODE ELF validator rejects malformed headers, ranges and relocations");
}
