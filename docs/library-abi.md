# CODE library ABI 3

## Rebuilding

Rebuild all libraries in dependency order, then rebuild each application.
Remove stale deployed binaries. Metadata format 1 now requires ABI 3, a
CODE_ABI3_ interface marker and CODE_3_ entry names. The compiler rejects
ABI 1 and 2 metadata. Foreign C symbol names and platform conventions remain
unchanged. Recompile import libraries and regenerate headers with their DLL.

## Calls and ownership

Hosted CODE entries and dispatch slots receive a hidden pointer to two
pointer-sized cells before the optional receiver and ordinary arguments.
Cell zero owns a pending Exception view. Cell one borrows a diagnostic call
site. An outer call supplies a zeroed stack frame. A nested CODE entry saves
its module's previous TLS binding, binds the incoming frame, runs the body,
and restores the previous binding on normal and exceptional returns.
Synchronous reentry through another CODE module shares this frame. Each
module lazily publishes a TLS index with compare-and-exchange. Racing
initializers release unused indices. No loader callback or global call lock
is required. Workers and native callback thunks attach on entry. Keep modules
loaded for process lifetime, join workers, and unregister callbacks only
after foreign users stop invoking them. Index exhaustion or a failed binding
terminates the process. Protect shared mutable data using CODE synchronization.

The pending exception travels through CODE calls with a zero return placeholder.
The caller tests pending before using the result. The ordinary unwind path
releases temporaries, runs finally blocks, and either catches the owned view
or passes it on. Rethrow preserves the initial throw site. A foreign export
always gets a fresh frame and terminates with a diagnostic and status 1 on
an uncaught exception. A registered native callback follows the existing
callback contract, returning zero on failure and propagating pending state
to an attached synchronous CODE caller. On a detached foreign thread its
pending value is released before detachment. Foreign code must never unwind
through CODE.

Each concrete allocation supplies the table for every superclass occurrence.
Slot zero contains the field destructor and a pointer to the allocating
module's type lookup function. Other slots retain function and root-relative
receiver offset pairs. The lookup accepts a root pointer, 64-bit qualified
type ID and query mode. Membership can match a repeated ancestor. Unique
projection rejects duplicates. Exact lookup checks the allocation type.
A zero ID requests its exception diagnostic label. Unrelated consumers can
define new subclasses without rewriting any library. Each branch has its own
fields and constructor. All branches retain one atomic owner and the last
release invokes the allocating module's destructor exactly once.

## Generic distribution

Use fully qualified exports and explicit requests for closed specializations.
See [Core](../examples/ABI2/Core/Core.codeproj).

```json
{
  "exports": ["Core.Root", "Core.Box", "Core.echo"],
  "specializations": ["Core.Box<int>", "Core.echo<int>", "Core.Root.copy<int>"]
}
```

The ordinary binder validates type arguments and constraints in the producer
and consumer. Closed templates contain only declaration skeletons. Their
constructor and function bodies execute in the producer. Specializations use
a cache keyed by declaration and resolved arguments and deterministic hash
suffixes independent of discovery order. Compile each needed method on a
non-generic class by listing it separately. List a concrete generic class used
in an ordinary binary signature as a closed specialization.

For consumer-generated specializations see [Branch](../examples/ABI2/Branch/Branch.codeproj).
Set `exportGenericTemplates` to true. This ships the generic declaration text,
including generic bodies, initializer expressions and comments within those
templates. Inspect metadata before distribution. Ordinary compiled functions
still have empty implementation blocks. A generic class definition necessarily
includes all its member implementations. Use `templateDependencies` for
fully qualified ordinary namespace helpers called by templates. Those helpers
stay compiled and are unavailable to consumer CODE. This is a language access
rule, not a security boundary. Use only trusted libraries and templates.

Open methods on shared classes specialize directly in the caller. A virtual
generic override across modules needs a closed method specialization so
the producer and consumer agree on a dispatch slot. Requests for closed
methods use an ordinary class owner. A parameterized owner such as
`Box<int>.map<string>` is unsupported. Use an open class template for such
local specializations. Generic aliases, raw data and external declaration
exports, Boolean constraint types directly in binary signatures and automatic
package resolution remain unsupported. Constraints on generic parameters
continue to work. Freestanding archives have no hosted TLS, object or
exception runtime.

## ABI 3 object and descriptor layout

The object root now has three preceding 64-bit words. The destruction
worklist link is at -24, the atomic weak count at -16 and the atomic strong
count at -8. String and array headers retain their earlier layouts.
One implicit weak reference lasts through field destruction. Weak handles
store the original branch view. Its first word remains the root address
until the final weak release. A compare-exchange increments the strong
count only when it is nonzero. The thread that decrements the count to
zero owns destruction and passes a worklist pointer as the second argument
of the field destructor. Only the last weak release frees the allocation.

The word immediately before each hosted dispatch table is reserved for
a descriptor pointer. Modular builds populate it with an immortal UTF-8
description produced in the allocating module. Branch offsets and positive
method indices retain their meaning. The exception base includes private
space for 24 immutable source frame pointers, shared across module calls.
Do not load ABI 2 artifacts into this runtime. Rebuild packages from source,
including their dependencies. Foreign C names retain their existing ABI.
