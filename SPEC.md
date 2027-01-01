# CODE language specification · Phase 12

[Code.g4](CODE.CLI/Compiler/Code.g4) defines the executable subset. See [ROADMAP.md](ROADMAP.md) for planned features.

See the [original 8-bit BDSM reference](docs/BDSM.md) and [x64 BDSM-86/64 dialect](docs/BDSM-x86.md).

## Phase 12

### Numbers and definitions

Decimal digits may contain single underscores between digits. The same rule
applies separately to fractional and exponent digits and to digits following
a binary `0b` or hexadecimal `0x` prefix. Prefix and suffix letters ignore
case. Decimal fractions require digits on both sides of the decimal point.
An exponent uses `e`, an optional sign and decimal digits. Fractions and
exponents default to double. A decimal `f` selects float and `d` selects
double. Integer suffixes are `L`, `U` and `UL` in all three bases. Hex
digits D and F always contribute to the value. Unsuffixed integers use
signed int then long by range. A literal outside its type range is an error.

```code
def Pixels as (Width * Height);
def Width as 1_920;
def Height as 1_080;
def RowBytes as (Width * sizeof(uint));
native struct ScanLine { byte pixels[RowBytes]; }
enum Flags { enabled = 0b01, ready = 0x02 | 1 }
```

A value definition binds in declaration scope. Forward references work and
cycles fail compilation. Numeric operations, integer bitwise AND, XOR, OR, complement and shifts,
comparisons, Boolean logic, string literal concatenation, numeric casts,
enum values and native layout queries fold to typed values. Checked integer
constant arithmetic rejects overflow. Narrowing casts truncate. Calls,
Shift counts use the low five or six bits according to the promoted width. Right shift sign extends signed values.
assignments, increments and runtime variables are unavailable. Use constant
expressions for case labels, enum values and positive native inline array
lengths. Exported closed declarations carry folded values. No runtime
initialization function or mutable storage is created for a definition.

### Ownership and scope exit

Ordinary object variables, fields and array entries own strong references.
A weak handle pins the allocation and the original branch address. Its
atomic acquisition succeeds only while the strong count is nonzero. The
last strong release destroys fields even if weak handles survive. Object
field chains use a native worklist. Nested arrays may still consume stack.
Strong cycles require explicit breaking or a weak edge.

In hosted code `defer { ... }` protects the remaining statements in its
lexical block. Cleanup observes the current values of the already declared
slots. It runs in reverse registration order on fallthrough, return, outward
break or continue, and catchable exception propagation. Conditional and loop
registrations occur only when reached. As with finally, a new transfer in
cleanup replaces a pending one. Process exit, fatal faults and termination
outside CODE do not guarantee cleanup.

See [hosted reflection and Unicode](StandardLibrary/README.md#phase-12-hosted-apis)
and the [library ABI](docs/library-abi.md) for metadata and interoperability.


## Binary packages

A project may declare named `packageSources` and `packageReferences` with
`id`, `version` and optional `source`. Package IDs are ASCII and case
insensitive. Package versions use exactly three numeric components. An
exact version, inclusive minimum or inclusive minimum with exclusive upper
bound constrains selection. Each target in a solution resolves one version
and origin per package ID. ABI 3, target and exact compiled dependency
fingerprints must still match. Existing non-package references keep their
own version rules.

`codec restore` records the selection in a sibling `.codelock`. Build,
rebuild and run consume verified cached binaries and never query package
repositories. Package exports follow compiled-library visibility and generic
template rules. Optional archive sources are documentation only.
See [the package and repository formats](docs/packages.md).

## Project graphs

Use `projectReferences` for local library projects and `compiledReferences`
for prebuilt metadata. Both accept a path string or an object containing
`path` and an optional exact numeric `version`. Dependencies inherit the
consumer target unless explicitly pinned to a compatible target. Project
and solution builds resolve transitive exports in dependency order. Cycles
are errors. No remote lookup occurs.

Build and run verify persistent content fingerprints and output hashes.
Rebuild forces compilation of the graph. Clean removes verified compiler
products. Dependencies inspects the graph without executing the application.
See [project configuration, lookup and cleanup](docs/projects.md) and
[Windows CLI examples](examples/Projects/README.md).

## Compiled libraries

Set project `outputType` to `StaticLibrary` or `DynamicLibrary`, specify a simple
`outputName`, an optional dotted numeric `version` (default 1.0.0) and a nonempty
`exports` array. No startup routine runs. Top-level executable statements, run,
and library output overrides are errors. Exe, Object and Kernel retain their
existing target rules.

| Target | StaticLibrary | DynamicLibrary |
|---|---|---|
| win-x64 | COFF .lib | .dll and import .lib |
| linux-x64, linux-arm64 | .a | .so |
| freestanding-x64 | .a | unsupported |
| uefi-x64 | unsupported | unsupported |

Each build writes `bin/<target>/<outputName>.codemeta` beside its native
artifacts. Keep separate names or output trees for simultaneous static and
dynamic distributions. See [standalone projects and commands](examples/Libraries/README.md).

Exports use fully qualified CODE names, including the default namespace for
unscoped declarations and the existing `struct` namespace for ordinary structs.
A function name selects its accessible overloads. Export classes, bases,
record types, enums, constants and simple def aliases explicitly. Include
referenced interface types, including private field layout dependencies.
A class retains member access rules, superclass aliases, constructors and
dispatch slots. Exporting a class never grants CODE access to private members.
Consumers may inherit from compiled classes. Protected access, automatic
overrides and independent superclass views follow the ordinary language rules.
Use `specializations` for closed generic exports or `exportGenericTemplates`
to distribute bodies of generic declarations for native specialization.
See [ABI 3 contracts, options and limitations](docs/library-abi.md).

List direct precompiled metadata paths in `compiledReferences`. Distribute transitive
metadata and binaries alongside them or configure `librarySearchPaths`. Use the normal qualified, suffix or scoped def lookup rules.
Conflicting qualified identities are errors. Qualify ambiguous short names.
An application can continue to supply source and native inputs via `references`.
Dynamic modules are copied beside the consumer. Keep them loaded for the full
lifetime of every value. Linux uses a SONAME and an origin-relative search
path. Static consumers link archive members at final link time. Dynamic libraries re-export embedded CODE archive entries. Conflicting
providers for one static dependency are rejected.

### Metadata and ABI 3

The UTF-8 JSON root contains `interface`, `artifacts` (filename to SHA-256)
and `nativeDependencies` (native library to symbols). Interface format 1
records ABI, target, architecture, profile, identity, version, default namespace,
exports, native mappings, ownership, convention and dependency fingerprints.
Except for opt-in open templates, the declarations array uses CODE declaration grammar with empty implementation
blocks. Semicolons retain abstract contracts. Constructor chains, executable
bodies and field initializers reside in machine code. Layout records give
field order, native offsets and alignment, base edges, method slots and
signatures. Import reconstructs the declarations and checks the resolved layout.
A CODE_ABI3_ marker encodes SHA-256 of the compiler's compact JSON interface.
Dependency fingerprints pin exact interfaces including library version.
Preserve compiler-produced metadata unchanged. Unknown schema members,
incompatible targets, versions, profiles and mismatched binaries require a
rebuild. Hashes check consistency only. Use trusted native libraries. ABI 3 is
experimental and future compiler versions may require a new ABI.

Hosted CODE calls across modules pass the thread context before the optional receiver. Entry symbols
use the first 128 bits of SHA-256 over library identity and resolved signature.
Arguments are borrowed, mutable parameter slots retain their contents, and
counted results transfer one reference. Allocations use the same process CRT
(libc or msvcrt) with an atomic 64-bit count immediately before the payload.
A count of -1 denotes immortal storage. Constructors run on initialized views
and call base constructors in declaration order. Each naturally aligned view
contains root and table pointers, its field aggregate (one byte if empty),
then its direct base views in order. Repeated bases retain distinct views.
Each 16-byte table entry pairs a function pointer with a root-relative receiver
offset. Slot zero holds the allocating module's field destructor and a type lookup function.
Queries use an ID derived from the first 64 bits of SHA-256 of the qualified class name.
The last strong owner invokes the destructor through the root. The final weak release frees the header
through the shared CRT. This also applies to a final release in a different module.

### Foreign exports

`nativeExports` maps an exported, unambiguous namespace function to a unique
C symbol. `generateHeader: true` emits a C/C++ header. Use fixed-width scalars,
pointers, native records or native scalar function pointers. Managed values
and ref parameters require explicit user wrappers. Native wrappers implement
Microsoft x64 or System V AMD64 including narrow integer extension, register
classification and hidden result storage. Windows DLLs have no entry routine.
Library calls require no explicit initialization. Thread-local contexts
support concurrent and nested callers, CODE workers and callbacks. Retrieve
process arguments in the application. Exceptions propagate through CODE calls
and virtual dispatch, including application overrides. At a native export an
uncaught exception prints a diagnostic and exits with status 1. Catch failures
inside the export to return an explicit status. Do not unwind a foreign
exception through CODE.

## Names and declarations

Identifiers are case-sensitive ASCII letters, digits and underscores, starting with a letter or underscore. Use PascalCase for classes and namespaces, camelCase for functions, methods, parameters and variables, and lowercase primitive names. These style conventions do not constrain user-defined names. Comments use `//` or `/* ... */`.

An unnamed root contains reserved namespaces `main` and `struct`. Declarations outside explicit namespaces belong to the project default namespace, initially `main`. Explicit namespaces begin at the root. Dotted declarations and nested blocks are equivalent. Namespaces may reopen in other files.

The reserved defaults correspond to global public for `main` and global global for `struct`. Both are accessible by name. Direct functions and classes in `struct` are registered globally.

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

The compiler parses application and library files with ANTLR. It indexes all declarations before binding bodies. Lookup searches the enclosing class and namespace chain first, then the root, explicit globals and unique qualified suffixes. For example, `Area.rectangle` or `rectangle` works when unambiguous. Use a full path to resolve an ambiguity. Instance methods need a receiver except within their own class. Duplicate symbols, conflicting global names and ambiguous references are errors. Constructors, instance methods and namespace functions support multiple signatures.

Non-generic bodies and instantiated generic bodies undergo semantic checks, including unused ones. A graph walk from the entry point selects the functions, literals and external declarations to emit, handling cycles. Both sides of a conditional count as reachable. The compiler does not fetch dependencies.

### Visibility and project scope

A declaration accepts up to two modifiers. The first controls access to the declaration. The second sets the default for its contents. Each omitted setting independently inherits the enclosing content default. At the unnamed root both settings are public.

| Modifier | Access |
| --- | --- |
| `private` | Inside the containing scope |
| `protected` | Private access plus derived classes on any inheritance path |
| `public` | Wherever the enclosing scope can be accessed |
| `global` | Across the current project, independent of namespace visibility |

A protected declaration in a scope without inheritance has private access. Its content setting is preserved. For example, inside a `public private namespace`, an unmodified class is private with private contents, a `public class` has private contents and a `private public class` has public contents.

An instance member always needs a receiver. Global fields require a global class. Namespace functions may overload by parameter types, including global overloads in separate namespaces. Duplicate global signatures and conflicting global names are errors. An accessible signature cannot expose a less accessible class through its parameters, result or fields. A global declaration has project scope only. Compiled libraries require explicit exports.

`struct Point { int x; int y; }` declares `global global class Point` in the reserved `struct` namespace. Both `Point` and `struct.Point` refer to the same class. Instances have normal reference identity and ownership. Data-only use is a convention.

### Semantic aliases

```code
def Shapes as Geometry;
def Circle as Shapes.Circle;
def Print as Terminal.sendLine;
def Mobile as Walker & Talker;
def greeting as "Hello";
```

These examples assume the named targets exist. A `def` binds a symbol, type expression or compile-time value in its declaration scope. Forward references and alias chains are supported. Using an alias checks access to both the alias and its target. A method alias retains the receiver requirement. Aliases can be declared in namespaces, classes and local blocks. Block aliases are lexical, including before their declaration. Use `global def` at namespace scope for a project-wide alias. Duplicate definitions, invalid targets, cycles and ambiguous names are errors. Literal aliases use ordinary literal rules and require no runtime slot.

### Boolean class types and narrowing

```code
def Local as Walker & !Networked;
void process(Walker | Talker item) {
    if (item is Local & Talker) {
        Local walker = item;
        walker.walk();
        item.talk();
    }
}
```

Class types combine with `!` (exclusion), `&` (intersection) and `|` (union), in decreasing precedence. Parentheses override precedence. Constraints apply to parameters, results, locals and fields. Inheritance declarations and construction still require a class. An intersection exposes its constituents' members subject to ambiguity checks. A union requires a compatible field type or method signature and result on every alternative. Narrow the receiver first when a member is unavailable.

The compiler tests implication by checking for a possible counterexample using transitive inheritance. A subclass intersected with the exclusion of its ancestor is contradictory. Independent classes can acquire a common subclass. A fresh construction has a known concrete class. An ancestor variable alone cannot establish an exclusion, even if its declared class lacks the excluded base.

`is` tests actual membership using the complete object's dispatch table. Null fails every test, including an exclusion. No cast syntax is required. Test a local or parameter and assign it to the desired type in the successful branch. The compiler tracks both branches, negation and short-circuit conditions, discards facts on reassignment, and keeps only shared facts at control-flow joins. Loop analysis is conservative. Copy a mutable field into a local before narrowing it.

Constraint conversions preserve the original counted reference. No wrapper or additional class is created. For a member access or conversion to a specific superclass, the compiler validates branch selection across possible concrete classes and emits adjustments for reachable allocations. A membership test alone cannot disambiguate repeated ancestors. Narrow to a class that declares superclass aliases, then select the intended branch. See [Constraints.code](examples/Constraints.code).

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

### Instances and construction

```code
class Counter {
    int value = 1;
    Counter() {}
    Counter(int value) { this.value = value; }
    int advance() { return ++value; }
}

let first = new Counter(10);
Counter other = new Counter();
let alias = first;
alias.advance();
if (first.value == 11 && other.value == 1) { Terminal.sendLine("Independent"); }
```

Each `new` produces a distinct heap allocation, including for empty classes. The compiler indexes class names before resolving field, parameter and return types. Class identity follows the resolved declaration, including its namespace. Fields require explicit non-void types and may contain class references, including references to their own class. A local or parameter shadows a same-named field. Use `this.field` to select the field. The current instance is read-only as a binding. Its fields are writable.

Constructors use the unqualified class name without a return type. A class with no declared constructor gets a parameterless constructor. Constructors follow the overload rules below. Arguments evaluate left to right before allocation. Fields start as zero, false, empty string or null as appropriate. Explicit initializers run in declaration order in the instance scope, then the constructor body runs. Standard mode uses the same constructor lookup and requires a parameterless Program constructor.

Class locals, arguments, results and fields carry strong references. Assignment shares an instance. Rebinding a by-value parameter changes the local binding, while mutation through it affects the caller's instance. Equality compares identity. References to different branches compare equal when they belong to the same complete allocation. Assignment accepts the same class, a unique superclass conversion or null. Untyped `let p = null;` infers Pointer. Use `Counter p = null;` for a nullable Counter. Null member access reports a runtime error.

### Inheritance and contracts

```code
class Named { string label(); }
class Counter {
    int value;
    Counter(int start) { value = start; }
    string label() { return "counter"; }
}
class Meter : Named as named, Counter as counter {
    Meter(int start) : Counter(start), Named() {}
    string label() { return counter.label() + "!"; }
}
let meter = new Meter(3);
Named item = meter;
Terminal.sendLine(item.label()); // counter!
```

Superclass names can be qualified and declared in other files. Cycles are errors. Each inheritance path has independent fields, including repeated ancestors in a diamond. A local field hides inherited fields of the same name. Competing inherited fields or methods can coexist until a use requires a unique choice. A direct superclass alias selects a branch, as in `meter.counter.value`. Aliases can be chained. An implicit conversion in a local, field, argument or return requires exactly one path to the destination class. Select an alias first to resolve multiple paths. Null remains null through conversion.

A method signature consists of its name and ordered parameter types. A matching subclass declaration overrides every inherited match and must preserve the return type. Other signatures remain overloads. Lookup uses static argument types. Exact matches rank first, numeric widening ranks by steps in the numeric type order, and all superclass conversions have equal rank. A candidate wins when it is at least as good for every argument and better for at least one compared with each alternative. Ties are errors regardless of superclass order.

Ordinary instance calls dispatch to the most derived override along the selected path. An alias call such as `meter.counter.label()` calls that implementation directly. Storing the alias in a variable restores ordinary dispatch. Inside an instance, `base.label()` calls a unique inherited implementation directly and `base.value` accesses a unique inherited field. Competing paths require aliases.

A bodyless instance declaration such as `string label();` is a contract. An override can implement several contracts. A unique compatible inherited implementation can also satisfy a contract from a sibling branch. A class with outstanding contracts can be used as a reference type. Constructing it is an error. A contract alone has no implementation for a direct call.

### Construction and native dispatch

List direct superclass calls after the constructor parameter list as in `Meter` above. Each omitted call requires a parameterless constructor. The compiler initializes all fields to safe defaults and installs dispatch tables before running user code. Direct branches run once each in inheritance declaration order, recursively, regardless of initializer list order. Each branch evaluates its own arguments before its constructor. The class then runs its field initializers and constructor body. Virtual calls during construction can observe default values in later branches or subclass fields.

LLVM lays out one allocation with a 24-byte header (destruction link, weak count and strong count) followed by the complete object. Each branch contains a root pointer, a dispatch table pointer, an unpacked payload in field order and inline direct superclass branches. LLVM computes sizes and aligned offsets with typed getelementptr. Empty payloads use one byte. Aliases add no storage. These layouts are private to the compiler.

Each reachable implementation is emitted once. Per-path table entries supply a function and receiver offset from the root. Reachability includes virtual targets for classes allocated by reachable code. Every branch retains and releases the same root. At zero references the concrete destructor releases fields in reverse declaration order, then visits branches in reverse construction order and frees the allocation once.

## Types and execution

| CODE | LLVM x64 | Meaning |
|---|---|---|
| void | void | No return value |
| bool | i1 | true or false |
| char | i8 | Unsigned character code |
| byte, sbyte | i8 | Unsigned and signed 8-bit integers |
| short, ushort | i16 | Signed and unsigned 16-bit integers |
| uint | i32 | Unsigned 32-bit integer |
| ulong | i64 | Unsigned 64-bit integer |
| nint, nuint | i64 | Signed and unsigned pointer-width integers on all x64 targets |
| Pointer<T> | ptr | Unmanaged typed address, 64 bits |
| native cdecl (T) -> U | ptr | Native function address, 64 bits |
| int | i32 | Signed 32-bit integer |
| long | i64 | Signed 64-bit integer |
| float | float | IEEE binary32 |
| double | double | IEEE binary64 |
| string | ptr | Immutable NUL-terminated byte string |
| Pointer | ptr | Untyped native address, including null |
| class name | ptr | Reference with nominal class identity |
| enum name | i32 | Distinct enumeration type |
| T[] | ptr | Fixed-length native array |

Functions take zero or more typed arguments by value. Non-void functions must return a value on all paths recognized by the binder. Use an initialized local declaration (`int n = 1;` or `let n = 1;`), assignment, a call, `return`, `if` with optional `else`, or `while`. Branches and loops require braces and a boolean condition. Block locals expire at block exit. Redeclaring an active local or parameter is an error.

### Inferred local declarations

`let` replaces `var`. A `let` local is mutable and its type is fixed at compile time by its initializer. Calls use their declared return type. Parameters, locals and expressions retain their static types. An alias or object-returning function preserves the resolved class type. A void call cannot initialize a local.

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

Decimal integers default to int or long by range. Use L for long, U for unsigned (uint or ulong by range), UL for ulong and f or F for float. Decimal fractions default to double. Single quotes denote a byte character. Operators in descending precedence are parentheses and calls, unary minus and !, then `* / %`, then `+ -`, then shifts `<< >>`, then `< <= > >=`, then `== !=`, integer `&`, `^`, `|`, then `&&` and `||`. Small integer operands promote to int. Binary arithmetic selects the later of int, uint, long, ulong, nint, nuint, float and double, converting the operands to that type. Use explicit casts when mixing unsigned and signed types. Implicit integer widening in assignments requires a wider type that can represent the full source range. Contextually typed native integer literals must fit the target. Integer casts truncate low bits on narrowing, preserve bits at equal width and extend according to source signedness on widening. Numeric conversions such as `(int)x` allow explicit narrowing. Integer division truncates toward zero. Remainder requires integers. Integer add, subtract and multiply wrap. Integer division and remainder check for zero divisors and signed overflow. Out-of-range floating-to-integer conversions remain unchecked. Boolean and pointer equality are supported.

### Control flow and updates

Loops use `while (condition) { ... }`, `do { ... } while (condition);` or `for (initializer; condition; update) { ... }`. Each for clause may be omitted. The default condition is true. The initializer may declare a loop-local variable. Break exits the innermost loop. Continue jumps to the update in a for loop and to the condition in while and do/while loops. Both statements require an enclosing loop.

Boolean `&&` and `||` short-circuit. They bind below equality, with `&&` tighter than `||`. Prefix and postfix `++` and `--` update numeric storage and produce the new and old value respectively. Compound assignment statements support `+=`, `-=`, `*=`, `/=` and `%=` using normal binary typing and assignment checks. String `+=` concatenates. The target address is evaluated once, before the right-hand expression.

## Reference parameters

```code
void increment(ref int number) { number++; }
int value = 10;
(ref int) -> void step = increment;
step(ref value);
```

A ref parameter aliases the caller's writable storage for the duration of the call. The modifier is required on both sides and participates in overload and callback signatures. The storage type must match exactly, even for subclasses and numeric types. Locals, writable fields, array elements and typed pointer locations are eligible. Literals, computed temporaries and immutable string bytes are ineligible. Passing the same location twice aliases it twice.

Reading a ref parameter yields its current value. Assigning a counted value transfers ownership into the original location and releases the previous value. The caller keeps an array or object containing a referenced location alive through the call, including exceptional exits. A reference cannot be stored, returned, captured or converted to a stack pointer. Returning a copy of its current value follows ordinary return rules. Native declarations and native callback signatures use explicit pointers for output storage.

## Explicit casts

Use `(Type)expression`. Postfix member access and calls bind more tightly than a cast. Write `((Pointer<int>)memory).value` to access a converted pointer. Parenthesized names followed by subtraction or another argument list use declared type names to distinguish casts from grouped expressions. The former function-style conversions and primitive methods are removed.

* Numeric, character and enum conversions follow the numeric rules above. Enum values use signed 32-bit storage. False converts to zero and true to one. Numeric zero converts to false and other values to true.
* Text conversion is explicit except for string concatenation. Integer input accepts an optional sign and one or more ASCII decimal digits within the destination range. Unsigned targets reject a minus sign. Floating input uses the C numeric locale with a decimal point and optional signed e or E exponent. Input must be fully consumed. Spaces, grouping, hexadecimal notation, nonfinite values, overflow and nonzero values rounded to zero are rejected. Representable subnormals are allowed.
* Boolean text is exactly `true` or `false`. A char takes one UTF-8 character in U+0001 through U+00FF. An enum accepts an exact member name or a signed decimal int. Malformed and out-of-range conversions raise InvalidCastException with the destination type.
* Cast between pointer types, native function addresses and 64-bit integer addresses with expressions such as `(Pointer<int>)memory` and `(nuint)p`. Reinterpretation preserves bits. It does not convert the referenced contents or validate the address. Use NativeString for explicit copying and encoding.
* An unambiguous superclass conversion is implicit. For `Person person = (Person)entity;` the compiler checks that a concrete class can satisfy both types. The runtime checks the actual allocation, selects the requested inheritance view and preserves identity. The same check supports Boolean constraints such as `(Named & Entity)entity`. Null stays null. An incompatible object raises InvalidCastException. Impossible casts and ambiguous projections are compile-time errors. Select a superclass alias to choose between repeated branches. The `is` test and flow-sensitive narrowing remain available.

## Primitive formatting

```code
enum State { Ready, Running }
let number = 42;
string text = (string)number;
Terminal.sendLine("Count: " + number);
Terminal.sendLine(State.Ready);
Terminal.sendLine(true);
```

The cast `(string)value` formats a primitive or enum. Primitives have no instance methods. A class can declare an ordinary method named `toString`. The compiler uses the same operation for a non-string operand of binary `+` when the other operand is a string. Both operand orders work. Evaluation proceeds left to right, once per operand. Two numbers still add, so `1 + 2 + "!"` yields `"3!"` and `"!" + 1 + 2` yields `"!12"`. Assignments, returns and ordinary argument binding still require compatible types. Both `string text = 42;` and `int number = "42";` are errors.

| Input | Text |
| --- | --- |
| bool | `true` or `false` |
| char | UTF-8 encoding of the corresponding code point U+0001 through U+00FF. Zero produces the two printable characters `\0` because embedded NUL is unsupported. |
| Integer types | Decimal digits using the declared signedness, without grouping or suffix. Phase 8 distinguishes numeric byte from char. |
| float, double | General decimal format with 7 and 15 significant digits respectively, omitting insignificant trailing zeros. Scientific notation uses lowercase `e`, a sign and at least two exponent digits. Special values print as `NaN`, `Infinity` or `-Infinity`. |
| string | The original string |
| enumeration | First declared member name for the value, or signed decimal for an unnamed value |

Floating-point display uses nearest-even rounding at ties. Windows floating-point output uses the Universal CRT with standard rounding (Windows 10 version 2004 or newer). Formatting assumes the default C numeric locale and is intended for readable output. It does not guarantee exact binary round trips. A generic parameter constrained as `T: enum` accepts only concrete enumeration types. When a namespace function has both ordinary and generic overloads, an exact accessible ordinary signature takes precedence over inferred specialization. A declared callback signature can select an exact overload, including `list.forEach(Terminal.sendLine)`.

## Strings and ownership

Literals use UTF-8 bytes with a trailing zero. Supported escapes include `\\`, `\"`, `\n`, `\r` and `\t`. Strings cannot contain embedded NUL. Equality compares bytes. Literals have static storage and an immortal count. Concatenation and `NativeString.fromUtf8(p)` allocate immutable owned copies.

Arrays, objects and dynamic strings use atomic reference counting. A new allocation owns one reference. Reading a counted value retains it before the source can be released. Assignment transfers the evaluated reference and releases the previous destination, including for self-assignment. Calls borrow operands, with the callee retaining its parameter and receiver slots. Returning a reference transfers ownership to the caller before releasing the callee's locals. Discarded expressions, scope exit, loop transfers and early returns release owned references. At zero, a class-specific destructor releases counted fields recursively and frees storage. Allocation failure reports a runtime error.

Strong cycles cannot be collected automatically. Clear a link with `null` while the cycle is reachable. Very deep destruction chains can exhaust the native stack. There is no tracing collector, user-defined finalization or cleanup guarantee on abnormal termination.

String indexing reads an unsigned byte as int without a bounds check. Use `NativeString.fromUtf8(p)` to copy terminated UTF-8 from a live buffer. The compiler copies a borrowed, non-null external string result immediately, before releasing the arguments. External functions may borrow CODE string bytes only during a call. Raw pointers have no automatic ownership. External declarations cannot take or return managed class or array references. Use Pointer for native allocations, copy text before releasing the underlying buffer and use the allocator's matching release routine. Native code must never free or mutate CODE-owned strings.

## Native calls

The implemented declaration syntax is `extern "windows-library" ["linux-library"] convention "export" result localName(parameters);`. Without the second library, the same filename is used on both targets.

```code
namespace System {
    extern "kernel32.dll" win64 "GetCurrentProcessId" int processId();
}
if (System.processId() != 0) { Terminal.sendLine("Running"); }
```

On Windows x64, cdecl, stdcall and win64 use the unified target calling convention. Linux x64 accepts cdecl for functions and uses the System V ABI. Use exact ABI widths, e.g. int for a Windows LONG. Library filenames accept ASCII letters, digits, underscores, dots and hyphens, starting with a letter, digit or underscore. Exports use identifier syntax. Imports are fixed-arity and use the declared types. The programmer is responsible for ABI accuracy. Incompatible declarations for a reachable export are rejected. LLD generates import libraries from the reachable DLL exports. Linux links by exact library filename through the system linker. Target runtime dependencies for primitive string operations are separate from the CODE source library.

## Terminal and standard library

`StandardLibrary/` beside codec supplies ordinary CODE files. Replace the directory, add files, pass `--stdlib DIR` to select another tree, or use `--no-stdlib` to skip discovery. A missing default tree is allowed. An explicitly selected tree must exist. No terminal function is reserved. Files ending in `.linux.code` and `.windows.code` in this tree apply only to the corresponding compilation target. See the [library reference](StandardLibrary/README.md).

| Call | Behavior |
|---|---|
| Terminal.send(value) | Formats a supported primitive or enum and writes bytes without an added newline and flushes output |
| Terminal.sendLine(value) | Formats a supported primitive or enum and sends text followed by a newline |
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
  "defaultNamespace": "main",
  "target": "win-x64",
  "outputType": "Exe",
  "exclude": ["old/Example.code"],
  "additionalSources": ["../common"],
  "optimize": true
}
```

`defaultNamespace` accepts a dotted identifier path and applies to unqualified declarations and entry lookup in both modes. Explicit file-level namespaces remain at the root. The reserved `struct` namespace cannot be the project default.

Paths resolve from the containing manifest. Project directories and additional directories are searched recursively for .code files. Exclusions are exact file paths. Omit target for the host default on Windows or Linux x64. Set linux-x64 for native Linux builds or win-x64 for Windows cross-compilation. Run requires a compatible host. The default outputType is Exe. The freestanding target also accepts Object and Kernel. See [standalone targets](#standalone-targets). Unknown JSON keys are rejected to avoid silently ignoring build settings.

## Hosted runtime diagnostics

A fatal failure flushes buffered output, writes a diagnostic to standard error and exits with status 1. The report includes the error type, a message, relevant values and the source filename with one-based line and column. The position refers to the start of the failing expression or statement. For calls into the standard library, the report also includes the application call site.

```text
Runtime error: IndexOutOfBounds
  Index is outside the array.
  Index: 100
  Array length: 3
  Location: Test.code:4:1
```

The compiler checks array length and indices, null dereferences, native allocation results, integer division and remainder by zero, and signed division overflow. In programs without reachable exception handling or throws the same reporter handles terminal input allocation failures, bad collection indices, empty stack or queue reads, duplicate dictionary inserts and missing dictionary reads. It uses constant text, a fixed stack buffer for decimal formatting and descriptor 2. It works with `--no-stdlib` and needs no CODE heap allocation.

Use the terminating statement `runtimeError("InvalidSize", "Expected a positive size.", "Size", size);` in application or library code. The first two strings are required literals. Optionally provide up to two pairs of a literal label and an integer expression convertible to long. Arguments evaluate left to right. This statement ends control flow. Recognized recoverable codes use the typed handlers described below. Other codes terminate immediately. Arbitrary external code and non-null unsafe pointers can still cause native faults outside these checks.

## Named struct initialization

```code
struct Point { int x; int y; }
struct Line { Point start; Point end; }
let lines = [new Line {
    start = new Point { y = 5, x = 2 + 1 },
    end = new Point { x = 8 }
}];
```

`new Point { ... }` allocates a single instance, runs ordinary parameterless construction, then evaluates and stores the named fields in source order. Omitted fields retain their constructed values. Empty braces and a trailing comma are allowed. Each field must be accessible, writable, type-compatible and named at most once. Replacing a counted field releases its old reference. The syntax applies to `struct` declarations only. Assignment and comparison retain normal reference semantics.

## Inline data

```code
<<DATA as header
name, path
"Ada", C:\work
<<EOF

Terminal.send(header);
```

The opening and closing markers each occupy a dedicated line. Space and tab indentation and trailing horizontal whitespace on marker lines are ignored. The name must be an identifier. No semicolon follows the closing marker. The payload starts immediately after the opener's LF or CRLF and ends just before the first standalone `<<EOF` line, including the line ending preceding that line. Adjacent markers produce an empty string.

Payload characters retain their original indentation, blank lines, line endings, quotation marks and backslashes. There is no escape or interpolation processing. Comments, CODE syntax and non-standalone markers are ordinary data. Markers in source comments or quoted strings do not open a block. As with other CODE strings, embedded zero bytes are unsupported.

Each declaration binds an immutable string in its enclosing scope using normal name and collision checks. Local declarations are block-scoped. Referenced data is stored in the executable as UTF-8 constant storage. It requires no runtime file access. See [InlineData.code](examples/InlineData.code).

## Arrays

```code
int[] make(int size) { return new int[size]; }
let numbers = make(3);
numbers[0] = 10;
let names = ["Buddy", "Nova", "Lavonne"];
int[][] rows = [[1], [2, 3]];
foreach (row in rows) {
    foreach (int n in row) { numbers[1] += n; }
}
```

`T[]` is a fixed-length counted reference. Assignment shares the array and equality compares identity. Element types are invariant. An index or length must convert to int. Indices start at zero and `.length` is read-only. A null access, negative length or index outside the array reports a runtime error. Zero length is valid. Raw pointer and string byte indexing retain their previous unchecked behavior.

An initializer uses the declared element type when available. Otherwise a unique type among the elements must accept all values. Give an empty initializer a type, for example `int[] values = [];`. Use parentheses for a Boolean element type, as in `(Walker & Talker)[]`. Jagged arrays store references to independently allocated rows. `new int[n][]` creates n null row references.

A single native allocation stores a reference count, length, cleanup callback and aligned contiguous payload. Elements use their specialized native widths. The default is zero for numbers, characters and enums, false for bool, the empty string for string and null for other references. This also applies to fields typed by a type parameter. Reading an element retains a counted result. Replacing it releases the previous reference, and destroying the array releases its remaining elements. Arrays and collections can participate in strong cycles. Clear the relevant links explicitly.

## Generics

```code
class Box<T> {
    T item;
    Box(T item) { this.item = item; }
    T read() { return item; }
    U echo<U>(U value) { return value; }
}
T identity<T>(T value) { return value; }
def Wrapped<T> as Box<T>;
let a = new Box(42);
let b = new Wrapped<string>("hello");
let c = identity(a);
Terminal.sendLine(c.echo(b.read()));
```

Classes, namespace functions and methods accept comma-separated type parameters. Constructors use their enclosing class parameters. A superclass may be a specialization, as in `class Child<T> : Box<T> { Child(T item) : Box<T>(item) {} }`. Separate type argument lists produce distinct invariant types. Type arguments may include primitives, enums, class constraints, arrays and nested specializations. Use `def Names as List<string>;` for a closed alias.

The compiler indexes templates before resolving uses. It infers parameters from argument types, including array elements and nested generic arguments. Supply explicit types when there is no unique binding, for example `new List<int>()`. Return context alone does not infer arguments. This version supports one generic function or method template per qualified name. Generic methods require bodies.

A constraint follows a colon, for example `class Group<T : Walker & Talker> { T leader; void move() { leader.walk(); } }`. Arguments must imply their constraint under the same Boolean rules as other class references. An unconstrained ancestor cannot prove an exclusion. A caller can narrow a value before passing it to a generic function. Constraints describe types, so a concrete type argument must itself establish the requested facts.

The binder specializes parsed declarations with resolved type bindings. Member bodies and operations are checked at specialization time, including operations on unconstrained parameters. Unused templates receive syntax and discovery checks. The compiler caches specializations and emits reachable native implementations. Recursion through an existing specialization is allowed. Growing instantiation chains are limited to 48 levels to diagnose runaway expansion. No managed runtime or generic wrapper objects are required.

## Indexed classes and iteration

Declare ordinary methods `T get(K key)` and `void set(K key, T value)` to support `obj[key]` and `obj[key] = value`. Each operation requires only its own method. Access checks, overload selection, inheritance and virtual dispatch follow normal method rules.

For class iteration, `iterator()` returns an ordinary object with `bool moveNext()` and `T current()`. The loop evaluates its source once and keeps the iterator alive through loop exit. Arrays iterate directly by index.

```code
class Scores {
    private int[] values = new int[4];
    int get(int i) { return values[i]; }
    void set(int i, int value) { values[i] = value; }
    Collections.Cursor<int> iterator() { return new Collections.Cursor<int>(values); }
}
let scores = new Scores();
scores[0] = 4;
scores[0] += 2;
foreach (int score in scores) {
    if (score == 0) { continue; }
    if (score == 6) { break; }
}
```

Compound indexed assignments capture the receiver and key once. Use ordinary assignment or compound assignment for custom indexers. The iteration variable is local to each iteration. Use `foreach (item in items)` to infer the type from the element or `current()`, or `foreach (Point item in items)` to specify it. The loop always introduces a new variable. Reusing an accessible variable name or writing `let` in this declaration is an error. Ordinary inferred locals still require `let`. Continue advances to the next element and break exits. Arrays read live elements at each step. Class iterators define their own mutation behavior.

## Standard collections

[Collections.code](StandardLibrary/Collections.code) provides these classes under `Collections`. Automatic lookup allows their short names when unambiguous. The classes can be replaced with other CODE source. Treat the exposed count and capacity fields as read-only metadata.

| Type | Operations and behavior |
| --- | --- |
| `List<T>` | `add`, `insert`, `removeAt`, `remove`, `indexOf`, `clear`, `contains`, `forEach`, `map`, `filter`, brackets, `count`, `capacity`. Capacity grows geometrically from four. Clear retains capacity. |
| `Stack<T>` | `push`, `pop`, `peek`, `contains`, `remove`, `clear`, `count`. Iteration starts at the top. |
| `Queue<T>` | `enqueue`, `dequeue`, `peek`, `contains`, `remove`, `clear`, `count`. A growing circular buffer gives amortized constant-time enqueue and constant-time dequeue. |
| `Dictionary<K, V>` | `add`, `remove`, `containsKey`, `contains`, `keys`, `values`, `clear`, `count`, brackets. Assignment inserts or replaces. Remove returns whether a key existed. Iteration yields keys in insertion order. |

All four create shallow snapshots for iteration, with linear time and storage. Later collection changes do not change the sequence. Referenced objects remain shared. Removal and clear release obsolete references. Invalid indices, empty pop, peek or dequeue, duplicate dictionary add and missing dictionary reads report runtime errors.

The dictionary uses parallel lists and linear key search. It uses CODE equality, including string content, object identity across superclass views, array identity and ordinary numeric comparison. Floating-point NaN does not compare equal to itself. See [the example](examples/Collections.code).

## Enumerations and switch

```code
enum GameState { Menu, Playing = 4, Paused, GameOver }
let state = GameState.Playing;
switch (state) {
    case GameState.Menu, GameState.Paused: Terminal.sendLine("Waiting");
    case GameState.Playing: Terminal.sendLine("Playing");
    default: Terminal.sendLine("Finished");
}
```

An enum is a distinct signed 32-bit type. Numbering starts at zero and increments after each implicit or explicit integer value. Use `(int)state` and `(GameState)4` for explicit conversions. Integer conversion to an enum permits unnamed values. Enum members are qualified and checked at compile time.

Switch evaluates an int, long, enum or string once. Use comma-separated labels or adjacent empty case labels to share a body. Labels must be compatible constants. Duplicate values and multiple defaults are errors. Each body exits automatically. A trailing break is optional. Explicit fallthrough is unsupported.

## Exceptions

```code
class BadInput : Exception {
    BadInput(string description) : Exception(description) {}
}
void validate(string value) {
    if (value.trim() == "") { throw new BadInput("Missing value"); }
}
try { validate(""); }
catch (BadInput problem) { Terminal.sendLine(problem.message); }
catch (Exception other) { throw; }
finally { Terminal.sendLine("Finished validation"); }
```

A try block requires one or more catches, a finally block, or both. Throw an instance with a unique conversion to `Exceptions.Exception`. The standard library defines the hierarchy and exposes the inherited string fields `message` and `location`. Catch clauses match the dynamic type in source order, including inherited bases. A broader catch before a subsumed catch is an error. Only the selected handler runs. Its binding is local to the catch. A bare `throw;` inside a catch propagates the original object and location even if the binding changed. An exception raised by a handler continues outward.

Finally runs once on fallthrough, return, loop transfer out of the region and exception propagation. A return expression is evaluated before cleanup. A new exception or return from finally supersedes the suspended transfer. Fatal runtime termination and explicit process exit bypass this mechanism.

CODE emits LLVM branches for exceptional control flow. A pending reference owns the exception until the caller or handler takes it. Each exceptional edge releases live locals and intermediate references, including unfinished arrays and constructor receivers. The native entry point reports an uncaught exception's concrete type, message and source position to stderr, then exits with code 1. Each concurrent entry has a thread-local pending slot. Rethrowing a shared failure preserves its original location. Foreign exceptions, signals and invalid native pointers cannot be caught. The default exception classes are required for try and throw.

| Failure | Catch type |
| --- | --- |
| Invalid array, list or substring range | `IndexOutOfBoundsException` |
| Null receiver, array or checked pointer | `NullReferenceException` |
| Integer division or remainder by zero | `DivideByZeroException` |
| Signed quotient overflow or empty stack/queue read | `InvalidOperationException` |
| Negative array length, duplicate dictionary key or invalid API argument | `InvalidArgumentException` |
| Missing dictionary key | `KeyNotFoundException` |
| Missing file | `FileNotFoundException`, derived from `IOException` |
| Other file, directory or platform I/O failure | `IOException` |

The compiler preserves the original detailed fatal diagnostic path when no throw or handler is reachable. Allocation failure always uses this path.

## Function values

```code
int add(int x, int y) { return x + y; }
(int) -> int accumulator(int total) {
    return (int n) => { total += n; return total; };
}
(int, int) -> int op = add;
let count = accumulator(op(2, 3));
let result = count(4);
```

A signature lists parameter types and a result, for example `(string) -> void` or `() -> bool`. It can type a local, field, parameter or return value. An unambiguous function name creates a reference. A typed callback variable or a uniquely determined callback parameter can disambiguate an overload by exact signature. An instance method reference evaluates and retains its receiver once and preserves dispatch. Calling the value checks arity and parameter conversions. Resolve overloaded functions with a typed lambda such as `(int n) => overloaded(n)`. Generic functions must be called inside a wrapper when a concrete reference is needed.

Lambda parameters require explicit types. Expression bodies return the expression result. A block infers its result from the first return or defaults to void, with ordinary return checking on other paths. Lexical captures use shared, mutable, reference-counted storage, so writes are visible through other closures after the declaring frame returns. Bound methods and closures participate in the usual strong-reference cycles. Explicitly break cycles, for example by clearing a callback field. Managed function values use CODE’s object ABI. Register them with `nativeCallback` before passing them to C.

## Phase 8 native interop

Hosted CODE targets little-endian Windows x64, Linux x86-64 and Linux AArch64. Fixed-width integers have the sizes listed in [Types and execution](#types-and-execution). The default alignment is the width in bytes, including 8 for pointers and 1 for bool. A bool occupies one byte in memory and maps to C `_Bool`. Use int for a Win32 BOOL. C long is 32 bits on Windows and 64 bits on Linux. CODE long is always 64 bits. Signedness selects extension, division, remainder, comparison and formatting. Integer overflow wraps at the operation's width except for the existing checked division failures. A byte is numeric in Phase 8. Cast with `(char)value` for the previous character display.

### Addresses and layouts

```code
native struct Point { int x; int y; }
native struct Packet { byte tag; Point position; ushort readings[4]; Pointer<Point> link; }
native(1) struct Wire { byte tag; uint length; }

Packet packet;
packet.position.x = 7;
packet.readings[2] = 9;
Pointer<int> address = @packet.position.x;
Pointer<Pointer<int>> output = @address;
output.value.value = 100;
let copy = packet;
Terminal.sendLine(offsetof(Packet, readings));
```

Native declarations use their enclosing namespace. Ordinary CODE classes and structs retain reference semantics. Native structs are values. Assignment and parameter passing copy the bytes, including any pointer values. Native locals without an initializer are zero initialized. Use `new Point { x = 3, y = 4 }` for named initialization. Native records contain fields only. Managed strings, arrays, objects and ordinary function references are forbidden. A positive literal after a field name declares inline storage. Inline arrays have no count header or runtime bounds checks. Recursive layouts require pointer indirection.

Fields follow declaration order with natural target alignment. The optional pack maximum in `native(N) struct` is 1, 2, 4 or 8. The default is 8. Each offset rounds up to the smaller of the pack and field alignment. Final size rounds up to the largest effective alignment. Inline arrays repeat the entire element layout. The compiler limits individual native layouts to 1 MiB. Large stack frames may exceed the Windows toolchain's stack-probe support. Use native allocations for large buffers. The expressions `sizeof(T)`, `alignof(T)` and `offsetof(T, field)` produce int constants in bytes.

Both `Pointer` and `Pointer<T>` are primitive machine addresses with no allocation, wrapper or reference count. T must have unmanaged storage. Use `@local`, `@record.field` or `@p[i]` to obtain an address. Assigning `p = @other` changes the address. Assigning `p.value = other` writes the referenced storage. Access native fields through `p.value.field`. The expression `p[i]` denotes `(p + i).value`.

Integer offsets, increments and decrements scale by the element size for typed pointers and by one byte for untyped addresses. Subtracting same-type pointers gives an nint distance in those units. Compare same-type addresses or null. An untyped address requires an explicit cast such as `(Pointer<byte>)raw` before indexing or reading or writing a value. Multiplication and the `&` type intersection keep their existing meanings.

Only uncaptured native stack locals, their native fields and native memory are addressable. Taking addresses into managed arrays, objects, strings or captured cells is rejected. A stack address borrows the current frame. Direct returns, captures and common stores of tracked stack aliases are rejected. The compiler cannot track all paths through foreign calls, casts, other functions or native memory. Never retain a local address beyond its call frame. For longer lifetimes use an explicitly owned `NativeMemory` buffer. Only dereference live, correctly sized storage. Pointer arithmetic, indexing, casts and native calls are unsafe. Null checks do not detect arbitrary invalid addresses, bounds violations or use after free.

### Native unions and bitfields

```code
native union Number { uint bits; float value; }
native struct Flags { uint mode : 3; int delta : 5; uint category : 12; }
let word = new Number { bits = 1065353216u };
let flags = new Flags { mode = 3u, delta = -6 };
flags.category = 12u;
```

Native unions overlay their alternatives at offset zero. Size rounds the
largest member up to the effective alignment. A named initializer may
select one alternative. Reading another alternative interprets the same
storage, so word.value above equals 1.0f. A union can hold other native
records, pointers and inline arrays. Native(N) packing also applies to unions.

A named bitfield uses an integer storage type from byte or sbyte through
ulong, including nint and nuint. Width must be a positive integer no larger
than the storage width. Fields fill from the low bit on supported targets.
Microsoft layout reserves full storage units and starts a new one when
width overflows the unit or storage size changes. Linux uses the next
available bits within a naturally aligned unit. Explicit packing permits
crossing those boundaries. Ordinary Linux fields can use remaining whole
bytes. Reads extend according to signedness. Stores mask to the width
and preserve adjacent bits. Updates are non-atomic. Address-of, ref,
offsetof and direct assembly operands require addressable storage and
reject bitfields. Unnamed and zero-width separators are unsupported.

### C variadic imports

```code
extern "msvcrt.dll" "libc.so.6" cdecl "printf" int print(string format, ...);
print("%d %.2f\n", (short)9, 2.25f);
```

Use at least one fixed argument. The trailing arguments promote float to
double and bool, char and 8/16-bit integers to int. Other native scalars,
enums, native function pointers and addresses retain their ABI representation.
Strings pass a borrowed UTF-8 address valid for the call. The caller must
match the format and types. LLVM lowers an explicit variadic call for the
target ABI. CODE variadic bodies, aggregate variadic signatures, managed
objects and array arguments are rejected. Use fixed signatures for native
record calls. AAPCS64 uses SIMD registers for homogeneous aggregates of
up to four floats or doubles, general registers for other values up to
16 bytes, and indirect storage for larger composites.

### Static and dynamic symbols

```code
extern "probe.dll" "libprobe.so" cdecl "translate" Point movePoint(Point value, int delta);
extern "probe.dll" "libprobe.so" cdecl "output" void writeResult(Pointer<int> value, Pointer<Pointer<int>> address);
extern "probe.dll" "libprobe.so" & "exported_count" Pointer<int> countAddress();
```

The `&` declaration is a parameterless accessor for an exported data address. Its result must be a typed pointer. Multiple namespaces may bind the same library and compatible export. The compiler checks the declaration and all CODE call sites. The programmer must match the real native export, including signedness, encoding, packing and lifetime. Use [codec bind](docs/native.md) to generate declarations from C headers or Win32 metadata. Static imports support fixed-arity scalar calls and native record values. Windows passes 1, 2, 4 and 8 byte records as integers and uses indirect copies and hidden result buffers otherwise. System V uses up to two eight-byte register groups classified as integer or SSE, falling back to memory for larger or unaligned records and arguments without sufficient registers.

A native signature is written `native cdecl (int, int) -> int`. Windows also accepts stdcall and win64. A generic constraint `T: native` selects native function signatures. Dynamic functions and callback signatures support scalar types, enums and pointers. Use typed pointers for aggregate parameters and results in these signatures. Managed references and by-value records there produce compile-time errors. Variadic callbacks, vector types, C++ object ABIs and decorated export names are unsupported. Use a fixed-signature C wrapper for these interfaces.

```code
let library = NativeLibrary.open("probe.dll");
try {
    let twice = library.getFunction<native cdecl (int) -> int>("twice");
    Terminal.sendLine(twice(21));
    let count = (Pointer<int>)library.getData("exported_count");
    Terminal.sendLine(count.value);
} finally { library.close(); }
```

The inferred type of a loaded function is a counted `NativeLibrary.NativeProcedure<T>`. A callable wrapper supplies `nativeTarget()` returning a typed native address. CODE resolves this target immediately before the indirect call, after evaluating arguments. The library wrapper retains the library object and checks the handle on every call. Explicit close invalidates every wrapper sharing that handle. Raw addresses obtained by hand have no lifetime guard.

### Callbacks and exceptions

```code
extern "probe.dll" "libprobe.so" cdecl "remember" void remember(native cdecl (int) -> int callback);
int total = 0;
let callback = nativeCallback<native cdecl (int) -> int>((int n) => { total += n; return total; });
try {
    remember(callback);
    // Call native code that uses the callback here.
} finally {
    remember(null);
    releaseCallback(callback);
}
```

Registration accepts an exactly compatible namespace function, bound method or closure. A generated C ABI entry point holds a strong reference to the CODE function until release. Each signature has 32 concurrent registrations. Exhaustion and invalid release signal InvalidNativeOperation when exception handling is active. Unregister with the foreign library before release. Release once, even if the pointer was copied. Never call a released address, which may be reused. Foreign OS threads attach automatically at the outermost callback and detach before returning. The host must finish all callbacks before releasing the registration, unloading its library or exiting the process.

A throwing callback returns zero or void to the native caller. Further callback invocations while an exception is pending also return zero or void. On an attached CODE thread the surrounding native call checks the pending exception on return. A fresh foreign entry has no surrounding CODE call. It releases any uncaught exception on detach. Catch exceptions in the callback to return a distinct error code or report details. No exception unwinds through C. A native crash, ABI mismatch, thread violation or corrupt memory cannot reliably be translated to a CODE exception.

### Project references

```json
{
  "outputName": "Demo",
  "entryPoint": "Freeball",
  "references": [
    { "sources": ["../bindings"], "searchPaths": ["../native"] },
    { "target": "linux-x64", "libraries": ["libprobe.so"], "deploy": ["libprobe.so"] },
    { "target": "win-x64", "libraries": ["probe.dll"], "deploy": ["probe.dll"] }
  ]
}
```

Reference paths resolve from the manifest. Omit target to apply a group on all targets. Sources accept CODE files or directories, using normal declaration discovery. Search paths resolve native dependencies. Libraries list actual dependency filenames. Linux passes library names to the linker. Windows generates import libraries for reachable extern declarations. Use `linkInputs` for additional explicit object or archive paths. Only files named in `deploy` are copied beside the executable. Linux deployment adds an executable-relative loader search path. Declare only application-owned libraries for deployment. No packages are downloaded.

Binding and layout errors use compiler diagnostics. Explicit dependencies are checked for existence, and DLL and shared-object headers for target architecture. Remaining linker errors include the tool's diagnostic. Static loader failures may precede CODE startup. Runtime library, export, operation and allocation failures use the [native library exceptions](StandardLibrary/README.md#native-interop).

## Concurrency

Phase 9 keeps the thread, pool, task and synchronization APIs in the [CODE library](StandardLibrary/README.md#threading). There is no lock keyword, forced termination or async/await syntax.

### Ownership and publication

Each heap allocation has one aligned 64-bit count. All inheritance views retain and release the same allocation root. LLVM uses monotonic atomic increments and acquire-release decrements. Only the decrement observing a previous count of one runs destruction. Literal strings keep the immortal sentinel. The same rules apply to ordinary structs, arrays, collection backing storage, typed callback environments, captured cells and bound receivers.

Retaining requires an existing live reference. A thread must synchronize access to any variable that another thread might rebind, even when that variable holds a managed reference. For example, protect both reading and replacing a shared object field with the same mutex. A load followed by a retain cannot on its own prevent another worker from destroying the old referent between those two operations. Synchronize conflicting ordinary memory accesses, including closure captures. Do not mix atomic and ordinary accesses to the same concurrently accessed location. Break strong cycles explicitly and keep borrowed native memory alive through every worker access.

Initialization before start is visible to the worker. A successful join observes the completed work. Mutex unlock publishes to the next lock. A task writes its result or exception before signaling completion. Synchronization establishes visibility for data protected by that protocol. Scheduling order, fairness and the order of concurrent Terminal output are unspecified.

### Atomic instructions

The following operations accept writable, naturally aligned native integer storage passed by ref. Supported types are char, byte, sbyte, short, ushort, int, uint, long, ulong, nint and nuint. Managed values, bool, floating point, enums, pointers and aggregates are unsupported atomic operands. Address checks reject misaligned storage before executing the instruction. Packed fields may be misaligned. The programmer must still supply live memory. Arithmetic wraps at the declared width.

| Operation | Result |
| --- | --- |
| `atomicLoad(ref x)` | Current value |
| `atomicStore(ref x, next)` | Void |
| `atomicExchange(ref x, next)` | Previous value |
| `atomicCompareExchange(ref x, expected, next)` | Observed previous value, replacing it only on equality |
| `atomicIncrement(ref x)`, `atomicDecrement(ref x)` | Updated value |
| `atomicAdd(ref x, delta)`, `atomicSubtract(ref x, delta)` | Updated value |
| `atomicFence()` | Void |

An optional final constant selects the order. The default is `MemoryOrder.Sequential` (0, LLVM seq_cst). `Relaxed` (1, monotonic) only provides atomicity and per-location ordering. `Acquire` (2) orders following accesses after the operation. `Release` (3) publishes preceding accesses. `AcquireRelease` (4) combines both. Acquire and release synchronize through the same atomic publication. Use the numeric codes without the standard library.

Loads permit sequential, relaxed and acquire. Stores permit sequential, relaxed and release. Read-modify-write operations permit all five. Compare-exchange uses the same failure order except that release becomes relaxed and acquire-release becomes acquire. Fences permit all except relaxed. Unsupported orders and nonconstant orders are compilation errors.

```code
int ready = 0;
atomicStore(ref ready, 1, MemoryOrder.Release);
let published = atomicLoad(ref ready, MemoryOrder.Acquire);
```

### Runtime entries

Process startup establishes a TLS key for programs with worker or native callback entry points. The outer entry installs a stack-owned frame with an exception slot and diagnostic caller location. Synchronous reentry reuses this frame. Fresh foreign entries detach on both success and failure. A program with only the main entry uses a single frame without TLS imports. Process arguments are initialized once before application code. The callback registry is shared by design. Registration claims a slot atomically and invocation retains its callable while synchronized with removal. The slot gate is released before running user code. Each invocation and each worker owns a reference through completion.

A Thread captures exceptions before returning through the native ABI. Joining closes the native resource before rethrowing. Tasks capture failures individually, leaving their worker available for subsequent jobs. No CODE exception crosses an unmanaged stack frame. The runtime cannot recover from native memory corruption or OS faults.

### Freestanding boundary

| Layer | Current implementation | Required replacement for a new host |
| --- | --- | --- |
| CPU operations | Atomics.cs and Lifetime.cs lower to LLVM atomic instructions | Target instruction selection and alignment guarantees |
| Scheduling and TLS | ThreadRuntime.cs adapts CreateThread and Windows TLS or pthread_create and pthread keys | Entry trampoline, per-thread storage, thread creation and ABI |
| Synchronization and clocks | Threads.windows.code uses wait-by-address and kernel handles. Threads.linux.code uses architecture-specific private futex operations, clock_gettime and pthread_join | Park-if-equal, wake, monotonic time, thread IDs, sleep, yield, join and CPU count |
| Allocation and strings | Hosted malloc/free, C byte operations, number formatting, locales and parsing | Allocator, byte helpers, text and numeric routines |
| Startup and shutdown | Native.cs links a hosted executable. LLVM.cs supplies main. Diagnostics.cs, Unwind.cs and the platform library use CRT streams, exit, abort and OS facilities | Entry point, image layout, arguments, error sink, panic and termination policy |

Raw atomics on aligned locals lower directly without imports or runtime initialization. Dynamic safety checks can still require diagnostic support. The standard library's managed wrappers require allocation. Only the trusted ThreadHost library adapter may borrow ref int wait words for the duration of a native wait or wake. User native declarations continue to require explicit pointers.

## Standalone targets

The target descriptor selects architecture, operating environment, ABI, runtime profile, image format and libraries separately. Explicit `--target` wins over project `target`, which defaults to the compiler host. This applies to single files, source lists, project builds, rebuilds and each project in a solution. For solutions, `-o` and `--boot-dir` select the startup project's destination. `run` rejects non-host targets before launching. Without an explicit output path the CLI replaces the first input extension. Projects write to `bin/<target>/<outputName>` with the target extension.

| Target | ABI and triple | Artifact |
| --- | --- | --- |
| win-x64 | Microsoft x64, `x86_64-pc-windows-msvc` | Hosted PE .exe |
| linux-x64 | System V, `x86_64-pc-linux-gnu` | Hosted ELF executable |
| linux-arm64 | AAPCS64, `aarch64-unknown-linux-gnu` | Hosted little-endian ELF64, machine 183 |
| uefi-x64 | Microsoft x64, `x86_64-unknown-windows-msvc` | PE32+ .efi, subsystem 10 |
| freestanding-x64 | System V, `x86_64-unknown-none-elf` | ELF64 ET_REL .o or ET_EXEC .elf, machine 62 |

The Windows-compatible LLVM triple supplies COFF and the firmware ABI. It does not select Windows services. Firmware functions use `native win64` for EFIAPI. LLVM supplies 16-byte stack alignment and outgoing argument space. Both standalone profiles disable the red zone and omit the hosted main, process arguments, TLS setup, managed ownership helpers and exception machinery. Invalid checked operations such as division by zero, null dereference and unaligned atomic access trap directly. Other invalid raw memory accesses remain unsafe.

### Profile and memory

Use functions, native scalars, enums, native records and inline arrays, local values, branches, loops, ref parameters, address-of, pointer arithmetic and indexing, explicit numeric and address casts, static data and [atomic instructions](#atomic-instructions). An exactly typed native function pointer may be initialized from a matching named function. A protocol function pointer in a record may be invoked directly. Pass aggregates by pointer at external ABI boundaries.

Static strings and raw DATA text are pointers to immutable NUL-terminated UTF-8 in the image, with no count prefix. They remain live while the image is loaded. Indexing reads bytes without bounds checks. Local native records and inline storage have automatic lifetime. The caller owns any memory provided through a native pointer. Never retain the address of a dead stack frame.

Hosted extern imports, managed classes and ordinary structs, managed arrays and collections, managed callbacks and closures, exceptions, formatted or dynamically allocated strings, hosted I/O, threading, process and DLL APIs are unavailable. These checks cover declarations and bodies even when ordinary functions are unreachable. Use literal constants, native structs, firmware services or explicitly supplied function pointers instead. There is no automatic heap. The compiler rejects unavailable runtime dependencies. Large stack frames or aggregate copies can require unsupported stack probes or memory helpers. Use smaller records or caller-supplied buffers if a dependency is diagnosed.

### Entry and linking

UEFI defaults to `nuint efiMain(Pointer imageHandle, Pointer systemTable)`. A project may set `entryPoint` to a different unique function of exactly that signature, including a qualified name. The return value is EFI_STATUS. The hosted mode names Standard and Freeball are ignored on standalone profiles. No top-level statements are accepted. The compiler links with LLD using the EFI subsystem and no default libraries. A retained entry address provides a base relocation. Validation checks AMD64, PE32+, an executable entry section, base relocations and absence of normal, delayed, TLS, CLR and import address directories. `bootDirectory` is project-relative. `--boot-dir` resolves from the working directory and overrides it. Only UEFI stages `EFI/BOOT/BOOTX64.EFI`.

Freestanding Object modules require no entry. By default each non-private, unambiguous application function becomes an external symbol. An explicit `exports` array selects functions, literal def constants and raw DATA by name. Names resolve in the default namespace unless qualified. The emitted symbol uses the short name, which must be unique. Static text exports are byte arrays including the terminator. A custom entry is also retained. Internal dependencies follow normal reachability. EFI retention does not imply a Windows DLL export table.

```json
{
  "target": "freestanding-x64",
  "outputName": "KernelPart",
  "outputType": "Object",
  "exports": ["update", "Bias", "label"],
  "references": [
    { "target": "freestanding-x64", "sources": ["../native/shared.code"], "linkInputs": ["../native/support.o"] }
  ]
}
```

Use project reference groups to supply target-specific CODE sources and explicit native inputs. UEFI passes native objects to lld-link. Freestanding output uses ld.lld -r when additional objects are supplied. The default single ELF object needs no linker. No implicit CRT or OS libraries are added. Dynamic library references, deployment groups, ELF dynamic or TLS sections and unresolved dependencies are rejected. Object modules defer final placement and startup to a downstream linker. See [remaining systems work](ROADMAP.md#future-platform-work).

## Kernel output

The `freestanding-x64` target preserves relocatable Object output and direct source compilation. A project can instead request a statically linked kernel.

```json
{
  "target": "freestanding-x64",
  "outputType": "Kernel",
  "outputName": "kernel.elf",
  "entryPoint": "kernelMain",
  "loadAddress": 33554432,
  "optimize": true
}
```

The default load address is 32 MiB. Set a numeric byte address aligned to 4096 in [1 MiB, 4 GiB). The complete image must fit below 4 GiB. The entry defaults to kernelMain and must be a unique function with signature `void kernelMain(Pointer<Kernel.BootInfo> boot)` or the configured equivalent. Additional roots use exports. The output filename gets an .elf suffix unless already present. The System V ABI and disabled red zone apply throughout. No CRT, TLS, dynamic loader, unresolved symbols or runtime relocations are supported.

The compiler supplies a controlled LLD script. A stripped little-endian ELF64 ET_EXEC (machine 62) has exactly two PT_LOAD headers at offset 64, RX code and constants followed immediately on the next page boundary by RW initialized data and zero-fill storage. Physical and virtual addresses agree. The entry must be in the file-backed executable region. Segment offsets are page aligned, ordered, non-overlapping and bounded. The section table ends the file and contains only the null entry, PROGBITS, NOBITS and string tables. Both file and mapped image are limited to 64 MiB. This deliberately narrow profile excludes arbitrary third-party ELF programs.

The CODE loader checks the layout before requesting AllocateAddress. If the span is occupied, rebuild with a different loadAddress. The loader never applies a relocation. It copies each segment and zeros the memory tail, captures a persistent [boot record](StandardLibrary/README.md#kernel-boot-protocol), exits Boot Services and uses [ENTERKERNEL](docs/BDSM-x86.md#uefi-kernel-transfer) to transfer to the new stack. The ELF is a trusted payload. Format validation does not authenticate it.

## USB deployment

`-bootusb F`, `-bootusb f:` and `-bootusb F:\` select the same volume. Use once with a source build or a single project build or rebuild targeting `uefi-x64`. Solutions and other commands are rejected. Only the Windows host implements physical deployment. The options are CLI-only and cannot be enabled by a project. The [workflow](README.md#phase-92-bootable-usb-deployment) requires an interactive administrator console for storage inventory and cache flushing.

The Windows provider resolves the letter to a local partition, volume GUID and USB physical disk. It requires a unique disk identifier, serial, hardware identity and connection timestamp. It checks all partitions and rejects system, boot, recovery, paging, hidden, offline, unknown or ambiguous storage. Only GPT basic data and ordinary MBR FAT/data types are supported. Unpartitioned drives, special layouts, inaccessible volumes, read-only destinations and unsupported devices fail closed. Compiler, project, source, link input, staging, temporary and output drives are protected across the physical disk. Use local paths without links or mounted folders for these files.

After preflight, normal compilation, linking and image validation must succeed. The CLI prints the device and planned changes, then requires the exact drive letter without punctuation, ignoring case. There is no unattended override. It repeats identity and protection checks before mutation. Never unplug the device while deployment is running.

- The default erases the selected partition and formats FAT32 with label CODEBOOT. The supported formatting range is 512 MiB to 30 GiB. For larger partitions the confirmation covers deletion of that partition and recreation of a 30 GiB partition at its original offset. No whole-disk reset, fallback filesystem or legacy boot code is used.
- `-noformat` requires FAT32 on GPT basic data or an MBR FAT32 partition (0x0B or 0x0C). It never changes partition layout or filesystem. Only the selected payloads and missing parent directories are installed.
- `-bootlabel NAME` explicitly sets the volume label in either mode. CODE accepts 1–11 ASCII letters, digits, underscores, hyphens and internal spaces, excluding a leading hyphen. Labels are uppercased. Without this option an update preserves the label.

`-bootkernel PATH` adds one validated ELF kernel to a UEFI USB build. The kernel source drive is protected. The CLI lists both files and SHA-256 hashes before confirmation. It stages, flushes and verifies both temporary files before replacing `EFI\BOOT\BOOTX64.EFI` then `ChopOS\kernel.elf`. It validates and hashes each destination and flushes the volume. Replacements are individually committed. If the second fails, the error lists the files already replaced. Repair the pair before booting. Without this option EFI-only behavior is unchanged.

The compiler uses the volume GUID path to stage the image alongside `EFI\BOOT\BOOTX64.EFI`. It verifies SHA-256 and the native EFI headers before replacement and again at the destination, then flushes the Windows volume cache. Allow free space for the complete new file beside the old one. Failures return nonzero. There is no rollback of partition or label changes. No deployment dependencies enter the EFI application. Boot preparation does not sign the image or change firmware settings.

## Inline BDSM

A statement may consist of a line containing `<<BDSM`, one or more x64 instructions and a line containing `<<EOF`. Both markers allow indentation. The block consumes whole lines, like inline DATA. Normal CODE parsing resumes on the following line. Use inside a function, method or Freeball scope. Local labels are confined to their block. See the [instruction and operand specification](docs/BDSM-x86.md) for widths, clobbers, privileges and unsupported operations.

```text
int result = 0;
<<BDSM
MOVE EAX, 42
MOVE result, EAX
<<EOF
Terminal.sendLine(result);
```

The same operand syntax applies on all four x64 targets. The compiler binds storage by name, validates each instruction and emits one LLVM inline assembly operation per block. No processor state is promised between blocks. The [X64 library](StandardLibrary/README.md#x64-hardware) wraps common operations in CODE. Files ending in `.x64.code` in the standard library apply to the four x64 targets. The `.arm64.code` suffix selects Linux ARM64. ARM64 rejects BDSM-86/64 blocks. Files ending in `.kernel.code` apply to UEFI and freestanding builds. The `.uefi.code` suffix remains firmware-only. Unused functions are pruned.

## Volatile memory

Prefix a typed pointer dereference or indexed native scalar with `volatile`. It qualifies the individual access. For example, given a valid `Pointer<uint> device` the following reads and writes 32 bits.

```text
uint value = volatile device.value;
volatile device[1] = value;
```

LLVM emits a volatile load or store at the native scalar width. A compound assignment performs a read followed by a separate write. Record and whole-buffer accesses are rejected. The caller must provide a valid, correctly mapped device address, required alignment and supported access width.

| Mechanism | Guarantee or responsibility |
| --- | --- |
| Volatile access | Preserves individual observable accesses. Ordinary memory can still be reordered around them. |
| [Atomic operations](#atomic-instructions) | Provide indivisible operations with the selected memory order for suitable shared memory. Volatile alone gives no thread safety. |
| Compiler memory barrier | An inline BDSM memory clobber prevents compiler assumptions about memory across the block. It emits no hardware fence by itself. |
| CPU fence | LFENCE, SFENCE and MFENCE impose processor-specific ordering on loads, stores or both. |
| Device protocol | The driver must choose the memory type, ordering, access width, readbacks and completion checks required by the device. |

## Firmware handoff

Before leaving firmware, obtain a supported directly mapped GOP surface and reserve persistent storage for the [versioned boot information and final memory map](StandardLibrary/README.md#graphics-and-handoff). Successful ExitBootServices ends the lifetime of Boot Services and console protocols. Enter an independent kernel without returning to firmware. Phase 9.3 keeps the EFI image, active stack, map and boot data intact. Phase 9.4 adds the separate loader and physical allocator. It retains the active page tables and keeps interrupts disabled.
