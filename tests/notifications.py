"""Exercise notification controls on a clean AOSP emulator with a Wi-Fi IPv4 address."""
import argparse
import re
import time

from background import APK, PACKAGE, Emulator, check


def notice(device, promoted=False, label=None):
    dump = device.shell("dumpsys", "notification", "--noredact")
    records = [line for line in dump.splitlines()
               if "NotificationRecord(" in line and "pkg=" + PACKAGE + " " in line]
    if label is None:
        check(not records, "Stale notification")
        return
    check(len(records) == 1, "Expected a single microphone notification")
    check(("PROMOTED_ONGOING" in records[0]) == promoted, "Unexpected promotion state")
    if promoted:
        check(re.search("android.shortCriticalText=.*" + label, dump), "Incorrect chip text")


def notification_buttons(device, title, first):
    device.shell("cmd", "statusbar", "expand-notifications")
    time.sleep(0.8)
    nodes = device.screen(first, package="com.android.systemui")
    check(title in nodes and "断开连接" in nodes, "Notification title or controls missing")
    return nodes


def run(device, promoted, installed):
    if not installed:
        device.adb("install", "--no-incremental", "-r", "-g", str(APK))
    device.shell("am", "force-stop", PACKAGE)
    device.open()
    device.tap(device.screen("顶部状态")["顶部状态"])
    nodes = device.screen("预览静音状态")
    device.tap(nodes["预览静音状态"])
    nodes = device.screen("预览传音状态")
    check("已静音" in nodes, "Missing mute preview")
    notice(device)
    device.tap(nodes["完成"])
    device.tap(device.screen("等待电脑连接")["持续传音"])
    with device.receiver() as pc:
        nodes = device.screen("核对配对码")
        check(pc.code in nodes, "Wrong pairing code")
        device.tap(nodes["配对码一致，开启麦克风"])
        device.screen("等待电脑确认")
        notice(device, False, "等待电脑确认")
        pc.confirm()
        nodes = device.screen("正在传音")
        device.tap(nodes["顶部状态"])
        device.tap(device.screen("预览静音状态")["预览静音状态"])
        pc.verify("Preview while live", 2)
        device.tap(device.screen("完成")["完成"])
        device.shell("input", "keyevent", "KEYCODE_HOME")
        pc.verify("Live in background", 2)
        notice(device, promoted, "传音中")
        controls = notification_buttons(device, "正在向电脑传音", "静音")
        device.tap(controls["静音"])
        device.shell("cmd", "statusbar", "collapse")
        time.sleep(1)
        pc.verify("Muted from notification", 2, muted=True)
        notice(device, promoted, "已静音")
        controls = notification_buttons(device, "已静音，连接保持中", "返回应用")
        device.tap(controls["返回应用"])
        nodes = device.screen("恢复传音")
        check(pc.code in nodes, "Pairing lost from notification")
        pc.verify("Return without recording", 2, muted=True)
        device.tap(nodes["恢复传音"])
        device.screen("正在传音")
        pc.verify("Resumed in app", 2)
        device.shell("input", "keyevent", "KEYCODE_HOME")
        controls = notification_buttons(device, "正在向电脑传音", "静音")
        device.tap(controls["断开连接"])
        check(pc.ended.wait(5) and pc.error is None, "Notification disconnect failed")
        time.sleep(1)
        notice(device)
        print("PASS: preview, notification controls, audio, pairing and cleanup")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("serial", help="e.g. emulator-5554")
    parser.add_argument("--promoted", action="store_true", help="Expect Android Live Updates")
    parser.add_argument("--installed", action="store_true", help="Keep the existing app and user settings")
    args = parser.parse_args()
    emulator = Emulator(args.serial)
    try:
        run(emulator, args.promoted, args.installed)
    finally:
        emulator.shell("cmd", "statusbar", "collapse")
        emulator.shell("am", "force-stop", PACKAGE)
