# CODE projects and local dependencies

A project is a UTF-8 JSON file with a .codeproj extension. Paths in a project
resolve from its own directory. CLI paths resolve from the working directory.
See [the four-project example](../examples/Projects/README.md).

## Reference a library

```json
{
  "outputName": "Viewer",
  "entryPoint": "Freeball",
  "projectReferences": [
    "../Widgets/Widgets.codeproj",
    {"path": "../Graphics/Graphics.codeproj", "version": "1.2.0"}
  ],
  "compiledReferences": [
    {"path": "../vendor/Text.codemeta", "version": "2.0.0"}
  ],
  "librarySearchPaths": ["../vendor", "../vendor/runtime"]
}
```

Both arrays accept strings or objects with a path and an optional exact numeric
version. Use the same number of components as the producer (1.2 and 1.2.0
are different). A reference never triggers a download. See [packages](packages.md) for version ranges and explicit restoration.

Use projectReferences for independently built StaticLibrary and DynamicLibrary
projects. No project entry point is needed for a library. Its exports, version
(default 1.0.0) and ABI 3 metadata determine what consumers can use. The
compiler excludes nested referenced project directories from recursive
application source discovery. Keep projects in separate directories. Use
additionalSources or a references group's sources only when files really
belong to the current compilation. Exclude individual source files with exclude.
Do not also include referenced projects as source groups.

The compiler visits prerequisites before their consumers, once per project
path and effective target. A project's explicit target must match its consumer
when used as a dependency. Otherwise the dependency inherits the consumer's
target. A CLI --target overrides the target of each root. Windows and Linux
hosted projects support static and dynamic libraries. Freestanding projects
support static archives. UEFI retains its existing source and native inputs.

## Precompiled distribution

Use compiledReferences for explicit .codemeta paths. The compiler indexes
explicit references before following metadata edges. It reuses an exact matching
identity already supplied by a project or another reference. For an unresolved
name it looks for Name.codemeta beside the requesting metadata, then in
librarySearchPaths, then the applicable native reference search paths.
Companion binaries follow the same local-first rule. The first matching path
must validate. A conflicting local file is an error, even if another search
directory contains a compatible file.

Distribute the metadata for each library together with its named archive,
shared object or DLL and import library. Include transitive metadata and
artifacts as well. Metadata records exact dependency interface fingerprints,
artifact SHA-256 digests, embedded archive identities and native runtime file
hashes. Use trusted files. The checks detect inconsistencies and do not
authenticate a publisher. Rebuild older ABI 2 dynamic libraries that used
static dependencies before the embedded archive information was recorded.

Ordinary symbol lookup and access rules apply throughout the graph.
Unambiguous exported names need no import declaration. Use a qualified name or
a def alias for ambiguous short names. Two libraries cannot publish the same
fully qualified identity. Repeated references to one distribution are allowed.

Static archives contribute code at link time. A dynamic library includes its
static dependencies and exposes their ABI entry points to its consumers.
The final application then links against that provider instead of linking a
second copy of the embedded archive. Two independent dynamic providers that
both embed the same static library are rejected. Use one shared dynamic
dependency for that topology. Multiple static consumers of a common archive
can share it at the final link. List third-party object and archive paths in
references[].linkInputs. List required application-owned native runtime
files in references[].deploy. Libraries pass those files along to consumers.
System libraries remain the host's responsibility.

## Solutions and commands

A .codesln contains projects and startupProject, both relative to the solution.
The startup project must be listed. Projects reachable through references can
be omitted from the list. Independent entries are also built. The compiler
checks the graph for cycles before compiling any project.

```sh
codec dependencies Demo.codesln
codec build Demo.codesln
codec rebuild Demo.codesln
codec run Demo.codesln -- "one argument"
codec clean Demo.codesln
```

The same commands accept a .codeproj. With no arguments, build, rebuild,
clean, run and dependencies select the only
.codesln in the current directory, even when projects are present. Run launches
its startup project. Without a solution they select the only local .codeproj.
When neither exists, build, rebuild and run select a single local .code file.
Multiple matches at the first matching level require an explicit path.

The dependencies command prints names, versions, targets and kinds without
building, deploying or executing anything. It can inspect unbuilt projects.
Precompiled references require their metadata and binaries to be present.
Build and rebuild print per-project status followed by the selected path.
Run preserves application output and exit status. A build failure stops
execution, identifies the failed project and reports blocked consumers.
Custom -o and --boot-dir apply to the startup project only.

## Incremental builds and cleanup

A successful project build writes a .codebuild.json receipt beside the
artifact under `bin/<target>` by default. It records the project owner,
input fingerprint and SHA-256 digests of expected outputs. The fingerprint
covers source paths and bytes (including additional and relevant standard
library sources), configuration, effective build options, compiler module
identity, ABI, tool binaries, dependency metadata, native inputs and deployed
files. An unchanged timestamp cannot hide a content change. Missing or damaged
products trigger a build. Rebuild forces compilation throughout the graph.
Only successful builds replace the receipt. Use rebuild after changing
system SDKs, host libraries or tools invoked indirectly by the linker.

Clean traverses referenced projects and removes recorded default outputs
whose hashes still match, their receipts and tracked shared library copies.
It does not recursively remove output folders. Edited products, unknown
files, sources, external precompiled distributions, boot staging copies and
custom -o destinations are left alone. Clean before renaming a project,
changing its output name or removing references to avoid orphaned artifacts.
Select the original target to clean a cross-build.

## Debug and optimization options

`"debug": true` enables source debug metadata in a .codeproj. Pass
`--debug` to enable it for one command, including a discovered input.
The independent Boolean `optimize` selects LLVM code generation at O2
instead of the default O0. Keep it off for predictable stepping.
Project cache fingerprints include these flags. PDBs from linked Windows
outputs are tracked alongside the executable or DLL as `output.exe.pdb`
or `output.dll.pdb`. Clean removes owned, unchanged sidecars.
