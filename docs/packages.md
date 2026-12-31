# CODE binary packages · format 1

A repository can be a folder shared between developers or a directory on
an HTTPS server. There is no default feed or sign-in. Only use repositories
and packages you trust. Packages contain native code. SHA-256 detects changes
relative to a trusted index or lock. **It does not authenticate a publisher.**
Review changes to repository settings, lock files and hashes before running
code. Restore has no installation scripts or package hooks.

## Produce and publish

```json
{
  "outputName": "Numbers",
  "outputType": "StaticLibrary",
  "packageId": "buddy.numbers",
  "version": "1.0.0",
  "description": "Integer utilities",
  "exports": ["Numbers.offset"],
  "packageFiles": ["README.md", "LICENSE", "Main.code"]
}
```

Omit packageFiles for a binary-only release. ID defaults to the output
name, normalized to lowercase. Use ASCII alphanumerics separated by single
dots, hyphens or underscores, at most 100 characters. Reserved Windows
device names are invalid. The library and CODE namespace retain their
original names. Versions have three decimal components without leading
zeros, each within the signed 32-bit nonnegative range.

```sh
codec pack Numbers.codeproj --target linux-x64 --output out
codec package publish out/buddy.numbers.1.0.0.linux-x64.codepkg --repository Repository
```

Pack uses existing build receipts, defaults to bin/<target> and accepts
a project or solution. Pack and restore use the usual solution-first lookup
when the path is omitted. Pack visits all reachable static and dynamic
libraries in dependency order and skips executables. Publish every required
package, including local project dependencies. An unrepresented compiled
dependency fails packing. Convert it to a project or package reference first.
Generic library metadata follows [ABI 2](../SPEC.md), including the existing
opt-in requirement for exported templates. Bundling source changes no exports.

## Consume

```json
{
  "outputName": "App",
  "entryPoint": "Freeball",
  "packageSources": {
    "local": "../Repository",
    "private": "https://packages.example.com/code"
  },
  "packageReferences": [
    {"id": "buddy.numbers", "version": ">=1.0.0 <2.0.0", "source": "local"}
  ]
}
```

Paths resolve from the project. The following commands manage references.

```sh
codec package search numbers --source local
codec package add buddy.numbers --version ">=1.0.0" --source local --project App.codeproj
codec package list
codec restore
codec dependencies
codec run
codec package remove buddy.numbers --project App.codeproj
codec restore
```

Add inserts or replaces a requirement. Remove deletes it. Both edit JSON
without contacting repositories. Use --project with multi-project solutions.
Search reads configured indexes. A package cannot add a repository. Select
a source explicitly when multiple indexes offer the same identity. Compiled
dependencies inherit their parent's source unless explicitly selected in
the consuming graph. Use consistent source aliases across projects.

Restore solves each target together across the solution. Exact 1.0.0,
minimum >=1.0.0 and bounded >=1.0.0 <2.0.0 requirements are supported.
The resolver tries locked choices first, then descending numeric versions
in reference order, backtracking on conflicts. Compiled dependencies specify
exact versions and interface fingerprints. A higher version alone cannot
satisfy a different compiled interface. Separate solutions can be used for
independent consumers with incompatible requirements. Search is limited to
256 selected packages and 10,000 resolution attempts per target.

Commit each referencing project's sibling .codelock. Its targets object
maps target names to ID-ordered arrays of manifest, sha256, source and
origin records. Absolute local sources use a logical local alias. Keep that
alias mapped to the intended repository. No cache path is required.

| Command | Effect |
|---|---|
| codec restore | Reuse valid locked selections and resolve changes |
| codec restore --locked | Require existing compatible selections and leave the lock untouched |
| codec restore --update | Reconsider versions, preferring the highest compatible choices |
| codec restore --offline | Use cached selections and local repositories only |
| codec restore --target win-x64 | Resolve a second target while retaining other targets |

Offline combines with locked or update. Build, rebuild, run, dependencies
and pack never fetch packages. Clean leaves the cache and locks intact.
A cache miss requires restore. For a damaged cache entry, delete only its
hash directory and restore again with --locked. Cache roots are
%LOCALAPPDATA%/CODE/Packages and ~/.cache/code/packages. CODE_PACKAGE_CACHE
overrides the root. Each ID/version/target/archive-hash directory holds the
archive, a local origin receipt and verified files. Installation stages in
a sibling directory before rename. Artifact hashes, metadata, target, ABI,
interface and lock selections participate in validation or build fingerprints.

## Archive and static repository layout

A .codepkg is a ZIP of flat files with manifest.json, <library>.codemeta,
the primary .a, .so, .lib or .dll, a Windows import library if needed, and
native link and runtime files recorded by the compiler. Declare native
deployment inputs in the project's references. Optional files use the
extra- prefix. Included CODE source gets an additional .txt suffix so that
application source discovery cannot compile it. File basenames must be
unique and portable. The reader rejects directories, traversal, absolute
paths, links, case collisions, oversized archives and unlisted files. Limits
are 512 entries, a 4 MiB manifest and 256 MiB each for archive and total extracted bytes.

The manifest records format 1, id, version, target, abi 2, library,
fingerprint, optional description, dependencies and files. Each dependency
has id, version, library and fingerprint. The files object maps each payload
basename to uppercase SHA-256. The archive hash covers the manifest too.

The repository root contains index.json, a JSON array of objects with
manifest and sha256 fields, and archives named
<ID>.<version>.<target>.codepkg. Publish serializes local writers, installs
the validated archive first and atomically replaces the index. Repeating
identical bytes is safe. A changed release requires a new version.
For static hosting upload the archives first and replace index.json last.
Serve direct HTTPS GET requests without redirects, embedded credentials,
query strings or fragments. The index limit is 16 MiB. Explicit HTTP is
limited to localhost, 127.0.0.1 or [::1] for development.

See the [standalone Windows exercise](../examples/Packages/README.md).
