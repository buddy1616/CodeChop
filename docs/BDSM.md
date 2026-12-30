# Original 8-bit BDSM language and encoding reference

This specification describes the [standalone assembler at a773eb2](https://github.com/buddy1616/BDSM/tree/a773eb24ccb7485b626edce5c82502bbd890cdc7/BDSM). Its C# source defines syntax and emitted bytes. The repository contains no CPU emulator, hardware schematic or execution manual. Hardware effects inferred from names are identified below. For proposed use inside CODE, see [x86 and x64 bindings](BDSM-x86.md). Current `codec` does not accept BDSM instructions.

## Assemble a first program

Save the following as `demo.bdsm`. On the original machine this is intended to repeatedly send ASCII A to the LCD.

```text
letter byte 'A'
again:
LDA letter       ; load register A from variable slot 0
SHOW O1          ; route A to the LCD input
JMP again        ; jump to byte offset 3
```

From the BDSM repository root with the .NET 8 SDK, run

```sh
dotnet run --project BDSM/BDSM.csproj -- demo.bdsm demo.bin -s
```

The built CLI accepts `bdsm source destination [-s] [-o]`. The destination is positional. Here `-o` **allows overwriting** and `-s` prints symbols, variable values and program bits. Check the diagnostics and a freshly generated file. Early error returns can still give exit code zero.

The output is a headerless byte stream for the original machine. There is no executable header, relocation information or automatic terminator. The demo assembles to these bytes in hexadecimal.

| Offset | Bytes | Expansion |
| ---: | --- | --- |
| 0 | `0A 00 41` | Initialize RAM slot 0 to 65 |
| 3 | `05 10 00` | `MOVE I1, letter` |
| 6 | `03 31` | `MOVE I3, O1` |
| 8 | `50 03` | Close jump to 3 |

## Source syntax

Use one statement per line. A semicolon starts a comment even inside quotes. Blank lines are ignored. Mnemonics and operand references are lowercased. Use lowercase symbol definitions, lowercase `byte`, and a single space between declaration fields. Instruction operands accept commas or whitespace. Avoid trailing commas.

```text
statement   = name ":" | name " byte " initializer | mnemonic [ operands ]
initializer = literal | single quoted ASCII character | double quoted ASCII character
literal     = decimal-byte | "b" binary-digits
address     = "[" literal "]"
input       = "I" index
output      = "O" index
index       = decimal-index | four-binary-digits
```

This grammar describes the reliable subset. Use simple identifiers beginning with a letter and declare each once before use. Avoid names that look like operands. The assembler looks up labels first, then variables, then prefixes I, O, B and brackets, finally decimal numbers. There is no hexadecimal source syntax. Use 0–255 for byte operands. `b101010` means 42. In a selector, exactly four characters after the prefix select binary parsing. `I0010` means I2 and `O10` means decimal output 10.

- A label occupies its own line. It records the current **program byte offset**. There is one pass, so a forward label has no fixup. A repeated label replaces the previous binding for subsequent instructions.
- A variable reserves the next **RAM byte index** starting at zero. Its declaration emits executable initialization at that point. Jumping over it skips initialization. Keep within 256 slots. A bare variable operand encodes its slot. Brackets accept a numeric address, so use `letter` or `[0]`, never `[letter]`.
- Use `x byte 1` followed by `POKE x, 0` if a named zero is needed. In this revision a numeric zero initializer produces an empty value array and can crash emission. An empty quoted initializer has the same issue. Use nonempty one-character ASCII declarations.

## Original hardware only

Read I as the **input of the receiving component** and O as the **output of the sending component**. Write the destination first. The two columns below are independent namespaces from [Enums.cs](https://github.com/buddy1616/BDSM/blob/a773eb24ccb7485b626edce5c82502bbd890cdc7/BDSM/Enums.cs).

| Decimal index | I destination | O source |
| ---: | --- | --- |
| 0 | NONE | NONE |
| 1 | REGISTER_A | REGISTER_A |
| 2 | REGISTER_B | REGISTER_B |
| 3 | LCD | ALU |
| 4 | PROG_COUNTER_H | PROG_COUNTER_H |
| 5 | PROG_COUNTER_L | PROG_COUNTER_L |
| 6 | INSTRUCTION | PROGRAM_MEMORY |
| 7 | ARGUMENT | ARGUMENT |
| 8 | RAM_PAGE | UNUSED_1 |
| 9 | RAM_ADDRESS | UNUSED_2 |
| 10 | RAM | RAM |
| 11 | STACK | STACK |
| 12 | UNUSED_1 | UNUSED_3 |
| 13 | UNUSED_2 | UNUSED_4 |
| 14 | UNUSED_3 | UNUSED_5 |
| 15 | Unassigned | Unassigned |

Only use assigned endpoints. The input index is shifted left four bits and the output index is stored unshifted. For `MOVE I1, O2`, the operand is `(1 << 4) OR 2`, giving `03 12` including the opcode. A standalone input still occupies the high nibble, as in `POP I1` → `33 10`. The parser does not fully enforce the nibble range. Oversized outputs can corrupt the destination bits.

The names suggest a byte datapath with two operand registers, a separate ALU output, split program counter, paged RAM, stack and display. The assembler does not specify clock timing, reset vector, stack depth, LCD protocol, carry or borrow polarity, flag lifetime, signed comparisons or precise side effects. Check those against the original hardware before depending on them.

## Instruction reference

All opcodes below are hexadecimal. Append one byte per operand in source order except for packed MOVE. In the tables, `I` and `O` denote selectors, `K` a literal, `V` a variable, `[K]` a bracketed numeric address and `D` a result destination. Use an input such as I1 for D. The arithmetic handler only checks operand count.

### Data movement

| Source form | Opcode | Use |
| --- | --- | --- |
| `MOVE I, O` | 03 | Packed route |
| `MOVE I, K` | 04 | Load literal |
| `MOVE I, [K]` or `MOVE I, V` | 05 | Load RAM |
| `MOVE [K], O` or `MOVE V, O` | 06 | Store output |
| `MOVE [K], K` | 07 | Store literal |
| `POKE K, K, K` or `POKE K, K, O` | 08, 09 | Two address bytes followed by value or output |
| `POKE K, K` or `POKE V, K` or `MOVE V, K` | 0A | Zero-page literal store |
| `POKE K, O` or `POKE V, O` | 0B | Zero-page output store |
| `PEEK K, K` | 0C | Two-byte address read request |
| `PEEK K` or `PEEK V` | 0D | Zero-page read request |

Aliases are MOV, POK and PEK respectively. PEEK and POKE take plain address bytes. PEEK encodes no explicit destination. For a RAM copy use an intermediate register, for example `MOVE I1, [5]` then `MOVE [6], O1`. Avoid routing RAM to itself via I10 or O10.

The five built-in single-operand macros expand before parsing. MOVA and LDA expand to `MOVE I1, source`, MOVB and LDB to `MOVE I2, source`, and SHOW to `MOVE I3, source`. There is no general macro definition directive.

### Operand setup and ALU

MATH (MAT) encodes two operands. The following operation has its own destination. For example, `MATH 5, 7` followed on a new line by `ADD I1` emits `10 05 07 14 10`. This is the apparent operand-setup and addition sequence. Exact register and flag effects require hardware confirmation.

| Opcode | MATH operands |
| --- | --- |
| 10 | `K, K` |
| 11 | `[K], [K]` or `V, V` |
| 12 | `K, [K]` or `K, V` |
| 13 | `[K], K` or `V, K` |

Mixing a variable and a bracketed address directly is unsupported. Each mnemonic below takes one D. Entries advance by one opcode from left to right. Parentheses give accepted aliases.

| Range | Mnemonics in order |
| --- | --- |
| 14–17 | ADD, ADDC (ADC), INC, SUB |
| 18–1B | SUBB (SBB), DEC, SHFL (SHL), ROTL (RTL) |
| 20–23 | NOTA (NTA), NOR, ANNA (ANA), FALS (FAL) |
| 24–27 | NAND (NAN), NOTB (NOB), XOR, ANNB (ANB) |
| 28–2B | ORNA (ONA), XNOR (XNO), BOUT (BOU), AND |
| 2C–2F | TRUE (TRU), ORNB (ONB), OR, AOUT (AOU) |

The logic opcodes name 16 functions. The assembler supplies no truth table for ANNA, ANNB, ORNA or ORNB. Do not infer which operand is complemented from opcode order alone.

### Control and stack

| Opcode | Syntax and aliases |
| --- | --- |
| 00–02 | NOOP (NOP), HALT (HLT), RSET (RST), each without operands |
| 30–31 | `PUSH O`, `PUSH K` (PSH) |
| 33 | `POP I` |
| 35–39 | SWAP (SWP), STSH (STS), RSTR (RSR), NPSH (NPU), NPOP (NPO), each without operands |
| 3A | `CALL K, K` (CAL), two literal bytes only |
| 3B | RTRN (RET), no operands |
| 70 | KAOS (KAO), no operands, hardware effect unspecified |

Avoid `PUSH V` and `POP V`. Their enum entries are 32 and 34, but both handlers leave the opcode at 00 and append the variable slot. Use a register as an intermediate. The original stack instructions do not define a CODE calling convention.

### Branches

| Full | Close | Mnemonic | Alias | Condition suggested by name |
| --- | --- | --- | --- | --- |
| 40 | 50 | JUMP | JMP | Always |
| 41 | 51 | JMPC | JC | Carry |
| 42 | 52 | JPNC | JNC | No carry |
| 43 | 53 | JMPZ | JZ | Zero |
| 44 | 54 | JPNZ | JNZ | Nonzero |
| 45 | 55 | JMPE | JE | Equal |
| 46 | 56 | JPNE | JNE | Unequal |
| 47 | 57 | JMPG | JG | Greater |
| 48 | 58 | JPNG | JNG | Not greater |
| 49 | 59 | JMPL | JL | Less |
| 4A | 5A | JPNL | JNL | Not less |

Two literals select full form, for example `JMP 1, 44` emits `40 01 2C`. One literal selects close form, so `JMP 44` emits `50 2C`. A label selects close form when its offset and the branch opcode are in the same 256-byte program page. Otherwise the assembler emits page then low byte. These are absolute page offsets, never signed relative displacements. The enum names beginning CJ are internal. Use the same source mnemonic for both forms.

### Assembler pitfalls

Unknown mnemonics can silently emit opcode 00 plus their parsed arguments. MOVE can retain excess arguments. NOOP, HALT, RSET and KAOS also lack strict arity checks. Negative numbers and oversized selectors may be truncated during byte emission. Keep to the forms above and compare emitted bytes when porting. These behaviors apply only to the original assembler. BDSM-86/64 has its own target-specific validation rules.

For implementation details see [line processing](https://github.com/buddy1616/BDSM/blob/a773eb24ccb7485b626edce5c82502bbd890cdc7/BDSM/BdsmCodeFile.cs), [operand parsing](https://github.com/buddy1616/BDSM/blob/a773eb24ccb7485b626edce5c82502bbd890cdc7/BDSM/BdsmArgument.cs) and [instruction dispatch and branches](https://github.com/buddy1616/BDSM/blob/a773eb24ccb7485b626edce5c82502bbd890cdc7/BDSM/BdsmInstruction.cs).


## Original assembler issue tracker

These reports document the 8-bit implementation. They impose no compatibility requirements on CODE.

- [#1 Variable PUSH and POP opcodes](https://github.com/buddy1616/BDSM/issues/1)
- [#2 Unknown mnemonics](https://github.com/buddy1616/BDSM/issues/2)
- [#3 Forward label support](https://github.com/buddy1616/BDSM/issues/3) (enhancement)
- [#4 Zero initializer crash](https://github.com/buddy1616/BDSM/issues/4)
- [#5 Selector and byte range validation](https://github.com/buddy1616/BDSM/issues/5)
