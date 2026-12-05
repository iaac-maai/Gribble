"""Breakpoint engine core: the bridge between Grasshopper and a hidden Blender.

A background thread listens on a localhost TCP port and only does socket I/O.
Each request is queued for Blender's main thread (bpy must never be touched
from another thread), handled there, and the reply is sent back.

Wire format (docs/protocol.md): 4-byte big-endian length + UTF-8 JSON, both
ways. Every request gets exactly one reply with "ok": true/false.

Features plug in by registering a handler:

    from breakpoint_engine import handler

    @handler("collapse")
    def collapse(msg):
        ...
        return {"ok": True, ...}
"""

import json
import os
import queue
import socket
import struct
import threading
import time
import traceback

HOST = "127.0.0.1"
DEFAULT_PORT = 28770
MAX_MESSAGE = 512 * 1024 * 1024
REPLY_TIMEOUT = 1800.0  # long simulations are allowed

_handlers = {}
_inbox = queue.Queue()      # items: (message dict, reply queue)
_server = None
state = {"quit": False, "requests": 0}


def handler(kind):
    """Decorator: register a function that answers messages of this type."""
    def register(fn):
        _handlers[kind] = fn
        return fn
    return register


@handler("ping")
def _ping(msg):
    import bpy
    return {"ok": True, "blender": bpy.app.version_string,
            "background": bpy.app.background, "features": sorted(_handlers)}


@handler("quit")
def _quit(msg):
    state["quit"] = True
    return {"ok": True}


# ---------------------------------------------------------------- networking

def _recv_exact(conn, n):
    buf = bytearray()
    while len(buf) < n:
        chunk = conn.recv(min(n - len(buf), 1 << 20))
        if not chunk:
            return None
        buf.extend(chunk)
    return bytes(buf)


def _send_frame(conn, obj):
    data = json.dumps(obj).encode("utf-8")
    conn.sendall(struct.pack(">I", len(data)) + data)


class _Server(threading.Thread):
    def __init__(self, port):
        super().__init__(daemon=True, name="BreakpointServer")
        self.port = port
        self.halt = threading.Event()
        self.ready = threading.Event()
        self.error = None

    def run(self):
        try:
            sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            if os.name != "nt":  # on Windows this would allow double binding
                sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            sock.bind((HOST, self.port))
            sock.listen(8)
            sock.settimeout(0.5)
        except OSError as exc:
            self.error = "Port %d unavailable: %s" % (self.port, exc)
            self.ready.set()
            return
        self.ready.set()
        with sock:
            while not self.halt.is_set():
                try:
                    conn, _ = sock.accept()
                except socket.timeout:
                    continue
                except OSError:
                    break
                with conn:
                    self._serve(conn)

    def _serve(self, conn):
        conn.settimeout(30.0)
        try:
            while not self.halt.is_set():
                header = _recv_exact(conn, 4)
                if header is None:
                    return
                (length,) = struct.unpack(">I", header)
                if length > MAX_MESSAGE:
                    _send_frame(conn, {"ok": False, "error": "message too large"})
                    return
                body = _recv_exact(conn, length)
                if body is None:
                    return
                box = queue.Queue(maxsize=1)
                _inbox.put((json.loads(body.decode("utf-8")), box))
                try:
                    reply = box.get(timeout=REPLY_TIMEOUT)
                except queue.Empty:
                    reply = {"ok": False, "error": "Blender did not answer within %d s" % REPLY_TIMEOUT}
                _send_frame(conn, reply)
        except ConnectionError:
            return  # client hung up
        except (OSError, ValueError) as exc:
            print("Breakpoint: bad request:", exc, flush=True)


# ------------------------------------------------------------ main thread

def process_pending():
    """Handle every queued request. Call from Blender's main thread only."""
    handled = 0
    while True:
        try:
            msg, box = _inbox.get_nowait()
        except queue.Empty:
            return handled
        kind = msg.get("type")
        fn = _handlers.get(kind)
        t0 = time.perf_counter()
        try:
            reply = fn(msg) if fn else {"ok": False, "error": "unknown request type %r" % kind}
        except Exception as exc:  # keep the engine alive on a bad request
            traceback.print_exc()
            reply = {"ok": False, "error": "%s: %s" % (type(exc).__name__, exc)}
        reply.setdefault("ms", (time.perf_counter() - t0) * 1000.0)
        box.put(reply)
        state["requests"] += 1
        handled += 1


def start(port=DEFAULT_PORT):
    """Start listening. Returns None on success, an error message otherwise."""
    global _server
    stop()
    _server = _Server(port)
    _server.start()
    _server.ready.wait(2.0)
    return _server.error


def stop():
    global _server
    if _server is not None:
        _server.halt.set()
        _server.join(2.0)
        _server = None
