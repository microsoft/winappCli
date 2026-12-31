# Host: crops a vm_screenshot to the Windows Terminal window opened by term-run.ps1 (found by its dark Campbell
# background) and trims the empty rows below the last output line, so the text stays large at comment width.
#   python crop-terminal.py full.png out.png
import sys
from PIL import Image
im = Image.open(sys.argv[1]).convert("RGB"); W, H = im.size; px = im.load()
dark = lambda p: p[0] < 22 and p[1] < 22 and p[2] < 22
rows = [y for y in range(H) if sum(1 for x in range(0, W, 4) if dark(px[x, y])) > 80]
cols = [x for x in range(W) if sum(1 for y in range(0, H, 4) if dark(px[x, y])) > 60]
if not rows or not cols: sys.exit("no terminal window found")
x0, x1, y0, y1 = min(cols), max(cols), min(rows), max(rows)
top = y0
while top > 0 and sum(px[x, top - 1][0] for x in range(x0, x1, 8)) / max(1, (x1 - x0) // 8) < 60: top -= 1   # tab bar
last = y0
for y in range(y0, y1):
    if any(sum(px[x, y]) > 300 for x in range(x0 + 10, x1 - 10, 3)): last = y
im.crop((x0, top, x1 + 1, min(y1, last + 18))).save(sys.argv[2]); print(sys.argv[2], (x1 - x0, min(y1, last + 18) - top))
