#!/usr/bin/env bash
# Linux x64 with LLVM opt/llc, GCC libasan and util-linux.
set -euo pipefail
cd "$(dirname "$0")/.."
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
dotnet run --project CODE.CLI -- tests/Lifetime.code --emit-ir -o "$work/stress"
# A leaked chain per iteration would exceed this virtual memory ceiling.
prlimit --as=16777216 -- "$work/stress" > "$work/bounded"
grep -Fxq 'abc!?' "$work/bounded"
echo 'PASS 200000 iterations within 16 MiB address space'

# Instrument generated functions, including retain/release and destructors.
instrument_native_test() {
    local base="$1"
    sed -e '1i target triple = "x86_64-pc-linux-gnu"' -e '/^define /s/) {/) sanitize_address {/' "$base.ll" > "$base-check.ll"
    opt -passes=asan "$base-check.ll" -o "$base.bc"
    llc -filetype=obj "$base.bc" -o "$base.o"
    cc -no-pie -fsanitize=address "$base.o" -o "$base-check"
}
instrument_native_test "$work/stress"
ASAN_OPTIONS=detect_leaks=1:halt_on_error=1 "$work/stress-check" > "$work/result"
grep -Fxq 'abc!?' "$work/result"
echo 'PASS AddressSanitizer and LeakSanitizer'

# Run the full platform fixture with leak detection and a tight descriptor
# budget. Repeated reads, failed text decoding and enumeration must close.
dotnet run --project CODE.CLI -- tests/Phase7.code --emit-ir -o "$work/platform"
instrument_native_test "$work/platform"
(cd "$work" && ASAN_OPTIONS=detect_leaks=1:halt_on_error=1 prlimit --nofile=32 -- ./platform-check > platform-result)
grep -Fxq 'phase7' "$work/platform-result"
echo 'PASS file, exception and callback ownership under ASan and descriptor limit'

# The worker owns its closure, including references to both inheritance views.
dotnet run --project CODE.CLI -- tests/Phase9.code --emit-ir -o "$work/threads"
instrument_native_test "$work/threads"
ASAN_OPTIONS=detect_leaks=1:halt_on_error=1 timeout 90 "$work/threads-check" > "$work/thread-result"
grep -Fxq 'phase9-ok' "$work/thread-result"
echo 'PASS concurrent ownership, worker exceptions and shutdown under ASan and LSan'

# Sequential joins should reuse thread stacks. Leaking even a few dozen 8 MiB
# pthread stacks exceeds this ceiling. Limit glibc's per-thread malloc arenas.
cat > "$work/joins.code" <<'CODE'
let count = new Atomic<int>(0);
for (int i = 0; i < 256; i++) {
    let t = new Thread(() => { count.increment(); });
    t.start();
    t.join();
}
Terminal.sendLine(count.load());
CODE
dotnet run --project CODE.CLI -- "$work/joins.code" -o "$work/joins"
MALLOC_ARENA_MAX=2 timeout 60 prlimit --as=268435456 -- "$work/joins" | grep -Fxq 256
echo 'PASS repeated native joins within 256 MiB address space'

# Local CPU operations need no library calls, even without the CODE library.
cat > "$work/atomic.code" <<'CODE'
int word = 1;
atomicStore(ref word, 2, 3);
let old = atomicCompareExchange(ref word, 2, 8, 4);
atomicFence();
let current = atomicLoad(ref word, 2);
atomicDecrement(ref word);
CODE
dotnet run --project CODE.CLI -- "$work/atomic.code" --no-stdlib --emit-ir -o "$work/atomic"
for op in 'store atomic' cmpxchg 'acq_rel acquire' 'fence seq_cst' 'load atomic' 'atomicrmw sub'; do
    grep -Fq "$op" "$work/atomic.ll"
done
if grep -q '^declare ' "$work/atomic.ll"; then exit 1; fi
echo 'PASS local atomic instructions without runtime imports'

# Exercise worklist destruction, weak acquisition, boxed values and defer.
for fixture in Lifetime WeakRace Reflection Unicode; do
    base="$work/phase12-$fixture"
    dotnet run --project CODE.CLI -- "tests/phase12/$fixture.code" --emit-ir -o "$base"
    instrument_native_test "$base"
    ASAN_OPTIONS=detect_leaks=1:halt_on_error=1 "$base-check" > "$base-result"
    echo "PASS Phase 12 $fixture under ASan and LSan"
done
