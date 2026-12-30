# ChopOS two-image QA

[Boot.code](Loader/Boot.code) runs as an EFI application. [Main.code](Kernel/Main.code) runs as a separately linked System V ELF kernel. This example is self-contained in CodeChop. The Phase 9.3 single-image project remains available separately.

![Six lines rendered by the independent kernel under OVMF](screen.png)

## Windows x64 build and deployment

Run from the CodeChop repository root in Command Prompt. Install the .NET 10 SDK and LLVM 19 or newer with llc or clang, lld-link and ld.lld. Adjust the LLVM directory if needed.

```bat
set "CODE_LLVM_BIN=C:\Program Files\LLVM\bin"
dotnet build CodeChop.sln -c Release
set "CODEC=%CD%\CODE.CLI\bin\Release\net10.0\codec.exe"
set "KERNEL=%CD%\examples\ChopOS\Kernel\bin\freestanding-x64\kernel.elf"
"%CODEC%" build examples\ChopOS\Kernel\Kernel.codeproj
"%CODEC%" build examples\ChopOS\Loader\Loader.codeproj
"%CODE_LLVM_BIN%\llvm-readobj.exe" --file-headers --program-headers "%KERNEL%"
```

Expect ELF64, machine x86-64, executable type, two loadable segments and an entry in the executable segment. The default kernel starts at 32 MiB. The loader reads the address from the image. If firmware reports the fixed range unavailable, select another page-aligned address in [Kernel.codeproj](Kernel/Kernel.codeproj), rebuild the kernel and redeploy both images.

Use a **dedicated backed-up FAT32 USB**. From an administrator Command Prompt at the same location with the same variables, replace F with its actual drive letter. Review the physical identity, both payload paths and proposed writes before confirming.

```bat
"%CODEC%" build examples\ChopOS\Loader\Loader.codeproj -bootusb F -noformat -bootkernel "%KERNEL%"
```

The command preserves unrelated files and replaces both boot files. Omitting `-noformat` **erases the selected partition** after confirmation. See [USB safeguards](../../SPEC.md#usb-deployment). A failed deployment can leave mismatched files. Redeploy and verify both before booting. To check the deployed hashes independently, run

```bat
certutil -hashfile "%KERNEL%" SHA256
certutil -hashfile F:\ChopOS\kernel.elf SHA256
certutil -hashfile examples\ChopOS\Loader\bin\uefi-x64\Loader.efi SHA256
certutil -hashfile F:\EFI\BOOT\BOOTX64.EFI SHA256
```

Safely eject and select the USB in the one-time x64 UEFI boot menu. These unsigned development images require trusted test media. SHA-256 checks copying accuracy. The loader does not authenticate the kernel. Secure Boot may reject the loader.

## Expected behavior

The firmware console briefly prints `ChopOS kernel loaded.` The kernel then draws the six lines shown above. It allocates two distinct frames and writes and checks all 1,024 uint values on both pages. It frees them, rejects a double free and checks the free count. Any failed step stops the sequence. The CPU halts with maskable interrupts off. There is no keyboard or shutdown handler. Stop the VM or reset the dedicated test system.

The [handoff contract](../../StandardLibrary/README.md#kernel-boot-protocol) describes the identity mapping, descriptor, framebuffer and ownership requirements. This demo does not change the page tables.

## Standalone CODE checks

Use [Boot.code](Loader/Boot.code) as a standalone loader input with `"%CODEC%" examples\ChopOS\Loader\Boot.code --target uefi-x64 -o Loader.efi`. For a minimal independent kernel check, save the following as `Main.code` in a new directory with a copy of `Kernel.codeproj`. Build that project and substitute its kernel.elf in the deployment command.

```text
void kernelMain(Pointer<Kernel.BootInfo> boot) {
    let screen = @boot.value.display;
    Display.clear(screen, 0U);
    Display.text(screen, 20, 20, "Independent entry", 3, 16777215U);
    Kernel.PageAllocator pool;
    if (Kernel.initializePages(boot, @pool)) {
        let page = Kernel.allocatePage(@pool);
        if (page != 0) {
            let word = (Pointer<uint>)page;
            volatile word.value = 42U;
            if (volatile word.value == 42U && Kernel.freePage(@pool, page)) {
                Display.text(screen, 20, 60, "Page verified", 3, 16777215U);
            }
        }
    }
    while (true) { X64.halt(); }
}
```

## Automated QA

Run from the CodeChop root on Linux x64 with the SDK, LLVM, LLD, GNU binutils and a C compiler. The C harness only supplies synthetic inputs for tests. Both shipping images use CODE exclusively.

```sh
bash scripts/test-kernel.sh
dotnet run --file tests/UsbTests.cs
python3 examples/ChopOS/test-boot.py --case missing
python3 examples/ChopOS/test-boot.py --case invalid
python3 examples/ChopOS/test-boot.py --case unavailable
python3 examples/ChopOS/test-boot.py
```

The VM tests use qemu-system-x86_64 and OVMF_CODE_4M.fd and OVMF_VARS_4M.fd from OVMF_DIR or /usr/share/OVMF. Each run gets private variables and a temporary read-only FAT USB tree. The negative tests omit or alter only a disposable payload. The normal test requires the 1280×800 reference frame, checks the last status string is exclusive to the ELF, then verifies the halted instruction pointer lies inside its executable segment with IF clear. Inspect bin/serial.log, bin/screen.ppm and bin/monitor.log. Phase 9.4 has been tested under emulation only.
