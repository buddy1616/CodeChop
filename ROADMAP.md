# CODE roadmap

Phase 6.1 adds native runtime diagnostics, inferred foreach variables without let, named struct initializers and inline data blocks. Phase 7 adds native exceptions and unwinding, closures, collection callbacks, UTF-8 string operations, filesystem access and process environment APIs. See [SPEC.md](SPEC.md) for current semantics. Phase 7.1 adds primitive formatting and terminal overloads.

| Phase | Focus |
| --- | --- |
| 8 | Native interoperability and external libraries |
| 8.1 | Native pointers, reference parameters and explicit casts |
| 9 | Native multithreading and concurrency |
| 9.1 | Freestanding ELF objects and x64 UEFI applications |
| 9.2 | Windows USB deployment for UEFI applications |
| 9.3 | Inline BDSM, volatile access, GOP and Boot Services exit |
| 9.4 | Fixed-address ELF kernels, two-image USB deployment and physical pages |
| 10 | Native compiled libraries, metadata ABI 1 and C exports |
| 10.0.1 | ABI 2 inheritance, exception propagation, concurrency and generic libraries |
| 10.1 | Local project graphs, transitive references and incremental builds |
| 10.2 | Binary packages, local and static HTTPS repositories, target locks and offline builds |
| 11 | Native unions and bitfields, C varargs, COM, Linux ARM64, binding generation, binary inspection, PCG32 and entropy |
| 12 | Language and compiler maturation, reflection, memory ownership, Unicode, debugging and benchmarks (current) |
| 13 | Standard library expansion, native graphics and native GUI foundations |
| 14 | CodeChop IDE written in CODE |
| 15 | Self-hosting CODE compiler |

## Future platform work

[Standalone targets](SPEC.md#standalone-targets) establish the first ChopOS building blocks. Package management and stable binary compatibility remain future work. The following systems capabilities need separate design and validation.

- Extend [BDSM-86/64](docs/BDSM-x86.md) only with validated privilege, feature, register and ordering contracts. UEFI has bounded CR3 and CR4 reads. Control-register writes, MSRs and mode transitions remain deferred. Specify device-specific cacheability and ordering.
- Extend the [two-image ChopOS](examples/ChopOS/README.md) handoff with module information, ACPI parsing and payload authentication.
- Extend linking with custom section placement, linker scripts, address models, relocation rules, stack initialization, CPU entry stubs and a startup contract independent of the hosted runtime.
- Extend physical allocation beyond the low 4 GiB after implementing independent page tables, virtual address space management and fault handling.
- Define interrupt entry and return ABIs, descriptor tables, saved CPU state, interrupt controllers and timer support.
- Bring up additional processors, per-CPU data, TLS, context switching and a scheduler. Supply the existing thread and synchronization adapters with kernel implementations.

## USB deployment follow-up

Validate the Windows provider on disposable hardware, including unplug and reconnect, permission failures and FAT32 updates. Add a Linux storage provider behind the same deployment interface. Future ChopOS payloads can extend the verified file copy step to include modules, drivers, configuration, filesystem images, libraries and applications. Phase 9.4 stages and verifies the loader and optional ELF kernel.

## Follow-up work

1. Validate execution on a Windows runner, including console code pages, text mode and packaging. Extend foreign calls to additional ABIs and data layouts. Specify checked numeric conversions and improve pointer safety.
2. Extend weak reference diagnostics and iterative release to nested array graphs. Improve input error reporting and Unicode character semantics. Extend standard library coverage to Math, IO, Memory, System and Time.
3. Extend source and native references to compiled projects, versioned dependencies and library export boundaries. Never silently download CODE dependencies.
4. Evaluate faster runtime membership lookup and compact dispatch tables for large projects. Improve constraint solving for deeply nested expressions and track more flow facts across loops.
5. Extend generic overload inference and improve specialization diagnostics. Decide how to enforce the data-only struct convention. Extend constant evaluation to more native layout contexts.
6. Evaluate hashing and key-comparer contracts for dictionaries, read-only collection metadata and lower-allocation iteration options.
