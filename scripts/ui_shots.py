#!/usr/bin/env python3
"""Runs GPUScout in demo mode under Xvfb and captures a screenshot of each page with ffmpeg.

Usage: python3 scripts/ui_shots.py [output_dir] [app_dll_or_exe]
"""
import os, subprocess, sys, time, signal, glob

OUT = sys.argv[1] if len(sys.argv) > 1 else "/tmp/shots"
APP = sys.argv[2] if len(sys.argv) > 2 else os.path.abspath(
    os.path.join(os.path.dirname(__file__), "..", "src", "GPUScout", "bin", "Debug", "net8.0", "GPUScout"))

W, H = 1400, 900
DISPLAY = ":77"

os.makedirs(OUT, exist_ok=True)
marker = os.path.join(OUT, "current.txt")
for f in glob.glob(os.path.join(OUT, "*")):
    os.remove(f)

xvfb = subprocess.Popen(["Xvfb", DISPLAY, "-screen", "0", f"{W}x{H}x24"],
                        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
time.sleep(1.2)

env = dict(os.environ, DISPLAY=DISPLAY, DOTNET_ROOT="/home/z/my-project/.dotnet")
env["PATH"] = "/home/z/my-project/.dotnet:" + env.get("PATH", "")
if APP.endswith(".dll"):
    app = subprocess.Popen(["/home/z/my-project/.dotnet/dotnet", APP, "--demo", "--shots", OUT],
                           env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
else:
    app = subprocess.Popen([APP, "--demo", "--shots", OUT],
                           env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)

def grab(name):
    png = os.path.join(OUT, name + ".png")
    cmd = ["ffmpeg", "-y", "-loglevel", "error", "-f", "x11grab",
           "-video_size", f"{W}x{H}", "-i", DISPLAY, "-frames:v", "1", png]
    subprocess.run(cmd, check=False)
    print("captured", png, os.path.exists(png) and os.path.getsize(png) > 10000)

last = None
deadline = time.time() + 120
captured = set()
try:
    while time.time() < deadline:
        if app.poll() is not None:
            break
        try:
            cur = open(marker).read().strip()
        except Exception:
            cur = None
        if cur and cur != last and cur != "done" and cur not in captured:
            time.sleep(1.3)  # let the page render
            grab(cur)
            captured.add(cur)
            last = cur
        if cur == "done" and len(captured) >= 6:
            break
        time.sleep(0.25)
finally:
    for p in (app, xvfb):
        try:
            p.terminate()
        except Exception:
            pass
    time.sleep(0.6)
    for p in (app, xvfb):
        try:
            p.kill()
        except Exception:
            pass
    if app.stdout:
        try:
            out = app.stdout.read()
            if out.strip():
                print("--- app output (tail) ---")
                print("\n".join(out.splitlines()[-30:]))
        except Exception:
            pass
print("done, captured:", sorted(captured))
