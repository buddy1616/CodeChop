# CODE roadmap

Phase 6.1 adds native runtime diagnostics, inferred foreach variables without let, named struct initializers and inline data blocks. Phase 7 adds native exceptions and unwinding, closures, collection callbacks, UTF-8 string operations, filesystem access and process environment APIs. See [SPEC.md](SPEC.md) for current semantics. The following work is pending.

1. Validate execution on a Windows runner, including console code pages, text mode and packaging. Extend foreign calls to additional ABIs and data layouts. Specify checked numeric conversions and improve pointer safety.
2. Evaluate weak references, cycle handling and iterative destruction of deep object graphs. Improve input error reporting and Unicode character semantics. Extend standard library coverage to Math, IO, Memory, System and Time.
3. Add project references, versioned dependencies and library export boundaries. Never silently download CODE dependencies.
4. Evaluate faster runtime membership lookup and compact dispatch tables for large projects. Improve constraint solving for deeply nested expressions and track more flow facts across loops.
5. Extend generic overload inference and improve specialization diagnostics. Decide how to enforce the data-only struct convention. Consider constant expressions beyond literal aliases.
6. Evaluate hashing and key-comparer contracts for dictionaries, read-only collection metadata and lower-allocation iteration options.
