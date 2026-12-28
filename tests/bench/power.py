"""Two endpoint readings of whole-phone battery use. No polling or device changes."""
import argparse
import ipaddress
import json
import math
from datetime import datetime, timezone
from pathlib import Path
import subprocess
import time


def sample(level, temperature, charge):
    if not 0 <= level <= 100:
        raise ValueError("电量应在 0% 到 100% 之间")
    if temperature is not None and not math.isfinite(temperature):
        raise ValueError("温度无效")
    return {"level_pct": level, "temperature_C": temperature,
            "charge_uAh": charge if charge and charge > 0 else None}


def parse_battery(text):
    fields = {}
    for line in text.lower().splitlines():
        key, _, value = line.partition(":")
        fields[key.strip()] = value.strip()
    if "updates stopped" in text.lower() or fields.get("present") == "false":
        raise ValueError("系统电量更新已停止或未检测到电池")
    # Android BATTERY_STATUS_DISCHARGING = 3. Check the power source separately
    # because a plugged-in phone may still report a net discharge.
    if (fields.get("status") != "3"
            or any(fields.get(k + " powered") != "false" for k in ("ac", "usb", "wireless"))
            or any(v != "false" for k, v in fields.items() if k.endswith(" powered"))):
        raise ValueError("未确认手机处于拔电放电状态，本轮无效")
    if fields.get("scale") != "100" or "level" not in fields:
        raise ValueError("系统电量百分比缺失或量程不兼容，可改用 --manual")

    def number(key):
        try:
            return int(fields.get(key, ""))
        except ValueError:
            return None

    temp = number("temperature")
    return sample(int(fields["level"]), None if temp is None else temp / 10,
                  number("charge counter"))


def read_adb(adb, serial):
    address, _, port = serial.rpartition(":")
    if not port.isdecimal() or not 1 <= int(port) <= 65535:
        raise ValueError("请指定已连接的无线 adb 地址 IP:PORT")
    ipaddress.IPv4Address(address)

    def read(*args):
        return subprocess.check_output([adb, "-s", serial, *args], timeout=15).decode("utf-8").strip()

    if read("get-serialno") != serial:
        raise ValueError("adb 目标与指定的无线地址不一致")
    device = read("shell", "getprop", "ro.serialno")
    model = read("shell", "getprop", "ro.product.model")
    if not model or not device or device.lower() == "unknown":
        raise ValueError("无法核对设备身份，可改用 --manual")
    # Compare the hardware ID in memory only. Do not save it or the IP.
    return (model, device), parse_battery(read("shell", "dumpsys", "battery"))


def read_manual():
    if input("确认同一部手机已拔电且全程不充电，输入 y 确认：").strip().lower() != "y":
        raise ValueError("未确认拔电，本轮无效")
    level = int(input("当前电量百分比（整数）："))
    temp = input("电池温度 °C（未知留空）：").strip()
    charge = input("剩余电荷 µAh（未知留空）：").strip()
    return (None, None), sample(level, float(temp) if temp else None, int(charge) if charge else None)


def metrics(start, end, elapsed):
    if not math.isfinite(elapsed) or elapsed <= 0:
        raise ValueError("测量时长无效")
    warnings = ["整机估算，仅测首尾，无法检测中途充电。电量计会分批更新，短时结果误差较大。"]
    drop = start["level_pct"] - end["level_pct"]
    if drop < 0:
        raise ValueError("电量百分比上升，本轮无效")
    if not drop:
        warnings.append("电量百分比未变化，不能据此判断耗电为零。")
    a, b = start["charge_uAh"], end["charge_uAh"]
    used = None
    if a is not None and b is not None and a > b:
        used = (a - b) / 1000
    else:
        warnings.append("电荷计缺失、未更新或逆向变化，仅参考百分比变化，不推算 mAh。")
    return {"elapsed_s": round(elapsed, 2), "used_mAh": round(used, 2) if used else None,
            "avg_mA": round(used * 3600 / elapsed, 1) if used else None,
            "drop_pp": drop or None, "pp_per_hour": round(drop * 3600 / elapsed, 1) if drop else None,
            "warnings": warnings}


def measure(args):
    def snapshot():
        identity, state = read_manual() if args.manual else read_adb(args.adb, args.serial)
        state["time_utc"] = datetime.now(timezone.utc).isoformat(timespec="seconds")
        return identity, state, time.monotonic()

    identity, start, t0 = snapshot()
    print(f"{args.label} · {identity[0] or '人工记录'} · {start['level_pct']}% · "
          f"等待 {args.minutes:g} 分钟，请全程保持拔电。", flush=True)
    time.sleep(args.minutes * 60)
    other, end, t1 = snapshot()
    if identity != other:
        raise ValueError("两次读取的设备不同，本轮无效")
    return {"label": args.label, "source": "manual" if args.manual else "adb",
            "model": identity[0], "start": start, "end": end, **metrics(start, end, t1 - t0)}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--label", required=True, help="机型、产品、模式、场景、轮次")
    parser.add_argument("--minutes", type=float, default=60)
    parser.add_argument("--out", type=Path, required=True)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--serial", help="已连接的无线 adb IPv4:PORT")
    source.add_argument("--manual", action="store_true", help="手工输入两次读数，无需 adb")
    parser.add_argument("--adb", default="adb")
    parser.add_argument("--hold-cable", type=int, help="耗电测试期间保持虚拟麦克风工作")
    args = parser.parse_args(argv)
    if not math.isfinite(args.minutes) or args.minutes <= 0:
        parser.error("--minutes 必须为正数")
    if args.out.exists():
        parser.error("输出文件已存在，请为本轮指定新文件")
    try:
        args.out.parent.mkdir(parents=True, exist_ok=True)
        if args.hold_cable is None:
            result = measure(args)
        else:
            from probe import hold_cable
            with hold_cable(args.hold_cable) as capture:
                time.sleep(3)
                result = measure(args)
                if not capture.active:
                    raise ValueError("虚拟麦克风中途停止，本轮无效")
        result["held_cable"] = args.hold_cable is not None
        with args.out.open("x", encoding="utf-8") as out:
            json.dump(result, out, indent=2, ensure_ascii=False, allow_nan=False)
            out.write("\n")
        print(json.dumps(result, indent=2, ensure_ascii=False))
    except (OSError, subprocess.SubprocessError, ValueError, EOFError) as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    main()
