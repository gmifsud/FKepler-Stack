#!/usr/bin/env python3
"""Generate English SVG recreations of the Kepler README diagrams.

Layouts and colours mirror the originals in Kepler-Framework/Kepler-Images
(target, split, overview, workflow); every label is translated to English.
Usage: gen_svgs.py <out_dir>
"""
import sys, os
from xml.sax.saxutils import escape

FONT = "Helvetica Neue, Helvetica, Arial, sans-serif"
BROWN, ORANGE, GREY, RED = "#A65F34", "#FF8300", "#8E8E8E", "#A93A35"
BLUE, GREEN, TEAL, OLIVE, BLACK = "#2370BC", "#279150", "#078F9E", "#9E8B2D", "#000000"


class Svg:
    def __init__(self, w, h):
        self.w, self.h, self.parts, self.markers = w, h, [], set()

    def marker(self, colour):
        self.markers.add(colour)
        return f"url(#arr{colour.lstrip('#')})"

    def text(self, cx, cy, label, w, h, size=40, fill="#FFFFFF", anchor="middle", x=None):
        lines = label.split("\n")
        longest = max(len(l) for l in lines)
        fs = min(size, (w - 30) / (0.58 * max(longest, 1)), (h - 12) / (1.2 * len(lines)))
        y0 = cy - (len(lines) - 1) * fs * 0.6
        tx = cx if x is None else x
        for i, l in enumerate(lines):
            self.parts.append(
                f'<text x="{tx:.1f}" y="{y0 + i * fs * 1.2:.1f}" font-family="{FONT}" font-size="{fs:.1f}" '
                f'fill="{fill}" text-anchor="{anchor}" dominant-baseline="central">{escape(l)}</text>')

    def box(self, x, y, w, h, fill, label="", rx=28, size=40, fg="#FFFFFF", stroke=None, align="middle"):
        s = f' stroke="{stroke}" stroke-width="5"' if stroke else ""
        self.parts.append(f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="{rx}" fill="{fill}"{s}/>')
        if label:
            if align == "start":
                self.text(x + w / 2, y + h / 2, label, w, h, size, fg, anchor="start", x=x + 16)
            else:
                self.text(x + w / 2, y + h / 2, label, w, h, size, fg)

    def dashed(self, x, y, w, h, colour=BLACK, rx=30, width=3):
        self.parts.append(f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="{rx}" fill="none" '
                          f'stroke="{colour}" stroke-width="{width}" stroke-dasharray="14 10"/>')

    def line(self, x1, y1, x2, y2, colour=BLACK, width=4, arrow=True, dash=False):
        m = f' marker-end="{self.marker(colour)}"' if arrow else ""
        d = ' stroke-dasharray="14 10"' if dash else ""
        self.parts.append(f'<line x1="{x1}" y1="{y1}" x2="{x2}" y2="{y2}" stroke="{colour}" stroke-width="{width}"{d}{m}/>')

    def cylinder(self, x, y, w, h, fill, label, size=44):
        ry = 40
        self.parts.append(
            f'<path d="M{x},{y + ry} A{w / 2},{ry} 0 0 0 {x + w},{y + ry} L{x + w},{y + h - ry} '
            f'A{w / 2},{ry} 0 0 1 {x},{y + h - ry} Z" fill="{fill}"/>')
        self.parts.append(f'<ellipse cx="{x + w / 2}" cy="{y + ry}" rx="{w / 2}" ry="{ry}" fill="{fill}" stroke="#FFFFFF" stroke-width="4"/>')
        self.text(x + w / 2, y + h / 2 + 20, label, w, h / 2, size)

    def cloud(self, cx, cy, rx, ry, fill, label, size=40, bubbles=()):
        for dx, dy, r in [(-0.55, 0.15, 0.55), (0.55, 0.15, 0.55), (-0.25, -0.35, 0.6), (0.3, -0.35, 0.55), (0, 0.35, 0.6)]:
            self.parts.append(f'<ellipse cx="{cx + dx * rx:.1f}" cy="{cy + dy * ry:.1f}" rx="{r * rx:.1f}" ry="{r * ry * 1.1:.1f}" fill="{fill}"/>')
        for bx, by, br in bubbles:
            self.parts.append(f'<circle cx="{bx}" cy="{by}" r="{br}" fill="{fill}"/>')
        self.text(cx, cy, label, rx * 2, ry * 1.4, size)

    def raw(self, s):
        self.parts.append(s)

    def render(self, title):
        defs = "".join(
            f'<marker id="arr{c.lstrip("#")}" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="6" markerHeight="6" '
            f'orient="auto-start-reverse"><path d="M0,0 L10,5 L0,10 Z" fill="{c}"/></marker>' for c in sorted(self.markers))
        return (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {self.w} {self.h}" width="{self.w}" height="{self.h}" '
                f'role="img" aria-label="{escape(title)}">\n<title>{escape(title)}</title>\n'
                f'<defs>{defs}</defs>\n<rect width="100%" height="100%" fill="#FFFFFF"/>\n' + "\n".join(self.parts) + "\n</svg>\n")


def target():
    rows = [
        ("Service info", ["Collect service methods and parameters",
                          "Collect export time, version, service owner and test owner"]),
        ("Service groups", ["Let consumers use the service cluster of a specific group",
                            "Let providers export one signature for different purposes"]),
        ("Service quality", ["Collect call error rate and response time",
                             "Estimate stability ranking and quality trend"]),
        ("Service load", ["Calculate total load and per-host load",
                          "Provide load ranking and historical trend charts"]),
        ("Dependencies", ["Collect depends-on / depended-on-by information"]),
        ("Distribution", ["Collect the physical IP distribution of each service"]),
        ("Statistics", ["Call count statistics and ranking",
                        "Error count statistics and ranking",
                        "Response time statistics and ranking"]),
        ("Monitoring", ["Collect key business data to support decisions"]),
        ("Service switches", ["Apply to all hosts of a service",
                              "Apply to specific hosts of a service"]),
        ("Throttling", ["Overall throttling per consumer",
                        "Per-service throttling per consumer"]),
        ("Authorisation", ["Reject unauthorised callers"]),
    ]
    H, G, L, X2 = 104, 6, 440, 448
    total = sum(len(r[1]) for r in rows)
    s = Svg(1770, total * (H + G) + G)
    y = G
    for i, (head, items) in enumerate(rows):
        c = BROWN if i % 2 == 0 else ORANGE
        span = len(items) * (H + G) - G
        s.box(6, y, L - 6, span, c, head, size=40)
        for j, it in enumerate(items):
            s.box(X2, y + j * (H + G), 1770 - X2 - 6, H, c, it, size=38, align="start")
        y += span + G
    return s.render("Service health checklist")


def split():
    s = Svg(1576, 951)
    def local_row(y):
        s.dashed(8, y - 32, 1560, 155)
        s.box(40, y, 433, 90, GREY, "Service Impl")
        s.box(571, y, 433, 90, GREY, "Service Interface")
        s.box(1103, y, 433, 90, GREY, "Local Invoker")
        s.line(476, y + 45, 563, y + 45, dash=True)
        s.line(1100, y + 45, 1012, y + 45)
    local_row(40)
    s.box(10, 165, 1556, 57, RED, "Upgrade to remote service", rx=28, size=36)
    s.line(788, 226, 788, 280)
    s.dashed(8, 288, 1560, 372)
    s.box(40, 292, 433, 90, GREY, "Service Impl")
    s.line(258, 442, 258, 390)
    s.box(40, 447, 433, 90, BLUE, "Service Interface")
    s.box(40, 541, 433, 90, ORANGE, "Kepler (For Server)", size=42)
    s.box(1103, 292, 433, 90, GREY, "Remote Invoker")
    s.line(1320, 384, 1320, 440)
    s.box(1103, 447, 433, 90, BLUE, "Service Interface")
    s.box(1103, 541, 433, 90, ORANGE, "Kepler (For Client)", size=42)
    s.cloud(590, 440, 95, 45, GREY, "Proxy", 38, bubbles=((550, 520, 14), (507, 547, 7)))
    s.cloud(986, 440, 95, 45, GREY, "Proxy", 38, bubbles=((1025, 520, 14), (1070, 547, 7)))
    s.line(476, 586, 668, 586, arrow=False)
    s.raw(f'<path d="M668,586 L722,546 L722,566 L854,566 L854,546 L908,586 L854,626 L854,606 L722,606 L722,626 Z" fill="{GREEN}"/>')
    s.text(788, 586, "NIO", 200, 60, 34)
    s.line(910, 586, 1095, 586)
    s.box(10, 665, 1556, 57, RED, "Downgrade to local call", rx=28, size=36)
    s.line(788, 726, 788, 780)
    local_row(822)
    return s.render("Upgrade a local call to a remote service and downgrade it back")


def overview():
    s = Svg(2420, 1170)
    # Registry
    s.dashed(8, 8, 435, 1155, BROWN)
    s.dashed(38, 40, 375, 560, BROWN)
    s.box(40, 40, 372, 120, GREY, "Registry", size=44)
    for i, t in enumerate(["Service\nmetadata", "Service\nconfiguration", "Static\nstatus"]):
        s.box(72, 197 + i * 125, 308, 118, TEAL, t, size=40)
    s.line(226, 602, 226, 688)
    s.cylinder(40, 695, 372, 405, GREY, "ZooKeeper\nstorage")
    # Servers
    s.dashed(477, 8, 780, 495, BROWN)
    for x, svcs in ((508, "AB"), (883, "AC")):
        s.dashed(x, 38, 343, 330, BROWN)
        for i, c in enumerate(svcs):
            s.box(x + 32, 72 + i * 125, 277, 118, ORANGE, f"Service {c}", size=42)
        s.box(x + 2, 353, 338, 118, BLUE, "Kepler Server", size=42)
    s.cloud(1420, 170, 125, 95, BLUE, "Scale\nout / in", 40, bubbles=((1365, 338, 30), (1300, 395, 15)))
    s.box(478, 510, 1088, 88, RED, "TCP/IP", rx=40, size=42)
    # Clients
    s.dashed(477, 602, 1090, 560, BROWN)
    for i, (x, svcs) in enumerate(((508, "AB"), (853, "AC"), (1197, "BC"))):
        s.dashed(x, 665, 340, 437, BROWN)
        s.box(x + 2, 665, 336, 118, GREEN, "Kepler Client", size=42)
        for j, c in enumerate(svcs):
            s.box(x + 32, 822 + j * 125, 277, 118, ORANGE, f"Service {c}", size=42)
    # Monitor / Admin
    s.dashed(1602, 8, 810, 1155, BROWN)
    s.dashed(1632, 70, 375, 435, BROWN)
    s.box(1634, 70, 372, 120, GREY, "Monitor", size=44)
    s.box(1666, 228, 308, 118, TEAL, "Status\ncollection", size=40)
    s.box(1666, 353, 308, 118, TEAL, "Dependency\ncollection", size=40)
    s.line(2008, 288, 2062, 288)
    s.cylinder(2070, 70, 310, 430, GREY, "MongoDB")
    s.dashed(1632, 540, 375, 520, BROWN)
    s.box(1634, 540, 372, 120, GREY, "Admin", size=44)
    s.box(1666, 697, 308, 118, TEAL, "Monitoring", size=40)
    s.box(1666, 822, 308, 118, TEAL, "Governance", size=40)
    s.box(1634, 978, 372, 120, RED, "REST API", size=42)
    for i, t in enumerate(["Quality\nmonitoring", "Resource\nmonitoring", "Status\ntuning", "Parameter\ncallback"]):
        s.box(2072, 572 + i * 125, 308, 118, GREEN, t, size=38)
    s.line(1972, 710, 2066, 682)
    s.line(1976, 757, 2064, 757)
    s.line(1976, 882, 2064, 882)
    s.line(1972, 928, 2066, 958)
    return s.render("Kepler architecture overview")


def workflow():
    s = Svg(1732, 513)
    s.box(10, 8, 307, 90, GREEN, "Client", size=44)
    s.box(822, 8, 307, 90, BLUE, "Registry", size=44)
    s.box(10, 415, 307, 90, GREEN, "Service", size=44)
    s.box(822, 415, 307, 90, OLIVE, "Monitor", size=44)
    # Admin block
    s.box(1290, 165, 310, 182, BROWN, rx=40)
    s.text(1440, 255, "Admin", 220, 60, 44)
    s.box(1538, 196, 186, 120, RED, "REST\nAPI", size=40, stroke="#FFFFFF")
    s.box(1197, 102, 215, 90, BROWN, "Push\nchanges", size=36, stroke="#FFFFFF")
    s.box(1197, 290, 215, 90, BROWN, "Analyse\ndata", size=36, stroke="#FFFFFF")
    s.line(1194, 147, 1094, 104, BROWN)
    s.line(1194, 365, 1094, 408, BROWN)
    # Subscribe / callback
    s.line(430, 52, 326, 52, BLUE)
    s.line(712, 52, 814, 52, BLUE)
    s.box(430, 8, 282, 90, BLUE, "Subscribe /\ncallback", size=36)
    # Remote call
    s.line(163, 100, 163, 196, GREEN, arrow=False)
    s.line(163, 288, 163, 406, GREEN)
    s.box(40, 197, 215, 90, GREEN, "Remote\ncall", size=36)
    # Data collection (client)
    s.line(258, 100, 318, 132, OLIVE, arrow=False)
    s.line(505, 222, 874, 408, OLIVE)
    s.box(290, 133, 245, 90, OLIVE, "Data\ncollection", size=36)
    # Register / callback
    s.line(530, 270, 874, 104, BLUE)
    s.line(380, 350, 266, 408, BLUE)
    s.box(290, 258, 245, 90, BLUE, "Register /\ncallback", size=36)
    # Data collection (service)
    s.line(320, 460, 446, 460, OLIVE, arrow=False)
    s.line(694, 460, 814, 460, OLIVE)
    s.box(447, 415, 247, 90, OLIVE, "Data\ncollection", size=36)
    return s.render("Kepler roles and interactions")


if __name__ == "__main__":
    out = sys.argv[1]
    os.makedirs(out, exist_ok=True)
    for name, fn in (("target", target), ("split", split), ("overview", overview), ("workflow", workflow)):
        with open(os.path.join(out, f"{name}.svg"), "w", encoding="utf-8") as f:
            f.write(fn())
        print("wrote", name)
