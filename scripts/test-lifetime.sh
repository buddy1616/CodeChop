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
sed -e '1i target triple = "x86_64-pc-linux-gnu"' -e '/^define /s/) {/) sanitize_address {/' "$work/stress.ll" > "$work/check.ll"
opt -passes=asan "$work/check.ll" -o "$work/check.bc"
llc -filetype=obj "$work/check.bc" -o "$work/check.o"
cc -no-pie -fsanitize=address "$work/check.o" -o "$work/check"
ASAN_OPTIONS=detect_leaks=1:halt_on_error=1 "$work/check" > "$work/result"
grep -Fxq 'abc!?' "$work/result"
echo 'PASS AddressSanitizer and LeakSanitizer'
