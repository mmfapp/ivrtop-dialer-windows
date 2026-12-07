"""generate-icon.py - the macOS app icon from the ORIGINAL brand file (CLAUDE.md rule 7: resize/crop/composite only).

    python mac/scripts/generate-icon.py        (needs Pillow; runs on Windows, macOS or Linux)

Source: windows/assets/brand/monitor-on-gradient.png, the same artwork as the Windows app icon (owner decision 2026-11-27).
macOS icons follow Apple's template: the artwork is resized to 824x824, its corners are rounded (radius 185.4, like
the system icons) and it sits centred on a transparent 1024x1024 canvas. Nothing is redrawn and the artwork is not changed.
Output (committed): mac/App/Assets.xcassets/AppIcon.appiconset. Re-run after the brand file changes.
"""
import json
import os

from PIL import Image, ImageDraw

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
SRC = os.path.join(ROOT, 'windows', 'assets', 'brand', 'monitor-on-gradient.png')
ASSETS = os.path.join(ROOT, 'mac', 'App', 'Assets.xcassets')
OUT = os.path.join(ASSETS, 'AppIcon.appiconset')

CANVAS, BODY, RADIUS = 1024, 824, 185.4
SUPER = 4  # the corner mask is drawn 4x larger, then reduced, for smooth edges


def master():
    art = Image.open(SRC).convert('RGBA')
    side = min(art.size)  # the file is square (3509x3508): centre-crop the 1 px difference
    left, top = (art.width - side) // 2, (art.height - side) // 2
    art = art.crop((left, top, left + side, top + side)).resize((BODY, BODY), Image.LANCZOS)

    mask = Image.new('L', (BODY * SUPER, BODY * SUPER), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, BODY * SUPER - 1, BODY * SUPER - 1), radius=RADIUS * SUPER, fill=255)
    mask = mask.resize((BODY, BODY), Image.LANCZOS)

    icon = Image.new('RGBA', (CANVAS, CANVAS), (0, 0, 0, 0))
    off = (CANVAS - BODY) // 2
    icon.paste(art, (off, off), mask)
    return icon


def main():
    os.makedirs(OUT, exist_ok=True)
    icon = master()
    images = []
    for pt in (16, 32, 128, 256, 512):
        for scale in (1, 2):
            px = pt * scale
            name = f'icon_{pt}x{pt}{"@2x" if scale == 2 else ""}.png'
            img = icon if px == CANVAS else icon.resize((px, px), Image.LANCZOS)
            img.save(os.path.join(OUT, name), optimize=True)
            images.append({'filename': name, 'idiom': 'mac', 'scale': f'{scale}x', 'size': f'{pt}x{pt}'})
    info = {'author': 'xcode', 'version': 1}
    with open(os.path.join(OUT, 'Contents.json'), 'w', encoding='utf-8', newline='\n') as f:
        json.dump({'images': images, 'info': info}, f, indent=2)
        f.write('\n')
    with open(os.path.join(ASSETS, 'Contents.json'), 'w', encoding='utf-8', newline='\n') as f:
        json.dump({'info': info}, f, indent=2)
        f.write('\n')
    print(f'{len(images)} icon images -> {OUT}')


if __name__ == '__main__':
    main()
