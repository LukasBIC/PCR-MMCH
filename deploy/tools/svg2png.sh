#!/bin/sh
# Použití: svg2png.sh VSTUP.svg VYSTUP.png [VYSKA]  – běží v obrazu mcr.microsoft.com/playwright (Chromium, BSD), bez sítě.
set -eu
in="$1"; out="$2"; h="${3:-300}"
w=$(python3 - "$in" "$h" <<'PY'
import re, sys, xml.etree.ElementTree as ET
r = ET.parse(sys.argv[1]).getroot(); h = int(sys.argv[2])
def num(v):
    m = re.match(r'\s*([0-9.]+)\s*(px)?\s*$', v or '')
    return float(m.group(1)) if m else None
vb = (r.get('viewBox') or '').replace(',', ' ').split()
W, H = (float(vb[2]), float(vb[3])) if len(vb) == 4 else (num(r.get('width')), num(r.get('height')))
if not W or not H: sys.exit('SVG nemá viewBox ani číselné width/height')
print(max(1, round(h * W / H)))
PY
)
work=$(mktemp -d)
cp "$in" "$work/logo.svg"
printf '<!doctype html><html><head><style>html,body{margin:0;background:transparent}img{display:block;height:%spx;width:%spx}</style></head><body><img src="logo.svg"></body></html>' "$h" "$w" > "$work/index.html"
shell=$(ls -d /ms-playwright/chromium_headless_shell-*/chrome-*/ | head -1)
"$shell/chrome-headless-shell" --no-sandbox --disable-gpu --hide-scrollbars --allow-file-access-from-files \
  --default-background-color=00000000 --window-size="$w,$h" --screenshot="$out" "file://$work/index.html" >/dev/null 2>&1
rm -rf "$work"
python3 -c "import struct,sys;d=open(sys.argv[1],'rb').read(32);w,h=struct.unpack('>II',d[16:24]);print(f'{sys.argv[1]}: {w}x{h} px, barevný typ {d[25]} (6 = RGBA)')" "$out"
