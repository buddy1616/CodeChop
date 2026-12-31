#ifdef _WIN32
typedef void *Handle;
__declspec(dllimport) Handle CreateThread(void*, unsigned long long, unsigned long (*)(void*), void*, unsigned long, unsigned long*);
__declspec(dllimport) unsigned long WaitForSingleObject(Handle, unsigned long);
__declspec(dllimport) int CloseHandle(Handle);
#define RESULT unsigned long
#else
#include <pthread.h>
typedef pthread_t Handle;
#define RESULT void *
#endif
extern int probe(int);
static RESULT exercise(void *data) {
    int *value = data;
    for (int i = 0; i < 500; ++i)
        if (probe(*value + i) != *value + i) { *value = -1; break; }
    return 0;
}
int main(void) {
    Handle threads[8];
    int values[8];
    for (int i = 0; i < 8; ++i) {
        values[i] = i * 1000;
#ifdef _WIN32
        threads[i] = CreateThread(0, 0, exercise, &values[i], 0, 0);
        if (!threads[i]) return 2;
#else
        if (pthread_create(&threads[i], 0, exercise, &values[i])) return 2;
#endif
    }
    for (int i = 0; i < 8; ++i) {
#ifdef _WIN32
        if (WaitForSingleObject(threads[i], ~0u)) return 3;
        CloseHandle(threads[i]);
#else
        if (pthread_join(threads[i], 0)) return 3;
#endif
        if (values[i] < 0) return 1;
    }
    return 0;
}
