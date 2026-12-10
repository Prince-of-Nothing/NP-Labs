"""Renders the live transcript as an animated GIF: commands and results on the left, the broker's log
and the subscribers' output on the right. Every line is one the processes printed; PASS and FAIL lines
are the checks the live script made."""
import json, sys, textwrap
from PIL import Image, ImageDraw, ImageFont

import os
# usage: render_video.py [transcript.jsonl] [output.webp|output.gif]; the default transcript is the one of the last live run
SRC = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.environ.get("LAB4_LIVE_DIR", os.path.join(__import__("tempfile").gettempdir(), "lab4-live")), "transcript.jsonl")
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.splitext(SRC)[0] + "-video.webp"
W, H = 960, 540
FONT = ImageFont.truetype("C:/Windows/Fonts/consola.ttf", 13)
FONT_B = ImageFont.truetype("C:/Windows/Fonts/consolab.ttf", 13)
FONT_T = ImageFont.truetype("C:/Windows/Fonts/consolab.ttf", 18)
LINE = 16
BG, PANE, EDGE = (13, 17, 23), (22, 27, 34), (48, 54, 61)
TXT, DIM, CYAN, GREEN, RED, AMBER = (201, 209, 217), (110, 118, 129), (121, 192, 255), (63, 185, 80), (248, 81, 73), (210, 153, 34)

events = [json.loads(l) for l in open(SRC, encoding="utf-8")]
# the Go coverage builds print one note per run; it is not part of the test
events = [e for e in events if "GOCOVERDIR" not in e["text"]]

PANES = {
    "cmd": (12, 52, 600, 526, "Commands and results"),
    "broker": (614, 52, 948, 280, "Broker log"),
    "subs": (614, 296, 948, 526, "Subscribers"),
}


def wrap(text, width):
    lines = textwrap.wrap(text, width=width, break_long_words=True, break_on_hyphens=False) or [""]
    return lines


def color_for(e):
    if e["kind"] == "section":
        return CYAN
    if e["kind"] == "pass":
        return GREEN
    if e["kind"] == "fail":
        return RED
    if e["text"].startswith("$"):
        return AMBER
    return TXT


class State:
    def __init__(self):
        self.cmd, self.broker, self.subs = [], [], []

    def add(self, e):
        if e["pane"] == "cmd":
            target, width, color = self.cmd, 74, color_for(e)
            font = FONT_T if e["kind"] == "section" else (FONT_B if e["kind"] in ("pass", "fail") else FONT)
            if e["kind"] == "section":
                target.append(("", None, None))  # a gap before each section
            for piece in wrap(e["text"], width):
                target.append((piece, color, font))
        elif e["pane"] == "broker":
            for piece in wrap(e["text"], 40):
                self.broker.append((piece, DIM if "GET" in e["text"] or "Delivered" in e["text"] else TXT, FONT))
        else:
            tag = e["pane"]
            for piece in wrap(f"[{tag}] {e['text']}", 40):
                self.subs.append((piece, GREEN if "[" in piece and "]" in piece and ":" in piece else TXT, FONT))

    def trim(self):
        self.cmd = self.cmd[-40:]
        self.broker = self.broker[-19:]
        self.subs = self.subs[-30:]


def draw_pane(d, box, title, lines, max_lines, tail=True):
    x0, y0, x1, y1, _ = box
    d.rectangle([x0, y0, x1, y1], fill=PANE, outline=EDGE)
    d.text((x0 + 10, y0 + 6), title, font=FONT_B, fill=CYAN)
    rows = lines[-max_lines:]
    y = y0 + 30
    for text, color, font in rows:
        if text and color is not None:
            d.text((x0 + 10, y), text, font=font, fill=color)
        y += LINE


def render(state, title_line):  # noqa
    img = Image.new("RGB", (W, H), BG)
    d = ImageDraw.Draw(img)
    d.text((14, 10), "Lab 4 message broker: live test, Go and C#, HTTP and gRPC", font=FONT_T, fill=TXT)
    d.text((14, 32), title_line[:120], font=FONT, fill=DIM)
    rows_cmd = (PANES["cmd"][3] - PANES["cmd"][1] - 36) // LINE
    rows_broker = (PANES["broker"][3] - PANES["broker"][1] - 36) // LINE
    rows_subs = (PANES["subs"][3] - PANES["subs"][1] - 36) // LINE
    draw_pane(d, PANES["cmd"], PANES["cmd"][4], state.cmd, rows_cmd)
    draw_pane(d, PANES["broker"], PANES["broker"][4], state.broker, rows_broker)
    draw_pane(d, PANES["subs"], PANES["subs"][4], state.subs, rows_subs)
    return img


def duration(e):
    if e.get("hold"):
        return int(e["hold"])
    return {"section": 1800, "pass": 900, "fail": 1500}.get(e["kind"], 380 if e["pane"] == "cmd" else 300)


frames, durations = [], []
state = State()
pending = None
title_line = ""
for e in events:
    if e["pane"] == "cmd" and e["kind"] == "section":
        title_line = e["text"]
    state.add(e)
    state.trim()
    if e["pane"] in ("broker", "subs") and e["kind"] not in ("section", "pass", "fail"):
        pending = (pending or 0) + duration(e)
        if pending < 900:
            continue
        frames.append(render(state, title_line)); durations.append(pending); pending = None
        continue
    if pending:
        frames.append(render(state, title_line)); durations.append(pending); pending = None
    frames.append(render(state, title_line)); durations.append(duration(e))

if pending:
    frames.append(render(state, title_line)); durations.append(pending)
if OUT.endswith(".webp"):
    frames[0].save(OUT, format="WEBP", save_all=True, append_images=frames[1:], duration=durations, loop=0, quality=60, method=4)
else:
    small = [f.quantize(colors=64, method=Image.Quantize.MEDIANCUT) for f in frames]
    small[0].save(OUT, save_all=True, append_images=small[1:], duration=durations, loop=0, optimize=True, disposal=2)
print("frames", len(frames), "seconds", round(sum(durations) / 1000, 1), "bytes", __import__("os").path.getsize(OUT))
