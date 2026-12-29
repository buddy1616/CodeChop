# CODE roadmap

Phase 6.1 adds native runtime diagnostics, inferred foreach variables without let, named struct initializers and inline data blocks. Phase 7 adds native exceptions and unwinding, closures, collection callbacks, UTF-8 string operations, filesystem access and process environment APIs. See [SPEC.md](SPEC.md) for current semantics. Phase 7.1 adds primitive formatting and terminal overloads.

| Phase | Focus |
| --- | --- |
| 8 | Native interoperability and external libraries |
| 8.1 | Native pointers, reference parameters and explicit casts |
| 9 | Native multithreading and concurrency (current) |
| 10 | Compiled CODE libraries, metadata and package management |
| 11 | Automatic native binding generation from C headers and Win32 metadata |
| 12 | Optional .NET runtime hosting and managed assembly interoperability |
| 13 | Cross-platform GUI and graphics |
| 14 | CodeChop IDE written in CODE |
| 15 | Self-hosting CODE compiler |

## Future platform work

The [host boundary](SPEC.md#freestanding-boundary) separates CPU atomics from the hosted thread, synchronization and TLS adapters. A separate freestanding target requires its own ABI, startup, allocation, diagnostics and platform services. UEFI and a standalone operating system remain long-term objectives. Phase 10 remains compiled CODE libraries.

## Follow-up work

1. Validate execution on a Windows runner, including console code pages, text mode and packaging. Extend foreign calls to additional ABIs and data layouts. Specify checked numeric conversions and improve pointer safety.
2. Evaluate weak references, cycle handling and iterative destruction of deep object graphs. Improve input error reporting and Unicode character semantics. Extend standard library coverage to Math, IO, Memory, System and Time.
3. Extend source and native references to compiled projects, versioned dependencies and library export boundaries. Never silently download CODE dependencies.
4. Evaluate faster runtime membership lookup and compact dispatch tables for large projects. Improve constraint solving for deeply nested expressions and track more flow facts across loops.
5. Extend generic overload inference and improve specialization diagnostics. Decide how to enforce the data-only struct convention. Consider constant expressions beyond literal aliases.
6. Evaluate hashing and key-comparer contracts for dictionaries, read-only collection metadata and lower-allocation iteration options.
