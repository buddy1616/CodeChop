// Linux-only fault injection. First interrupt the call, then return one byte
// at a time, and fail permanently after a complete 32-bit read.
#include <errno.h>
#include <sys/types.h>
ssize_t getrandom(void *p, size_t length, unsigned flags) {
    static int calls;
    if (++calls == 1) { errno = EINTR; return -1; }
    if (calls > 5) { errno = EIO; return -1; }
    *(unsigned char *)p = calls - 1;
    return 1;
}
