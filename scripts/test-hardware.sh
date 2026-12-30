#!/usr/bin/env bash
# Linux x64. Only hosted instructions execute here.
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet build --nologo >/dev/null
repo=$PWD
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
codec() { dotnet "$repo/CODE.CLI/bin/Debug/net10.0/codec.dll" "$@"; }
cd "$work"
mkdir app
cp "$repo/tests/Hardware.code" app/
for optimize in false true; do
    echo '{"entryPoint":"Freeball","outputName":"Probe","optimize":'"${optimize}"'}' >app/P.codeproj
    codec build app/P.codeproj --emit-ir
    exe=app/bin/linux-x64/Probe
    test "$("./$exe")" = hardware-ok
    opt -O2 -S "$exe.ll" -o optimized.ll
    for op in load store; do test "$(grep -c "$op volatile i32" optimized.ll)" -ge 2; done
    grep -q '~{rbx}' optimized.ll
    codec build app/P.codeproj --target win-x64
    if [[ -n "${CODE_WINE:-}" ]]; then
        test "$("$CODE_WINE" app/bin/win-x64/Probe.exe | tr -d '\r')" = hardware-ok
    fi
done
echo 'PASS hosted variables, labels, register views, CPUID, volatile widths and live values'
cat >native.code <<'CODE'
uint ports(ushort port, uint data) {
    X64.disableInterrupts();
    X64.writePort32(port, data);
    X64.enableInterrupts();
    X64.halt();
    return X64.readPort32(port);
}
ulong ticks() { return X64.timestamp(); }
CODE
codec native.code --target freestanding-x64 -o test.o
objdump -d test.o >disassembly
for op in cli sti hlt rdtsc in out; do grep -qw "$op" disassembly; done
echo 'PASS freestanding instruction selection (disassembly only)'
cat >abi.code <<'CODE'
void disturb() {
    <<BDSM
    MOV RBX, 1
    MOV R12, 2
    MOV R13, 3
    MOV R14, 4
    MOV R15, 5
    <<EOF
}
CODE
codec abi.code --target freestanding-x64 -o abi.o
cat >abi.c <<'C'
extern void disturb(void);
int main(void) {
    register long b asm("rbx") = 11, a asm("r12") = 12, c asm("r13") = 13;
    register long d asm("r14") = 14, e asm("r15") = 15;
    asm volatile("" : "+r"(a), "+r"(b), "+r"(c), "+r"(d), "+r"(e));
    disturb();
    asm volatile("" : "+r"(a), "+r"(b), "+r"(c), "+r"(d), "+r"(e));
    return b != 11 || a != 12 || c != 13 || d != 14 || e != 15;
}
C
cc -O2 abi.c abi.o -o abi
./abi
echo 'PASS native nonvolatile register preservation'
reject() {
    printf 'int result = 0;\n<<BDSM\n%s\n<<EOF\n' "$1" >bad.code
    if codec bad.code --no-stdlib >report 2>&1; then exit 1; fi
    grep -Fq 'bad.code(3,1)' report
    grep -Fiq "$2" report
}
for op in CLI STI HLT 'OUT DX, AL' 'IN AL, DX'; do reject "$op" privileged; done
reject 'MOVE RAX, result' width
reject 'MOVE AH, R8B' REX
reject 'MOVE RSP, 0' reserved
reject 'MOVE AL, 256' range
reject 'JMP outside' label
reject 'KAOS' unsupported
reject 'MOV EAX, missing' unknown
reject 'MOV CR0, RAX' unknown
reject 'MOVE EAX,' operands
printf '<<BDSM\nNOP\n' >bad.code
if codec bad.code --no-stdlib >report 2>&1; then exit 1; fi
grep -q 'Unterminated BDSM' report
echo 'PASS malformed blocks, source lines, privilege, width and branch restrictions'
