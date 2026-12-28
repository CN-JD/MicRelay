"""Measure payload per second of audio using a silent AOSP emulator and Windows Link."""
import argparse
import re
import time

from background import APK, PACKAGE, Emulator, check
from reconnect import network
from smart import windows_receiver


def run(device, profile, cable, seconds):
    device.shell("am", "force-stop", PACKAGE)
    device.open()
    device.tap(device.screen("等待电脑连接")["持续传音"])
    with network(device), windows_receiver(profile, cable) as pc:
        nodes = device.screen("核对配对码")
        code = next(t for t in nodes if re.fullmatch(r"[A-F0-9]{4}(  [A-F0-9]{4}){2}", t))
        pc.expect("pair:" + code)
        pc.command("approve")
        pc.expect("wait")
        device.tap(nodes["配对码一致，开启麦克风"])
        pc.expect("live", 10)
        time.sleep(1)
        first, _ = pc.command("stats")
        start = time.monotonic()
        time.sleep(seconds)
        frames, details = pc.command("stats")
        elapsed = time.monotonic() - start
        actual, total, target, trimmed, empty = details.split(",")
        ms = 20 if profile == "Classic" else 10
        check(actual == profile, f"{profile} silently fell back to {actual}")
        check((frames - first) * ms > elapsed * 900, "Audio rate too low")
        # The sample and byte counters are read while capture is running.
        packet = {"Fast": 321, "Classic": 641, "Opus": 53}[profile]
        # The 1.7 probe/mirror phase counts PCM payload without legacy framing.
        low = frames * (320 if profile == "Fast" else packet)
        check(low - packet <= int(total) <= frames * packet + packet, "Wrong per-frame size")
        rate = int(total) * 8 / (frames * ms)
        if cable:
            check(20 <= int(target) <= 140, "Unexpected target depth")
            check(int(trimmed) < frames * .01, "Excessive queue trimming")
        print(f"{actual}: {frames} frames, {total} bytes, {rate:.2f} kbps; "
              f"target {target} ms, trimmed {trimmed}, underruns {empty}", flush=True)
        device.tap(device.screen("正在传音")["断开连接"])
        pc.expect("end")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("serial")
    parser.add_argument("--seconds", type=int, default=5)
    parser.add_argument("--profile", choices=["Fast", "Opus", "Classic"])
    parser.add_argument("--virtual-cable", action="store_true",
                        help="Send the emulator's silent stream to the local VB-CABLE")
    args = parser.parse_args()
    emulator = Emulator(args.serial)
    emulator.adb("install", "--no-incremental", "-r", "-g", str(APK))
    try:
        for mode in ([args.profile] if args.profile else ("Classic", "Fast", "Opus")):
            run(emulator, mode, args.virtual_cable, max(3, args.seconds))
    finally:
        emulator.shell("am", "force-stop", PACKAGE)
