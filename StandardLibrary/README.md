# CODE standard library

These CODE sources ship beside `codec`. The compiler binds the selected target's sources and follows reachable calls, including virtual methods and callbacks. A program using only `Terminal.sendLine` does not link filesystem or command-line imports. Use `--stdlib DIR` to replace the library. See [SPEC.md](../SPEC.md) for exception handling, ownership and foreign call rules.

## Terminal output and conversion

```code
let count = 42;
Terminal.send("Count: ");
Terminal.sendLine(count);
Terminal.sendLine(true);
Terminal.sendLine("Value: " + 3.14159);
string label = (string)count;
```

[Terminal.code](Terminal.code) defines overloads of `send` and `sendLine` for string, bool, char, byte, sbyte, short, ushort, int, uint, long, ulong, nint, nuint, float, double and enumerations. Both flush output. Only `sendLine` appends a newline. The overloads call the same [primitive formatter](../SPEC.md#primitive-formatting) used by string concatenation. Booleans are lowercase. Enums use the first declared name or the unnamed value's decimal digits. Floats and doubles display up to 7 and 15 significant digits respectively. Use `(int)ch` to print the numeric value of a character.

Use `(int)text` or `(double)text` to parse numbers. [Explicit casts](../SPEC.md#explicit-casts) require a complete input and use a decimal point regardless of locale. Catch `InvalidCastException` for invalid syntax or range. Use NativeString for encoding conversions and copies of native buffers.

Windows floating-point formatting uses the Universal CRT. Standard nearest-even rounding requires Windows 10 version 2004 or newer. Numeric output assumes the default C numeric locale.

Use `(string)value` when passing a primitive to a string-only API. The compiler rejects implicit assignments between numbers and strings. For an overloaded callback, supply a concrete signature such as `(int) -> void print = Terminal.sendLine;`.

## Text

CODE strings contain NUL-terminated UTF-8. Lengths and offsets count **bytes**, starting at zero. For example, `"café".length` is 5 and `"café".substring(3, 2)` is `"é"`. String indexing returns an unsigned byte as int and remains unchecked. Keep raw indices within the buffer.

| Member | Result |
| --- | --- |
| `length` | Byte count excluding the terminator |
| `substring(start, length)` | A copy of the byte range. Out-of-range indices raise IndexOutOfBoundsException. Cutting a code point raises InvalidArgumentException. |
| `contains(value)`, `startsWith(value)`, `endsWith(value)` | Case-sensitive byte comparisons. An empty value matches. |
| `indexOf(value)` | First byte offset, -1 if absent, 0 for an empty value |
| `replace(oldValue, newValue)` | All non-overlapping matches replaced from left to right |
| `split(delimiter)` | A string[] preserving empty fields, including trailing fields |
| `trim()` | Removes ASCII space and bytes 9 through 13 from both ends |
| `toUpper()`, `toLower()` | Converts ASCII letters and preserves all other UTF-8 bytes |

Empty delimiters and empty replacement search strings raise InvalidArgumentException. Comparisons do not normalize Unicode. Full Unicode case conversion and locale-aware trimming are unsupported. String members resolve to ordinary functions in [Strings.code](Strings.code).

## Files and paths

[Filesystem.code](Filesystem.code) owns the shared logic. [Linux](Platform.linux.code) uses glibc on x86-64. [Windows](Platform.windows.code) uses UTF-16 Win32 APIs and the wide-character C runtime on x64. File contents are read and written in binary mode, preserving newlines and any UTF-8 BOM. The library closes streams and directory handles on exceptional exits.

| API | Behavior |
| --- | --- |
| `File.exists(path)`, `Directory.exists(path)` | True for the corresponding kind of entry. Missing or inaccessible entries return false. |
| `File.readAllText(path)` | Reads NUL-free UTF-8. Malformed text raises IOException. |
| `File.readAllBytes(path)` | Returns byte[] with the entire content, including zeros. |
| `File.writeAllText(path, content)`, `File.appendText(path, content)` | Create as needed, then overwrite or append the string bytes. |
| `File.writeAllBytes(path, content)` | Overwrites with byte[] or int[] containing values from 0 to 255. |
| `File.delete(path)` | Removes a file. A missing file raises FileNotFoundException. |
| `File.copy(source, destination)` | Copies content in memory and overwrites the destination. |
| `File.move(source, destination)` | Native rename. Use a fresh destination for portability. Cross-volume moves can fail. |
| `Directory.create(path)`, `Directory.delete(path)` | Create missing parents, or remove one empty directory. |
| `Directory.getFiles(path)`, `Directory.getDirectories(path)` | Nonrecursive string[] in platform order, each name joined to the supplied path. |
| `Directory.getCurrent()`, `Directory.setCurrent(path)` | Read or change the process working directory. |
| `Path.combine(first, second)` | Uses the target separator. A rooted second component replaces the first. |
| `Path.getFileName(path)`, `Path.getDirectoryName(path)` | Last component or parent portion. A bare filename has an empty parent. |
| `Path.getExtension(path)` | Last suffix including the dot. A sole leading or trailing dot gives an empty extension. |
| `Path.getFullPath(path)` | Absolute path with dot segments resolved lexically. It need not exist. |

Mutating operations return void. Reads and copies buffer the file in memory with a 1 GiB read limit, subject to available memory. Copy does not preserve metadata. Directory deletion is nonrecursive. Use UTF-8 filenames on Linux. Windows paths are subject to native API and CRT limits. Use [typed handlers](../SPEC.md#exceptions) for failed operations.

## Process environment

Both Standard and Freeball programs use the same API. Run `codec run app.code -- "two words" --flag` to pass two arguments.

- `Environment.getArguments()` returns a new string[] excluding the executable name.
- `Environment.getVariable(name)` returns a string, or an empty string for an absent variable. `Environment.setVariable(name, value)` updates this process's environment. Empty names and names containing = are invalid.
- `Environment.getExecutablePath()` returns the running binary's absolute path. Linux requires /proc/self/exe.
- `Environment.exit(code)` terminates immediately, skipping CODE cleanup. Return or throw when finally blocks need to run.

## Collections

[Collections.code](Collections.code) uses the [snapshot iteration protocol](../SPEC.md#standard-collections). Continue to use `foreach (item in items)`.

- List, Stack and Queue implement `contains(value)`, `clear()` and `remove(value)`. Removal deletes the first match in iteration order and returns whether a match existed.
- `List.indexOf(value)` returns the first index or -1. `forEach((T) -> void)` calls an action on each item. `filter((T) -> bool)` returns a new List of matches. `map((T) -> U)` returns a new List of transformed values. All three traverse a snapshot and propagate callback exceptions.
- `Dictionary.contains(key)` is equivalent to `containsKey(key)`. `keys()` and `values()` produce independent shallow List snapshots in matching insertion order. `remove(key)` returns bool and `clear()` releases the entries.

See [ReadLines.code](../examples/ReadLines.code) for a file processing example and [Phase7.code](../tests/Phase7.code) for executable API checks.

## Native interop

The compiler supplies typed addresses, native layouts and call instructions. The loader, memory APIs and string conversion are ordinary CODE source. Read the [ABI restrictions and callback example](../SPEC.md#phase-8-native-interop) before binding a foreign API. The C declaration and CODE signature must agree, including ownership, pointer depth, field packing, scalar widths and the callback convention.

### NativeLibrary

| Operation | Result and ownership |
| --- | --- |
| `NativeLibrary.open(string path)` | Returns a Library with an owned OS handle. Use a trusted path. |
| `library.getFunction<T>(string name)` | Returns a callable NativeProcedure<T>, where T is a native function signature. It retains the Library and checks that it remains open when called. |
| `library.getData(string name)` | Returns a borrowed Pointer to an export. Use `(Pointer<T>)address` with its actual data type. |
| `library.close()` | Releases the handle. Subsequent operations and calls through loaded wrappers throw InvalidNativeOperationException. |

Windows uses LoadLibraryW, GetProcAddress and FreeLibrary. Linux uses dlopen with immediate symbol resolution, dlsym and dlclose. Use try/finally to close the library exactly once. Neither dropping the last CODE reference nor freeing a callback closes a handle. Wait until all active calls finish and unregister callbacks before closing. Raw addresses, including a raw function address obtained through the low-level nativeTarget accessor, are unsafe and valid only while the owner remains open. Never free a borrowed export.

An open failure raises NativeLibraryNotFoundException. A missing export raises NativeSymbolNotFoundException. The exception message identifies the library or export. Invalid operations raise InvalidNativeOperationException. These errors cover ordinary loader failures. Native faults and foreign exceptions are outside CODE recovery.

### NativeMemory

```code
let storage = NativeMemory.allocateZeroed(2 * sizeof(int));
try {
    let values = (Pointer<int>)storage;
    values[0] = 40;
    values[1] = 2;
    Terminal.sendLine(values[0] + values[1]);
} finally { NativeMemory.free(storage); }
```

| Signature | Contract |
| --- | --- |
| `Pointer allocate(long size)` | Allocate uninitialized storage. Size must be positive. |
| `Pointer allocateZeroed(long size)` | Allocate zero-filled storage. Size must be positive. |
| `Pointer reallocate(Pointer address, long size)` | Resize. Use the new address and invalidate old aliases on success. On failure the old allocation remains owned by the caller. |
| `void free(Pointer address)` | Release one owned allocation. Null is allowed. |
| `void copy(Pointer destination, Pointer source, long size)` | Copy disjoint byte ranges. |
| `void move(Pointer destination, Pointer source, long size)` | Copy with possible overlap. |
| `void fill(Pointer destination, int value, long size)` | Repeat the low byte. |
| `int compare(Pointer first, Pointer second, long size)` | Compare unsigned bytes, returning negative, zero or positive. |

Sizes count bytes. Invalid allocation sizes and allocation failures raise NativeAllocationException. Null range arguments and negative range sizes raise InvalidNativeOperationException. Keep the allocation alive through every use. Bounds, alignment, dangling addresses and double frees are the caller's responsibility. Use the foreign API's own release function for buffers it allocated unless its contract specifically permits this allocator.

### NativeString

`NativeString.toUtf8(string text)` and `NativeString.toUtf16(string text)` return owned Pointer buffers including a zero terminator. Free each with NativeMemory.free. UTF-16 uses little-endian 16-bit code units on both targets, including surrogate pairs. Linux wchar_t generally has a different width.

`NativeString.fromUtf8(Pointer data)` and `NativeString.fromUtf16(Pointer data)` borrow terminated buffers and return independent CODE strings. Overloads taking an additional int length read exactly that many UTF-8 bytes or UTF-16 code units, excluding the terminator. Invalid input or embedded zero in an explicitly sized range raises InvalidNativeOperationException. The caller must supply readable memory, including a reachable terminator when length is omitted.

### Native callbacks

`nativeCallback<native cdecl (int) -> int>(handler)` registers a CODE function, bound method or compatible closure and returns a raw native function pointer. The registration retains the managed callable. After unregistering it from the library, call `releaseCallback(pointer)` exactly once. Each signature has 32 simultaneous slots. A native pointer copy does not create an additional registration. Only synchronous calls on the CODE thread are supported. General multithreading and callbacks from foreign threads are deferred.
