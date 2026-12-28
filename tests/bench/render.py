"""Receiver-only benchmark, using a verified, idle VB-CABLE, never a physical input."""
from pathlib import Path
import os
import subprocess
import time

from probe import RATE, cable, devices, locate, marker, np, sd

root = Path(__file__).resolve().parents[2]
exe = root / "build/RenderProbe.exe"
csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"


def main():
    endpoints = [i for i, dev in devices().items() if cable(dev)]
    if len(endpoints) != 1:
        raise RuntimeError("One VB-CABLE endpoint required")
    subprocess.run([csc, "/nologo", "/platform:x64", "/codepage:65001", "/out:" + str(exe),
                    "/r:System.Security.dll", f"/resource:{root / 'build/media.dll'},media.dll",
                    root / "windows/Link.cs", root / "windows/Media.cs", root / "windows/Discovery.cs",
                    root / "windows/OpusDecoder.cs", root / "tests/RenderProbe.cs", root / "windows/EventRender.cs", root / "windows/Cable.cs",
                    root / "windows/Playout.cs", root / "windows/WaveCable.cs",
                    root / "windows/CaptureMonitor.cs"], check=True)
    pulse = marker()
    samples = []
    times = []

    def receive(frames, count, timing, status):
        now = time.perf_counter()
        times.append((now, count, bool(status)))
        samples.append(frames[:, 0].copy())

    results = {"v16": [], "fast": [], "queued": []}
    glitches = {key: 0 for key in results}
    with subprocess.Popen([exe], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as process:
        try:
            if process.stdout.readline().strip() != "idle":
                raise RuntimeError("Disconnect MicRelay and stop apps using VB-CABLE before testing")
            with sd.InputStream(device=endpoints[0], samplerate=RATE, channels=1,
                                dtype="float32", latency="low", callback=receive,
                                extra_settings=sd.WasapiSettings(auto_convert=True)):
                time.sleep(0.4)
                for run in range(21):
                    order = list(results)
                    for mode in order[run % 3:] + order[:run % 3]:
                        first = len(samples)
                        print(mode, file=process.stdin, flush=True)
                        start, hz, trimmed, underruns = map(int, process.stdout.readline().split())
                        last = len(samples)
                        if not run:
                            continue
                        signal = np.concatenate(samples[first:last])
                        offset, score = locate(signal, pulse)
                        if offset is None:
                            continue
                        pos = 0
                        for stamp, size, error in times[first:last]:
                            if pos + size > offset:
                                if not error:
                                    results[mode].append((stamp - start / hz) * 1000)
                                break
                            pos += size
                        glitches[mode] += trimmed + underruns
        finally:
            process.stdin.close()
            process.wait(timeout=5)
    for mode, data in results.items():
        if not data:
            raise RuntimeError(f"Missing {mode} test markers")
        events = "unavailable" if mode == "classic" else str(glitches[mode])
        print(f"{mode}: {len(data)}/20, median={np.median(data):.1f} ms, "
              f"P95={np.percentile(data, 95):.1f} ms, queue events={events}")
        if len(data) < 19:
            raise RuntimeError("Too many missed test markers")


if __name__ == "__main__":
    main()
