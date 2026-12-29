# Phase 9.1 verification

The [CODE demo](../examples/Firmware/Hello.code) uses the requested entry signature and console calls unchanged. The library uses lower camelCase wrappers for memory services and preserves UEFI capitalization on native table fields. Unbound table slots are opaque pointers. No C shim or hosted runtime enters the demo.

| Stage | Observed result |
| --- | --- |
| Compilation | LLVM 19 llc and Clang each produced x64 native code. |
| Linking | LLD linked the EFI application. The separate freestanding ELF64 relocatable module linked into and ran in a native test harness. |
| Image validation | AMD64 PE32+ EFI application, executable entry point, base relocations and no hosted imports. |
| Emulated firmware | QEMU 10.0.13, q35 TCG and OVMF 2025.02 booted the staged removable-media image without a guest OS. Space returned control to the firmware UI. |
| Physical hardware | Untested. The image is unsigned. Secure Boot acceptance is unverified. |

## Reproduce on Linux x64

Follow the [toolchain and boot instructions](../README.md#boot-verification). Run from the repository root.

```sh
bash scripts/test-firmware.sh
python3 scripts/test-uefi.py
```

The second test checks these serial lines before sending the key and looking for OVMF's UiApp. Other firmware builds may use different serial logging. The script saves serial.log and screen.ppm under examples/Firmware/bin.

```text
Hello, World!
Powered by CODE.

Press any key to exit.
```

![Captured OVMF framebuffer](uefi-hello.png)

## Scope of the checks

OVMF exercised screen clearing, text output, event waiting and keyboard input. The [protocol fixture](../tests/firmware/Protocols.code) and [test host](../tests/firmware/host.c) separately exercised Microsoft x64 callbacks including pool and page allocation, release, memory map outputs, stall, status propagation and UTF-16 conversion. Those memory and delay calls were simulated.

Set GNU_EFI_INCLUDE to the directory containing efi.h for the optional [header checks](../tests/firmware/layout.c). GNU-EFI 3.0.18 confirmed the sizes, alignments and field offsets checked by the fixture, including ConIn, ConOut and BootServices at bytes 48, 64 and 96. The official UEFI site was inaccessible during verification. These checks cover the bound interfaces only.

Both hosted regression runs passed 236 checks each, including Linux execution and Windows execution through Wine. Native interop, lifetime and bundled toolchain checks also passed. QEMU, OVMF and GNU-EFI are test dependencies only.

## Phase 9.2 USB checks

Run `dotnet run --file tests/UsbTests.cs` from the repository root for the simulated provider and real CODE compilation tests. On Linux with PowerShell 7 on PATH, `python3 scripts/test-storage.py` exercises the embedded Windows script against fake CIM and Storage commands. The mock replaces the Windows administrator check. These tests cannot establish Windows cmdlet compatibility or real hardware behavior.

With dosfstools and mtools in addition to the VM prerequisites, `python3 scripts/test-uefi.py --fat32` creates a temporary partitioned disk image, copies and compares the staged EFI bytes and boots it as read-only USB storage. This passed with the demo output and keyboard return shown above. The image uses an MBR FAT32 partition and is built independently of Windows formatting. No physical drive was modified.
