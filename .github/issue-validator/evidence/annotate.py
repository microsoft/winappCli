# Annotated before/after evidence image (variant D). Reproducible per run: the highlight boxes come from Windows OCR
# (ocr.ps1 -> <image>.ocr.json, lines with pixel boxes) matched against text patterns in the spec, not hand-placed.
#   python annotate.py spec.json out.png
# spec: {"title": "...", "layout": "stack" | "grid", "scale": 1.0,
#        "rows": [{"label": "...", "before": "a.png", "after": "b.png" | null,
#                  "marks": [{"n": 1, "side": "before|after", "from": "regex", "to": "regex", "nth": 0, "tone": "bad|good|new"}]}],
#        "captions": {"1": "...", "2": "..."}}
import json, re, sys, math
from PIL import Image, ImageDraw, ImageFont

BG, CARD, BORDER, FG, MUTED = (13, 17, 23), (22, 27, 34), (48, 54, 61), (230, 237, 243), (139, 148, 158)
TONE = {"bad": (248, 81, 73), "good": (63, 185, 80), "new": (88, 166, 255), "chg": (210, 153, 34)}
F = lambda size, bold=False: ImageFont.truetype(r"C:\Windows\Fonts\segoeuib.ttf" if bold else r"C:\Windows\Fonts\segoeui.ttf", size)

def ocr_lines(path):
    with open(path.rsplit(".", 1)[0] + ".ocr.json", encoding="utf-8-sig") as f:
        d = json.load(f)
    return d if isinstance(d, list) else [d]

def find_box(lines, mark, s):
    """Union box of the OCR lines from the nth match of `from` through the first later match of `to`."""
    hits = [i for i, l in enumerate(lines) if re.search(mark["from"], l["text"], re.I)]
    if len(hits) <= mark.get("nth", 0):
        raise SystemExit(f"no OCR line matches {mark['from']!r} (nth {mark.get('nth', 0)})")
    a = lines[hits[mark.get("nth", 0)]]; b = a
    if mark.get("to"):
        later = [l for l in lines if l["y"] >= a["y"] - 4 and re.search(mark["to"], l["text"], re.I)]
        b = min(later, key=lambda l: l["y"]) if later else a
    y0 = min(a["y"], b["y"]); y1 = max(a["b"], b["b"])
    sel = [l for l in lines if l["y"] >= y0 - 2 and l["b"] <= y1 + 2]
    x0 = min(l["x"] for l in sel); x1 = max(l["r"] for l in sel)
    p = 8
    return [int((x0 - p) * s), int((y0 - p) * s), int((x1 + p) * s), int((y1 + p) * s)]

def badge(d, cx, cy, n, color, r=17):
    d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=color)
    t = str(n); f = F(22, True); w = d.textlength(t, font=f)
    d.text((cx - w / 2, cy - 15), t, fill=BG, font=f)

def arrow(d, a, b, color, width=4):
    d.line([a, b], fill=color, width=width)
    ang = math.atan2(b[1] - a[1], b[0] - a[0]); L = 16
    pts = [b, (b[0] - L * math.cos(ang - 0.45), b[1] - L * math.sin(ang - 0.45)), (b[0] - L * math.cos(ang + 0.45), b[1] - L * math.sin(ang + 0.45))]
    d.polygon(pts, fill=color)

def wrap(text, font, maxw):
    lines, cur = [], ""
    for w in str(text).split():
        t = (cur + " " + w).strip()
        if cur and font.getlength(t) > maxw: lines.append(cur); cur = w
        else: cur = t
    return lines + [cur] if cur else lines or [""]

def main(spec_path, out):
    spec = json.load(open(spec_path, encoding="utf-8"))
    s = spec.get("scale", 1.0); M, GAP, HEAD = 40, 70, 46
    rows = []
    for r in spec["rows"]:
        imgs = {}
        for side in ("before", "after"):
            if r.get(side):
                im = Image.open(r[side]).convert("RGB"); rs = s * r.get("scale", 1.0)
                imgs[side] = (im.resize((int(im.width * rs), int(im.height * rs)), Image.LANCZOS), ocr_lines(r[side]), rs)
        rows.append((r, imgs))
    # Layout: panel boxes in canvas coordinates. Long titles and captions wrap to the card width.
    imw = max(im.width for _, imgs in rows for im, _, _ in imgs.values())
    width = imw + 2 * M + 60 if spec.get("layout") == "stack" else 2 * imw + 2 * M + 90
    title = wrap(spec["title"], F(30, True), width - 2 * M)
    caps = {n: wrap(t, F(24), width - 2 * M - 44) for n, t in sorted(spec.get("captions", {}).items(), key=lambda kv: (len(str(kv[0])), str(kv[0])))}
    panels = []; y = M + 60 + 38 * (len(title) - 1)
    if spec.get("layout") == "stack":
        for r, imgs in rows:
            for side in ("before", "after"):
                if side in imgs:
                    im = imgs[side][0]; panels.append((r, side, M + 60, y + HEAD, im, imgs[side][1:])); y += HEAD + im.height + GAP
    else:
        colw = imw
        for r, imgs in rows:
            h = max(im.height for im, _, _ in imgs.values())
            for k, side in enumerate(("before", "after")):
                x = M + k * (colw + 90)
                if side in imgs:
                    im = imgs[side][0]; panels.append((r, side, x, y + HEAD, im, imgs[side][1:]))
                else:
                    panels.append((r, side, x, y + HEAD, None, None))
            y += HEAD + h + GAP
    height = y + 30 + sum(46 + 32 * (len(c) - 1) for c in caps.values())
    canvas = Image.new("RGB", (width, height), BG); d = ImageDraw.Draw(canvas)
    d.rounded_rectangle([10, 10, width - 10, height - 10], 18, fill=CARD, outline=BORDER, width=2)
    for i, line in enumerate(title): d.text((M, M - 6 + 38 * i), line, fill=FG, font=F(30, True))
    marks = {}
    for r, side, x, py, im, lines in panels:
        label = spec.get("side_labels", {}).get(side) or ("BEFORE · main" if side == "before" else "AFTER · this PR") + (f"  ·  {r['label']}" if r.get("label") else "")
        d.text((x, py - HEAD + 6), label, fill=TONE["bad"] if side == "before" else TONE["good"], font=F(22, True))
        if im is None:
            d.text((x, py + 20), "– didn't exist on main", fill=MUTED, font=F(22)); continue
        canvas.paste(im, (x, py)); d.rectangle([x - 1, py - 1, x + im.width, py + im.height], outline=BORDER, width=2)
        for m in r.get("marks", []):
            if m["side"] != side: continue
            bx = find_box(lines[0], m, lines[1]); color = TONE[m.get("tone", "chg")]
            box = [x + bx[0], py + bx[1], x + bx[2], py + bx[3]]
            d.rounded_rectangle(box, 10, outline=color, width=4)
            cx, cy = (box[0] - 28, (box[1] + box[3]) // 2) if spec.get("layout") == "stack" else (box[0] - 4, box[1] - 4)
            badge(d, cx, cy, m["n"], color)
            marks.setdefault(m["n"], {})[side] = (box, color)
    for n, sides in marks.items():
        if "before" in sides and "after" in sides:
            (b, _), (a, c) = sides["before"], sides["after"]
            if spec.get("layout") == "stack":
                x0 = M + 18 + 6 * (n % 3)
                pts = [(b[0] - 46, (b[1] + b[3]) // 2), (x0, (b[1] + b[3]) // 2), (x0, (a[1] + a[3]) // 2)]
                d.line(pts, fill=MUTED, width=3); arrow(d, pts[-1], (a[0] - 46, (a[1] + a[3]) // 2), MUTED, 3)
            else:
                arrow(d, (b[2] + 6, (b[1] + b[3]) // 2), (a[0] - 24, (a[1] + a[3]) // 2), MUTED, 3)
    cy = y + 6
    for n, text in caps.items():
        tone = next((m.get("tone", "chg") for r, _ in rows for m in r.get("marks", []) if str(m["n"]) == n and m["side"] == "after"), "chg")
        badge(d, M + 14, cy + 18, n, TONE[tone])
        for i, line in enumerate(text): d.text((M + 44, cy + 2 + 32 * i), line, fill=FG, font=F(24))
        cy += 46 + 32 * (len(text) - 1)
    canvas.save(out, optimize=True); print(out, canvas.size)

if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
