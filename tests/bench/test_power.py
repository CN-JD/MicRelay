"""All timers, ADB responses and manual readings are simulated."""
import contextlib
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

if __package__:
    from . import power
else:
    import power


BATTERY = """Current Battery Service state:
  AC powered: false
  USB powered: false
  Wireless powered: false
  Dock powered: false
  Charge counter: 3600000
  status: 3
  present: true
  level: 75
  scale: 100
  temperature: 291
"""


class PowerTest(unittest.TestCase):
    def test_no_implicit_or_usb_target(self):
        with patch.object(power.subprocess, "check_output") as read:
            for target in ("", "USB_123", "emulator-5554", "192.0.2.1:0"):
                with self.subTest(target=target), self.assertRaises(ValueError):
                    power.read_adb("adb", target)
            read.assert_not_called()
            read.return_value = b"192.0.2.2:5555"
            with self.assertRaisesRegex(ValueError, "地址不一致"):
                power.read_adb("adb", "192.0.2.1:5555")
            self.assertEqual(read.call_count, 1)

    def test_charging_unverified_or_simulated_is_invalid(self):
        for bad in ("AC powered: true", "USB powered: true", "Wireless powered: true",
                    "Dock powered: true", "status: 2", "present: false", "scale: 0",
                    "(UPDATES STOPPED -- use 'reset' to restart)"):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                power.parse_battery(BATTERY + bad)
        with self.assertRaises(ValueError):
            power.parse_battery(BATTERY.replace("USB powered", "missing"))

    def test_counter_unavailable_or_stale(self):
        start = power.parse_battery(BATTERY)
        for counter in ("", "unknown", "0", "-1", "3600000", "3610000"):
            with self.subTest(counter=counter):
                end = power.parse_battery(BATTERY.replace("3600000", counter).replace("75", "73"))
                result = power.metrics(start, end, 1800)
                self.assertIsNone(result["used_mAh"])
                self.assertIsNone(result["avg_mA"])
                self.assertEqual(result["pp_per_hour"], 4)
                self.assertTrue(result["warnings"])
        unavailable = power.metrics(start, start, 3600)
        self.assertIsNone(unavailable["pp_per_hour"])
        with self.assertRaises(ValueError):
            power.metrics(start, dict(start, level_pct=76), 3600)

    def test_only_two_readings_on_selected_phone(self):
        serial = "192.0.2.1:37451"
        adb = "custom adb.exe"
        commands = []

        def fake_read(command, timeout):
            self.assertEqual(command[:3], [adb, "-s", serial])
            request = " ".join(command[3:])
            commands.append(request)
            if request == "shell dumpsys battery":
                if commands.count(request) == 1:
                    return BATTERY.encode()
                return BATTERY.replace("3600000", "3500000").replace("291", "305").encode()
            return {"get-serialno": serial, "shell getprop ro.serialno": "PRIVATE",
                    "shell getprop ro.product.model": "Fake phone"}[request].encode()

        with tempfile.TemporaryDirectory() as folder, \
                patch.object(power.subprocess, "check_output", side_effect=fake_read), \
                patch.object(power.time, "monotonic", side_effect=[1, 1801]), \
                patch.object(power.time, "sleep", side_effect=lambda _: commands.append("sleep")), \
                contextlib.redirect_stdout(io.StringIO()):
            path = Path(folder) / "run.json"
            power.main(["--serial", serial, "--adb", adb, "--label", "手机 场景",
                        "--minutes", "30", "--out", str(path)])
            raw = path.read_text(encoding="utf-8")
            self.assertNotIn("PRIVATE", raw)
            self.assertNotIn(serial, raw)
            data = json.loads(raw)
            self.assertEqual(data["label"], "手机 场景")
            self.assertEqual(data["elapsed_s"], 1800)
            self.assertEqual(data["used_mAh"], 100)
            self.assertEqual(data["avg_mA"], 200)
            self.assertEqual(data["start"]["temperature_C"], 29.1)
            self.assertEqual(data["end"]["temperature_C"], 30.5)
            self.assertIsNone(data["pp_per_hour"])
            self.assertEqual([c for c in commands if c in ("sleep", "shell dumpsys battery")],
                             ["shell dumpsys battery", "sleep", "shell dumpsys battery"])

    def test_device_changed(self):
        first = power.parse_battery(BATTERY)
        readings = [(("Phone", "A"), first), (("Phone", "B"), first.copy())]
        with patch.object(power, "read_adb", side_effect=readings), \
                patch.object(power.time, "sleep"), contextlib.redirect_stdout(io.StringIO()), \
                self.assertRaisesRegex(ValueError, "设备不同"):
            power.measure(power.argparse.Namespace(manual=False, adb="adb", serial="fake",
                                                   label="test", minutes=60))

    def test_manual_percent_only(self):
        replies = ["y", "72", "", "", "y", "68", "", ""]
        with patch("builtins.input", side_effect=replies), patch.object(power.time, "sleep"), \
                patch.object(power.subprocess, "check_output") as adb, \
                patch.object(power.time, "monotonic", side_effect=[0, 7200]), \
                contextlib.redirect_stdout(io.StringIO()):
            result = power.measure(power.argparse.Namespace(manual=True, label="test", minutes=120))
            adb.assert_not_called()
            self.assertEqual(result["drop_pp"], 4)
            self.assertEqual(result["pp_per_hour"], 2)
            self.assertIsNone(result["used_mAh"])
            self.assertIsNone(result["start"]["temperature_C"])
        with patch("builtins.input", return_value="n"), self.assertRaises(ValueError):
            power.read_manual()


if __name__ == "__main__":
    unittest.main()
