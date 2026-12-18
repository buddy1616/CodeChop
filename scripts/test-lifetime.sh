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
