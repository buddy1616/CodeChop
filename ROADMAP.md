# CODE roadmap

Phase 3 adds native class layouts, instance state, constructors, reference counting, loops and short-circuit logic to the typed compiler and source library described in [SPEC.md](SPEC.md). The following work is pending.

1. Validate execution on a Windows runner, including console code pages, text mode and packaging. Extend foreign calls to additional ABIs and data layouts. Specify checked division, numeric conversion and pointer safety.
2. Evaluate weak references, cycle handling and iterative destruction of deep object graphs. Improve input error reporting and Unicode character semantics. Extend standard library coverage to Math, IO, Memory, System and Time.
3. Add configurable default namespaces, two-level visibility, inherited access defaults, protected namespace rules, project references, versioned dependencies and library export boundaries. Never silently download CODE dependencies.
4. Add contracts, general overload resolution and polymorphism. Multiple inheritance must store each branch independently, including every repeated ancestor. Matching signatures should override automatically. Resolve ambiguities at use through explicit paths or optional superclass aliases. Declaration order must never decide precedence.
5. Design intersection, union and exclusion types. Add scoped def aliases with cycle and access checks. Decide how data-only structs should be enforced without introducing a separate object representation.
