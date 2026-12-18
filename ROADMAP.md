# CODE roadmap

Phase 2 implements the typed compiler, namespace lookup, reachable native imports and source-based terminal library described in [SPEC.md](SPEC.md). The following work is pending.

1. Validate execution on a Windows runner, including console code pages, text mode and packaging. Extend foreign calls to additional ABIs and data layouts. Specify checked division, numeric conversion and pointer safety.
2. Design bounded string lifetimes for long-running programs, richer input error reporting and Unicode character semantics. Extend standard library coverage to Math, IO, Memory, System and Time.
3. Add configurable default namespaces, two-level visibility, inherited access defaults, protected namespace rules, project references, versioned dependencies and library export boundaries. Never silently download CODE dependencies.
4. Define object identity, ownership, fields and constructors. Add contracts, overload resolution and polymorphism. Multiple inheritance must preserve independent state on each diamond branch, diagnose ambiguity at use and allow explicit branch aliases.
5. Design intersection, union and exclusion types. Add scoped def aliases with cycle and access checks. Decide how data-only structs should be enforced without introducing a separate object representation.
