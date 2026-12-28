"""Exercise the shipped Android encryption and Windows Rust receiver over AVD NAT."""
import argparse
import os
from pathlib import Path
import re
import subprocess
import tempfile
import time

from background import APK, PACKAGE, Emulator, check
from reconnect import network
from smart import windows_receiver, check_lock


def expect_transport(pc, mode, timeout):
    start = time.monotonic()
    while time.monotonic() - start < timeout:
        frames, current = pc.command("transport")
        if current == mode:
            print(mode, frames, flush=True)
            return frames
        time.sleep(.02)
    raise AssertionError(f"expected {mode}, got {current}, {frames} frames")


def run(device):
    device.adb("install", "--no-incremental", "-r", "-g", str(APK))
    device.shell("am", "force-stop", PACKAGE)
    device.open()
    ip = re.search(r"inet ([0-9.]+)/", device.shell("ip", "-4", "addr", "show", "wlan0"))[1]
    device.tap(device.screen("等待电脑连接")["智能省电"])
    dex = f"/data/local/tmp/relay17test-{os.getpid()}.jar"
    device.adb("push", str(APK.parent / "relay17test.jar"), dex)
    device.shell("chmod", "444", dex)
    with tempfile.TemporaryDirectory(dir=APK.parent) as folder, network(device):
        token = str(Path(folder) / "trust.dat")
        with windows_receiver(trust_file=token) as pc:
            nodes = device.screen("核对配对码")
            code = next(t for t in nodes if re.fullmatch(r"[A-F0-9]{4}(  [A-F0-9]{4}){2}", t))
            pc.expect("pair:" + code)
            pc.command("approve")
            port = pc.command("port")[1]
            check(int(port) > 0, "Windows DLL did not load")
            with subprocess.Popen(device.command + ["shell", "CLASSPATH=" + dex,
                                  "app_process", "/system/bin", "Datagrams", ip, port],
                                  stdout=subprocess.PIPE, text=True) as relay:
                check(relay.stdout.readline().strip() == "ready", "emulator UDP relay failed")
                try:
                    device.tap(nodes["配对码一致，开启麦克风"])
                    pc.expect("standby")
                    device.tap(device.screen("智能待机")["持续传音"])
                    pc.expect("live")
                    first = expect_transport(pc, "UDP", 2)
                    check(first < 80, "slow path confirmation")
                    print(relay.stdout.readline().strip(), flush=True)
                    recovered = expect_transport(pc, "TCP", 4)
                    check(recovered > 100, "UDP stopped before deliberate outage")
                    check(int(pc.command("loss")[1]) >= 2, "lost/tampered frames were not concealed")
                    time.sleep(1)
                    check(pc.expect("live") >= recovered + 75, "TCP did not keep streaming")
                    device.tap(device.screen("正在传音")["智能省电"])
                    pc.expect("standby")
                    device.tap(device.screen("智能待机")["静音"])
                    pc.expect("mute")
                    pc.command("cancel")
                    device.screen("重新连接")
                finally:
                    if relay.poll() is None:
                        relay.terminate()
        device.shell("am", "force-stop", PACKAGE)
        device.open()
        device.screen("等待电脑连接")
        with windows_receiver(trust_file=token) as pc:
            pc.command("1")
            check(pc.expect("mute", 10) == 0, "trusted resume bypassed manual mute")
            check_lock(device, False)
            device.tap(device.screen("已静音")["恢复传音"])
            pc.expect("quiet")
            pc.command("0")
            pc.expect("standby")
            check_lock(device, False)
            pc.command("cancel")
            device.screen("重新连接")
        device.tap(device.screen("忘记已配对的电脑")["忘记已配对的电脑"])
        device.tap(device.screen("忘记")["忘记"])
        device.tap(device.screen("重新连接")["重新连接"])
        device.screen("等待电脑连接")
        with windows_receiver(trust_file=token) as pc:
            nodes = device.screen("核对配对码")
            code = next(t for t in nodes if re.fullmatch(r"[A-F0-9]{4}(  [A-F0-9]{4}){2}", t))
            check(pc.expect("pair:" + code) == 0, "revoked peer reconnected")
            device.tap(nodes["断开连接"])
        print("PASS: authenticated UDP, loss, duplicate, tamper, TCP fallback, saved trust, mute, revoke")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("serial")
    emulator = Emulator(parser.parse_args().serial)
    try:
        run(emulator)
    finally:
        emulator.shell("am", "force-stop", PACKAGE)
