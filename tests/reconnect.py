"""Blackhole and reset real MicRelay TLS connections on a silent Android emulator."""
import argparse
import re
import select
import socket
import ssl
import subprocess
import threading
import time
from contextlib import contextmanager

from background import APK, PACKAGE, Emulator, check
from smart import check_lock, windows_receiver


def check_asleep(device):
    check(re.search(r"mWakefulness=(Asleep|Dozing)", device.shell("dumpsys", "power")),
          "The emulator screen was on during the network test")


class Network:
    """Relay encrypted bytes only. A pause leaves sockets open, a drop closes both."""
    def __init__(self, listener, port):
        self.listener, self.port = listener, port
        self.stop = threading.Event()
        self.drop = threading.Event()
        self.pause = threading.Event()
        self.count = 0

    def run(self):
        while not self.stop.is_set():
            if self.drop.is_set() or not select.select([self.listener], [], [], 0.05)[0]:
                self.stop.wait(0.05)
                continue
            pc, _ = self.listener.accept()
            self.count += 1
            try:
                with pc, socket.create_connection(("127.0.0.1", self.port), 3) as phone:
                    # Match both production sockets. The proxy must not add
                    # its own Nagle delay on top of the emulated Wi-Fi link.
                    for peer in (pc, phone):
                        peer.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                    while not self.stop.is_set() and not self.drop.is_set():
                        if self.pause.is_set():
                            self.stop.wait(0.05)
                            continue
                        ready, _, _ = select.select([phone, pc], [], [], 0.05)
                        if not ready:
                            continue
                        source = ready[0]
                        data = source.recv(16384)
                        if not data:
                            break
                        (phone if source is pc else pc).sendall(data)
            except OSError:
                pass  # A reset from either endpoint is a normal part of this test.

    def reject_unknown_session(self):
        ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
        ctx.check_hostname = False
        ctx.verify_mode = ssl.CERT_NONE
        ctx.minimum_version = ctx.maximum_version = ssl.TLSVersion.TLSv1_2
        with socket.create_connection(("127.0.0.1", self.port), 4) as raw:
            with ctx.wrap_socket(raw) as other:
                other.sendall(b"RMR2" + bytes(32))
                check(other.recv(1) == b"\x0a", "Unapproved session accepted")
        print("Unknown session refused", flush=True)


@contextmanager
def network(device):
    ip = re.search(r"inet ([0-9.]+)/", device.shell("ip", "-4", "addr", "show", "wlan0"))[1]
    port = device.adb("forward", "tcp:0", "tcp:42864")
    try:
        # Keep one emulator-only listener for successive TLS connections.
        command = f"echo $$; exec toybox nc -s 127.0.0.1 -p 42864 -L /system/bin/toybox nc -q 1 {ip} 42861"
        with subprocess.Popen(device.command + ["shell", command], stdout=subprocess.PIPE) as bridge:
            pid = str(int(bridge.stdout.readline()))
            try:
                with socket.socket() as listener:
                    listener.bind(("127.0.0.1", 42861))
                    listener.listen()
                    net = Network(listener, int(port))
                    worker = threading.Thread(target=net.run, daemon=True)
                    worker.start()
                    try:
                        yield net
                    finally:
                        net.stop.set()
                        worker.join(4)
            finally:
                if bridge.poll() is None:
                    device.shell("kill", pid)
                bridge.wait(timeout=5)
    finally:
        device.adb("forward", "--remove", "tcp:" + port)


def run(device, long_stall, profile="Fast"):
    device.adb("install", "--no-incremental", "-r", "-g", str(APK))
    device.shell("am", "force-stop", PACKAGE)
    device.open()
    device.tap(device.screen("等待电脑连接")["智能省电"])
    with network(device) as net, windows_receiver(profile) as pc:
        nodes = device.screen("核对配对码")
        code = next(t for t in nodes if re.fullmatch(r"[A-F0-9]{4}(  [A-F0-9]{4}){2}", t))
        pc.expect("pair:" + code)
        pc.command("approve")
        pc.expect("wait")
        device.tap(nodes["配对码一致，开启麦克风"])
        check(pc.expect("standby") == 0, "Audio before first demand")
        pc.command("1")
        pc.expect("quiet")
        check(pc.command("stats")[1].startswith(profile + ","), "Wrong negotiated profile")
        pc.command("0")
        idle = pc.expect("standby")
        device.shell("input", "keyevent", "KEYCODE_SLEEP")
        net.pause.set()
        time.sleep(24)
        check_asleep(device)
        check_lock(device, False)
        net.pause.clear()
        check(pc.expect("standby") == idle, "Standby sent audio")
        pc.command("1")
        check(pc.expect("quiet") > idle, "Demand failed after network stall")
        check(net.count == 1, "Short stall broke the original connection")
        print("24 s locked stall survived on original connection", flush=True)

        pc.command("0")
        idle = pc.expect("standby")
        if long_stall:
            # No FIN/RST and no traffic in either direction. Each peer must
            # notice its own idle timeout before the network is restored.
            time.sleep(1)
            net.pause.set()
            start = time.monotonic()
            pc.expect("retry", 155)
            elapsed = time.monotonic() - start
            check(elapsed >= 115, f"Idle timeout too short ({elapsed:.1f}s)")
            net.pause.clear()
            check(pc.expect("standby", 20) == idle, "Audio after long idle timeout")
            check_asleep(device)
            check_lock(device, False)
            print(f"Recovered from {elapsed:.1f} s locked outage", flush=True)

        net.drop.set()
        pc.expect("retry")
        time.sleep(1)
        check_lock(device, False)
        net.reject_unknown_session()
        net.drop.clear()
        check(pc.expect("standby", 15) == idle, "Unexpected audio while reconnecting")
        check_asleep(device)
        check_lock(device, False)
        pc.command("1")
        live = pc.expect("quiet")
        check(live > idle, "No audio after locked recovery")
        check_lock(device, True)

        # A demand from the failed stream must not open the microphone.
        net.drop.set()
        pc.expect("retry")
        pc.command("0")
        net.drop.clear()
        check(pc.expect("standby", 15) == live, "Old demand replayed")
        check_lock(device, False)
        device.open()
        nodes = device.screen("智能待机")
        check(code in nodes, "New pairing required")
        device.tap(nodes["静音"])
        muted = pc.expect("mute")
        net.drop.set()
        pc.expect("retry")
        pc.command("1")
        net.drop.clear()
        check(pc.expect("mute", 15) == muted, "Recovery bypassed manual mute")
        check_lock(device, False)
        nodes = device.screen("已静音")
        check(code in nodes, "Original pairing lost")
        device.tap(nodes["恢复传音"])
        pc.expect("quiet")
        device.tap(device.screen("正在传音")["持续传音"])
        pc.expect("live")
        net.drop.set()
        before = pc.expect("retry")
        pc.command("0")
        net.drop.clear()
        pc.expect("live", 15)
        time.sleep(1)
        check(pc.expect("live") > before + 20, "Continuous mode did not recover")
        check(pc.command("stats")[1].startswith(profile + ","), "Profile lost on recovery")
        check(code in device.screen("正在传音"), "Continuous mode lost pairing")

        # Keep both ends of the proxy open until the explicit stop reaches the phone.
        pc.command("cancel")
        device.screen("重新连接")
    check_lock(device, False)
    check("isForeground=true" not in device.shell("dumpsys", "activity", "services", PACKAGE),
          "Service remained in recovery after PC disconnect")
    print("PASS: lock, idle, automatic recovery, fresh demand, manual mute and PC stop")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("serial")
    parser.add_argument("--long-stall", action="store_true", help="Also exercise the 135 s idle timeout")
    parser.add_argument("--profile", choices=["Fast", "Classic", "Opus"], default="Fast")
    args = parser.parse_args()
    emulator = Emulator(args.serial)
    try:
        run(emulator, args.long_stall, args.profile)
    finally:
        emulator.shell("input", "keyevent", "KEYCODE_WAKEUP")
        emulator.shell("am", "force-stop", PACKAGE)
