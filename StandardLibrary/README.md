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

[Filesystem.code](Filesystem.code) owns the shared logic. [Linux](Platform.linux.code) uses glibc on x86-64 and AArch64. [Windows](Platform.windows.code) uses UTF-16 Win32 APIs and the wide-character C runtime on x64. File contents are read and written in binary mode, preserving newlines and any UTF-8 BOM. The library closes streams and directory handles on exceptional exits.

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

`nativeCallback<native cdecl (int) -> int>(handler)` registers a CODE function, bound method or compatible closure and returns a raw native function pointer. The registration retains the managed callable. After unregistering it from the library, call `releaseCallback(pointer)` exactly once. Each signature has 32 simultaneous slots. A native pointer copy does not create an additional registration. Foreign threads attach on entry and detach on return. Wait for all invocations to finish before releasing the registration. Exceptions propagate to a surrounding CODE call on that thread. On a fresh foreign entry, an uncaught failure returns zero or void and the runtime releases the exception. Use an explicit error channel when zero is also a valid result. Async signal handlers, stale pointers and invocations during process teardown are unsupported.

## Threading

The following classes live in Threading. Concurrent collections live in Collections. Existing CODE name lookup allows the short class names shown here.

```code
let mutex = new Mutex();
let counter = new Atomic<int>(0);
let thread = new Thread(() => {
    mutex.lock();
    try { Terminal.sendLine("Worker running"); }
    finally { mutex.unlock(); }
    counter.increment();
});
thread.start();
thread.join();
Terminal.sendLine(counter.load());
```

- `Thread(() -> void work)` accepts a closure, function or bound method. Call `start()` once and `join()` once for every successful start. Joining before start, joining yourself, concurrent joins and repeated starts or joins raise InvalidOperationException. Join releases the native handle and propagates the worker's original failure. Dropping a running thread reference cannot substitute for joining it.
- `getId()` returns zero until the worker enters. `isAlive()` covers startup and execution. `isCompleted()` indicates that the action finished, including failure. OS thread IDs may be reused.
- `Threading.sleep(int milliseconds)`, `Threading.yield()`, `Threading.getCurrentThreadId()` and `Threading.getProcessorCount()` use the selected host. Sleep requires a nonnegative duration.
- `cancel()` requests cancellation. Work canceled before dispatch raises OperationCanceledException. Running code must poll `isCancellationRequested()` and return or throw. A shared `Cancellation` object provides those same two operations for closures. Cancellation does not interrupt a blocked wait.
- `Atomic<T>(initial)` offers `load()`, `store(next)`, `exchange(next)`, `compareExchange(expected, next)`, `increment()`, `decrement()`, `add(delta)` and `subtract(delta)`. The default is sequential consistency. Use `loadAcquire()`, `storeRelease(next)`, `loadRelaxed()` and `storeRelaxed(next)` for weaker ordering. See [atomic instructions](../SPEC.md#atomic-instructions) for types, return values, barriers and all explicit orders.

### Blocking and ownership

Timed operations take integer milliseconds and return false on timeout. Zero polls. Minus one waits indefinitely except for BlockingQueue.tryDequeue, which takes a nonnegative timeout. Waits use monotonic deadlines and may resume late. The synchronization objects store their wait words inline and own no persistent OS handles. Keep them reachable until all users finish. Always release acquired locks in finally blocks. There is no automatic abandoned-lock recovery or fairness guarantee.

| Class | Operations and behavior |
| --- | --- |
| `Mutex()` | `lock()`, `tryLock()`, `tryLock(ms)`, `owned()`, `unlock()`. Nonrecursive, only the owner may unlock. |
| `ConditionVariable()` | `wait(mutex)` and `wait(mutex, ms)` require ownership, release the mutex and reacquire it before returning. Use a predicate loop and change the predicate under the same mutex. `notifyOne()` and `notifyAll()` do not store permits. |
| `Semaphore(initial)` or `Semaphore(initial, maximum)` | `wait()` or `wait(ms)` consumes one permit. Any thread can `release()` one permit. Exceeding the maximum throws. |
| `ReadWriteLock()` | `readLock()`, `tryReadLock(ms)`, `readUnlock()`, `writeLock()`, `tryWriteLock(ms)`, `writeUnlock()`. Multiple readers or one writer. No recursion or upgrades. New readers may delay writers. |
| `Event()` or `Event(manualReset, initial)` | Defaults to manual reset and unsignaled. `set()`, `reset()`, `wait()`, `wait(ms)`. A successful auto-reset wait consumes the signal. Repeated sets coalesce. |

### Pools and tasks

```code
let pool = new ThreadPool(4);
try {
    let task = pool.submit<int>(() => { return 42; });
    Terminal.sendLine(task.getResult());
} finally { pool.shutdown(); }
```

A positive worker count creates a fixed set of reusable threads. `submit<T>(() -> T)` returns Task<T>. For a void callback, `post(() -> void)` returns Task<bool> with true on success. The unbounded FIFO queue orders admission to workers. Completion order may differ. `pool.wait()` waits for the pending count to reach zero. `shutdown()` stops admission, drains work and joins workers. Call it exactly once. Individual failures are observed through task results.

Tasks provide `isCompleted()`, `wait()`, `wait(ms)`, `getResult()`, `cancel()` and `isCancellationRequested()`. Waiting observes completion. Getting a result waits and returns the stored value or rethrows the original exception. Multiple readers share managed results. Use the pool to create tasks and reserve `execute()` for worker dispatch. Pool cancellation rejects new work and requests cancellation of all remaining jobs. Queued cancellations complete when a worker dequeues them. Running jobs may capture a shared token or poll the pool.

Workers can submit nested work while admission is open. Calling pool.wait or shutdown from one of its workers throws. Waiting for another task can deadlock if all workers wait on queued tasks. Avoid cyclic waits and keep a worker available for every dependency. No work stealing or async/await is provided.

### Concurrent collections

- `ConcurrentQueue<T>` supports `enqueue(item)`, `dequeue()`, `tryDequeue(ref result)` and `count()`.
- `ConcurrentDictionary<K,V>` supports `set(key, value)`, `get(key)`, `tryAdd(key, value)`, `tryGet(key, ref result)`, `remove(key)` and `count()`.
- `BlockingQueue<T>` supports `enqueue(item)`, blocking `dequeue()`, `tryDequeue(ref result, ms)` and `close()`. Closing wakes waiters and rejects further writes. Queued elements remain readable. An empty closed queue throws on dequeue and returns false on tryDequeue.

Each method synchronizes its own operation. Counts are snapshots. Values returned by reference remain shared. Protect compound operations and mutable elements separately. Ordinary List, Stack, Queue and Dictionary instances require external synchronization when shared with writers.

## UEFI firmware

[The Firmware namespace](Firmware.uefi.code) loads automatically for `uefi-x64`. Pass the original system table pointer supplied to `efiMain` as the first argument of each call. All wrappers return `EFI_STATUS` (native unsigned integer). Zero means success, the high bit indicates an error, and other nonzero values are warnings. Check status before using outputs.

| Call | Behavior |
| --- | --- |
| `Firmware.send(systemTable, text)` | Converts a static UTF-8 string to NUL-terminated UTF-16 on the stack, including surrogate pairs, and calls OutputString in chunks. Glyph support depends on firmware. |
| `Firmware.sendLine(systemTable, text)` | Writes text followed by CR and LF. |
| `Firmware.clearScreen(systemTable)` | Clears ConOut. |
| `Firmware.waitForKey(systemTable)` | Waits on the ConIn event and consumes a keystroke. |
| `Firmware.stall(systemTable, microseconds)` | Delays for a native unsigned microsecond count. |
| `Firmware.allocatePool(table, kind, bytes, result)` | Takes a uint memory type, nuint byte count and Pointer&lt;Pointer&gt; output. |
| `Firmware.freePool(table, buffer)` | Releases the original pool pointer. |
| `Firmware.allocatePages(table, policy, kind, pages, address)` | Takes uint allocation policy and memory type, nuint count of 4 KiB pages and Pointer&lt;ulong&gt; physical address in/out. |
| `Firmware.freePages(table, address, pages)` | Takes the physical address by value and original page count. |
| `Firmware.getMemoryMap(table, size, buffer, key, stride, version)` | Takes pointers to nuint byte count in/out, EFI_MEMORY_DESCRIPTOR storage, nuint map key, nuint descriptor size and uint version. |

The caller owns successful allocations. Pair each with its matching release before returning to firmware. For the map, query with size zero and a null buffer, expect EFI_BUFFER_TOO_SMALL, allocate extra space for growth and retry if needed. Walk by the returned stride. Allocations and frees can invalidate the map key.

These helpers require live boot services and valid console protocols. After successful ExitBootServices, stop using **all** of these wrappers, including console, event, delay, memory map and allocation calls. The [demo](../examples/Firmware/Hello.code) returns to firmware without exiting boot services.

## X64 hardware

[Processor.x64.code](Processor.x64.code) uses [inline BDSM](../docs/BDSM-x86.md) on all four x64 targets.

- `X64.identify(uint leaf, uint subleaf)` returns a native CpuId with uint fields a, b, c and d for EAX, EBX, ECX and EDX. Query leaf zero for the highest basic leaf and consult processor documentation before requesting feature leaves.
- `X64.hasTimestampCounter()` checks CPUID leaf 1 EDX bit 4. `X64.timestamp()` reads RDTSC into a ulong. Check feature availability and OS permission first. The counter is neither serialized nor a wall clock.
- `X64.pause()` hints to the processor during a spin wait. `X64.loadFence()`, `X64.storeFence()` and `X64.memoryFence()` issue LFENCE, SFENCE and MFENCE. See [volatile memory](../SPEC.md#volatile-memory) for ordering limits.

[Ports.kernel.code](Ports.kernel.code) is restricted to standalone builds. `X64.readPort8/16/32(port)` and `X64.writePort8/16/32(port, data)` use a ushort port and byte, ushort or uint data respectively. For example, the 16-bit read is `X64.readPort16(port)`. Only access a device you control using its specified protocol. A target name grants no I/O privileges. `X64.disableInterrupts()` and `X64.enableInterrupts()` operate on the current CPU. Enable interrupts only with valid handlers. `X64.halt()` executes HLT once and may resume. Use a loop for a terminal halt.

## Graphics and handoff

[Handoff.uefi.code](Handoff.uefi.code) binds LocateProtocol and ExitBootServices using the Microsoft x64 firmware ABI. All three functions below return EFI_STATUS. Check for zero before continuing.

1. `Firmware.graphics(table, display)` locates GOP and copies current mode data to a caller-owned `Pointer<Display.Surface>`. It does not change the mode. EFI_UNSUPPORTED covers missing direct access, BLT-only modes and unsupported layouts.
2. Allocate `sizeof(Firmware.BootInfo)` bytes of EfiLoaderData (type 2) and pass the typed pointer to `Firmware.prepareBoot(table, boot)`. It captures graphics, queries the map size and reserves a loader-data pool with 16 KiB of headroom.
3. `Firmware.exitBootServices(handle, table, boot)` retrieves the map and calls the real exit slot with the image handle and current key. EFI_INVALID_PARAMETER triggers a fresh map and retry, up to four calls total. No allocation, console or other protocol calls intervene. A map exceeding capacity produces an error.
4. Before any exit attempt, failure permits normal cleanup of successful allocations. After an attempt, even on failure, the demo uses only direct framebuffer access and halts. On success never return to UEFI, call Boot Services, or use firmware keyboard or console protocols.

Version 1 contains version and structureBytes, the display snapshot, map pointer, allocation capacity, valid byte count, key, descriptor stride, descriptorVersion and attempted flag. The map retains all descriptor types, physical ranges, page counts and attributes. Iterate by stride, including any firmware padding. Retain reserved, runtime and device ranges and protect the entire live image, stack, boot record, map and framebuffer. The demo reclaims nothing. Future versions can append ACPI and module metadata.

### Drawing directly

[Framebuffer.kernel.code](Framebuffer.kernel.code) works without Boot Services. Pass a valid pointer to a Surface containing pixels, bytes, width, height, stride in pixels, format and channel masks. `Display.valid(s)` accepts 32-bit RGB (0), BGR (1) and bitmask (2) layouts with matching byte-aligned RGB or BGR channels. Maximum stride is 65535 and maximum height is 32768. The reported mapping must cover every scan line.

Use `Display.rgb(s, red, green, blue)` with byte components to get a packed uint. Drawing takes that packed value as the last argument.

| Call | Result |
| --- | --- |
| `Display.clear(s, color)` | Fill visible pixels, leaving stride padding untouched |
| `Display.pixel(s, x, y, color)` | One volatile pixel write |
| `Display.fill(s, x, y, width, height, color)` | Filled rectangle |
| `Display.horizontal(s, x, y, length, color)` and `Display.vertical(s, x, y, length, color)` | Single-pixel lines |
| `Display.character(s, x, y, code, scale, color)` | Original 5×7 bitmap glyph, scale 1–256 |
| `Display.text(s, x, y, message, scale, color)` | Static ASCII string with six-column spacing |

Coordinates begin at the top left. Invalid origins and dimensions are ignored. Drawing clips to the right and bottom edges. The initial font covers English letters, space and period. Other bytes draw a box.

## Kernel boot protocol

The x64 loader passes a pointer to a persistent, naturally aligned, little-endian
`Kernel.BootInfo` in RDI. Version 1 occupies 288 bytes. Validate the version
and size before reading the remaining fields. The older `Firmware.BootInfo`
remains available for single-image applications.

| Byte offset | Fields | Meaning |
|---|---|---|
| 0, 4 | version, structureBytes | Two uint values |
| 8 | display | Display.Surface with pixels, byte capacity, width, height, pixel stride, format and four masks |
| 56, 64, 72 | map, bytes, stride | Pointer to the final memory map, valid byte count and descriptor spacing |
| 80, 84 | descriptorVersion, reservedCount | uint map revision and number of extra ranges (at most eight) |
| 88 | entry | Kernel entry address |
| 96, 112, 128 | image, stack, metadata | Kernel load envelope, dedicated stack and allocator workspace |
| 144, 152 | rsdp, root | Optional borrowed ACPI pointer and physical page table root |
| 160 | reserved[8] | Additional protected ranges including the EFI image and full map allocation |

Each Region holds two 64-bit unsigned values, start and byte count. Advance by
stride when walking the map. The 40-byte Descriptor prefix holds kind at 0,
physical at 8, virtualAddress at 16, pages at 24 and attributes at 32.
The loader retains the record, map and backing allocations after firmware exit.
Treat the handoff as read-only. The kernel owns the stack and writable metadata
and may draw to the borrowed framebuffer. Keep firmware tables and live mappings
intact. ELF permissions describe segments. The loader reserves the image as
EfiLoaderCode and does not install page-level write or execute protections.

### Physical pages

Call `Kernel.initializePages(boot, allocator)` once with a pointer to a fresh
PageAllocator and check its Boolean result. The example dedicates one page to
the record, 16 to the stack and 256 to metadata. One byte per 4096-byte frame
records reserved, free or allocated state. Initialization rejects overlapping
or malformed descriptors and excludes page zero, protected and runtime memory,
the handoff and all retained regions. Only writable identity-mapped conventional
pages below 4 GiB are candidates. The four-level walk requires identity access
to the live page tables. Five-level paging is unsupported.

`Kernel.allocatePage(allocator)` returns an unzeroed physical address or zero
on exhaustion. Stop using all aliases before `Kernel.freePage(allocator, address)`.
It returns false for invalid, misaligned, reserved or already released pages.
`Kernel.totalPages(allocator)` counts eligible frames after exclusions and
`Kernel.freePages(allocator)` tracks remaining capacity. Use one allocator on
one CPU. Reinitialization loses outstanding allocation records.

See the [independent kernel and physical QA examples](../examples/ChopOS/README.md).

## Compiled libraries

Hosted library builds resolve ordinary standard library sources at compile time.
Reachable helpers are linked into the module. Consumers need the library's
metadata and artifacts and their own normal compiler installation. Freestanding
archives retain the restricted standalone profile. Keep hosted collections,
exceptions and closures behind foreign entry points. Use native records,
scalar callbacks and caller-owned buffers for foreign interfaces. Catch
recoverable exceptions inside an exported operation before returning a status.
See the [ABI and restrictions](../SPEC.md#compiled-libraries) and
[CODE and C clients](../examples/Libraries/README.md).

### ABI 3 library use

The standard Exceptions hierarchy has the same type identities across hosted
modules. CODE callers can catch custom exported subclasses or their standard
bases. Rethrow retains the original location. Concurrent CODE calls use separate
thread contexts. Thread, managed closures and registered callbacks can run
inside libraries. Join workers and release callback registrations before their
code or data can become unavailable. Protect shared fields with normal locks
or atomics. See the [ABI 3 contracts](../docs/library-abi.md).

## Random and entropy

```code
let game = new Random(42UL);
Terminal.sendLine((long)game.nextUInt());
let roll = game.nextInt(1, 7);
let chance = game.nextDouble();
let heads = game.nextBool();
let independent = new Random();
```

[Numerics.Random](Random.code) implements PCG-XSH-RR 64/32 with stream
selector 54. Initialize the 64-bit state to seed + 109 and discard a draw.
Each draw transforms the old state with PCG's xorshift and rotate and
advances by multiplying by 6364136223846793005 and adding 109 modulo
2^64. Seed 42 gives unsigned 2707161783 then 2068313097. This generator
is deterministic and unsuitable for secrets. Each instance has its own
state. Synchronize calls when sharing an instance between threads.

- nextUInt returns a uint.
- nextInt(minimum, maximum) includes minimum and excludes maximum. It
  rejects samples below 2^32 modulo the span before taking the remainder.
  Empty and reversed ranges throw InvalidArgumentException.
- nextDouble divides a draw by 2^32, producing a value in [0, 1).
- nextBool tests the high bit.

The default constructor obtains two uint draws from Entropy, high word
first. [Linux](Entropy.linux.code) uses glibc getrandom with flags zero,
retries EINTR and completes short reads. [Windows](Entropy.windows.code)
uses BCryptGenRandom with the system-preferred provider.

`Entropy.fill(Pointer<byte> destination, nuint length)` needs writable
storage for the full byte count. Zero length succeeds. Null with nonzero
length or an OS error returns false. Discard all output on failure because
part of the buffer may have been written. `Entropy.nextUInt()` and default
Random construction throw IOException on failure. Neither service uses a
clock fallback. Hosted services are excluded from firmware and kernel
builds. A standalone system needs its own entropy provider.

## COM on Windows

[COM.windows.code](COM.windows.code) supplies GUID, HRESULT, IUnknown and
IUnknownTable. Pass 0u to COM.initialize for a multithreaded apartment or
2u for an apartment-threaded one. COM.succeeded includes S_FALSE. Balance
each successful initialization with COM.uninitialize on the same thread
after releasing owned references. COM.failed tests for a negative HRESULT.

COM.queryInterface takes a borrowed interface pointer, GUID pointer and
address of a Pointer output slot. A successful result owns one reference.
COM.addRef obtains another. COM.release consumes one. A ComReference
adopts one existing owned reference and get returns a borrowed pointer.
Call close in finally. Close is idempotent. CODE reference counting does
not automatically release the underlying COM interface. Keep calls in
the appropriate apartment and obey each interface's threading rules.
See [the typed vtable test](../tests/phase11/COM.code).

## Phase 12 hosted APIs

### Reflection

```code
class Meter {
    int ticks;
    int add(int n) { ticks += n; return ticks; }
}

let meter = new Meter();
let info = Reflection.inspect(meter);
Terminal.sendLine(info.fullName());
Reflection.write(meter, "ticks", Reflection.box(4));
Reflection.Value[] args = [Reflection.box(3)];
let result = Reflection.invoke(meter, "add", args);
Terminal.sendLine(result.get<int>());
```

`Reflection.typeOf<T>()` describes a static specialization.
`Reflection.inspect(value)` evaluates the argument once and uses the actual
allocation type for class views. Inspecting a null object raises a null
reference error. `TypeInfo` exposes `name()`, `fullName()`, `kind()`,
`visibility()`, `library()`, `fields()`, `methods()`, `bases()` and `aliases()`.
Compare library identity and qualified name across modules. An enum provides
parallel `enumNames()` and decimal `enumValues()` string arrays.
Native records report `size()` and `alignment()` in bytes. A FieldInfo has
`name`, `typeName`, `branch`, `visibility`, byte `offset` and bit `width` and
`shift`. Managed fields have offset -1. A MethodInfo includes `name`,
`returnType`, `parameters` (type names), `branch` and `visibility`.
Constructors use the name #ctor. Lookup with `field(name)` or
`method(name, parameterTypes)` takes a string and, for methods, a TypeInfo
array. Missing members return null. Resolve ambiguous paths by qualifying
the name with the branch, for example `main.Combo.left.value`.

`Reflection.box<T>(value)` stores a strong typed value. Use `holds<T>()`
or `get<T>()` on the returned Value. Retrieval requires the exact boxed
type and a mismatch throws InvalidCastException. Boxing a reference retains
its identity. Use `Reflection.read(receiver, name)` to get a box and
`Reflection.construct<T>(arguments)` for a checked constructor call.
Invocation selects exact parameter types. A void result returns null.

The compiler specializes operations for the receiver's static class. Virtual
calls still dispatch normally. Obtain a checked derived view to call members
unique to a subclass. Only publicly accessible members are exposed, including
when the caller has private access. Unsupported ref parameters, native
signatures, callbacks and open generic methods are excluded from dispatch.
Unknown, ambiguous and unsupported requests raise InvalidArgumentException.
There is no arbitrary address access. Reflection on a native record describes
layout only. A modular build retains descriptions for allocated classes so
other modules can inspect them. A standalone program with no runtime
inspection omits those descriptions. Reflective invocation can retain all
eligible overloads of the selected class.

### Weak ownership and cleanup

```code
class Node { Node next; Weak<Node> previous; }
let first = new Node();
first.next = new Node();
first.next.previous = new Weak<Node>(first);
let owner = first.next.previous.lock();
```

In a debug build, inspect module-local 64-bit counters
`code_debug_allocations` and `code_debug_destructions` in a debugger. They
count class allocations and entry into field destruction in the allocating
module. Arrays, strings and expired weak storage are excluded.

The recovered view is strong and owned if the target is alive. Expiry
returns null. Hold that result throughout the operation. The lock synchronizes
ownership only. Protect mutable fields separately. Weak handles can prolong
the storage of a destroyed object until the last handle is released.
Use `defer { resource.close(); }` after acquisition for lexical cleanup. An
unconditional strong cycle still leaks. Use the Linux sanitizer and bounded
memory checks in `scripts/test-lifetime.sh` during development.

### Unicode

String length, indexing, substring offsets and char remain byte-oriented.
`Unicode.codePointCount(s)`, `Unicode.codePointAt(s, index)` and
`Unicode.slice(s, start, count)` operate on zero-based Unicode scalar
values. A base letter plus a combining accent counts as two scalars even
when displayed as a single grapheme. These scans are linear.
`Unicode.fromCodePoint(uint)` rejects surrogates, out-of-range values
and U+0000, reserved by the string ABI. `Unicode.validUtf8(byte[])`
validates CODE-compatible UTF-8 including the NUL restriction.
`Unicode.toUtf8(s)` and `Unicode.toUtf16(s)` return owned, terminated
native buffers. Release them with NativeMemory.free. The corresponding
`fromUtf8(pointer, byteCount)` and `fromUtf16(pointer, unitCount)`
borrow input and exclude the terminator from the count.
