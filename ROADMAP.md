# CODE roadmap

Phase 5 adds Boolean class types, runtime membership checks, flow narrowing, scoped aliases, two-layer visibility, namespace overloads, configurable default namespaces and reference-based structs to the native compiler. See [SPEC.md](SPEC.md) for current semantics. The following work is pending.

1. Validate execution on a Windows runner, including console code pages, text mode and packaging. Extend foreign calls to additional ABIs and data layouts. Specify checked division, numeric conversion and pointer safety.
2. Evaluate weak references, cycle handling and iterative destruction of deep object graphs. Improve input error reporting and Unicode character semantics. Extend standard library coverage to Math, IO, Memory, System and Time.
3. Add project references, versioned dependencies and library export boundaries. Never silently download CODE dependencies.
4. Evaluate faster runtime membership lookup and compact dispatch tables for large projects. Improve constraint solving for deeply nested expressions and track more flow facts across loops.
5. Reuse Boolean constraints for generic parameters. Decide how to enforce the data-only struct convention. Consider constant expressions beyond literal aliases.
