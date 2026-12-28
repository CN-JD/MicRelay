"""Measure PC speaker -> phone -> virtual mic, without writing sound to disk."""
import argparse
from contextlib import ExitStack
from datetime import datetime
import json
from pathlib import Path
import re
import time

import numpy as np
import sounddevice as sd


RATE = 48000
WINDOW = 1.45
THRESHOLD = 0.32


def marker(reverse=False):
    # Distinct sweeps so a delayed first marker cannot masquerade as a retry.
    t = np.arange(int(RATE * 0.12)) / RATE
    start, end = (2750, 550) if reverse else (550, 2750)
    phase = 2 * np.pi * (start * t + (end - start) * t * t / 0.24)
    return (0.1 * np.hanning(len(t)) * np.sin(phase)).astype('float32')


def locate(audio, pulse):
    """Normalized matched filter. Return sample offset and score, or None on a miss."""
    x = np.asarray(audio, dtype='float64')
    y = np.asarray(pulse, dtype='float64')
    n = len(y)
    if len(x) < n:
        return None, 0.0
    size = 1 << (len(x) + n - 2).bit_length()
    corr = np.fft.irfft(np.fft.rfft(x, size) * np.fft.rfft(y[::-1], size), size)
    energy = np.r_[0., np.cumsum(x*x)]
    power = np.maximum(energy[n:] - energy[:-n], n * 1e-10)
    match = np.abs(corr[n-1:len(x)]) / np.sqrt(power * (y @ y))
    k = int(match.argmax())
    score = float(match[k])
    return (k if score >= THRESHOLD else None), round(score, 3)


def devices():
    apis = sd.query_hostapis()
    return {i: d for i, d in enumerate(sd.query_devices())
            if apis[d["hostapi"]]["name"] == "Windows WASAPI"}


def cable(d):
    return d["max_input_channels"] and re.fullmatch(
        r"CABLE Output \((?:\d+- )?VB-Audio Virtual Cable\)", d["name"], re.I)


def speaker(d):
    return d["max_output_channels"] and "cable" not in d["name"].lower()


def hold_cable(index):
    """Request recording during a power run without retaining the samples."""
    d = devices().get(index)
    if not d or not cable(d):
        raise ValueError("Select a valid WASAPI CABLE Output with --hold-cable")
    return sd.RawInputStream(device=index, channels=min(2, d["max_input_channels"]),
                             samplerate=RATE, dtype="float32", latency="high",
                             extra_settings=sd.WasapiSettings(auto_convert=True),
                             callback=lambda data, frames, timing, status: None)


class Probe:
    """Short capture windows. Time both app callbacks on the same PC clock."""
    def __init__(self):
        self.pulse = None
        self.audio = np.empty(int(RATE * WINDOW), dtype='float32')
        self.listening = False

    def play(self, outdata, frames, timing, status):
        now = time.perf_counter()
        outdata.fill(0)
        pulse = self.pulse
        if pulse is None:
            return
        if status:
            self.glitch = True
        if self.sent == 0:
            self.launch = now
        count = min(frames, len(pulse) - self.sent)
        outdata[:count] = pulse[self.sent:self.sent + count, None]
        self.sent += count
        if self.sent == len(pulse):
            self.pulse = None

    def receive(self, indata, frames, timing, status):
        now = time.perf_counter()
        if not self.listening:
            return
        if status:
            self.glitch = True
        i = self.used
        j = min(i + frames, len(self.audio))
        if j > i:
            self.audio[i:j] = indata[:j-i, 0]
            self.arrivals.append((i, j, now))
            self.used = j

    def measure(self, reverse=False):
        pulse = marker(reverse)
        self.sent = self.used = 0
        self.glitch = False
        self.arrivals = []
        self.launch = None
        self.listening = True
        self.pulse = pulse
        time.sleep(WINDOW + 0.05)
        self.listening = False
        self.pulse = None
        try:
            if self.glitch or self.sent < len(pulse) or self.used < RATE * 1.3:
                return dict(status="host_io_error")
            offset, score = locate(self.audio[:self.used], pulse)
            if offset is None:
                return dict(status="miss", correlation=score)
            # Time of the first input callback containing the matched onset.
            arrival = next(t for i, j, t in self.arrivals if i <= offset < j)
            delay = 1000 * (arrival - self.launch)
            if not 0 <= delay <= 1300:
                return dict(status="timing_error")
            return dict(status="hit", ms=round(delay, 1), correlation=score)
        finally:
            self.audio.fill(0)


def stats(rows, key):
    values = [r[key]["ms"] for r in rows if r[key]["status"] == "hit"]
    missed = sum(r[key]["status"] == "miss" for r in rows)
    return dict(probes=len(rows), hits=len(values), misses=missed,
                invalid=len(rows) - len(values) - missed,
                median_ms=round(float(np.median(values)), 1) if values else None,
                p95_ms=round(float(np.percentile(values, 95)), 1) if len(values) >= 20 else None)


def run(args, src, dst):
    probe = Probe()
    wake = args.mode == "wake"
    data = dict(label=args.label, mode=args.mode, input=src["name"], output=dst["name"],
                sample_rate=RATE, interval_s=args.every, planned=args.count, rows=[])
    args.out.parent.mkdir(parents=True, exist_ok=True)
    shared = dict(samplerate=RATE, dtype="float32", latency="low",
                  extra_settings=sd.WasapiSettings(auto_convert=True))

    def capture():
        return sd.InputStream(device=args.input, channels=min(2, src["max_input_channels"]),
                              callback=probe.receive, **shared)

    with ExitStack() as opened:
        opened.enter_context(sd.OutputStream(device=args.output, callback=probe.play,
                                             channels=min(2, dst["max_output_channels"]), **shared))
        if not wake:
            opened.enter_context(capture())
        start = time.monotonic()
        # In wake mode leave the input fully closed before the first attempt too.
        first = start + (args.every if wake else 3)
        for i in range(args.count):
            time.sleep(max(0, first + i * args.every - time.monotonic()))
            row = dict(at=datetime.now().astimezone().isoformat(timespec='seconds'),
                       elapsed_s=round(time.monotonic() - start, 2))
            with ExitStack() as window:
                if wake:
                    window.enter_context(capture())
                    time.sleep(0.10)
                row["first"] = probe.measure()
                if wake:
                    row["retry"] = probe.measure(reverse=True)
            data["rows"].append(row)
            for key in (["first", "retry"] if wake else ["first"]):
                data[key] = stats(data["rows"], key)
            temp = args.out.with_suffix(".json.tmp")
            temp.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
            temp.replace(args.out)
            print(f"{i+1}/{args.count}", row, flush=True)
    print(data["first"])


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--list", action="store_true")
    p.add_argument("--label")
    p.add_argument("--mode", choices=["latency", "lock", "wake"])
    p.add_argument("--input", type=int)
    p.add_argument("--output", type=int)
    p.add_argument("--count", type=int)
    p.add_argument("--every", type=int)
    p.add_argument("--out", type=Path)
    args = p.parse_args()
    available = devices()
    if args.list:
        for i, d in available.items():
            if cable(d) or speaker(d):
                print(i, "IN " if cable(d) else "OUT", d["name"])
        return
    if not args.mode or not args.out or not args.label or args.out.suffix != ".json":
        p.error("Choose --mode, --label and --out path.json")
    if args.out.exists():
        p.error("Choose a new output file for each run")
    if args.input not in available or not cable(available[args.input]):
        p.error("Select the standard VB-CABLE capture device with --input")
    if args.output not in available or not speaker(available[args.output]):
        p.error("Select a physical speaker with --output")
    if args.count is None:
        args.count = 30 if args.mode == "latency" else 60
    if args.every is None:
        args.every = 2 if args.mode == "latency" else 60
    if args.count < 1 or args.every < (8 if args.mode == "wake" else 2):
        p.error("Invalid count or interval. Allow at least 8s between wake tests, 2s otherwise")
    print("OUT", available[args.output]["name"], "-> phone -> IN", available[args.input]["name"])
    print(f"{args.mode}: {args.count} tests, every {args.every}s. Ctrl+C stops.", flush=True)
    run(args, available[args.input], available[args.output])


if __name__ == "__main__":
    main()
