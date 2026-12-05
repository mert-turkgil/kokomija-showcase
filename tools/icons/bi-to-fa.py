# Generates src/Kokomija.WebUI/wwwroot/scss/components/_icons-bi-shim.scss: the Bootstrap Icons class names still
# used by older views (`bi bi-cart`), drawn with Font Awesome glyphs, so the site loads one icon font.
# Each surface switches to native Font Awesome classes when it is redesigned; then its names can leave the map.
#
# Usage (from the repo root): python tools/icons/bi-to-fa.py
# Fails if a mapped Font Awesome name does not exist in wwwroot/lib/fontawesome/css/all.min.css, or if a `bi-*`
# name used in Views/ or wwwroot/js/ has no mapping.
import os, re, sys

ROOT = os.path.join(os.path.dirname(__file__), '..', '..', 'src', 'Kokomija.WebUI')
FA_CSS = os.path.join(ROOT, 'wwwroot', 'lib', 'fontawesome', 'css', 'all.min.css')
OUT = os.path.join(ROOT, 'wwwroot', 'scss', 'components', '_icons-bi-shim.scss')

BRANDS = {'facebook', 'google', 'x-twitter', 'pinterest', 'linkedin', 'stripe', 'apple', 'instagram', 'whatsapp'}

# Bootstrap Icons name → Font Awesome 7 name (solid unless it is a brand)
MAP = {
    'info-circle': 'circle-info', 'info-circle-fill': 'circle-info', 'check-circle': 'circle-check',
    'check-circle-fill': 'circle-check', 'trash': 'trash-can', 'trash3': 'trash-can', 'trash-fill': 'trash',
    'arrow-left': 'arrow-left', 'arrow-right': 'arrow-right', 'exclamation-triangle': 'triangle-exclamation',
    'exclamation-triangle-fill': 'triangle-exclamation', 'eye': 'eye', 'eye-slash': 'eye-slash', 'x-circle': 'circle-xmark',
    'x-circle-fill': 'circle-xmark', 'x-octagon-fill': 'circle-xmark', 'truck': 'truck', 'truck-front-fill': 'truck-front',
    'chevron-right': 'chevron-right', 'chevron-left': 'chevron-left', 'chevron-down': 'chevron-down',
    'chevron-double-right': 'angles-right', 'chevron-double-left': 'angles-left', 'star': 'star', 'star-fill': 'star',
    'star-half': 'star-half-stroke', 'stars': 'wand-magic-sparkles', 'plus': 'plus', 'plus-lg': 'plus',
    'plus-circle': 'circle-plus', 'plus-circle-fill': 'circle-plus', 'check': 'check', 'check-lg': 'check',
    'pencil': 'pen', 'pencil-square': 'pen-to-square', 'stripe': 'stripe', 'search': 'magnifying-glass',
    'box': 'box', 'box2': 'box', 'box-seam': 'box', 'box-seam-fill': 'box', 'box2-heart': 'box-open',
    'boxes': 'boxes-stacked', 'arrow-return-left': 'arrow-rotate-left', 'arrow-return-right': 'arrow-rotate-right',
    'ticket-perforated': 'ticket', 'ticket-perforated-fill': 'ticket', 'translate': 'language',
    'shield-check': 'shield-halved', 'shield-fill-check': 'shield-halved', 'shield-lock': 'shield-halved',
    'shield-lock-fill': 'shield-halved', 'shield-exclamation': 'shield-halved', 'shield-fill-exclamation': 'shield-halved',
    'building': 'building', 'building-fill': 'building', 'building-check': 'building-circle-check',
    'building-lock': 'building-lock', 'building-add': 'building-circle-arrow-right', 'images': 'images', 'image': 'image',
    'envelope': 'envelope', 'envelope-fill': 'envelope', 'envelope-check': 'envelope-circle-check',
    'envelope-paper': 'envelope-open-text', 'envelope-heart': 'envelope-open-text', 'magic': 'wand-magic-sparkles',
    'gear': 'gear', 'person-gear': 'user-gear', 'database-fill-gear': 'database', 'database': 'database',
    'cloud-arrow-up': 'cloud-arrow-up', 'cloud-upload': 'cloud-arrow-up', 'clock-history': 'clock-rotate-left',
    'clock': 'clock', 'clock-fill': 'clock', 'lock': 'lock', 'lock-fill': 'lock', 'unlock': 'unlock',
    'currency-dollar': 'dollar-sign', 'currency-exchange': 'money-bill-transfer', 'cash': 'money-bill',
    'cash-stack': 'money-bills', 'cash-coin': 'coins', 'calendar3': 'calendar', 'calendar-month': 'calendar',
    'calendar-range': 'calendar-days', 'calendar-event': 'calendar-day', 'calendar-event-fill': 'calendar-day',
    'calendar-day': 'calendar-day', 'calendar-check': 'calendar-check', 'calendar-week': 'calendar-week',
    'calendar-plus': 'calendar-plus', 'calendar-heart': 'calendar-check', 'x': 'xmark', 'x-lg': 'xmark',
    'person': 'user', 'person-fill': 'user', 'person-circle': 'circle-user', 'person-plus': 'user-plus',
    'person-plus-fill': 'user-plus', 'person-check': 'user-check', 'person-badge': 'id-badge', 'people': 'users',
    'people-fill': 'users', 'palette': 'palette', 'palette2': 'palette', 'arrow-counterclockwise': 'rotate-left',
    'arrow-clockwise': 'rotate-right', 'arrow-repeat': 'arrows-rotate', 'receipt': 'receipt',
    'receipt-cutoff': 'receipt', 'list': 'bars', 'list-ul': 'list-ul', 'menu-button-wide': 'bars', 'inbox': 'inbox',
    'gift': 'gift', 'gift-fill': 'gift', 'box-arrow-in-right': 'right-to-bracket', 'box-arrow-right': 'right-from-bracket',
    'box-arrow-up-right': 'arrow-up-right-from-square', 'upc-scan': 'barcode', 'grid': 'table-cells-large',
    'grid-3x3': 'table-cells', 'grid-3x3-gap': 'table-cells', 'grid-3x3-gap-fill': 'table-cells',
    'grid-1x2': 'table-columns', 'collection': 'layer-group', 'stack': 'layer-group', 'exclamation-circle': 'circle-exclamation',
    'exclamation-circle-fill': 'circle-exclamation', 'exclamation-octagon': 'circle-exclamation',
    'bag': 'bag-shopping', 'bag-check': 'bag-shopping', 'bag-check-fill': 'bag-shopping', 'bag-x': 'bag-shopping',
    'bag-plus': 'cart-plus', 'tag': 'tag', 'tag-fill': 'tag', 'tags': 'tags', 'send': 'paper-plane',
    'send-fill': 'paper-plane', 'rulers': 'ruler-combined', 'link-45deg': 'link', 'key': 'key', 'key-fill': 'key',
    'credit-card': 'credit-card', 'credit-card-2-front': 'credit-card', 'credit-card-2-back': 'credit-card',
    'save': 'floppy-disk', 'percent': 'percent', 'hourglass-split': 'hourglass-half', 'hourglass-bottom': 'hourglass-end',
    'graph-up': 'chart-line', 'graph-up-arrow': 'arrow-trend-up', 'graph-down-arrow': 'arrow-trend-down',
    'bar-chart': 'chart-column', 'pie-chart-fill': 'chart-pie', 'activity': 'chart-line', 'geo-alt': 'location-dot',
    'geo-alt-fill': 'location-dot', 'pin-map': 'map-location-dot', 'gem': 'gem', 'folder': 'folder', 'folder2': 'folder',
    'folder2-open': 'folder-open', 'folder-plus': 'folder-plus', 'folder-symlink': 'folder-tree', 'wallet2': 'wallet',
    'wallet-fill': 'wallet', 'lightbulb': 'lightbulb', 'facebook': 'facebook', 'calculator': 'calculator',
    'telephone': 'phone', 'telephone-fill': 'phone', 'phone': 'mobile-screen', 'tablet': 'tablet-screen-button',
    'pause-circle': 'circle-pause', 'pause-circle-fill': 'circle-pause', 'pause': 'pause', 'journal-text': 'book',
    'globe': 'globe', 'cart': 'cart-shopping', 'cart3': 'cart-shopping', 'cart-fill': 'cart-shopping',
    'cart-check': 'cart-shopping', 'cart-x': 'cart-shopping', 'briefcase': 'briefcase', 'toggle-on': 'toggle-on',
    'toggles': 'toggle-on', 'question-circle': 'circle-question', 'question-circle-fill': 'circle-question',
    'printer': 'print', 'infinity': 'infinity', 'house': 'house', 'house-door': 'house', 'heart': 'heart',
    'heart-fill': 'heart', 'grip-vertical': 'grip-vertical', 'chat-left-text': 'message', 'chat-text': 'message',
    'chat-dots': 'comment-dots', 'trophy-fill': 'trophy', 'speedometer2': 'gauge-high', 'sliders': 'sliders',
    'shop': 'shop', 'rocket-takeoff': 'rocket', 'piggy-bank': 'piggy-bank', 'newspaper': 'newspaper',
    'lightning': 'bolt', 'lightning-fill': 'bolt', 'lightning-charge-fill': 'bolt', 'life-preserver': 'life-ring',
    'hash': 'hashtag', 'google': 'google', 'filter': 'filter', 'funnel': 'filter', 'file-earmark-text': 'file-lines',
    'file-earmark-excel': 'file-excel', 'file-earmark-pdf': 'file-pdf', 'download': 'download',
    'cone-striped': 'triangle-exclamation', 'code-slash': 'code', 'clipboard': 'clipboard', 'clipboard-check': 'clipboard-check',
    'wifi': 'wifi', 'twitter': 'x-twitter', 'sticky': 'note-sticky', 'sort-down': 'arrow-down-wide-short',
    'slash-circle': 'ban', 'signpost-split': 'signs-post', 'router': 'network-wired', 'plug': 'plug',
    'pinterest': 'pinterest', 'patch-check-fill': 'certificate', 'linkedin': 'linkedin', 'headset': 'headset',
    'flag': 'flag', 'flag-usa': 'flag-usa', 'diagram-3': 'sitemap', 'dash': 'minus', 'cookie': 'cookie',
    'circle-fill': 'circle', 'card-text': 'rectangle-list', 'bell': 'bell', 'bell-fill': 'bell', 'bank': 'building-columns',
    'apple': 'apple', '1-circle': 'circle', '2-circle': 'circle', '1-square': 'square',
    # Names that views pick in C# and write as `bi-@icon` (Account, OrderDetails, ReturnRequestDetails, admin lists)
    'arrow-up': 'arrow-up', 'arrow-down': 'arrow-down', 'dash-circle': 'circle-minus', 'dash-circle-fill': 'circle-minus',
    'gear-fill': 'gear', 'house-check-fill': 'house-circle-check', 'patch-check': 'certificate', 'play': 'play',
}

# Prefixes of names a view assembles at runtime (listed in full above)
PARTIAL = {'arrow'}

# Glyph codepoints from the vendored Font Awesome CSS: `.fa-a,.fa-b{--fa:"\f07a"}`
css = open(FA_CSS, encoding='utf-8').read()
codes = {}
for selectors, value in re.findall(r'((?:\.fa-[a-z0-9-]+,?)+)\{--fa:"([^"]+)"', css):
    for name in re.findall(r'\.fa-([a-z0-9-]+)', selectors):
        codes.setdefault(name, value)

missing_fa = sorted({fa for fa in MAP.values() if fa not in codes})
if missing_fa:
    sys.exit(f'Font Awesome has no glyph for: {missing_fa}')

# Every bi-* name the views and scripts use must be mapped (bare "bi-" prefixes built in JS are ignored)
used = set()
for folder in ('Views', os.path.join('wwwroot', 'js')):
    for base, _, files in os.walk(os.path.join(ROOT, folder)):
        for file in files:
            if file.endswith(('.cshtml', '.js')):
                text = open(os.path.join(base, file), encoding='utf-8', errors='ignore').read()
                used |= {m for m in re.findall(r'\bbi-([a-z0-9][a-z0-9-]*[a-z0-9])\b', text)}
# ... and the names chosen in C# (`Icon = "truck"`, written by a view as `bi-@icon`)
for base, _, files in os.walk(ROOT):
    if os.sep + 'bin' in base or os.sep + 'obj' in base:
        continue
    for file in files:
        if file.endswith('.cs'):
            text = open(os.path.join(base, file), encoding='utf-8', errors='ignore').read()
            used |= set(re.findall(r'Icon\s*=>?\s*"([a-z0-9-]+)"', text))
unmapped = sorted(used - MAP.keys() - PARTIAL)
if unmapped:
    sys.exit(f'Unmapped Bootstrap Icons names: {unmapped}')

lines = [
    '// ============================================',
    '// BOOTSTRAP ICONS → FONT AWESOME (generated by tools/icons/bi-to-fa.py; do not edit by hand)',
    '// Older views still write `bi bi-cart`; these rules draw the same idea with Font Awesome, so the site loads',
    '// one icon font. A surface moves to native `fa-*` classes when it is redesigned.',
    '// ============================================',
    '',
    '.bi {',
    '  display: inline-block;',
    '  font-family: "Font Awesome 7 Free";',
    '  font-style: normal;',
    '  font-weight: 900;',
    '  font-variant: normal;',
    '  line-height: 1;',
    '  text-rendering: auto;',
    '  -webkit-font-smoothing: antialiased;',
    '  -moz-osx-font-smoothing: grayscale;',
    '',
    '  &::before {',
    '    content: var(--bi-glyph);',
    '  }',
    '}',
    '',
]
# Only the names in use (and every name a view may assemble from a PARTIAL prefix): the shop's base stylesheet carries
# this file, so an unused mapping costs every page
emit = {bi for bi in MAP if bi in used or any(bi.startswith(prefix + '-') for prefix in PARTIAL)}
brand_names = sorted(bi for bi, fa in MAP.items() if fa in BRANDS and bi in emit)
if brand_names:
    lines.append(',\n'.join(f'.bi-{bi}' for bi in brand_names) + ' {')
    lines += ['  font-family: "Font Awesome 7 Brands";', '  font-weight: 400;', '}', '']
for bi in sorted(emit):
    value = codes[MAP[bi]]
    lines.append(f'.bi-{bi} {{ --bi-glyph: "{value}"; }}')
open(OUT, 'w', encoding='utf-8', newline='\n').write('\n'.join(lines) + '\n')
print(f'{len(MAP)} icons mapped, {len(emit)} written ({len(used)} names used) -> {os.path.relpath(OUT)}')
