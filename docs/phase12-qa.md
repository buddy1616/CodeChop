# Phase 12 QA

Run these from the repository root on a Linux x64 host with the .NET 10 SDK,
LLVM 19 tools, a C compiler and GDB. The Python runner uses a new temporary
tree and checks each process exit status and output.

```sh
python3 scripts/test-phase12.py
bash scripts/test-lifetime.sh
python3 scripts/test-phase12.py --bench
```

The optional `--cross` run adds Windows x64 under Wine and Linux ARM64
under QEMU user emulation. Set CODE_WINE to the Wine executable, configure
CODE_ARM64_CC and CODE_ARM64_SYSROOT as in [native tools](native.md), put
qemu-aarch64 on PATH and point CODE_ARM64_LOADER at its target library root.
Use CODEC_DLL to select a specific compiler build. For individual cases use
`codec run tests/phase12/Reflection.code` or another file in the same folder.

| Area | Fixture and expected behavior |
| --- | --- |
| Syntax | Constants and Shifts check numeric spelling, forward references, aliases, record layout and enums. The runner rejects malformed constants and cycles. |
| Reflection | Reflection checks dynamic type discovery, private member exclusion, constructor calls, argument types, repeated field names, generic names and thrown exceptions. |
| Resource lifetime | Lifetime releases a chain of 100,000 nodes and tests outward control transfers. WeakRace races acquisition with the last strong release. Unicode checks scalar indexing, surrogate rejection and native buffer cleanup. |
| Libraries | The runner builds library/Core and library/App from separate source trees, then checks the value 53, the imported weak field, downstream subclass identity and exception frames in both modules. |
| Debugging | Debug stops on line 3 with answer 42 and seed 31. The runner verifies DWARF, PDB source entries, incremental rebuilds and clean. Trace intentionally exits with an unhandled exception. |

## Benchmark sample

The benchmark rebuilds the consumer against a separately built dynamic library.
The two settings select LLVM code generation at O0 and O2 through llc, or
the corresponding Clang flag when using that driver. The compiler skips
reference count operations on known immortal literals, uses a fast path for
nonfinal strong releases and calls directly when a newly constructed receiver
has an exact declared implementation. The measurements below compare build
settings within Phase 12. They do not isolate the effects of those changes.

This sample used a shared Linux x64 AMD EPYC 9V74 host, .NET SDK 10.0.405
and LLVM 19.1.7. Each runtime is the median of five separate process runs
including startup. A normal loop does 200,000 iterations. Reflection uses
5,000 reads with boxing and checked extraction. The two workers perform
100,000 increments each. The benchmark checks identical nonzero checksums.

| Workload | O0 ms | O2 ms | Checksum |
| --- | ---: | ---: | ---: |
| Arithmetic | 5.26 | 2.22 | 1599970 |
| Function call | 5.12 | 3.89 | 1999961 |
| Construction and destruction | 62.50 | 44.45 | 1800000 |
| Reference ownership | 17.75 | 5.65 | 1400000 |
| Multiple inheritance dispatch | 38.49 | 27.88 | 1600000 |
| Generic specialization | 6.25 | 15.49 | 1000000 |
| Arrays | 12.54 | 5.39 | 800000 |
| List | 36.57 | 32.62 | 600000 |
| Concurrent increments | 32.68 | 26.15 | 200000 |
| Dynamic library | 21.46 | 9.99 | 1600000 |
| Reflective read | 15.60 | 3.13 | 35000 |

O0 took 4.380 seconds to build a 225,784-byte executable. O2 took
6.214 seconds to build a 176,632-byte executable. Other regression tests
ran concurrently. Timings varied across runs, including which setting
was faster for some workloads. Repeat on an idle host before drawing
performance conclusions. Sizes exclude the shared library and debug data.
