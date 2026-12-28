"""Offline tests. No audio streams are opened."""
import unittest
from contextlib import contextmanager, nullcontext
import json
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest.mock import patch

import numpy as np

import probe


class ProbeTests(unittest.TestCase):
    def test_delay_gain_noise_and_inversion(self):
        rng = np.random.default_rng(8)
        for reverse in (True, False):
            tone = probe.marker(reverse)
            data = rng.normal(0, .002, probe.RATE)
            data[6210:6210+len(tone)] -= tone * .3
            self.assertEqual(probe.locate(data, tone)[0], 6210)
            self.assertIsNone(probe.locate(data, probe.marker(not reverse))[0])
            self.assertIsNone(probe.locate(np.zeros(probe.RATE), tone)[0])

    def test_full_probe_and_erasure(self):
        p = probe.Probe()
        length = 480
        sent = np.zeros((160 * length, 2), dtype="float32")
        now = [0.]

        def simulate(_):
            for block in range(150):
                i = length * block
                now[0] = i / probe.RATE
                p.play(sent[i:i+length], length, None, False)
                p.receive(np.zeros((length, 2)) if block < 12
                          else sent[i-12*length:i-11*length], length, None, False)

        with patch.object(probe.time, "perf_counter", side_effect=lambda: now[0]), \
                patch.object(probe.time, "sleep", side_effect=simulate):
            result = p.measure()
        self.assertEqual(result["status"], "hit")
        self.assertEqual(result["ms"], 120.0)
        self.assertFalse(p.audio.any())

    def test_stats_keep_invalid_separate(self):
        rows = [{"first": dict(status="hit", ms=i)} for i in range(20)]
        self.assertIsNone(probe.stats(rows[:2], "first")["p95_ms"])
        rows.extend([{"first": dict(status=s)} for s in ("miss", "host_io_error")])
        stats = probe.stats(rows, "first")
        self.assertEqual([stats[k] for k in ("hits", "misses", "invalid")], [20, 1, 1])
        self.assertEqual(stats["median_ms"], 9.5)

    def test_device_restrictions(self):
        self.assertTrue(probe.cable(dict(name="CABLE Output (VB-Audio Virtual Cable)", max_input_channels=2)))
        self.assertFalse(probe.cable(dict(name="Microphone (Realtek)", max_input_channels=2)))
        self.assertFalse(probe.speaker(dict(name="CABLE Input (VB-Audio Virtual Cable)", max_output_channels=2)))

    def test_wake_releases_capture_between_rounds(self):
        for mode in ("lock", "wake"):
            events = []

            @contextmanager
            def capture(**kwargs):
                events.append("start")
                try:
                    yield
                finally:
                    events.append("stop")

            def measure(**kwargs):
                events.append("retry" if kwargs.get("reverse") else "first")
                return {"status": "hit", "ms": 100}

            with TemporaryDirectory() as tmp, \
                    patch.object(probe.sd, "InputStream", side_effect=capture), \
                    patch.object(probe.sd, "OutputStream", return_value=nullcontext()), \
                    patch.object(probe.Probe, "measure", side_effect=measure), \
                    patch.object(probe.time, "sleep"), patch("builtins.print"):
                args = SimpleNamespace(label="offline", mode=mode, input=1, output=2,
                                       count=2, every=60, out=Path(tmp) / "run.json")
                probe.run(args, {"name": "in", "max_input_channels": 2},
                          {"name": "out", "max_output_channels": 2})
                self.assertEqual(json.loads(args.out.read_text())["first"]["hits"], 2)
            if mode == "wake":
                self.assertEqual(events, ["start", "first", "retry", "stop"] * 2)
            else:
                self.assertEqual(events, ["start", "first", "first", "stop"])


if __name__ == "__main__":
    unittest.main()
