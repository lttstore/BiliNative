"""Measures what the player's picture processing does to a real video, with the libmpv the app ships.

    python tools/playback_quality.py deband <file> --at 37,95 [--config name=iterations/threshold/range/grain ...]
                                                              [--config name=@shader.glsl[+more.glsl][;option=value ...]]
    python tools/playback_quality.py interp <file> --start 60 [--frames 50] [--preset fast:4 --preset medium:2 ...]
                                             [--mode half|real|cut] [--fps 60] [--load 8]

deband  Pauses on each time, renders the frame with every debanding configuration and reports, against the frame
        without debanding: the steps left in flat areas, how much real detail moved, and the GPU time per frame while
        the scene plays. Writes one picture per time with the darkest banding and the busiest detail side by side.
        A configuration is mpv's own debanding with the four numbers given, or shaders (the app's own by name, any
        other by path) with their options. Without --config: no debanding, mpv's defaults and the app's two levels.

interp  Frame interpolation with fruc_vulkan on the NVIDIA adapter, per preset (perf:grid).
        half: every second frame is dropped and made up again, and compared with the frame that was dropped.
        real: the video is raised to --fps as the player does; there is no frame to compare with, so only what must
        not move is judged: sharp edges that stand still in the video (burnt-in subtitles, logos).
        cut: the frames from --start on have a cut in them, and the video is raised to --fps across it. A frame made up
        between the two scenes should be one of the two frames around it, whole: reported is how far it is from the
        nearer one, as a share of how far the two are apart, and how much of the picture is neither.
        --load plays each preset for that many seconds and reports whether it keeps up and how busy the optical flow
        engine is.

Pictures are compared as 8-bit luma code values. Needs numpy and opencv-python; a window opens while it runs.
"""

import argparse
import ctypes
import json
import os
import subprocess
import sys
import tempfile
import threading
import time

import cv2
import numpy as np

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LIBMPV = os.path.join(ROOT, "lib", "libmpv", "x64", "libmpv-2.dll")
SHADERS = os.path.join(ROOT, "src", "BiliNative.App", "Assets", "Shaders")

# What the app sets for every player (MpvPlayer) and for the balanced and high 性能模式 (PlaybackTuning.Render).
BASE = {
    "config": "no", "terminal": "no", "osc": "no", "osd-level": "0", "input-default-bindings": "no",
    "ao": "null", "force-window": "yes", "focus-on": "never", "geometry": "1280x720+40+40",
    "title": "playback-quality", "keep-open": "yes", "pause": "yes",
    "vo": "gpu-next", "gpu-context": "auto", "framedrop": "no", "hwdec-codecs": "all",
    "dither": "fruit", "dither-depth": "auto", "correct-downscaling": "yes", "linear-downscaling": "yes",
    "sigmoid-upscaling": "yes", "screenshot-format": "png", "screenshot-png-compression": "1",
    "screenshot-high-bit-depth": "yes",
}
TIERS = {
    "balanced": {"scale": "lanczos", "cscale": "lanczos", "dscale": "hermite", "scale-antiring": "0"},
    "high": {"scale": "ewa_lanczossharp", "cscale": "ewa_lanczossharp", "dscale": "hermite", "scale-antiring": "0.6"},
}

# The app's 标准 and 增强 (PlaybackTuning.Render), after no debanding and mpv's own with its defaults.
DEBAND_CONFIGS = ["off=0/0/0/0", "mpv=1/48/16/32", "standard=@deband.glsl;strength=3", "strong=@deband.glsl;strength=5"]
INTERP_PRESETS = ["fast:4", "medium:4", "fast:2", "medium:2"]


class Mpv:
    def __init__(self, options):
        self._dll = ctypes.CDLL(LIBMPV)
        d = self._dll
        d.mpv_create.restype = ctypes.c_void_p
        d.mpv_set_option_string.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_char_p]
        d.mpv_set_property_string.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_char_p]
        d.mpv_initialize.argtypes = [ctypes.c_void_p]
        d.mpv_get_property_string.argtypes = [ctypes.c_void_p, ctypes.c_char_p]
        d.mpv_get_property_string.restype = ctypes.c_void_p
        d.mpv_free.argtypes = [ctypes.c_void_p]
        d.mpv_command.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_char_p)]
        d.mpv_terminate_destroy.argtypes = [ctypes.c_void_p]
        self._ctx = d.mpv_create()
        for name, value in options.items():
            if d.mpv_set_option_string(self._ctx, name.encode(), str(value).encode()) < 0:
                raise RuntimeError(f"mpv option {name}={value} was refused")
        if d.mpv_initialize(self._ctx) < 0:
            raise RuntimeError("mpv_initialize failed")

    def get(self, name):
        p = self._dll.mpv_get_property_string(self._ctx, name.encode())
        if not p:
            return None
        text = ctypes.string_at(p).decode("utf-8", "replace")
        self._dll.mpv_free(p)
        return text

    def number(self, name, default=float("nan")):
        text = self.get(name)
        return float(text) if text not in (None, "") else default

    def set(self, name, value):
        if self._dll.mpv_set_property_string(self._ctx, name.encode(), str(value).encode()) < 0:
            raise RuntimeError(f"mpv refused {name}={value}")

    def command(self, *args):
        argv = (ctypes.c_char_p * (len(args) + 1))(*[str(a).encode() for a in args], None)
        return self._dll.mpv_command(self._ctx, argv)

    def close(self):
        self.command("quit")
        time.sleep(0.3)
        self._dll.mpv_terminate_destroy(self._ctx)

    def wait(self, done, seconds, what):
        end = time.time() + seconds
        while time.time() < end:
            if done():
                return
            time.sleep(0.02)
        raise RuntimeError(f"timed out waiting for {what}")

    def open(self, path):
        self.command("loadfile", path)
        self.wait(lambda: self.number("video-params/w", 0) > 0, 20, "the video to open")

    def seek(self, seconds):
        """Lands on the frame at `seconds`, paused, and returns its time."""
        self.set("pause", "yes")
        self.command("seek", f"{seconds:.3f}", "absolute+exact")
        time.sleep(0.15)
        self.wait(lambda: self.get("seeking") == "no" and self.get("time-pos") is not None, 20, "the seek")
        time.sleep(0.25)
        return self.number("time-pos")

    def step(self):
        """Shows the next frame and returns its time, or None at the end."""
        before = self.number("time-pos")
        self.command("frame-step")
        end = time.time() + 5
        while time.time() < end:
            now = self.number("time-pos")
            if now == now and abs(now - before) > 1e-4:
                time.sleep(0.03)
                return now
            time.sleep(0.01)
        return None

    def shot(self, path):
        """The frame on screen as it is rendered at the size of the video, as 8-bit luma code values (float)."""
        if os.path.exists(path):
            os.remove(path)
        self.command("screenshot-to-file", path, "video")
        self.wait(lambda: os.path.exists(path) and os.path.getsize(path) > 0, 10, "the screenshot")
        return read_luma(path)

    def frame_time_us(self):
        passes = json.loads(self.get("vo-passes") or "{}").get("fresh", [])
        return sum(p["avg"] for p in passes) / 1000.0


def read_image(path):
    return cv2.imdecode(np.fromfile(path, dtype=np.uint8), cv2.IMREAD_UNCHANGED)


def read_luma(path):
    image = read_image(path)
    scale = 65535.0 if image.dtype == np.uint16 else 255.0
    b, g, r = (image[..., i].astype(np.float32) * (255.0 / scale) for i in range(3))
    return 0.0722 * b + 0.7152 * g + 0.2126 * r


def write_image(path, image):
    cv2.imencode(".png", image)[1].tofile(path)


def label(image, text):
    cv2.putText(image, text, (8, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (0, 0, 0), 4)
    cv2.putText(image, text, (8, 22), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (255, 255, 255), 1)
    return image


def to_bgr(luma, gain):
    return cv2.cvtColor(np.clip(luma * gain, 0, 255).astype(np.uint8), cv2.COLOR_GRAY2BGR)


def player(args, extra):
    options = dict(BASE)
    options.update(TIERS[args.tier])
    options.update(extra)
    return Mpv(options)


# --- deband ---------------------------------------------------------------------------------------------------

def parse_deband(text):
    """(name, title, shaders, shader options, the four numbers of mpv's debanding)."""
    name, value = text.split("=", 1)
    if value.startswith("@"):
        files, *options = value[1:].split(";")
        shaders = [f if os.path.isabs(f) or os.path.exists(f) else os.path.join(SHADERS, f) for f in files.split("+")]
        return name, f"{name} {' '.join(options)}".strip(), shaders, dict(o.split("=") for o in options), None
    iterations, threshold, radius, grain = (float(v) for v in value.split("/"))
    return name, f"{name} {int(iterations)}/{threshold:g}/{radius:g}/{grain:g}", [], {}, (int(iterations), threshold, radius, grain)


def apply_deband(mpv, config, grain=True):
    """Renders with `config`; without `grain`, with whatever noise it adds left out, to compare the pictures."""
    _, _, shaders, options, builtin = config
    if not grain and "grain" in options:
        options = dict(options, grain="0")
    mpv.set("glsl-shader-opts", ",".join(f"{k}={v}" for k, v in options.items()))
    mpv.set("glsl-shaders", ";".join(shaders))
    mpv.set("deband", "yes" if builtin and builtin[0] > 0 else "no")
    if builtin and builtin[0] > 0:
        iterations, threshold, radius, builtin_grain = builtin
        mpv.set("deband-iterations", iterations)
        mpv.set("deband-threshold", threshold)
        mpv.set("deband-range", radius)
        mpv.set("deband-grain", builtin_grain if grain else 0)


def local_range(luma, size):
    kernel = np.ones((size, size), np.uint8)
    return cv2.dilate(luma, kernel) - cv2.erode(luma, kernel)


def steps(luma, flat):
    """Differences over 6 pixels of the smoothed picture, where both ends lie in a flat area."""
    smooth = cv2.blur(luma, (5, 5))
    dx = np.abs(smooth[:, 6:] - smooth[:, :-6])[flat[:, 6:] & flat[:, :-6]]
    dy = np.abs(smooth[6:, :] - smooth[:-6, :])[flat[6:, :] & flat[:-6, :]]
    return np.concatenate([dx, dy])


def busiest(mask, width, height):
    """Top left corner of the window holding most of `mask`."""
    sums = cv2.boxFilter(mask.astype(np.float32), -1, (width, height), normalize=False, anchor=(0, 0))
    sums = sums[: max(1, mask.shape[0] - height), : max(1, mask.shape[1] - width)]
    y, x = np.unravel_index(np.argmax(sums), sums.shape)
    return int(x), int(y)


def run_deband(args):
    configs = [parse_deband(c) for c in (args.config or DEBAND_CONFIGS)]
    if configs[0][2] or configs[0][4][0] != 0:
        configs.insert(0, parse_deband(DEBAND_CONFIGS[0]))
    times = [float(t) for t in args.at.split(",")]
    mpv = player(args, {"gpu-api": "d3d11", "hwdec": "d3d11va,auto-safe", "deband": "no"})
    try:
        mpv.open(args.file)
        print(f"{os.path.basename(args.file)}: {mpv.get('video-params/w')}x{mpv.get('video-params/h')} "
              f"{mpv.get('container-fps')} fps, {mpv.get('hwdec-current')}, shown at "
              f"{mpv.get('osd-dimensions/w')}x{mpv.get('osd-dimensions/h')}, {args.tier}")
        for at in times:
            landed = mpv.seek(at)
            print(f"\n== {landed:.2f} s")
            print(f"{'config':<26}{'steps >0.6':>11}{'steps >1.2':>11}{'detail moved':>14}{'edges kept':>12}{'GPU/frame':>11}")
            shots = {}
            for config in configs:
                apply_deband(mpv, config, grain=False)
                time.sleep(0.45)
                clean = mpv.shot(os.path.join(args.out, "frame.png"))
                apply_deband(mpv, config)
                time.sleep(0.45)
                shots[config[0]] = (clean, mpv.shot(os.path.join(args.out, "frame.png")))

            off = shots[configs[0][0]][0]
            spread = local_range(off, 5)
            detail = spread >= 10
            flat = (spread <= 6) & (cv2.dilate(detail.astype(np.uint8), np.ones((17, 17), np.uint8)) == 0) \
                & (cv2.blur(off, (9, 9)) > 2)
            edges = cv2.magnitude(cv2.Sobel(off, cv2.CV_32F, 1, 0), cv2.Sobel(off, cv2.CV_32F, 0, 1))

            # While the scene plays: what a frame costs to render.
            cost = {}
            mpv.set("ab-loop-a", f"{at:.3f}")
            mpv.set("ab-loop-b", f"{at + args.play:.3f}")
            mpv.set("pause", "no")
            for config in configs:
                apply_deband(mpv, config)
                time.sleep(args.play + 0.5)
                cost[config[0]] = mpv.frame_time_us()
            mpv.set("pause", "yes")
            mpv.set("ab-loop-a", "no")
            mpv.set("ab-loop-b", "no")

            for config in configs:
                name = config[0]
                clean = shots[name][0]
                left = steps(clean, flat)
                moved = float(np.sqrt(np.mean((clean - off)[detail] ** 2))) if detail.any() else 0.0
                grad = cv2.magnitude(cv2.Sobel(clean, cv2.CV_32F, 1, 0), cv2.Sobel(clean, cv2.CV_32F, 0, 1))
                kept = float(grad[detail].sum() / max(1e-6, edges[detail].sum())) if detail.any() else 1.0
                print(f"{config[1]:<26}{(left > 0.6).mean() * 100:>10.2f}%{(left > 1.2).mean() * 100:>10.2f}%"
                      f"{moved:>10.2f} LSB{kept * 100:>11.1f}%{cost[name] / 1000:>8.2f} ms")
            print(f"flat areas {flat.mean() * 100:.0f}% of the picture, detail {detail.mean() * 100:.0f}%")

            # Side by side: where the banding is worst (brightened), and where the detail is densest.
            width, height = 480, 270
            band = cv2.blur(off, (5, 5))
            banding = np.zeros_like(flat)
            banding[:, :-6] = (np.abs(band[:, 6:] - band[:, :-6]) > 1.2) & flat[:, 6:] & flat[:, :-6]
            bx, by = busiest(banding, width, height)
            dx, dy = busiest(detail, width, height)
            gain = float(np.clip(200.0 / max(1.0, np.percentile(off[by:by + height, bx:bx + width], 99.5)), 1, 12))
            rows = []
            for config in configs:
                shown = shots[config[0]][1]
                left = label(to_bgr(shown[by:by + height, bx:bx + width], gain), f"{config[0]} (x{gain:.1f})")
                right = label(to_bgr(shown[dy:dy + height, dx:dx + width], 1.0), f"{config[0]} detail")
                rows.append(np.hstack([left, right]))
            path = os.path.join(args.out, f"deband-{at:g}s.png")
            write_image(path, np.vstack(rows))
            print(f"picture: {path}")
    finally:
        mpv.close()


# --- frame interpolation --------------------------------------------------------------------------------------

def nvidia_device():
    try:
        out = subprocess.run(["nvidia-smi", "--query-gpu=name", "--format=csv,noheader"],
                             capture_output=True, text=True, timeout=10).stdout.strip().splitlines()
        return out[0].strip() if out else None
    except (OSError, subprocess.SubprocessError):
        return None


def collect(mpv, start, count, directory, tag):
    """The frames from `start` on, as (time, luma)."""
    frames = []
    at = mpv.seek(start)
    for index in range(count):
        frames.append((at, mpv.shot(os.path.join(directory, f"{tag}.png"))))
        at = mpv.step()
        if at is None:
            break
    return frames


def still_edges(before, frame, after):
    """Sharp edges that stand still over three frames of the video: burnt-in text, logos."""
    stack = np.stack([cv2.blur(f, (3, 3)) for f in (before, frame, after)])
    still = (stack.max(axis=0) - stack.min(axis=0)) < 2.0
    edge = cv2.magnitude(cv2.Sobel(frame, cv2.CV_32F, 1, 0), cv2.Sobel(frame, cv2.CV_32F, 0, 1)) > 160
    near = cv2.dilate(edge.astype(np.uint8), np.ones((5, 5), np.uint8)) > 0
    # Only where something else in the picture moves is there anything to get wrong.
    return still & near


def psnr(a, b):
    mse = float(np.mean((a - b) ** 2))
    return 99.0 if mse < 1e-9 else 10 * np.log10(255.0 ** 2 / mse)


def watch_adapter(seconds, result):
    """Samples the adapter while a preset plays: optical flow engine use and power."""
    try:
        out = subprocess.run(["nvidia-smi", "dmon", "-s", "pu", "-c", str(max(2, int(seconds)))],
                             capture_output=True, text=True, timeout=seconds + 15).stdout.splitlines()
    except (OSError, subprocess.SubprocessError):
        return
    header = next((line.lstrip("# ").split() for line in out if line.startswith("# gpu")), None)
    if not header:
        return
    rows = [line.split() for line in out if line and not line.startswith("#")]
    for name in ("ofa", "pwr", "sm"):
        if name in header:
            values = [float(r[header.index(name)]) for r in rows if r[header.index(name)].replace(".", "").isdigit()]
            if values:
                result[name] = (sum(values) / len(values), max(values))


def run_interp(args):
    device = args.device or nvidia_device()
    if not device:
        sys.exit("no NVIDIA adapter found; name one with --device")
    presets = [p.split(":") for p in (args.preset or INTERP_PRESETS)]
    mpv = player(args, {"gpu-api": "vulkan", "gpu-context": "winvk", "vulkan-device": device, "hwdec": "vulkan",
                        "deband": "no"})
    try:
        mpv.open(args.file)
        fps = mpv.number("container-fps")
        print(f"{os.path.basename(args.file)}: {mpv.get('video-params/w')}x{mpv.get('video-params/h')} {fps:g} fps, "
              f"{mpv.get('hwdec-current')} on {device}; {args.mode}, {args.frames} frames from {args.start:g} s")
        truth = collect(mpv, args.start, args.frames, args.out, "truth")
        times = np.array([t for t, _ in truth])

        if args.mode == "cut":
            run_cut(mpv, args, presets, truth, times, fps)
            return

        if args.mode == "half":
            chain = "framestep=step=2,fruc_vulkan=fps={fps:.6f}:perf={perf}:grid={grid}"
            wanted = len(truth)
            print(f"\n{'preset':<12}{'PSNR mean':>11}{'PSNR worst':>12}{'still edges off by':>28}{'worst frame':>13}")
        else:
            chain = "fruc_vulkan=fps={target}:perf={perf}:grid={grid}"
            wanted = int(len(truth) * args.fps / fps)
            print(f"\n{'preset':<12}{'made-up frames':>15}{'still edges off by':>28}{'worst frame':>13}")

        for perf, grid in presets:
            mpv.set("vf", chain.format(fps=fps, target=args.fps, perf=perf, grid=grid))
            time.sleep(0.5)
            frames = collect(mpv, args.start, wanted, args.out, "made")
            scores, edge_errors, worst = [], [], None
            matched = [(int(np.argmin(np.abs(times - at))), at, frame) for at, frame in frames]
            matched = [(n, at, frame) for n, at, frame in matched if 0 < n < len(truth) - 1]
            # Which half of the frames was dropped depends on where the seek landed: it is the half that differs.
            dropped = max((0, 1), key=lambda parity: np.mean(
                [np.mean(np.abs(frame - truth[n][1])) for n, _, frame in matched if n % 2 == parity] or [0]))
            for nearest, at, frame in matched:
                offset = abs(times[nearest] - at)
                made_up = offset > 0.002 if args.mode == "real" else (nearest % 2 == dropped and offset < 0.002)
                if not made_up:
                    continue
                before, real, after = truth[nearest - 1][1], truth[nearest][1], truth[nearest + 1][1]
                mask = still_edges(before, real, after)
                # A picture that stands still altogether has nothing to get wrong.
                if mask.sum() < 200 or np.mean(np.abs(before - after) > 4) < 0.02:
                    edge = float("nan")
                else:
                    edge = float(np.mean(np.abs(frame - real)[mask]))
                    edge_errors.append(edge)
                score = psnr(frame, real) if args.mode == "half" else float("nan")
                scores.append(score)
                rank = -score if args.mode == "half" else (edge if edge == edge else -1)
                if worst is None or rank > worst[0]:
                    worst = (rank, at, frame, real, mask)
            name = f"{perf}:{grid}"
            edge_text = f"{np.mean(edge_errors):.2f} LSB (worst {np.max(edge_errors):.2f})" if edge_errors else "no still edges"
            if args.mode == "half":
                print(f"{name:<12}{np.mean(scores):>8.2f} dB{np.min(scores):>9.2f} dB{edge_text:>28}"
                      f"{worst[1]:>11.2f} s" if scores else f"{name:<12}no frames")
            else:
                print(f"{name:<12}{len(scores):>15}{edge_text:>28}{worst[1]:>11.2f} s" if worst else f"{name:<12}no frames")
            if worst:
                _, at, frame, real, mask = worst
                error = np.clip(np.abs(frame - real) * 4, 0, 255)
                marked = to_bgr(real, 1.0)
                marked[mask] = (0, 0, 255)
                tiles = [label(to_bgr(real, 1.0), "video"), label(to_bgr(frame, 1.0), f"{name} at {at:.2f}s"),
                         label(to_bgr(error, 1.0), "difference x4"), label(marked, "still edges")]
                small = [cv2.resize(t, (t.shape[1] // 2, t.shape[0] // 2), interpolation=cv2.INTER_AREA) for t in tiles]
                path = os.path.join(args.out, f"interp-{args.mode}-{perf}-{grid}.png")
                write_image(path, np.vstack([np.hstack(small[:2]), np.hstack(small[2:])]))
                print(f"  picture: {path}")

        if args.load > 0:
            print(f"\n{'preset':<12}{'keeps up':>10}{'flow engine':>18}{'power':>16}")
            for perf, grid in presets:
                mpv.set("vf", f"fruc_vulkan=fps={args.fps}:perf={perf}:grid={grid}")
                mpv.seek(args.start)
                mpv.set("pause", "no")
                time.sleep(2.0)
                sampled = {}
                watcher = threading.Thread(target=watch_adapter, args=(args.load, sampled))
                watcher.start()
                began, position = time.time(), mpv.number("time-pos")
                time.sleep(args.load)
                rate = (mpv.number("time-pos") - position) / (time.time() - began)
                mpv.set("pause", "yes")
                watcher.join()
                engine = "{:.0f}% (peak {:.0f}%)".format(*sampled["ofa"]) if "ofa" in sampled else "-"
                power = "{:.0f} W (peak {:.0f})".format(*sampled["pwr"]) if "pwr" in sampled else "-"
                print(f"{perf + ':' + grid:<12}{rate:>9.2f}x{engine:>18}{power:>16}")
            mpv.set("vf", "")
    finally:
        mpv.close()


def run_cut(mpv, args, presets, truth, times, fps):
    jumps = [float(np.mean(np.abs(truth[n + 1][1] - truth[n][1]))) for n in range(len(truth) - 1)]
    at = int(np.argmax(jumps))
    if jumps[at] < 4 * max(float(np.median(jumps)), 0.5):
        sys.exit(f"no cut in the {len(truth)} frames from {args.start:g} s")
    before, after = truth[at][1], truth[at + 1][1]
    print(f"cut between {times[at]:.3f} s and {times[at + 1]:.3f} s, the frames {jumps[at]:.1f} LSB apart")
    print(f"\n{'preset':<12}{'made-up frames':>15}{'off the nearer frame':>30}{'neither frame':>28}")
    for perf, grid in presets:
        mpv.set("vf", f"fruc_vulkan=fps={args.fps}:perf={perf}:grid={grid}")
        time.sleep(0.5)
        scores, worst = [], None
        for moment, frame in collect(mpv, args.start, int(len(truth) * args.fps / fps), args.out, "made"):
            if not (times[at] + 0.002 < moment < times[at + 1] - 0.002):
                continue
            off = min(float(np.mean(np.abs(frame - before))), float(np.mean(np.abs(frame - after)))) / jumps[at]
            neither = float(np.mean(np.minimum(np.abs(frame - before), np.abs(frame - after)) > 6))
            scores.append((off, neither))
            if worst is None or off > worst[0]:
                worst = (off, moment, frame)
        name = f"{perf}:{grid}"
        if not scores:
            print(f"{name:<12}{0:>15}")
            continue
        off, neither = np.array(scores).T * 100
        print(f"{name:<12}{len(scores):>15}{f'{off.mean():.1f}% (worst {off.max():.1f}%)':>30}"
              f"{f'{neither.mean():.1f}% (worst {neither.max():.1f}%)':>28}")
        tiles = [label(to_bgr(before, 1.0), "before"), label(to_bgr(worst[2], 1.0), f"{name} at {worst[1]:.2f}s"),
                 label(to_bgr(after, 1.0), "after")]
        path = os.path.join(args.out, f"interp-cut-{perf}-{grid}.png")
        write_image(path, np.hstack([cv2.resize(t, (t.shape[1] // 3, t.shape[0] // 3), interpolation=cv2.INTER_AREA)
                                     for t in tiles]))
        print(f"  picture: {path}")
    mpv.set("vf", "")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--tier", choices=sorted(TIERS), default="balanced", help="性能模式 to render with")
    parser.add_argument("--out", help="folder for the pictures (a new temporary one by default)")
    modes = parser.add_subparsers(dest="mode_name", required=True)

    deband = modes.add_parser("deband")
    deband.add_argument("file")
    deband.add_argument("--at", required=True, help="times in seconds, separated by commas")
    deband.add_argument("--config", action="append",
                        help="name=iterations/threshold/range/grain or name=@shader[;option=value]; repeatable")
    deband.add_argument("--play", type=float, default=3.0, help="seconds each configuration plays for its GPU time")
    deband.set_defaults(run=run_deband)

    interp = modes.add_parser("interp")
    interp.add_argument("file")
    interp.add_argument("--start", type=float, required=True)
    interp.add_argument("--frames", type=int, default=50, help="frames of the video to cover")
    interp.add_argument("--preset", action="append", help="perf:grid, e.g. medium:2; repeatable")
    interp.add_argument("--mode", choices=["half", "real", "cut"], default="half")
    interp.add_argument("--fps", type=int, default=60, help="frame rate to raise to in real mode and under --load")
    interp.add_argument("--load", type=float, default=0, help="seconds to play each preset for its load")
    interp.add_argument("--device", help="Vulkan device name (the first NVIDIA adapter by default)")
    interp.set_defaults(run=run_interp)

    args = parser.parse_args()
    args.file = os.path.abspath(args.file)
    args.out = os.path.abspath(args.out) if args.out else tempfile.mkdtemp(prefix="playback-quality-")
    os.makedirs(args.out, exist_ok=True)
    args.run(args)


if __name__ == "__main__":
    main()
