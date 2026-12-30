# BDSM-86/64 for CODE

**Planned dialect.** CODE borrows the original BDSM instruction syntax for native hardware operations. The compiler will validate operands for the target architecture and lower operations through LLVM. The [original 8-bit assembler](BDSM.md), its numbered hardware endpoints and its binary format are outside the compilation path. Current CodeChop targets x64. Inline BDSM and 32-bit targets are future work.

## Architecture-specific operands

Keep the destination-first convention. Use architectural names as aliases for the inputs and outputs of hardware operations. Operand position and the instruction determine whether a register is read, written or both. The following examples illustrate proposed spellings only.

| Proposed form | Meaning |
| --- | --- |
| `MOVE EAX, ECX` | Read ECX and write EAX. On x64 this clears the upper half of RAX. |
| `MOVE RAX, RCX` | Transfer all 64 bits. Requires x64. |
| `IN AL, DX` | Read a byte from the I/O port selected by DX into AL. |
| `OUT DX, AL` | Write AL to the I/O port selected by DX. |

A register alias identifies a processor register view. A macro can expand a longer operation into checked instructions. Keep device-specific port names in the platform or driver bindings. Validate widths, direction, privilege requirements and processor features after expansion. Report unsupported mnemonics and invalid operands at their source locations.

## Porting from the 8-bit CPU

The original `MOVE I3, O3` sends the ALU output to an LCD. Giving index 3 a single native register alias would turn this into a self-copy. BDSM-86/64 should reject the old numeric selectors. A port requires an explicit choice of operation.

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

A first native binding could describe a 32-bit add as the following **constraint sketch**, independent of future CODE syntax.

```text
operation    add32
left         uint, read/write, EAX
right        uint, read, compiler-selected general register
result       uint, same operand as left
effects      arithmetic flags changed, no memory access
```

For inputs 5 and 7, CODE should see 12. The compiler must load the left operand before the operation and use the returned value afterwards. A later block cannot assume EAX still contains 12. Ordinary addition can use CODE arithmetic. A stronger reason for fixed bindings is CPUID, which reads EAX and, for relevant leaves, ECX, then writes EAX, EBX, ECX and EDX. Model all four outputs even if the caller consumes only one.

- Record input, output, read/write, tied and early-clobber operands, register widths, flags, memory effects and observable side effects. Reject overlapping independent outputs. Preserve live values across clobbers. A compiler memory barrier alone does not provide a CPU fence.
- Preserve the target ABI. UEFI and Windows x64 use RCX, RDX, R8 and R9 for the first four integer argument positions and require caller shadow space. System V AMD64 uses RDI, RSI, RDX, RCX, R8 and R9 for the first six integer arguments. Keep stack alignment and nonvolatile registers intact. Do not permit arbitrary stack-pointer writes or untracked branches out of a block.
- Treat carry and borrow as explicit dependencies. Keep a flag producer and consumer together or materialize the flag as a value. Separate zero, equality, signed ordering and unsigned ordering.
- Distinguish registers, port I/O and memory-mapped I/O. x86 IN and OUT address a separate 16-bit port space with an immediate byte or DX and transfer through AL, AX or EAX. A BDSM index is never a port number by default. MMIO uses a mapped device address, documented access width and appropriate ordering.
- Gate port operations by privilege and I/O permissions. Control registers, model-specific registers and HLT require dedicated privileged operations and feature checks. Do not translate RSET, HALT or KAOS by spelling alone. A firmware image and a kernel have different service and ownership constraints.

## Before implementation

Specify native instructions against the processor manuals. For native tests, verify optimized and unoptimized code, register overlap diagnostics, ABI preservation and observable I/O ordering. Use an emulator for privileged operations.

Architecture references include the [Intel software developer manuals](https://www.intel.com/content/www/us/en/developer/articles/technical/intel-sdm.html), [Microsoft x64 calling convention](https://learn.microsoft.com/en-us/cpp/build/x64-calling-convention), [System V AMD64 ABI](https://gitlab.com/x86-psABIs/x86-64-ABI) and [LLVM inline assembly constraints](https://llvm.org/docs/LangRef.html#inline-assembler-expressions).
