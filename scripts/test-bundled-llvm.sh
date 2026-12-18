#!/usr/bin/env bash
# Linux x64 integration test. Pass a native LLVM prefix containing bin/llc and bin/lld-link.
set -euo pipefail
cd "$(dirname "$0")/.."
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
dotnet publish CODE.CLI -c Release -p:BundleLLVM=true "-p:LLVMRoot=${1:?provide an LLVM prefix}" -o "$work/tools"
test -x "$work/tools/llvm/bin/lld-link"
test -x "$work/tools/llvm/bin/llc" || test -x "$work/tools/llvm/bin/clang"
mkdir "$work/path"
for tool in cc as ld; do ln -s "$(command -v "$tool")" "$work/path/$tool"; done
cd "$work"
unset CODE_LLVM_BIN
echo 'class Program { void Main() { Console.WriteLine("Native CODE"); } }' > Demo.code
PATH="$work/path" tools/codec Demo.code
test "$(./Demo)" = 'Native CODE'
readelf -d Demo | grep NEEDED
echo '{"outputName":"Demo","target":"win-x64"}' > Demo.codeproj
PATH="$work/path" tools/codec build Demo.codeproj
objdump -p bin/win-x64/Demo.exe | grep 'DLL Name'
