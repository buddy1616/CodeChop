# Development roadmap

1. Validate Windows execution on a Windows runner, including Unicode console handling. Add versioned project schemas, independent library outputs, references, dependency ordering, resources, assets, debug information and shared settings. External CODE dependencies must be explicitly registered and versioned. Never download them implicitly.
2. Extend the declaration index with the unnamed root, reserved main (global public) and struct (global global) namespaces, configurable default namespaces and nested scopes spanning files. Implement separate symbol and content visibility, inherited defaults, namespace protected rules, global collision checks and library export boundaries. Visibility must remain independent of storage.
3. Add state, contracts, overload resolution and polymorphic methods. Multiple inheritance must preserve separate state on each branch of a diamond. Diagnose ambiguous references at use, support branch aliases and unambiguous base calls, and reject constructing classes with unsatisfied contracts. Decide ownership, destruction and ABI before exposing state across libraries.
4. Design intersection, union and exclusion types. Add scoped def aliases with cycle checks and visibility enforcement. Determine whether data-only structs require extra restrictions while preserving their class representation. Implement further Console, Math, IO, Memory, System and Time APIs.

These features remain outside the first milestone. No C# ownership, inheritance, import or overload conventions are assumed for undecided CODE behavior.
