# CODE language specification · Phase 7.1

[Code.g4](CODE.CLI/Compiler/Code.g4) defines the executable subset. See [ROADMAP.md](ROADMAP.md) for planned features.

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

An instance member always needs a receiver. Global fields require a global class. Namespace functions may overload by parameter types, including global overloads in separate namespaces. Duplicate global signatures and conflicting global names are errors. An accessible signature cannot expose a less accessible class through its parameters, result or fields. A global declaration has project scope only. External library export rules remain pending.

`struct Point { int x; int y; }` declares `global global class Point` in the reserved `struct` namespace. Both `Point` and `struct.Point` refer to the same class. Instances have normal reference identity and ownership. Data-only use is a convention.

### Semantic aliases

```code
def Shapes as Geometry;
def Circle as Shapes.Circle;
def Print as Terminal.sendLine;
def Mobile as Walker & Talker;
def greeting as "Hello";
```

These examples assume the named targets exist. A `def` binds a symbol, type expression or literal in its declaration scope. Forward references and alias chains are supported. Using an alias checks access to both the alias and its target. A method alias retains the receiver requirement. Aliases can be declared in namespaces, classes and local blocks. Block aliases are lexical, including before their declaration. Use `global def` at namespace scope for a project-wide alias. Duplicate definitions, invalid targets, cycles and ambiguous names are errors. Literal aliases use ordinary literal rules and require no runtime slot.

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

Class locals, arguments, results and fields carry strong references. Assignment shares an instance. Rebinding a parameter changes the local binding, while mutation through it affects the caller's instance. Equality compares identity. References to different branches compare equal when they belong to the same complete allocation. Assignment accepts the same class, a unique superclass conversion or null. Untyped `let p = null;` still infers ptr. Use `Counter p = null;` for a nullable Counter. Null member access reports a runtime error.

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

LLVM lays out one allocation with an eight-byte reference count followed by the complete object. Each branch contains a root pointer, a dispatch table pointer, an unpacked payload in field order and inline direct superclass branches. LLVM computes sizes and aligned offsets with typed getelementptr. Empty payloads use one byte. Aliases add no storage. These layouts are private to the compiler.

Each reachable implementation is emitted once. Per-path table entries supply a function and receiver offset from the root. Reachability includes virtual targets for classes allocated by reachable code. Every branch retains and releases the same root. At zero references the concrete destructor releases fields in reverse declaration order, then visits branches in reverse construction order and frees the allocation once.

## Types and execution

| CODE | LLVM x64 | Meaning |
|---|---|---|
| void | void | No return value |
| bool | i1 | true or false |
| char, byte | i8 | Unsigned byte. Both names denote the same type. |
| int | i32 | Signed 32-bit integer |
| long | i64 | Signed 64-bit integer |
| float | float | IEEE binary32 |
| double | double | IEEE binary64 |
| string | ptr | Immutable NUL-terminated byte string |
| ptr | ptr | Unsafe native byte pointer, including null |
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

Decimal integers default to int or long by range. Use L for long and f or F for float. Decimal fractions default to double. Single quotes denote a byte character. Operators in descending precedence are parentheses and calls, unary minus and !, then `* / %`, then `+ -`, then `< <= > >=`, then `== !=`. Numeric operands promote to at least int and the wider type in the table. Widening is implicit. Numeric conversions such as `int(x)` allow explicit narrowing. Integer division truncates toward zero. Remainder requires integers. Integer add, subtract and multiply wrap. Integer division and remainder check for zero divisors and signed overflow. Out-of-range floating-to-integer conversions remain unchecked. Boolean and pointer equality are supported.

### Control flow and updates

Loops use `while (condition) { ... }`, `do { ... } while (condition);` or `for (initializer; condition; update) { ... }`. Each for clause may be omitted. The default condition is true. The initializer may declare a loop-local variable. Break exits the innermost loop. Continue jumps to the update in a for loop and to the condition in while and do/while loops. Both statements require an enclosing loop.

Boolean `&&` and `||` short-circuit. They bind below equality, with `&&` tighter than `||`. Prefix and postfix `++` and `--` update numeric storage and produce the new and old value respectively. Compound assignment statements support `+=`, `-=`, `*=`, `/=` and `%=` using normal binary typing and assignment checks. String `+=` concatenates. The target address is evaluated once, before the right-hand expression.

## Primitive formatting

```code
enum State { Ready, Running }
let number = 42;
string text = number.toString();
Terminal.sendLine("Count: " + number);
Terminal.sendLine(State.Ready);
Terminal.sendLine(true);
```

The zero-argument method `toString()` returns a string. The compiler uses the same operation for a non-string operand of binary `+` when the other operand is a string. Both operand orders work. Evaluation proceeds left to right, once per operand. Two numbers still add, so `1 + 2 + "!"` yields `"3!"` and `"!" + 1 + 2` yields `"!12"`. Assignments, returns and ordinary argument binding still require compatible types. Both `string text = 42;` and `int number = "42";` are errors.

| Input | Text |
| --- | --- |
| bool | `true` or `false` |
| char (also byte) | UTF-8 encoding of the corresponding code point U+0001 through U+00FF. Zero produces the two printable characters `\0` because embedded NUL is unsupported. |
| int, long | Signed decimal digits without grouping or suffix |
| float, double | General decimal format with 7 and 15 significant digits respectively, omitting insignificant trailing zeros. Scientific notation uses lowercase `e`, a sign and at least two exponent digits. Special values print as `NaN`, `Infinity` or `-Infinity`. |
| string | The original string |
| enumeration | First declared member name for the value, or signed decimal for an unnamed value |

Floating-point display uses nearest-even rounding at ties. Windows floating-point output uses the Universal CRT with standard rounding (Windows 10 version 2004 or newer). Formatting assumes the default C numeric locale and is intended for readable output. It does not guarantee exact binary round trips. A generic parameter constrained as `T: enum` accepts only concrete enumeration types. When a namespace function has both ordinary and generic overloads, an exact accessible ordinary signature takes precedence over inferred specialization. A declared callback signature can select an exact overload, including `list.forEach(Terminal.sendLine)`.

## Strings and ownership

Literals use UTF-8 bytes with a trailing zero. Supported escapes include `\\`, `\"`, `\n`, `\r` and `\t`. Strings cannot contain embedded NUL. Equality compares bytes. Literals have static storage and an immortal count. Concatenation and `string(p)` allocate immutable owned copies.

Arrays, objects and dynamic strings use non-atomic reference counting. A new allocation owns one reference. Reading a counted value retains it before the source can be released. Assignment transfers the evaluated reference and releases the previous destination, including for self-assignment. Calls borrow operands, with the callee retaining its parameter and receiver slots. Returning a reference transfers ownership to the caller before releasing the callee's locals. Discarded expressions, scope exit, loop transfers and early returns release owned references. At zero, a class-specific destructor releases counted fields recursively and frees storage. Allocation failure reports a runtime error.

Strong cycles cannot be collected automatically. Clear a link with `null` while the cycle is reachable. Very deep destruction chains can exhaust the native stack. There is no tracing collector, thread-safe ownership, user-defined finalization or cleanup guarantee on abnormal termination.

Adding an integer byte offset to a ptr produces another ptr. `p[i]` reads a byte as int. Pointer writes store the low eight bits. Strings support reads only. These operations have no bounds checks. `string(p)` requires a valid non-null pointer to terminated bytes. The compiler copies a borrowed, non-null external string result immediately, before releasing the arguments. External functions may borrow CODE string bytes only during a call. Raw pointers have no automatic ownership. External declarations cannot take or return class or array references. Use ptr for native allocations, copy text before releasing the underlying buffer and use the allocator's matching release routine. Native code must never free or mutate CODE-owned strings.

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

Paths resolve from the containing manifest. Project directories and additional directories are searched recursively for .code files. Exclusions are exact file paths. Omit target for the host default on Windows or Linux x64. Set linux-x64 for native Linux builds or win-x64 for Windows cross-compilation. Run requires a compatible host. Only Exe is implemented. Unknown JSON keys are rejected to avoid silently ignoring build settings.

## Native runtime diagnostics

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

An enum is a distinct signed 32-bit type. Numbering starts at zero and increments after each implicit or explicit integer value. Use `int(state)` and `GameState(4)` for explicit conversions. Integer conversion to an enum permits unnamed values. Enum members are qualified and checked at compile time.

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

CODE emits LLVM branches for exceptional control flow. A pending reference owns the exception until the caller or handler takes it. Each exceptional edge releases live locals and intermediate references, including unfinished arrays and constructor receivers. The native entry point reports an uncaught exception's concrete type, message and source position to stderr, then exits with code 1. The pending slot is process-global for the current single-threaded execution model. Foreign exceptions, signals and invalid native pointers cannot be caught. The default exception classes are required for try and throw.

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

Lambda parameters require explicit types. Expression bodies return the expression result. A block infers its result from the first return or defaults to void, with ordinary return checking on other paths. Lexical captures use shared, mutable, reference-counted storage, so writes are visible through other closures after the declaring frame returns. Bound methods and closures participate in the usual strong-reference cycles. Explicitly break cycles, for example by clearing a callback field. Function values use CODE's native object ABI and cannot be passed as raw C function pointers.
