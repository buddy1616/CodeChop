# CODE language specification · Phase 2

[Code.g4](CODE.CLI/Compiler/Code.g4) defines the executable subset. See [ROADMAP.md](ROADMAP.md) for planned features.

## Names and declarations

Identifiers are case-sensitive ASCII letters, digits and underscores, starting with a letter or underscore. Use PascalCase for classes and namespaces, camelCase for functions, methods, parameters and variables, and lowercase primitive names. These style conventions do not constrain user-defined names. Comments use `//` or `/* ... */`.

An unnamed root contains reserved namespaces `main` and `struct`. Declarations outside explicit namespaces belong to `main`. Explicit namespaces begin at the root. Dotted declarations and nested blocks are equivalent. Namespaces may reopen in other files.

The reserved defaults correspond to global public for `main` and global global for `struct`. Both are accessible by name. Direct functions and classes in `struct` are registered globally. This phase implements global namespace functions and ordinary accessible declarations. The full two-modifier visibility system is pending.

```code
namespace Geometry {
    namespace Area {
        double rectangle(double width, double height) {
            return width * height;
        }
    }
}

double area = Geometry.Area.rectangle(2, 3);
if (area == 6) { Terminal.sendLine("Six"); }
```

The compiler parses application and library files with ANTLR. It indexes all declarations before binding bodies. Lookup searches the enclosing class and namespace chain first, then the root, explicit globals and unique qualified suffixes. For example, `Area.rectangle` or `rectangle` works when unambiguous. Use a full path to resolve an ambiguity. Instance methods need a receiver except within their own class. Duplicate symbols, conflicting global names and ambiguous references are errors. Function overloading is pending.

All bodies undergo semantic checks, including unused ones. A graph walk from the entry point selects the functions, literals and external declarations to emit, handling cycles. Both sides of a conditional count as reachable. The compiler does not fetch dependencies.

## Entry and classes

Standard mode requires this application entry signature in the default namespace.

```code
class Program {
    void main() {
        Terminal.sendLine("Hello, World!");
    }
}
```

The bootstrap invokes the equivalent of `new Program().main();`. Freeball mode executes top-level statements in order in exactly one application file. Library files cannot contain executable top-level statements. Direct builds infer Freeball if any top-level statements exist and Standard otherwise. A project specifies its entry mode explicitly.

Classes group methods. A local such as `let printer = new Printer();` or `Printer printer = new Printer();` records the receiver class. Direct calls on a parameterless construction also work. **Instances currently have no runtime storage, identity or state.** Method calls resolve statically. Fields, constructors with bodies, passing objects by value and inheritance remain unimplemented.

## Types and execution

| CODE | LLVM x64 | Meaning |
|---|---|---|
| void | void | No return value |
| bool | i1 | true or false |
| char | i8 | Unsigned byte |
| int | i32 | Signed 32-bit integer |
| long | i64 | Signed 64-bit integer |
| float | float | IEEE binary32 |
| double | double | IEEE binary64 |
| string | ptr | Immutable NUL-terminated byte string |
| ptr | ptr | Unsafe native byte pointer, including null |

Functions take zero or more typed arguments by value. Non-void functions must return a value on all paths recognized by the binder. Use an initialized local declaration (`int n = 1;` or `let n = 1;`), assignment, a call, `return`, `if` with optional `else`, or `while`. Branches and loops require braces and a boolean condition. Block locals expire at block exit. Redeclaring an active local or parameter is an error.

### Inferred local declarations

`let` replaces `var`. A `let` local is mutable and its type is fixed at compile time by its initializer. Calls use their declared return type. Parameters, locals and expressions retain their static types. A stateless class alias retains the receiver class. A void call cannot initialize a local.

```code
let count = 42;                // int
let price = 3.50;              // double
let weight = 2.5f;             // float
let message = "42";            // string
let zip = "00123";             // preserve leading zeros
let anotherZip = zip;          // string
let name = Terminal.receiveLine(); // string even for numeric input
```

Double-quoted literals always infer `string`, including numeric text and leading zeros. Single-quoted characters infer `char`. Inference never parses a string as a number.

Decimal integers default to int or long by range. Use L for long and f or F for float. Decimal fractions default to double. Single quotes denote a byte character. Operators in descending precedence are parentheses and calls, unary minus and !, then `* / %`, then `+ -`, then `< <= > >=`, then `== !=`. Numeric operands promote to at least int and the wider type in the table. Widening is implicit. Numeric conversions such as `int(x)` allow explicit narrowing. Integer division truncates toward zero. Remainder requires integers. Integer add, subtract and multiply wrap. Division by zero, signed division overflow and out-of-range floating-to-integer conversions lack checked semantics. Avoid them. Boolean and pointer equality are supported.

## Strings and ownership

Literals use UTF-8 bytes with a trailing zero. Supported escapes include `\\`, `\"`, `\n`, `\r` and `\t`. Strings cannot contain embedded NUL. Equality compares bytes. Concatenation requires two strings. Arguments, assignments and returns copy the pointer. Literal storage lasts for the process. Concatenation and `string(p)` allocate independent copies, tracked in a linked list and freed on normal return from the generated entry point. Allocation failure aborts. Repeated concatenations retain memory until exit. There is no tracing GC.

`p[i]` reads a byte as int. Pointer writes store the low eight bits. Strings support reads only. These operations have no bounds checks. `string(p)` requires a valid non-null pointer to terminated bytes. External string results must remain readable for the required lifetime. Use ptr for native allocations, copy text before releasing the underlying buffer and use the allocator's matching release routine. Native code must never free or mutate CODE-owned strings.

## Native calls

The implemented declaration syntax is `extern "windows-library" ["linux-library"] convention "export" result localName(parameters);`. Without the second library, the same filename is used on both targets.

```code
namespace System {
    extern "kernel32.dll" win64 "GetCurrentProcessId" int processId();
}
if (System.processId() != 0) { Terminal.sendLine("Running"); }
```

On Windows x64, cdecl, stdcall and win64 use the unified target calling convention. Linux x64 accepts cdecl and uses the system ABI. Use exact ABI widths, e.g. int for a Windows LONG. Library filenames accept ASCII letters, digits, underscores, dots and hyphens, starting with a letter, digit or underscore. Exports use identifier syntax. Imports are fixed-arity and use the declared types. The programmer is responsible for ABI accuracy. Incompatible declarations for a reachable export are rejected. LLD generates import libraries from the reachable DLL exports. Linux links by exact library filename through the system linker. Target runtime dependencies for primitive string operations are separate from the CODE source library.

## Terminal and standard library

`StandardLibrary/` beside codec supplies ordinary CODE files. Replace the directory, add files, pass `--stdlib DIR` to select another tree, or use `--no-stdlib` to skip discovery. A missing default tree is allowed. An explicitly selected tree must exist. No terminal function is reserved.

| Call | Behavior |
|---|---|
| Terminal.send(text) | Writes bytes without an added newline and flushes output |
| Terminal.sendLine(text) | Sends text followed by a newline |
| Terminal.receive() | Flushes output and returns one runtime input byte as int, or -1 on EOF or input failure |
| Terminal.receiveLine() | Flushes output, reads through LF or EOF, strips LF and any immediately preceding CR, and returns a string |

An empty line and EOF before any input both yield `""`. An unterminated final line returns its accumulated bytes. Use receive for explicit EOF detection. The temporary buffer grows geometrically, reserves space for the terminator and is freed after copying. Embedded zero input bytes become question marks in line mode. Windows CRT text-mode conversions and the terminal's character encoding can affect displayed bytes.

## Configuration

A .codesln builds independent executable projects in list order and runs the named startup project.

```json
{
  "projects": ["app/App.codeproj", "tools/Tool.codeproj"],
  "startupProject": "app/App.codeproj"
}
```

A .codeproj can also stand alone.

```json
{
  "outputName": "App",
  "entryPoint": "Standard",
  "target": "win-x64",
  "outputType": "Exe",
  "exclude": ["old/Example.code"],
  "additionalSources": ["../common"],
  "optimize": true
}
```

Paths resolve from the containing manifest. Project directories and additional directories are searched recursively for .code files. Exclusions are exact file paths. Omit target for the host default on Windows or Linux x64. Set linux-x64 for native Linux builds or win-x64 for Windows cross-compilation. Run requires a compatible host. Only Exe is implemented. Unknown JSON keys are rejected to avoid silently ignoring build settings.
