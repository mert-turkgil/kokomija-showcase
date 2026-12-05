# Cuts Inter's latin-ext file (85 KB, hundreds of letters) down to the Central European letters the shop needs:
# Polish first, then Czech, Slovak and Hungarian (names in DE/AT/NL orders use plain latin, which has its own
# file). Keeps the weight axis, so one file still serves every weight.
#
#   pip install fonttools brotli
#   python tools/fonts/subset-inter.py
#
# Writes src/Kokomija.WebUI/wwwroot/fonts/inter-ce-wght-normal.woff2 and prints the unicode-range that
# scss/base/_fonts.scss must use for it. Run again after updating @fontsource-variable/inter.
import os
from fontTools import subset

ROOT = os.path.join(os.path.dirname(__file__), '..', '..', 'src', 'Kokomija.WebUI')
SOURCE = os.path.join(ROOT, 'node_modules', '@fontsource-variable', 'inter', 'files', 'inter-latin-ext-wght-normal.woff2')
OUT = os.path.join(ROOT, 'wwwroot', 'fonts', 'inter-ce-wght-normal.woff2')

LETTERS = (
    'ĄąĆćĘęŁłŃńŚśŹźŻż'            # Polish (Ó ó are in the latin file)
    'ČčĎďĚěŇňŘřŠšŤťŮůŽž'         # Czech
    'ĽľĹĺŔŕ'                       # Slovak
    'ŐőŰű'                         # Hungarian
)

options = subset.Options()
options.flavor = 'woff2'
options.layout_features = ['*']
options.name_IDs = ['*']
font = subset.load_font(SOURCE, options)
subsetter = subset.Subsetter(options)
subsetter.populate(unicodes=[ord(c) for c in LETTERS])
subsetter.subset(font)
subset.save_font(font, OUT, options)

codes = sorted({ord(c) for c in LETTERS})
print(f'{os.path.getsize(SOURCE):,} -> {os.path.getsize(OUT):,} bytes')
print('unicode-range: ' + ', '.join(f'U+{c:04X}' for c in codes) + ';')
