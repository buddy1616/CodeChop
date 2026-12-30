# BDSM-86/64 for CODE

Phase 9.3 implements inline BDSM for all four x64 targets. CODE parses the directive, binds variables and lowers validated operations to LLVM inline assembly. There is no external BDSM executable or original CPU bytecode. The [8-bit reference](BDSM.md) describes a different processor. IA-32 register names below describe overlapping views available in long mode. No 32-bit target is provided.

## Writing a block

```text
int result = 0;
<<BDSM
MOVE EAX, 40
again:
INC EAX
CMP EAX, 42
JNE again
MOVE result, EAX
<<EOF
Terminal.sendLine(result);
```

Place a block inside a function, method or Freeball body. Opening and closing markers occupy their own lines with optional indentation. No trailing semicolon is required. Inside the block, semicolons introduce line comments. Write one instruction or label per line. Separate operands with a comma. Mnemonics and register names ignore case. CODE bindings and local labels are case-sensitive. Labels can be forward or backward references within one block.

### Instruction set

| Forms | Effects and restrictions |
| --- | --- |
| MOVE (MOV) dst, src | Writes dst without changing arithmetic flags. |
| ADD, SUB, AND, OR, XOR dst, src | Read and modify dst, update arithmetic flags. |
| INC, DEC dst | Modify dst and flags, preserving carry. |
| NOT dst | Invert bits without changing flags. |
| SHL (SHFL), SHR dst, count | Logical shift by CL or a decimal constant from zero through width minus one. x86 flag rules apply. |
| CMP, TEST left, right | Set flags for subtraction or bitwise AND without writing either operand. Use a register or immediate on the right of TEST. |
| JMP, JE/JZ, JNE/JNZ, JC/JNC, JA/JAE/JB/JBE, JG/JGE/JL/JLE/JNG/JNL, JO/JNO, JS/JNS, JP/JNP | Local branches. Use unsigned conditions for carry-based ordering and signed conditions for signed comparisons. |
| NOOP (NOP), PAUSE | No data operands. PAUSE hints at a spin wait. |
| CPUID | Reads EAX and when applicable ECX. Overwrites EAX, EBX, ECX and EDX. Query supported leaves first. |
| RDTSC | Reads the timestamp counter into EDX:EAX. Requires TSC support and permission. It does not serialize execution. |
| LFENCE, SFENCE, MFENCE | Load, store and full memory fences on x64. |
| IN, OUT | Privileged port access using AL, AX or EAX and DX or an unsigned byte port. |
| CLI, STI, HLT (HALT) | Privileged interrupt flag changes or halt. STI has an interrupt shadow. HLT may resume. |

Branch aliases JUMP, JMPC, JPNC, JMPZ, JPNZ, JMPE, JPNE, JMPG, JPNG, JMPL and JPNL correspond to JMP, JC, JNC, JZ, JNZ, JE, JNE, JG, JNG, JL and JNL. IN, OUT, CLI, STI and HLT require a standalone target. Target selection grants no execution privileges. Use a dedicated emulator for privileged testing. x86 port permissions and the current privilege level still apply. HLT requires ring zero. Except for the UEFI reads below, control-register access, MSR access, processor mode changes, arbitrary assembly, stack operations, CALL, RET, branches to CODE, SIMD and original-device instructions such as KAOS are unsupported.

### Binding and lowering

Use native integer or char storage, typed or raw pointers, or integer and pointer fields of native records. Local, parameter, ref, capture and visible instance field lookup follows CODE scope. Register names take priority. Use a temporary to disambiguate. Managed values, bool, floating-point operands and whole records are unsupported. A pointer binding accesses the pointer itself. Dereference memory in CODE. Pointer arithmetic and lifetime inside assembly are the programmer's responsibility.

Match widths exactly or convert in CODE first. Only one memory operand is allowed per instruction. Decimal immediates must fit the destination as signed or unsigned. A 64-bit operation other than a register MOV requires a sign-extended 32-bit immediate. High-byte registers cannot be paired with a REX operand or a variable binding. Stack and frame pointer families are reserved.

Each block is a single side-effecting assembly statement with memory and flags clobbers. LLVM supplies storage addresses in separate general registers. Every referenced register family, including implicit outputs, is reserved for the entire block. This conservative strategy protects live CODE values and allows LLVM to save nonvolatile registers. With memory bindings, use at most 13 distinct storage addresses and register families combined. Initialize inputs inside the block and store results back before leaving. Register values and flags are unspecified on entry.

## Architecture-specific operands

Keep the destination-first convention. Use architectural names as aliases for the inputs and outputs of hardware operations. Operand position and the instruction determine whether a register is read, written or both. The examples below use x64 operand names.

| Form | Meaning |
| --- | --- |
| `MOVE EAX, ECX` | Read ECX and write EAX. On x64 this clears the upper half of RAX. |
| `MOVE RAX, RCX` | Transfer all 64 bits. Requires x64. |
| `IN AL, DX` | Read a byte from the I/O port selected by DX into AL. |
| `OUT DX, AL` | Write AL to the I/O port selected by DX. |

A register alias identifies a processor register view. Use CODE functions to wrap longer sequences. Keep device-specific port names in the platform or driver bindings. Validate widths, direction, privilege requirements and processor features after expansion. Report unsupported mnemonics and invalid operands at their source locations.

## Porting from the 8-bit CPU

The original `MOVE I3, O3` sends the ALU output to an LCD. Giving index 3 a single native register alias would turn this into a self-copy. Numeric I/O selectors have no built-in binding. A port requires an explicit choice of operation.

| Original hardware | Native counterpart |
| --- | --- |
| A and B | Typed CODE operands or explicit register views when required |
| ALU output | Result of an operation with declared flag effects |
| LCD input | Firmware console or a ChopOS display driver |
| Split program counter | Labels and native control flow |
| Instruction and argument latches | No direct architectural operand |
| RAM page, address and data | Native pointers and explicitly sized memory operations |
| Byte stack | CODE storage or ABI-aware stack operations |

For the [first program](BDSM.md#assemble-a-first-program), the visible text operation can already be expressed in a CODE UEFI entry function as `Firmware.send(systemTable, "A");`. This sends one character. The original example loops. See [firmware service lifetimes](../StandardLibrary/README.md#uefi-firmware) before using the console. After ExitBootServices, ChopOS needs its own output driver.

## Native register contract

| Operand | IA-32 | x64 |
| --- | --- | --- |
| Accumulator family | AL, AH, AX, EAX | Same views plus RAX |
| Other legacy families | B, C, D families and SI, DI, BP, SP with 32-bit views | Also 64-bit views, SIL, DIL, BPL and SPL |
| Extended registers | Unavailable | R8–R15 with byte, word, doubleword and quadword views |
| Instruction pointer and flags | EIP and EFLAGS | RIP and RFLAGS |

Treat overlapping views as one register family. Writing EAX clears the upper half of RAX in 64-bit mode. Writing AX or AL preserves the other bits. AH, BH, CH and DH cannot appear in an instruction requiring a REX prefix. Avoid pinning B to BL by default because RBX is nonvolatile under both Microsoft x64 and System V AMD64.

- Preserve the target ABI. UEFI and Windows x64 use RCX, RDX, R8 and R9 for the first four integer argument positions and require caller shadow space. System V AMD64 uses RDI, RSI, RDX, RCX, R8 and R9 for the first six integer arguments. Keep stack alignment and nonvolatile registers intact. Do not permit arbitrary stack-pointer writes or untracked branches out of a block.
- Treat carry and borrow as explicit dependencies. Keep a flag producer and consumer together or materialize the flag as a value. Separate zero, equality, signed ordering and unsigned ordering.
- Distinguish registers, port I/O and memory-mapped I/O. x86 IN and OUT address a separate 16-bit port space with an immediate byte or DX and transfer through AL, AX or EAX. A BDSM index is never a port number by default. MMIO uses a mapped device address, documented access width and appropriate ordering.
- Gate port operations by privilege and I/O permissions. Control registers, model-specific registers and HLT require dedicated privileged operations and feature checks. Do not translate RSET, HALT or KAOS by spelling alone. A firmware image and a kernel have different service and ownership constraints.

Architecture references include the [Intel software developer manuals](https://www.intel.com/content/www/us/en/developer/articles/technical/intel-sdm.html), [Microsoft x64 calling convention](https://learn.microsoft.com/en-us/cpp/build/x64-calling-convention), [System V AMD64 ABI](https://gitlab.com/x86-psABIs/x86-64-ABI) and [LLVM inline assembly constraints](https://llvm.org/docs/LangRef.html#inline-assembler-expressions).

## UEFI kernel transfer

Only on uefi-x64, `MOVE RAX, CR3` and `MOVE RAX, CR4` read the active page table root and control flags. No writes or mode changes are permitted.

```text
<<BDSM
ENTERKERNEL entry, boot, top
<<EOF
```

This UEFI-only terminal operation must occupy its own block. Pass three distinct 64-bit storage bindings holding a verified executable entry address, the protocol pointer and the exclusive top of a dedicated writable stack. Use only after successful ExitBootServices. The compiler materializes all three values on the Microsoft x64 side before changing RSP. It disables maskable interrupts, clears DF, puts the boot pointer in RDI, aligns the top down to 16 bytes and calls the entry in RAX. The pushed return address gives System V entry RSP modulo 16 equal to 8. A returning kernel reaches a CLI/HLT loop on the new stack. There is no firmware return path or general-purpose stack manipulation.
