import contextlib
import io
import json
import tempfile
import unittest
from pathlib import Path

import cer


class CerTest(unittest.TestCase):
    def test_normalization(self):
        self.assertEqual(cer.normalize("停，打开 ＵＳＢ １２３。"), "停打开usb123")
        self.assertEqual(cer.normalize("速度 １ ． ２５ 倍！"), "速度1.25倍")
        for a, b in [("14", "十四"), ("1.25", "125"), ("-3", "3"), ("30%", "30"),
                     ("15:40", "1540"), ("打开", "别打开"), ("Ｃ＋＋", "C")]:
            self.assertNotEqual(cer.normalize(a), cer.normalize(b))

    def test_weighted_cer(self):
        result = cer.score("A", ["别动", "开门", "走", "今天几点开会"],
                           ["动", "关门", "走吧", "今天几点开会！"])
        self.assertAlmostEqual(result["cer"], 3 / 11)
        self.assertAlmostEqual(result["cer_percent"], 300 / 11)
        self.assertEqual(result["exact_sentences"], 1)
        self.assertEqual(result["first_char_mismatches"], 2)
        self.assertEqual(result["operations"], dict(substitute=1, insert=1, delete=1))
        self.assertEqual(result["details"][0]["errors"][0],
                         dict(op="delete", position=1, expected="别", actual=""))
        self.assertEqual(result["details"][2]["errors"][0]["position"], 2)
        self.assertEqual(cer.score("A", ["好"], ["好好好"])["cer"], 2)

    def test_missing_lines(self):
        result = cer.score("B", ["开", "关", "来", "走"], ["", "关", "[漏识别]", "   "])
        self.assertEqual(result["missed_sentences"], 3)
        self.assertEqual(result["first_char_mismatches"], 0)
        self.assertEqual(result["cer"], 0.75)
        self.assertEqual(result["details"][1]["errors"], [])
        for refs, got in [([], []), (["好"], []), (["好"], ["好", ""]), (["。"], ["好"])]:
            with self.assertRaises(ValueError):
                cer.score("B", refs, got)

    def test_cli(self):
        phrases = Path(__file__).with_name("phrases.txt")
        lines = phrases.read_text(encoding="utf-8").splitlines()
        self.assertEqual(len(lines), 20)
        with tempfile.TemporaryDirectory() as tmp:
            transcript = Path(tmp) / "raw.txt"
            output = Path(tmp) / "reports" / "score.json"
            args = ["--label", "随声麦", "--reference", str(phrases),
                    "--transcript", str(transcript), "--out"]
            transcript.write_bytes(("\r\n".join(lines[:-1]) + "\r\n\r\n").encode("utf-8-sig"))
            with contextlib.redirect_stdout(io.StringIO()):
                cer.main(args + [str(output)])
            report = json.loads(output.read_text(encoding="utf-8"))
            self.assertEqual(report["label"], "随声麦")
            self.assertEqual(report["exact_sentences"], 19)
            self.assertTrue(report["details"][-1]["missed"])
            with contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit):
                    cer.main(args + [str(transcript)])
                transcript.write_text("一句话\n", encoding="utf-8")
                with self.assertRaises(SystemExit):
                    cer.main(args + [str(output)])
            self.assertEqual(json.loads(output.read_text(encoding="utf-8")), report)


if __name__ == "__main__":
    unittest.main()
