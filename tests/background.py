"""Run against a disposable AOSP emulator with a Wi-Fi IPv4 address and no PIN."""
import argparse
import hashlib
import os
import re
import socket
import ssl
import subprocess
import threading
import time
import xml.etree.ElementTree as ET
from contextlib import contextmanager
from pathlib import Path

PACKAGE = "local.mic.relay"
APK = Path(__file__).resolve().parents[1] / "build" / "MicRelay.apk"


def check(condition, message):
    if not condition:
        raise AssertionError(message)


class Emulator:
    def __init__(self, serial):
        check(re.fullmatch(r"emulator-\d+", serial), "Use a disposable Android emulator")
        self.command = ["adb", "-s", serial]
        check(self.shell("getprop", "ro.kernel.qemu") == "1", "Emulator only")

    def adb(self, *args):
        return subprocess.check_output(self.command + list(args), timeout=30).decode("utf-8").strip()

    def shell(self, *args):
        return self.adb("shell", *args)

    def open(self):
        self.shell("input", "keyevent", "KEYCODE_WAKEUP")
        self.shell("wm", "dismiss-keyguard")
        self.shell("am", "start", "-W", "-n", PACKAGE + "/.MainActivity")

    def screen(self, expected, package=PACKAGE):
        for _ in range(3):
            xml = self.adb("exec-out", "uiautomator", "dump", "/dev/tty")
            if "</hierarchy>" not in xml:
                continue
            root = ET.fromstring(xml[:xml.index("</hierarchy>") + len("</hierarchy>")])
            nodes = {n.get("text"): n for n in root.iter("node") if n.get("package") == package}
            if expected in nodes:
                return nodes
        raise AssertionError("Missing phone UI text: " + expected)

    def tap(self, node):
        left, top, right, bottom = map(int, re.findall(r"\d+", node.get("bounds")))
        self.shell("input", "tap", str((left + right) // 2), str((top + bottom) // 2))

    @contextmanager
    def receiver(self):
        # adb forward targets loopback. The app listens on the Wi-Fi address only.
        ip = re.search(r"inet ([0-9.]+)/", self.shell("ip", "-4", "addr", "show", "wlan0"))[1]
        check(ip in self.screen("等待电脑连接"), "Wrong Wi-Fi address")
        port = self.adb("forward", "tcp:0", "tcp:42863")
        bridge = subprocess.Popen(self.command + [
            "shell", "toybox", "nc", "-s", "127.0.0.1", "-p", "42863", "-l",
            "-w", "10", "/system/bin/toybox", "nc", ip, "42861"])
        try:
            time.sleep(0.5)
            # As with the Windows receiver, authenticate the local self-signed
            # certificate by matching the pairing code before confirming.
            ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
            ctx.check_hostname = False
            ctx.verify_mode = ssl.CERT_NONE
            ctx.minimum_version = ctx.maximum_version = ssl.TLSVersion.TLSv1_2
            with socket.create_connection(("127.0.0.1", int(port)), timeout=8) as raw:
                with ctx.wrap_socket(raw) as link:
                    yield Receiver(link)
        finally:
            self.adb("forward", "--remove", "tcp:" + port)
            if bridge.poll() is None:
                bridge.terminate()
            bridge.wait(timeout=5)


class Receiver:
    """Count frames on one connection. Do not save or play any audio."""

    def __init__(self, link):
        self.link = link
        self.frames = self.mutes = self.waits = 0
        self.ended = threading.Event()
        self.error = None
        nonce = os.urandom(16)
        link.sendall(b"RM01" + nonce)
        phone = self.read(16)
        digest = hashlib.sha256(link.getpeercert(True) + nonce + phone).hexdigest().upper()
        self.code = "  ".join(digest[i:i+4] for i in (0, 4, 8))

    def read(self, size):
        data = bytearray()
        while len(data) < size:
            part = self.link.recv(size - len(data))
            if not part:
                raise EOFError
            data.extend(part)
        return data

    def confirm(self):
        self.link.sendall(b"Y")
        threading.Thread(target=self.receive, daemon=True).start()

    def receive(self):
        heartbeat = time.monotonic()
        try:
            while True:
                kind = self.read(1)[0]
                if kind == 1:
                    self.read(640)
                    self.frames += 1
                elif kind == 2:
                    self.mutes += 1
                elif kind == 0:
                    self.waits += 1
                else:
                    raise ValueError("Unexpected frame type")
                if time.monotonic() - heartbeat >= 0.8:
                    self.link.sendall(b"K")
                    heartbeat = time.monotonic()
        except (EOFError, ConnectionResetError):
            pass
        except Exception as error:
            self.error = error
        finally:
            self.ended.set()

    def verify(self, stage, duration, muted=False):
        frames, mutes = self.frames, self.mutes
        check(not self.ended.wait(duration), f"{stage}: lost connection ({self.error})")
        count = self.frames - frames
        if muted:
            check(count == 0 and self.mutes > mutes, "Mute must send status only")
        else:
            check(count >= 30 * duration, f"{stage}: only {count} frames")
        print(f"{stage}: {count} audio frames in {duration}s", flush=True)


def run(device, seconds):
    device.adb("install", "--no-incremental", "-r", "-g", str(APK))
    device.shell("am", "force-stop", PACKAGE)
    device.open()
    device.tap(device.screen("等待电脑连接")["持续传音"])
    with device.receiver() as pc:
        nodes = device.screen("核对配对码")
        check(pc.code in nodes, "Pairing codes differ")
        pc.confirm()
        time.sleep(1)
        check(pc.waits and not pc.frames, "Audio before phone approval")
        device.tap(nodes["配对码一致，开启麦克风"])
        device.screen("正在传音")
        pc.verify("Foreground", 2)

        device.shell("am", "start", "-W", "-a", "android.settings.SETTINGS")
        pc.verify("Background", seconds)
        device.shell("input", "keyevent", "KEYCODE_SLEEP")
        pc.verify("Locked", seconds)
        device.open()
        nodes = device.screen("正在传音")
        check(pc.code in nodes, "Pairing lost on return")

        device.tap(nodes["静音"])
        device.screen("恢复传音")
        device.shell("input", "keyevent", "KEYCODE_HOME")
        pc.verify("Muted in background", seconds, muted=True)
        device.open()
        nodes = device.screen("恢复传音")
        check(pc.code in nodes, "Pairing lost while muted")
        device.tap(nodes["恢复传音"])
        nodes = device.screen("正在传音")
        pc.verify("Resumed", 2)
        device.tap(nodes["断开连接"])
        check(pc.ended.wait(5) and pc.error is None, "Disconnect failed")
        device.screen("重新连接")
        check("isForeground=true" not in device.shell("dumpsys", "activity", "services", PACKAGE),
              "Foreground service still running")
        check(not re.search(r"PARTIAL_WAKE_LOCK.*MicRelay:stream", device.shell("dumpsys", "power")),
              "Wake lock still held")
        print("PASS: one connection throughout, cleanup complete")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("serial", help="e.g. emulator-5554")
    parser.add_argument("--seconds", type=int, default=10)
    args = parser.parse_args()
    emulator = Emulator(args.serial)
    try:
        run(emulator, max(8, args.seconds))
    finally:
        emulator.shell("input", "keyevent", "KEYCODE_WAKEUP")
        emulator.shell("am", "force-stop", PACKAGE)
