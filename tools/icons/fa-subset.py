"""Builds a trimmed Font Awesome (only the icons this repository uses) next to the full copy (phase 9.3, after SpeakingClub):

  src/Kokomija.WebUI/wwwroot/lib/fontawesome/css/fa-site.min.css     (icon rules for used icons + all base rules)
  src/Kokomija.WebUI/wwwroot/lib/fontawesome/webfonts/*-site.woff2   (fonts subset to the used code points)

Icons are found by scanning the source for "fa-<name>" tokens, the Bootstrap Icons shim's glyphs (--bi-glyph) and CSS
`content: "\\fxxx"` code points. Run it again after adding an icon, and after `npm run copy:libs` or the shim script:

    pip install fonttools brotli
    python tools/icons/fa-subset.py

    python tools/icons/fa-subset.py --check    (CI: fails when a used icon is missing from the trimmed set; needs no packages)

The font URLs carry ?v= + base64url(SHA-256), the same value ASP.NET's asp-append-version writes, so the layout's
<link rel="preload" ... asp-append-version="true"> and the stylesheet ask for the very same address.
"""
import base64
import hashlib
import os
import re
import sys

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
WEB = os.path.join(REPO, 'src', 'Kokomija.WebUI')
FA = os.path.join(WEB, 'wwwroot', 'lib', 'fontawesome')
SKIP_DIRS = {'bin', 'obj', 'node_modules', '.git', 'lib', 'css', 'Migrations'}
EXTS = {'.cshtml', '.cs', '.js', '.resx', '.html', '.json', '.scss'}

# 1. Every fa-* token in the source, the shim's glyphs, and icon code points written directly in CSS
tokens, css_points = set(), set()
for dirpath, dirnames, filenames in os.walk(os.path.join(REPO, 'src')):
    dirnames[:] = [d for d in dirnames if d not in SKIP_DIRS]
    for name in filenames:
        if os.path.splitext(name)[1].lower() not in EXTS:
            continue
        text = open(os.path.join(dirpath, name), encoding='utf-8', errors='ignore').read()
        tokens.update(re.findall(r'fa-[a-z0-9]+(?:-[a-z0-9]+)*', text))
        for hexcode in re.findall(r'(?:content|--bi-glyph):\s*["\']\\([0-9a-fA-F]{4,5})', text):
            point = int(hexcode, 16)
            if 0xE000 <= point <= 0xF8FF:   # Font Awesome lives in the Private Use Area
                css_points.add(point)

css = open(os.path.join(FA, 'css', 'all.min.css'), encoding='utf-8').read()
header_end = css.index('*/') + 2
header, body = css[:header_end], css[header_end:]

# 2. Split the stylesheet into top-level rules (handles @font-face / @keyframes / @media blocks)
rules, depth, start = [], 0, 0
for i, ch in enumerate(body):
    if ch == '{':
        depth += 1
    elif ch == '}':
        depth -= 1
        if depth == 0:
            rules.append(body[start:i + 1])
            start = i + 1
# A glyph is a hex escape ("\f07a"), an escaped character ("\+", "\%") or the character itself
icon_rule = re.compile(r'^((?:\.fa-[a-z0-9-]+,?)+)\{--fa:"((?:\\[0-9a-f]+ ?|\\[^0-9a-f]|[^"\\])+)"\}$')


def codepoints(value):
    out, i = [], 0
    while i < len(value):
        if value[i] == '\\':
            m = re.match(r'\\([0-9a-f]+) ?', value[i:])
            if m:
                out.append(int(m.group(1), 16))
                i += len(m.group(0))
            else:   # an escaped character stands for itself: "\+" is U+002B
                out.append(ord(value[i + 1]))
                i += 2
        else:
            out.append(ord(value[i]))
            i += 1
    return out


kept, used_points, used_icons, all_icons = [], set(), set(), set()
for rule in rules:
    m = icon_rule.match(rule.strip())
    if not m:
        kept.append(rule)  # base rules, utilities, animations, @font-face
        continue
    names = {s[1:] for s in m.group(1).split(',') if s}
    all_icons |= names
    if names & tokens:
        kept.append(rule)
        used_icons |= names & tokens
        used_points.update(codepoints(m.group(2)))
used_points |= css_points

# --check: is every icon the source uses in the trimmed stylesheet that is committed? (CI, phase 9.7)
if '--check' in sys.argv:
    site_css = open(os.path.join(FA, 'css', 'fa-site.min.css'), encoding='utf-8').read()
    in_site = set(re.findall(r'\.(fa-[a-z0-9-]+)(?=[,{])', site_css))
    absent = sorted(used_icons - in_site)
    if absent:
        print('Icons used in the source but missing from the trimmed Font Awesome:', ' '.join(absent))
        print('Run: pip install fonttools brotli && python tools/icons/fa-subset.py, and commit what it writes.')
        sys.exit(1)
    print(f'All {len(used_icons)} icons in use are in the trimmed set.')
    sys.exit(0)

from fontTools import subset            # only for writing the fonts
from fontTools.ttLib import TTFont

# 3. Subset the fonts to the used code points
fonts = ('fa-solid-900', 'fa-regular-400', 'fa-brands-400')
for font in fonts:
    src = os.path.join(FA, 'webfonts', font + '.woff2')
    dst = os.path.join(FA, 'webfonts', font + '-site.woff2')
    f = TTFont(src, recalcTimestamp=False)   # same input → same bytes → same URL hash (no needless changes)
    options = subset.Options()
    options.flavor = 'woff2'
    options.layout_features = ['*']
    options.notdef_outline = True
    s = subset.Subsetter(options)
    s.populate(unicodes=sorted(used_points))
    s.subset(f)
    f.flavor = 'woff2'
    f.save(dst)
    print(f'{font}: {os.path.getsize(src) // 1024} KB -> {os.path.getsize(dst) // 1024} KB')


def version(path):
    """The ?v= value asp-append-version writes: base64url of the file's SHA-256, no padding."""
    digest = hashlib.sha256(open(path, 'rb').read()).digest()
    return base64.urlsafe_b64encode(digest).decode('ascii').rstrip('=')


# 4. The stylesheet: swap (icons never hold back text), the site fonts, and only the v7 faces the shop uses
out_css = ''.join(kept).replace('font-display:block', 'font-display:swap')
for font in fonts:
    path = os.path.join(FA, 'webfonts', font + '-site.woff2')
    out_css = re.sub(r'url\(\.\./webfonts/' + font + r'\.woff2\)(?: format\("woff2"\))?(?:,url\(\.\./webfonts/' + font + r'\.ttf\) format\("truetype"\))?',
                     f'url(../webfonts/{font}-site.woff2?v={version(path)}) format("woff2")', out_css)
note = ('\n/* Trimmed by tools/icons/fa-subset.py: only the icons used in this repository, '
        f'{len(used_icons)} of {len(all_icons)}. Add an icon → run the script again. */\n')
open(os.path.join(FA, 'css', 'fa-site.min.css'), 'w', encoding='utf-8', newline='\n').write(header + note + out_css)

missing = sorted(t for t in tokens if t not in all_icons)
print(f'icons kept: {len(used_icons)} of {len(all_icons)}; css {len(css) // 1024} KB -> {len(header + out_css) // 1024} KB')
print('fa- tokens that are not icons (styles, sizes or typos):', ' '.join(missing))
