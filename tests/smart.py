"""Run a real Windows Link and Android service on a disposable, silent AOSP emulator."""
import argparse
import os
import re
import subprocess
import time
from contextlib import contextmanager
from pathlib import Path

from background import APK, PACKAGE, Emulator, check


class PC:
    def __init__(self, process):
        self.process = process

    def command(self, command="get"):
        try:
            print(command, file=self.process.stdin, flush=True)
            reply = self.process.stdout.readline()
        except OSError as error:
            raise RuntimeError(f"Receiver command {command!r} failed, exit={self.process.poll()}") from error
        if not reply:
            raise RuntimeError(f"Receiver exited during {command!r}, exit={self.process.wait(timeout=3)}")
        frames, state = reply.strip().split(" ", 1)
        return int(frames), state

    def expect(self, state, timeout=6):
        start = time.monotonic()
        while True:
            frames, current = self.command()
            if current == state:
                print(f"{current} ({frames} audio frames)", flush=True)
                return frames
            check(current != "end" and time.monotonic() - start < timeout,
                  f"Expected {state}, got {current} with {frames} frames")
            time.sleep(0.04)


@contextmanager
def windows_receiver(profile="Fast", real_cable=False, trust_file=None):
    root = APK.parent.parent
    exe = APK.parent / "LoopbackReceiver.exe"
    csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    options = ["/define:TEST_LINK", "/r:System.Security.dll", root / "windows/Media.cs", root / "windows/Discovery.cs"]
    media = APK.parent / "media.dll"
    if media.exists():
        options.append(f"/resource:{media},media.dll")
    codec = APK.parent / "codecs/win-x64/micopus.dll"
    if profile == "Opus":
        options.append(f"/resource:{codec},micopus.dll")
    if real_cable:
        options += ["/define:REAL_CABLE", root / "windows/EventRender.cs", root / "windows/Playout.cs", root / "windows/Cable.cs",
                    root / "windows/WaveCable.cs", root / "windows/CaptureMonitor.cs"]
        if os.getenv("MICRELAY_TRACE_TIMING"):
            options.append("/define:PLAYOUT_TRACE")
    subprocess.run([csc, "/nologo", "/platform:x64", "/codepage:65001", "/out:" + str(exe),
                    *options, root / "windows/Link.cs", root / "windows/OpusDecoder.cs",
                    root / "tests/LoopbackReceiver.cs"], check=True)
    with subprocess.Popen([exe, profile] + ([trust_file] if trust_file else []), stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as proc:
        try:
            yield PC(proc)
        finally:
            try:
                proc.stdin.close()
            except OSError:
                if proc.poll() is None:
                    raise
            proc.wait(timeout=6)
            check(proc.returncode == 0, f"Receiver failed on exit: {proc.returncode:#x}")


@contextmanager
def loopback(device):
    ip = re.search(r"inet ([0-9.]+)/", device.shell("ip", "-4", "addr", "show", "wlan0"))[1]
    device.adb("forward", "--no-rebind", "tcp:42861", "tcp:42863")
    try:
        with subprocess.Popen(device.command + [
            "shell", "toybox", "nc", "-s", "127.0.0.1", "-p", "42863", "-l",
            "-w", "10", "/system/bin/toybox", "nc", ip, "42861"]) as bridge:
            time.sleep(0.6)
            try:
                with windows_receiver() as pc:
                    yield pc
            finally:
                if bridge.poll() is None:
                    bridge.terminate()
    finally:
        device.adb("forward", "--remove", "tcp:42861")


def check_lock(device, expected):
    power = device.shell("dumpsys", "power")
    held = bool(re.search(r"PARTIAL_WAKE_LOCK.*MicRelay:stream", power))
    check(held == expected, f"Expected wake lock held={expected}")


def run(device):
    device.adb("install", "--no-incremental", "-r", "-g", str(APK))
    device.shell("am", "force-stop", PACKAGE)
    device.open()
    device.tap(device.screen("等待电脑连接")["智能省电"])
    with loopback(device) as pc:
        nodes = device.screen("核对配对码")
        code = next(t for t in nodes if re.fullmatch(r"[A-F0-9]{4}(  [A-F0-9]{4}){2}", t))
        pc.expect("pair:" + code)
        pc.command("approve")
        pc.expect("wait")
        device.tap(nodes["配对码一致，开启麦克风"])
        check(pc.expect("standby") == 0, "Unexpected startup audio")
        device.screen("智能待机")
        device.shell("input", "keyevent", "KEYCODE_SLEEP")
        time.sleep(13)
        check_lock(device, False)
        check(pc.expect("standby") == 0, "Standby sent audio")
        pc.command("1")
        check(pc.expect("quiet") > 0, "No audio after demand")
        check_lock(device, True)
        after = pc.expect("quiet")
        time.sleep(2)
        check(pc.expect("quiet") == after, "Quiet mode should suppress PCM")
        pc.command("0")
        pc.expect("standby")
        check_lock(device, False)
        pc.command("-1")
        pc.expect("unsupported")
        check_lock(device, False)
        pc.command("1")
        pc.expect("quiet")
        device.open()
        device.tap(device.screen("正在传音")["静音"])
        muted = pc.expect("mute")
        check_lock(device, False)
        pc.command("0")
        nodes = device.screen("已静音")
        device.tap(nodes["持续传音"])
        pc.command("1")
        device.tap(device.screen("已静音")["智能省电"])
        check(pc.expect("mute") == muted, "Mode switch bypassed manual mute")
        device.tap(device.screen("已静音")["恢复传音"])
        pc.expect("quiet")
        pc.command("0")
        pc.expect("standby")
        device.tap(device.screen("智能待机")["持续传音"])
        frames = pc.expect("live")
        time.sleep(2)
        check(pc.expect("live") >= frames + 60, "Continuous audio was suppressed")
        device.tap(device.screen("正在传音")["智能省电"])
        pc.expect("standby")
        device.tap(device.screen("智能待机")["静音"])
        pc.expect("mute")
        pc.command("1")
        time.sleep(7)
        pc.expect("mute")
        nodes = device.screen("已静音")
        check(code in nodes, "Pairing changed")
        device.tap(nodes["断开连接"])
        pc.expect("end")
        check_lock(device, False)

    # Persisted smart preference must fail closed with a v1.0 PC.
    device.shell("am", "force-stop", PACKAGE)
    device.open()
    with device.receiver() as old:
        nodes = device.screen("核对配对码")
        check(old.code in nodes and nodes["智能省电"].get("checked") == "true", "Mode or PIN lost")
        old.confirm()
        device.tap(nodes["配对码一致，开启麦克风"])
        nodes = device.screen("智能待机")
        old.verify("Old receiver", 3, muted=True)
        check(old.frames == 0, "Legacy peer triggered automatic recording")
        device.tap(nodes["持续传音"])
        device.screen("正在传音")
        old.verify("Old receiver continuous", 2)
    print("PASS: smart mode, real TLS, lock screen, manual mute, recovery and legacy fallback")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("serial")
    emulator = Emulator(parser.parse_args().serial)
    try:
        run(emulator)
    finally:
        emulator.shell("input", "keyevent", "KEYCODE_WAKEUP")
        emulator.shell("am", "force-stop", PACKAGE)
