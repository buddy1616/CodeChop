// Test fixture only. The entry and text data come from the linked EFI file.
// Simulate just the slots under test using the x64 firmware calling convention.
#include <assert.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#define EFI __attribute__((ms_abi))
typedef uint64_t Status;
typedef void *Ptr;
static Ptr system_table[15], in[3], out[10], boot[47];
static int cleared, waited, read_key, services;
static uint16_t text[256];
static unsigned length;
static Status EFI clear(Ptr self) { assert(self == out); cleared++; return 0; }
static Status EFI output(Ptr self, const uint16_t *s) {
    assert(self == out);
    while (*s) { assert(length < 255); text[length++] = *s++; }
    return 0;
}
static Status EFI wait_event(uint64_t count, Ptr *event, uint64_t *index) {
    assert(count == 1 && *event == in[2]); waited++; *index = 0; return 0;
}
static Status EFI read_input(Ptr self, uint16_t *key) {
    assert(self == in && waited); key[1] = 'X'; read_key++; return 0;
}
static Status EFI allocate_pool(unsigned kind, uint64_t bytes, Ptr *p) {
    assert(kind == 2 && bytes == 64); *p = text; services++; return 0;
}
static Status EFI free_pool(Ptr p) { assert(p == text); services++; return 0; }
static Status EFI allocate_pages(unsigned policy, unsigned kind, uint64_t n, uint64_t *p) {
    assert(!policy && kind == 2 && n == 1); *p = 0x12345000; services++; return 0;
}
static Status EFI free_pages(uint64_t p, uint64_t n) {
    assert(p == 0x12345000 && n == 1); services++; return 0;
}
static Status EFI get_map(uint64_t *bytes, Ptr map, uint64_t *key, uint64_t *stride, unsigned *version) {
    assert(!*bytes && !map && key && stride); *bytes = 48; *version = 1; services++; return 5;
}
static Status EFI stall(uint64_t micros) { assert(micros == 100); services++; return 0; }
// A stale first key forces exactly one retry. No other service is legal here.
static unsigned step;
static uint32_t pixels[12];
static uint32_t info[9] = {0, 3, 2, 1, 0, 0, 0, 0, 5};
static uintptr_t mode[5] = {1, (uintptr_t)info, sizeof(info), (uintptr_t)&pixels[1], 40};
static Ptr graphics[4] = {0, 0, 0, mode};
static uint64_t storage[2100];
static Status EFI locate(uint64_t *guid, Ptr registration, Ptr *result) {
    assert(step++ == 0 && !registration && guid[0] == 0x4a3823dc9042a9deULL && guid[1] == 0x6a5180d0de7afb96ULL);
    *result = graphics;
    return 0;
}
static Status EFI allocate_map(unsigned kind, uint64_t bytes, Ptr *result) {
    assert(step++ == 2 && kind == 2 && bytes == 96 + 16384);
    *result = storage;
    return 0;
}
static Status EFI final_map(uint64_t *size, Ptr buffer, uint64_t *key, uint64_t *stride, unsigned *version) {
    *stride = 48;
    *version = 1;
    if (!buffer) {
        assert(step++ == 1 && !*size);
        *size = 96;
        return (1ULL << 63) + 5;
    }
    assert((step == 3 || step == 5) && *size == 96 + 16384 && buffer == storage);
    *size = 96;
    *key = step == 3 ? 41 : 42;
    step++;
    return 0;
}
static Status EFI leave(Ptr handle, uint64_t key) {
    assert(handle == graphics && ((step == 4 && key == 41) || (step == 6 && key == 42)));
    step++;
    return key == 41 ? (1ULL << 63) + 2 : 0;
}
extern Status EFI image_entry(Ptr, Ptr);
int main(int argc, char **argv) {
    system_table[6] = in; system_table[8] = out; system_table[12] = boot;
    in[1] = read_input; in[2] = &waited; out[1] = output; out[6] = clear;
    boot[5] = allocate_pages; boot[6] = free_pages; boot[7] = get_map;
    boot[8] = allocate_pool; boot[9] = free_pool; boot[12] = wait_event; boot[31] = stall;
    if (argc > 1 && !strcmp(argv[1], "handoff")) {
        boot[7] = final_map; boot[8] = allocate_map; boot[29] = leave; boot[40] = locate;
        Status result = image_entry(graphics, system_table);
        if (result) { fprintf(stderr, "handoff failed %lu\n", result); return 1; }
        uint32_t expected[] = {0, 1,2,1,0,0, 1,2,3,0,0, 0};
        assert(step == 7 && !memcmp(expected, pixels, sizeof expected));
        return 0;
    }
    Status status = image_entry(NULL, system_table);
    if (status) { fprintf(stderr, "EFI test returned %lu\n", status); return 1; }
    if (argc > 1 && !strcmp(argv[1], "protocols")) {
        const uint16_t expected[] = {0xe9, 0x4e2d, 0xd83d, 0xde80, 0};
        assert(services == 6 && !memcmp(text, expected, sizeof expected));
    } else {
        const char *expected = "Hello, World!\r\nPowered by CODE.\r\n\r\nPress any key to exit.\r\n";
        assert(cleared == 1 && waited == 1 && read_key == 1 && length == strlen(expected));
        for (unsigned i=0; i<length; i++) { assert(text[i] == expected[i]); putchar(text[i]); }
    }
}
