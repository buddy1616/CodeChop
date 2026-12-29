#!/usr/bin/env python3
"""Boot the CODE demo from a temporary, read-only FAT USB device under OVMF."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time

repo = Path(__file__).resolve().parents[1]
project = repo / "examples/Firmware/Hello.codeproj"
output = project.parent / "bin"
firmware = Path(os.environ.get("OVMF_DIR", "/usr/share/OVMF")).resolve()
qemu = shutil.which("qemu-system-x86_64")
if not qemu or not (firmware / "OVMF_CODE_4M.fd").exists() or not (firmware / "OVMF_VARS_4M.fd").exists():
    raise SystemExit("QEMU and OVMF 4M required. Set PATH and OVMF_DIR.")
subprocess.run(["dotnet", "run", "--project", "CODE.CLI", "--", "build", str(project)],
               cwd=repo, check=True)
expected = b"Hello, World!\nPowered by CODE.\n\nPress any key to exit.\n"
with tempfile.TemporaryDirectory() as temp:
    work = Path(temp)
    shutil.copyfile(firmware / "OVMF_VARS_4M.fd", work / "vars.fd")
    boot = work / "media/EFI/BOOT"
    boot.mkdir(parents=True)
    shutil.copyfile(output / "media/EFI/BOOT/BOOTX64.EFI", boot / "BOOTX64.EFI")
    serial = work / "serial.log"
    serial.touch()
    paths = []
    for directory in os.environ.get("QEMU_DATA_DIRS", "").split(os.pathsep):
        if directory:
            paths.extend(["-L", str(Path(directory).resolve())])
    command = [
        qemu, *paths, "-machine", "q35", "-accel", "tcg", "-m", "256",
        "-net", "none", "-display", "none", "-no-reboot", "-serial", "file:serial.log",
        "-monitor", "stdio",
        "-drive", f"if=pflash,format=raw,unit=0,readonly=on,file={firmware}/OVMF_CODE_4M.fd",
        "-drive", "if=pflash,format=raw,unit=1,file=vars.fd",
        "-device", "qemu-xhci", "-drive", "if=none,id=media,format=raw,readonly=on,file=fat:media",
        "-device", "usb-storage,drive=media,bootindex=1"
    ]
    with subprocess.Popen(command, cwd=work, stdin=subprocess.PIPE, stdout=subprocess.DEVNULL) as vm:
        def wait_for(message):
            deadline = time.monotonic() + 90
            while vm.poll() is None and time.monotonic() < deadline:
                capture = serial.read_bytes().replace(b"\r", b"")
                if message in capture:
                    return
                time.sleep(0.2)
            raise RuntimeError(f"Expected {message!r}. Serial output: {serial.read_bytes()[-1500:]!r}")

        try:
            wait_for(expected)
            print(expected.decode(), end="")
            vm.stdin.write(b"screendump screen.ppm\nsendkey spc\n")
            vm.stdin.flush()
            wait_for(b'"UiApp"')
            shutil.copyfile(work / "screen.ppm", output / "screen.ppm")
            print("PASS OVMF USB boot, console output and return to firmware")
        finally:
            if vm.poll() is None:
                vm.terminate()
            vm.wait(timeout=10)
            shutil.copyfile(serial, output / "serial.log")
