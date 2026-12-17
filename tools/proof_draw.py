"""Drawing for the README proof images (tools/proof_card.py). Standard library only.

One 600-unit column. GitHub shows a README image at most about 343 px wide on a 375 px phone, so 23 units is
13.2 px there; no text is smaller (Svg.text asserts it). Two themes on GitHub's own surface colours, chosen by
<picture> with prefers-color-scheme. Flat colour only: no outlines, rules, gradients, shadows or monospace.
The same file is in opencareLabs/phizero and opencareLabs/phizero-dotnet.
"""
from xml.sax.saxutils import escape

W, PAD, MIN = 600, 36, 23
INNER = W - 2 * PAD
SANS = "-apple-system, BlinkMacSystemFont, 'Segoe UI', 'Noto Sans', Helvetica, Arial, sans-serif"
NUM = "font-variant-numeric:tabular-nums"

# GitHub's subtle canvas, its text and muted text, one green for "stayed in", one red for "got out",
# one amber for "PHI kept on this computer", and a neutral track.
THEMES = {
    "light": {"bg": "#F6F8FA", "ink": "#1F2328", "muted": "#59636E", "track": "#E3E7EB", "panel": "#EBEEF1",
              "safe": "#1A7F37", "leak": "#BC3B2A", "amber": "#9A6700", "on_fill": "#FFFFFF"},
    "dark": {"bg": "#161B22", "ink": "#E6EDF3", "muted": "#9AA5B1", "track": "#2B323B", "panel": "#21272F",
             "safe": "#6BC48A", "leak": "#EE8A7A", "amber": "#D9A93F", "on_fill": "#0D1117"},
}


def text_width(s, size, weight=400):
    # shortcut: average glyph widths, not real font metrics; wrap() keeps a margin for that
    return len(s) * size * (0.57 if weight >= 600 else 0.53)


def wrap(s, size, width, weight=400):
    lines, cur = [], ""
    for word in s.split():
        nxt = f"{cur} {word}".strip()
        if cur and text_width(nxt, size, weight) > width:
            lines.append(cur)
            cur = word
        else:
            cur = nxt
    return lines + [cur] if cur else lines


class Svg:
    def __init__(self, t):
        self.t, self.out = t, []

    def text(self, x, y, s, size=MIN, color="ink", weight=400, anchor="start", num=False):
        assert size >= MIN, (s, size)
        assert text_width(str(s), size, weight) <= W, s
        style = f' style="{NUM}"' if num else ""
        self.out.append(f'<text x="{x:.0f}" y="{y:.0f}" font-family="{SANS}" font-size="{size}" font-weight="{weight}" '
                        f'fill="{self.t[color]}" text-anchor="{anchor}"{style}>{escape(str(s))}</text>')

    def para(self, x, y, s, size=MIN, color="muted", width=INNER, weight=400, lh=1.36):
        """Wrapped lines, first baseline at y; returns the next baseline."""
        for line in wrap(s, size, width, weight):
            self.text(x, y, line, size, color, weight)
            y += size * lh
        return y

    def rect(self, x, y, w, h, color, r=0):
        if w > 0:
            self.out.append(f'<rect x="{x:.1f}" y="{y:.1f}" width="{w:.1f}" height="{h:.1f}" rx="{r}" fill="{self.t[color]}"/>')

    def bar(self, x, y, w, parts, h=12):
        """A track of width w, filled left to right by (share, color) parts."""
        self.rect(x, y, w, h, "track", h / 2)
        at = x
        for share, color in parts:
            if share > 0:
                pw = max(w * share, h)
                self.rect(at, y, pw, h, color, h / 2)
                at += pw

    def head(self, title, sub, hero=None):
        """Optional big figure, then the title and its one supporting line. Returns the next free y."""
        y = 64
        if hero:
            self.text(PAD - 3, 112, hero[0], 88, hero[1], weight=650, num=True)
            y = 166
        y = self.para(PAD, y, title, 34, "ink", weight=650, lh=1.2) + 6
        return self.para(PAD, y, sub, MIN, "muted") + 18

    def figures(self, y, items, cols=2):
        """Numbers set as type: (figure, color, caption). Returns the next free y."""
        cw = INNER / cols
        for i in range(0, len(items), cols):
            bottom = y
            for j, (fig, color, cap) in enumerate(items[i:i + cols]):
                x = PAD + j * cw
                self.text(x, y + 44, fig, 44, color, weight=650, num=True)
                bottom = max(bottom, self.para(x, y + 80, cap, MIN, "muted", width=cw - 22))
            y = bottom + 14
        return y

    def foot(self, y, lines):
        for s in lines:
            y = self.para(PAD, y, s, MIN, "muted") + 4
        return y

    def svg(self, h, title):
        head = (f'<svg xmlns="http://www.w3.org/2000/svg" width="{W}" height="{h:.0f}" viewBox="0 0 {W} {h:.0f}" role="img" '
                f'aria-labelledby="t">\n<title id="t">{escape(title)}</title>\n'
                f'<rect width="{W}" height="{h:.0f}" rx="16" fill="{self.t["bg"]}"/>')
        return head + "\n" + "\n".join(self.out) + "\n</svg>\n"


def rows_card(t, title, sub, rows, figures=(), foot=(), alt="", hero=None):
    """Run rows: plain name, what it is, the share that got out as one bar. rows: dicts with
    name, what, figure, color, parts [(share, color)]."""
    c = Svg(t)
    y = c.head(title, sub, hero) + 10
    for r in rows:
        c.text(PAD, y, r["name"], 25, "ink", weight=600)
        c.text(W - PAD, y, r["figure"], 25, r["color"], weight=650, anchor="end", num=True)
        y = c.para(PAD, y + 32, r["what"], MIN, "muted", width=INNER - 20)
        c.bar(PAD, y - 10, INNER, r["parts"])
        y += 44
    if figures:
        y = c.figures(y + 6, figures)
    y = c.foot(y + 14, foot)
    return c.svg(y + 14, alt or title)


def compare_card(t, title, sub, blocks, foot=(), alt=""):
    """One block per measure: its question, then one bar per engine. blocks: (question, [(engine, share, figure, color)])."""
    c = Svg(t)
    y = c.head(title, sub)
    name_w = 196
    bar_x, bar_w = PAD + name_w, INNER - name_w - 104
    for question, rows in blocks:
        y = c.para(PAD, y + 34, question, 25, "ink", weight=600, lh=1.25) - 4
        for engine, share, figure, color in rows:
            c.text(PAD, y + 26, engine, MIN, "muted")
            c.bar(bar_x, y + 11, bar_w, [(share, color)])
            c.text(W - PAD, y + 26, figure, 25, color if share > 0 else "ink", weight=650, anchor="end", num=True)
            y += 38
        y += 8
    y = c.foot(y + 22, foot)
    return c.svg(y + 14, alt or title)


def before_after_card(t, title, sub, figures, cols, rows, foot=(), alt=""):
    """Big before/now figures, then one line per case with a word per column. rows: (label, [(word, color)])."""
    c = Svg(t)
    y = c.figures(c.head(title, sub) - 10, figures)
    cx = [W - PAD - 128, W - PAD - 32]
    assert all(text_width(label, MIN) < cx[0] - 40 - PAD for label, _ in rows), "case name runs into the columns"
    y += 30
    for x, h in zip(cx, cols, strict=True):
        c.text(x, y, h, MIN, "muted", weight=600, anchor="middle")
    y += 12
    for label, words in rows:
        c.text(PAD, y + 29, label, MIN, "ink")
        for x, (word, color) in zip(cx, words, strict=True):
            c.text(x, y + 29, word, MIN, color, weight=600, anchor="middle")
        y += 42
    y = c.foot(y + 34, foot)
    return c.svg(y + 14, alt or title)
