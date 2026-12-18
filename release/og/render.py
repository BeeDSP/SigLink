#!/usr/bin/env python3
"""Render the link-preview images site/public/og/og-<lang>.png (1200x630) from card.html.

Needs a headless Chromium: pass --chrome PATH or set CHROME (e.g. Playwright's
chrome-headless-shell). The PNGs are committed under site/public/og/.
Run again after changing card.html or the texts below.
"""
import argparse
import glob
import io
import os
import re
import shutil
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))

TEXT = {
    'vi': {'TAGLINE': 'Nạp &amp; tinh chỉnh ADAU1701 từ SigmaStudio qua một board ESP32 cắm USB',
           'SUB': 'Thay mạch nạp USBi · ESP32-C3 SuperMini / ESP32-S2 Mini'},
    'en': {'TAGLINE': 'Program &amp; tune the ADAU1701 from SigmaStudio through a USB ESP32 board',
           'SUB': 'A USBi replacement · ESP32-C3 SuperMini / ESP32-S2 Mini'},
    'th': {'TAGLINE': 'โปรแกรมและปรับจูน ADAU1701 จาก SigmaStudio ผ่านบอร์ด ESP32 ที่เสียบ USB',
           'SUB': 'ใช้แทน USBi · ESP32-C3 / ESP32-S2 Mini'},
}


def find_chrome(arg):
    for c in [arg, os.environ.get('CHROME')] + sorted(glob.glob(os.path.expanduser(
            '~/.cache/ms-playwright/chromium_headless_shell-*/chrome-headless-shell-linux64/chrome-headless-shell'))):
        if c and os.path.exists(c):
            return c
    for name in ('chromium', 'chromium-browser', 'google-chrome', 'chrome', 'msedge'):
        p = shutil.which(name)
        if p:
            return p
    sys.exit('no headless Chromium found: pass --chrome or set CHROME')


# GitHub mark (Octicons mark-github path), as used on the site
GH_PATH = 'M6.766 11.328c-2.063-.25-3.516-1.734-3.516-3.656 0-.781.281-1.625.75-2.188-.203-.515-.172-1.609.063-2.062.625-.078 1.468.25 1.968.703.594-.187 1.219-.281 1.985-.281.765 0 1.39.094 1.953.265.484-.437 1.344-.765 1.969-.687.218.422.25 1.515.046 2.047.5.593.766 1.39.766 2.203 0 1.922-1.453 3.375-3.547 3.64.531.344.89 1.094.89 1.954v1.625c0 .468.391.734.86.547C13.781 14.359 16 11.53 16 8.03 16 3.61 12.406 0 7.984 0 3.563 0 0 3.61 0 8.031a7.88 7.88 0 0 0 5.172 7.422c.422.156.828-.125.828-.547v-1.25c-.219.094-.5.156-.75.156-1.031 0-1.64-.562-2.078-1.609-.172-.422-.36-.672-.719-.719-.187-.015-.25-.093-.25-.187 0-.188.313-.328.625-.328.453 0 .844.281 1.25.86.313.452.64.655 1.031.655s.641-.14 1-.5c.266-.265.47-.5.657-.656'


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--chrome')
    args = ap.parse_args()
    chrome = find_chrome(args.chrome)
    card = io.open(os.path.join(HERE, 'card.html'), encoding='utf-8').read()
    gh_path = GH_PATH
    for lang, t in TEXT.items():
        html = card.replace('{LANG}', lang).replace('{GH_PATH}', gh_path)
        for k, v in t.items():
            html = html.replace('{%s}' % k, v)
        tmp = os.path.join(HERE, '_card-%s.html' % lang)
        out = os.path.join(REPO, 'site', 'public', 'og', 'og-%s.png' % lang)
        io.open(tmp, 'w', encoding='utf-8').write(html)
        try:
            subprocess.run([chrome, '--headless', '--disable-gpu', '--no-sandbox', '--hide-scrollbars',
                            '--force-device-scale-factor=1', '--window-size=1200,630',
                            '--screenshot=' + out, 'file://' + tmp],
                           check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=60)
        finally:
            os.remove(tmp)
        print(out)


if __name__ == '__main__':
    main()
