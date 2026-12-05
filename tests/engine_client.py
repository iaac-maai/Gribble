"""Test helper: start the headless engine and talk to it like Grasshopper does."""

import glob
import json
import os
import socket
import struct
import subprocess
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ENGINE = os.path.join(ROOT, "src", "blender", "engine.py")


def find_blender():
    custom = os.environ.get("BREAKPOINT_BLENDER")
    if custom:
        return custom
    found = glob.glob(r"C:\Program Files\Blender Foundation\Blender*\blender.exe")
    if not found:
        raise SystemExit("Blender not found: set BREAKPOINT_BLENDER to blender.exe")
    return sorted(found)[-1]


def _recv_exact(sock, n):
    buf = bytearray()
    while len(buf) < n:
        chunk = sock.recv(n - len(buf))
        if not chunk:
            raise ConnectionError("engine closed the connection")
        buf.extend(chunk)
    return bytes(buf)


def request(msg, port, timeout=120):
    data = json.dumps(msg, separators=(",", ":")).encode("utf-8")
    with socket.create_connection(("127.0.0.1", port), timeout=3) as sock:
        sock.settimeout(timeout)
        sock.sendall(struct.pack(">I", len(data)) + data)
        (length,) = struct.unpack(">I", _recv_exact(sock, 4))
        return json.loads(_recv_exact(sock, length).decode("utf-8"))


class Engine:
    """Context manager: a fresh headless engine on its own port."""

    def __init__(self, port, log):
        self.port, self.log = port, log

    def __enter__(self):
        os.makedirs(os.path.dirname(self.log), exist_ok=True)
        self.proc = subprocess.Popen(
            [find_blender(), "-b", "--factory-startup", "--python", ENGINE, "--",
             "--port", str(self.port), "--parent-pid", str(os.getpid()), "--log", self.log],
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        for _ in range(300):
            if self.proc.poll() is not None:
                raise RuntimeError("engine exited while starting, see " + self.log)
            try:
                request({"type": "ping"}, self.port, timeout=5)
                return self
            except OSError:
                time.sleep(0.2)
        raise RuntimeError("engine did not start, see " + self.log)

    def request(self, msg, timeout=120):
        return request(msg, self.port, timeout)

    def __exit__(self, *exc):
        if self.proc.poll() is None:
            try:
                request({"type": "quit"}, self.port, timeout=5)
                self.proc.wait(15)
            except Exception:
                self.proc.kill()


def check(cond, label):
    print(("PASS  " if cond else "FAIL  ") + label, flush=True)
    if not cond:
        raise SystemExit(1)
