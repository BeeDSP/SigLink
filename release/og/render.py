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


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--chrome')
    args = ap.parse_args()
    chrome = find_chrome(args.chrome)
    card = io.open(os.path.join(HERE, 'card.html'), encoding='utf-8').read()
    # GitHub mark: the same Octicons path the site uses
    site_py = io.open(os.path.join(REPO, 'release', 'build_site.py'), encoding='utf-8').read()
    gh_path = re.search(r'<path d="([^"]+)"', site_py).group(1)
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
