"""Linux / WSL. Pass the paths to serial.elf and filter.elf. No disk, network or host devices."""
import argparse
from contextlib import contextmanager
import json
import os
from pathlib import Path
from select import select
import socket
import subprocess
import tempfile
import time


def expect(condition, message):
    if not condition:
        raise RuntimeError(message)


@contextmanager
def machine(image):
    with tempfile.TemporaryDirectory() as work:
        path = Path(work) / "monitor"
        bios = ["-L", os.environ["QEMU_BIOS"]] if "QEMU_BIOS" in os.environ else []
        with subprocess.Popen([
            "qemu-system-i386", *bios, "-nodefaults", "-nic", "none", "-display", "none",
            "-vga", "std", "-no-reboot", "-qmp", f"unix:{path},server=on,wait=off",
            "-serial", "stdio", "-device", "isa-debug-exit,iobase=0xf4,iosize=4",
            "-kernel", str(image.resolve())
        ], stdin=subprocess.PIPE, stdout=subprocess.PIPE, bufsize=0, cwd=work) as guest:
            try:
                with socket.socket(socket.AF_UNIX) as control:
                    limit = time.monotonic() + 10
                    while not path.exists() and guest.poll() is None and time.monotonic() < limit:
                        time.sleep(0.02)
                    control.settimeout(5)
                    control.connect(str(path))
                    with control.makefile("rb") as events:
                        expect("QMP" in json.loads(events.readline()), "missing QMP greeting")

                        def request(command, **args):
                            packet = {"execute": command, "arguments": args}
                            control.sendall(json.dumps(packet).encode() + b"\n")
                            while True:
                                reply = json.loads(events.readline())
                                if "event" not in reply:
                                    expect("return" in reply, reply)
                                    return reply["return"]

                        request("qmp_capabilities")
                        yield guest, request, Path(work)
            finally:
                if guest.poll() is None:
                    guest.kill()
                guest.wait(timeout=5)


def read(guest, count):
    result = bytearray()
    limit = time.monotonic() + 5
    while len(result) < count:
        expect(select([guest.stdout], [], [], max(0, limit - time.monotonic()))[0], "guest timeout")
        part = guest.stdout.read(count - len(result))
        expect(part, f"guest stopped early, code {guest.poll()}")
        result.extend(part)
    return bytes(result)


def terminal(image):
    with machine(image) as (guest, request, work):
        expect(read(guest, 1) == b">", "missing boot prompt")
        guest.stdin.write(b"vela\r!b")
        expect(read(guest, 5) == b"VELAb", "UART or persistent state failed")
        request("human-monitor-command", **{"command-line": "sendkey a"})
        expect(read(guest, 1) == b"a", "PS/2 input failed")
        screen = work / "screen.bin"
        request("pmemsave", val=0xb8000, size=14, filename=str(screen))
        expect(screen.read_bytes()[::2] == b">VELAba", "VGA text mismatch")
        guest.stdin.write(b"\x04")
        expect(guest.wait(timeout=5) == 1, "unexpected isa-debug-exit code")
    print("Multiboot, COM1, PS/2, VGA, state and shutdown passed")


def periodic(image):
    with machine(image) as (guest, _, _work):
        expect(read(guest, 3) == b"\0\0\0", "wrong initial state")
        for sample, expected in [(128, [64, 96, 112, 120, 124, 126, 127]),
                                 (32, [79, 55, 43, 37, 34, 33, 32])]:
            guest.stdin.write(bytes([sample]))
            # A few previous samples can be queued while the host schedules the test.
            expect(bytes(expected) in read(guest, 24), "filter trace mismatch")
    print("PIT releases and both serial sample transitions passed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("serial", type=Path)
    parser.add_argument("filter", type=Path)
    args = parser.parse_args()
    terminal(args.serial)
    periodic(args.filter)
