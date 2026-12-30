#!/usr/bin/env python3
"""Boot the CODE demo from a temporary, read-only FAT USB device under OVMF."""
import argparse
import struct
import hashlib
import os
import re
from pathlib import Path
import shutil
import subprocess
import tempfile
import time

output = Path(__file__).resolve().parent / "bin"
firmware = Path(os.environ.get("OVMF_DIR", "/usr/share/OVMF")).resolve()
qemu = shutil.which("qemu-system-x86_64")
if not qemu or not (firmware / "OVMF_CODE_4M.fd").exists() or not (firmware / "OVMF_VARS_4M.fd").exists():
    raise SystemExit("QEMU and OVMF 4M required. Set PATH and OVMF_DIR.")
parser = argparse.ArgumentParser()
messages = {
    "normal": b"ChopOS kernel loaded.",
    "missing": b"Cannot read ChopOS kernel.elf",
    "invalid": b"Invalid ELF kernel.",
    "unavailable": b"Kernel fixed load range unavailable.",
}
parser.add_argument("--case", choices=messages, default="normal")
case = parser.parse_args().case
expected = messages[case]
with tempfile.TemporaryDirectory() as temp:
    work = Path(temp)
    shutil.copyfile(firmware / "OVMF_VARS_4M.fd", work / "vars.fd")
    boot = work / "media/EFI/BOOT"
    boot.mkdir(parents=True)
    shutil.copyfile(output / "media/EFI/BOOT/BOOTX64.EFI", boot / "BOOTX64.EFI")
    kernel = output.parent / "Kernel/bin/freestanding-x64/kernel.elf"
    (work / "media/ChopOS").mkdir()
    payload = bytearray(kernel.read_bytes())
    start = struct.unpack_from("<Q", payload, 80)[0]
    end = start + struct.unpack_from("<Q", payload, 96)[0]
    status = b"Page release passed"
    if status not in payload or status in (boot / "BOOTX64.EFI").read_bytes():
        raise RuntimeError("Expected kernel-only status text")
    if case == "invalid":
        struct.pack_into("<Q", payload, 136, start)  # overlapping segments
        struct.pack_into("<Q", payload, 144, start)
    if case == "unavailable":
        # Above guest RAM. Alter the test copy only.
        for field in (24, 80, 88, 136, 144):
            value = struct.unpack_from("<Q", payload, field)[0]
            struct.pack_into("<Q", payload, field, value - start + 0x40000000)
    if case != "missing":
        (work / "media/ChopOS/kernel.elf").write_bytes(payload)
    media = "fat:media"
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
        "-device", "qemu-xhci", "-drive", f"if=none,id=media,format=raw,readonly=on,file={media}",
        "-device", "usb-storage,drive=media,bootindex=1"
    ]
    monitor = work / "monitor.log"
    with monitor.open("wb") as log, subprocess.Popen(command, cwd=work, stdin=subprocess.PIPE, stdout=log) as vm:
        def wait_for(message):
            deadline = time.monotonic() + 30
            while vm.poll() is None and time.monotonic() < deadline:
                capture = serial.read_bytes().replace(b"\r", b"")
                if message in capture:
                    return
                time.sleep(0.2)
            raise RuntimeError(f"Expected {message!r}. Serial output: {serial.read_bytes()[-1500:]!r}")

        try:
            wait_for(expected)
            if case != "normal":
                print("PASS loader refused", case)
                raise SystemExit(0)
            for i in range(60):
                capture = work / f"frame{i}.ppm"
                vm.stdin.write(f"screendump {capture.name}\n".encode())
                vm.stdin.flush()
                time.sleep(1)
                if capture.exists():
                    shutil.copyfile(capture, output / "screen.ppm")
                    image = capture.read_bytes()
                    # Full reference frame, including all six lines, on OVMF at 1280x800.
                    if hashlib.sha256(image).hexdigest() != "a00effa86c1dfb4ba5a0f8eba3871b4022103c3aa1c6fd9e57afab269701cf7f":
                        capture.unlink()
                        continue
                    vm.stdin.write(b"info registers\n")
                    vm.stdin.flush()
                    time.sleep(0.3)
                    flags = re.findall(rb"RIP=([a-fA-F0-9]+) RFL=([a-fA-F0-9]+).*HLT=(\d)", monitor.read_bytes())
                    if (flags and start <= int(flags[-1][0], 16) < end
                            and flags[-1][2] == b"1" and not int(flags[-1][1], 16) & 512):
                        print("PASS independent ELF status screen and halt inside kernel with IF clear")
                        break
            else:
                raise RuntimeError("Missing framebuffer pattern or halted CPU")
        finally:
            shutil.copyfile(monitor, output / "monitor.log")
            if vm.poll() is None:
                vm.terminate()
            vm.wait(timeout=10)
            shutil.copyfile(serial, output / "serial.log")
