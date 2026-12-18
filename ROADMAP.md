# CODE roadmap

Phase 4 implements native multiple inheritance, polymorphic instance methods, overloads, contracts, superclass aliases and constructor chaining. See [SPEC.md](SPEC.md) for current semantics. The following work is pending.

1. Validate execution on a Windows runner, including console code pages, text mode and packaging. Extend foreign calls to additional ABIs and data layouts. Specify checked division, numeric conversion and pointer safety.
2. Evaluate weak references, cycle handling and iterative destruction of deep object graphs. Improve input error reporting and Unicode character semantics. Extend standard library coverage to Math, IO, Memory, System and Time.
3. Add configurable default namespaces, two-level visibility, inherited access defaults, protected namespace rules, project references, versioned dependencies and library export boundaries. Never silently download CODE dependencies.
4. Extend overload resolution to namespace functions. Evaluate dispatch table size and devirtualization on larger inheritance graphs.
5. Design intersection, union and exclusion types. Add scoped def aliases with cycle and access checks. Decide how data-only structs should be enforced without introducing a separate object representation.
