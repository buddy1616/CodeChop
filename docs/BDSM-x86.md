# Using BDSM with CODE on x86 and x64

**Design proposal only.** The [BDSM reference](BDSM.md) documents the original assembler. CODE currently supports native pointers, ABI-bound function pointers, atomics and UEFI protocols. It has no inline BDSM parser or physical register API. CodeChop currently targets x64. The 32-bit notes below are for future design.

## Why a numeric register map loses information

`MOVE I3, O3` routes the ALU output to the LCD. Mapping index 3 to one CPU register turns that transfer into a self-copy and discards the observable display operation. Even indices 1 and 2, which do name registers on both sides, express byte values and say nothing about which machine registers a native calling convention makes available.

Use two distinct modes. Require an explicit choice and diagnose unsupported operations at compile time.

1. **Original-machine compatibility** resolves the encoded direction and index together. Back A and B with independent byte values that LLVM can allocate. Model original RAM and stack in separate bounded storage when needed. Require explicit device adapters and verified CPU semantics for hardware effects.
2. **Native x86 operations** use architectural register names and typed CODE operands. Let LLVM select registers unless an instruction or external contract mandates one. Never insert the original opcode bytes into executable x86 code.

## Proposed aliases and workarounds

The dotted names here illustrate a binding design. None is a predefined CODE symbol today.

| Original endpoint | Proposed symbolic binding | Native implementation decision |
| --- | --- | --- |
| I1/O1, I2/O2 | `A`, `B` with read and write access | Byte locals. Pin to AL or BL only on explicit request. |
| I3 | `LCD.write` | Device adapter. For text before UEFI handoff, convert the display byte to text and use the console protocol. |
| O3 | `ALU.result` | Explicit result value. An x86 ALU has no independently readable output register. |
| I4/O4, I5/O5 | `PC.high`, `PC.low` | Virtual program counter for emulation. Native branches use labels and relocations. There is no writable pair of RIP halves. |
| I6, O6, I7/O7 | `instruction.write`, `program.read`, `argument` | Original fetch/decode state. Require an emulation model. |
| I8, I9, I10/O10 | `RAM.page`, `RAM.offset`, `RAM.data` | Explicit bounded memory and byte offsets. Keep original RAM addresses separate from native pointers. |
| I11/O11 | `stack.write`, `stack.read` | Dedicated byte stack with explicit bounds and verified read/write behavior. Reserve ESP/RSP for the compiler. |
| NONE, unused, unassigned | No default binding | Reject until a hardware contract defines behavior. |

Use **aliases** for a single endpoint or architectural view. Use **macros** for sequences, such as the existing LDA and SHOW expansions, and validate their expanded operands. A macro cannot supply missing hardware. A console adapter is useful for displaying a character, but cannot guarantee LCD command timing or reproduce a controller's state.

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
- Treat carry and borrow as explicit dependencies. Keep a flag producer and consumer together or materialize the flag as a value. Separate zero, equality, signed ordering and unsigned ordering. Confirm the original flag rules before translating its branches.
- Distinguish registers, port I/O and memory-mapped I/O. x86 IN and OUT address a separate 16-bit port space with an immediate byte or DX and transfer through AL, AX or EAX. A BDSM index is never a port number by default. MMIO uses a mapped device address, documented access width and appropriate ordering.
- Gate port operations by privilege and I/O permissions. Control registers, model-specific registers and HLT require dedicated privileged operations and feature checks. Do not translate RSET, HALT or KAOS by spelling alone. A firmware image and a kernel have different service and ownership constraints.

## Before implementation

Confirm the original ALU truth table, flag updates, PEEK result path, stack operations and peripheral protocol with the hardware designer. Test legacy byte encodings separately from native execution. For native tests, verify optimized and unoptimized code, register overlap diagnostics, ABI preservation and observable I/O ordering. Use an emulator for privileged operations.

Architecture references include the [Intel software developer manuals](https://www.intel.com/content/www/us/en/developer/articles/technical/intel-sdm.html), [Microsoft x64 calling convention](https://learn.microsoft.com/en-us/cpp/build/x64-calling-convention), [System V AMD64 ABI](https://gitlab.com/x86-psABIs/x86-64-ABI) and [LLVM inline assembly constraints](https://llvm.org/docs/LangRef.html#inline-assembler-expressions).
