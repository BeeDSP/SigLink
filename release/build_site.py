#!/usr/bin/env python3
"""Build the SigLink download site: one install package per board + the online guides.

    dist/site/
      index.html                       pick your board (Vietnamese, the default)
      esp32c3.html, esp32s2.html       online guide, with the download button
      en/..., th/...                   the same pages in English / Thai (Thai: site only, not in the zips)
      guide/*.png                      screenshots shared by every guide
      _redirects                       old /download/<zip> URLs -> the GitHub release
    dist/release-assets/SigLink-<rel>-<chip>.zip   attach these to the GitHub release v<rel>

The site does not host the zips: every download button points at the GitHub release asset
(https://github.com/<repo>/releases/download/v<rel>/<zip>), so create that release before
(or right after) deploying.

Each zip holds SigLink-<rel>-<chip>/: install.bat, uninstall.bat, tools/siglink-setup.ps1,
tools/esptool/ (pinned, SHA-256 checked), plugin/SigLink.dll, firmware/*.bin (bootloader +
partition table + app merged at 0x0), manifest.json, README.txt, index.html / index.en.html
(offline guide, Vietnamese / English),
SHA256SUMS.txt.

Inputs:
  release/release.json             release number, boards, site URL, pinned esptool
  release/package/                 files common to every package (index.html = guide template)
  release/boards/<chip>/           board.json + guide fragments ({{NAME}} -> name.lower().html)
  plugin DLL                       --plugin-dll (default: plugin/SigLink/bin/x86/Release/SigLink.dll,
                                   built on Windows with: dotnet build plugin/SigLink/SigLink.csproj
                                   -c Release -p:Platform=x86). The plugin is the same for every board.
  firmware                         built here with ESP-IDF (run inside an ESP-IDF environment:
                                   export.sh / export.ps1), one build dir per chip: fw/build-<chip>

Usage:
  python release/build_site.py --plugin-dll path/to/SigLink.dll
  python release/build_site.py --plugin-dll ... --skip-fw-build      # reuse fw/build-<chip>
  python release/build_site.py ... --packages-from DIR               # site-only change: keep released zips
GitHub release (assets = dist/release-assets/*.zip):
  gh release create v<rel> --repo BeeDSP/SigLink --title "SigLink <rel>" --notes-file NOTES dist/release-assets/*.zip
Deploy (Cloudflare Pages; run from dist/ so dist/functions/_middleware.js, the language
detection, is deployed with the site):
  cd dist && wrangler pages deploy site --project-name siglink --branch main
"""
import argparse
import hashlib
import html
import io
import json
import os
import re
import shutil
import subprocess
import sys
import urllib.request
import zipfile

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
REL = os.path.join(REPO, 'release')
DIST = os.path.join(REPO, 'dist')
SITE = os.path.join(DIST, 'site')
CACHE = os.path.join(REL, '.cache')


def step(msg):
    print('== ' + msg, flush=True)


def sha256(path):
    h = hashlib.sha256()
    with open(path, 'rb') as f:
        for chunk in iter(lambda: f.read(1 << 20), b''):
            h.update(chunk)
    return h.hexdigest()


def read(path):
    with io.open(path, encoding='utf-8') as f:
        return f.read()


def write(path, text, crlf=False, encoding='utf-8'):
    if crlf:
        text = re.sub(r'\r?\n', '\r\n', text)
    with io.open(path, 'w', encoding=encoding, newline='') as f:
        f.write(text)


def versions():
    csproj = read(os.path.join(REPO, 'plugin', 'SigLink', 'SigLink.csproj'))
    plugin = re.search(r'<Version>([^<]+)</Version>', csproj).group(1)
    main_c = read(os.path.join(REPO, 'fw', 'main', 'main.c'))
    maj = re.search(r'#define FW_VER_MAJOR (\d+)', main_c).group(1)
    mnr = re.search(r'#define FW_VER_MINOR (\d+)', main_c).group(1)
    return plugin, '%s.%s' % (maj, mnr)


def build_firmware(chip, out_bin, skip_build):
    fw = os.path.join(REPO, 'fw')
    bdir = 'build-' + chip
    if not skip_build:
        step('firmware %s (idf.py build)' % chip)
        idf = shutil.which('idf.py') or shutil.which('idf.py.exe')
        if not idf:
            sys.exit('idf.py not found: run this inside an ESP-IDF environment (export.sh / export.ps1)')
        cmd = [sys.executable, os.path.join(os.environ['IDF_PATH'], 'tools', 'idf.py'),
               '-B', bdir, '-DIDF_TARGET=' + chip, '-DSDKCONFIG=%s/sdkconfig' % bdir, 'build']
        r = subprocess.run(cmd, cwd=fw, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        if r.returncode != 0:
            print(r.stdout[-4000:])
            sys.exit('firmware build failed (%s)' % chip)
    build = os.path.join(fw, bdir)
    if not os.path.exists(os.path.join(build, 'flash_args')):
        sys.exit('%s/flash_args missing: build the firmware first' % build)
    r = subprocess.run([sys.executable, '-m', 'esptool', '--chip', chip, 'merge_bin', '-o', out_bin, '@flash_args'],
                       cwd=build, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    if r.returncode != 0 or not os.path.exists(out_bin):
        print(r.stdout)
        sys.exit('merge_bin failed (%s)' % chip)


def get_esptool(cfg):
    os.makedirs(CACHE, exist_ok=True)
    z = os.path.join(CACHE, cfg['zip'])
    if not os.path.exists(z):
        step('download ' + cfg['url'])
        urllib.request.urlretrieve(cfg['url'], z)
    if sha256(z) != cfg['sha256']:
        os.remove(z)
        sys.exit('esptool zip SHA-256 mismatch')
    d = os.path.join(CACHE, 'esptool-' + cfg['version'])
    exe = os.path.join(d, 'esptool-windows-amd64', 'esptool.exe')
    if not os.path.exists(exe):
        with zipfile.ZipFile(z) as zf:
            zf.extractall(d)
    return os.path.join(d, 'esptool-windows-amd64')


def fill(text, values, fragments):
    for k, v in fragments.items():
        text = text.replace('{{%s}}' % k, v)
    left = re.findall(r'\{\{[A-Z_]+\}\}', text)
    if left:
        sys.exit('unfilled fragment(s): %s' % sorted(set(left)))
    for k, v in values.items():
        text = text.replace('{%s}' % k, v)
    left = re.findall(r'\{[A-Z_]+\}', text)
    if left:
        sys.exit('unfilled placeholder(s): %s' % sorted(set(left)))
    return text


# Languages. Vietnamese is the default (site root, index.html in the zip); another language
# lives in /<lang>/ on the site. The zips carry only the languages in OFFLINE_NAME (Thai is on
# the site only). A board's translated fragments are in release/boards/<chip>/<lang>/ (same file
# names), the translated page template in release/i18n/<lang>/. Adding a language: those files,
# the tables below, release/og/render.py and LANGS in release/functions/_middleware.js.
LANGS = ['vi', 'en', 'th']
LANG_NAME = {'vi': 'Tiếng Việt', 'en': 'English', 'th': 'ไทย'}
TEMPLATE = {lang: os.path.join(REL, 'i18n', lang, 'index.html') for lang in LANGS}
TEMPLATE['vi'] = os.path.join(REL, 'package', 'index.html')
OFFLINE_NAME = {'vi': 'index.html', 'en': 'index.en.html'}
WEB_DIR = {lang: '' if lang == 'vi' else lang for lang in LANGS}    # site subfolder
UP = {lang: '' if lang == 'vi' else '../' for lang in LANGS}        # from a page back to the site root (guide/)

T = {
    'vi': {
        'get': 'Tải bộ cài cho {board}', 'dl': 'Tải {zip}',
        'req': 'Plugin {plugin} · firmware {fw} · SigmaStudio {ss} · Windows 10/11 64-bit.',
        'extract': 'Giải nén cả file zip ra một thư mục rồi làm theo các bước bên dưới. Trong thư mục đó cũng có bản offline của trang này (<code>index.html</code>).',
        'other': 'Dùng board khác? <a href="index.html">Chọn board</a>.',
        'card_off': '    <div class="card"><b>Bộ cài SigLink</b>Thư mục có <code>install.bat</code> (chính là thư mục chứa trang này).</div>',
        'card_web': '    <div class="card"><b>Bộ cài SigLink</b>Tải ở <a href="#get">nút phía trên</a>, giải nén ra một thư mục có <code>install.bat</code>.</div>',
        'title': 'SigLink {rel} – nạp ADAU1701 từ SigmaStudio qua ESP32',
        'lead': 'Nạp và tinh chỉnh ADAU1701 từ SigmaStudio {ss} qua một board ESP32 giá rẻ cắm USB, thay cho mạch nạp USBi: Link-Compile-Download, kéo slider, Readback, và ghi chương trình vào EEPROM self-boot. Chọn đúng board bạn có: hai bộ cài dùng chung plugin, chỉ khác firmware và cách nối dây.',
        'guide': 'Hướng dẫn', 'download': 'Tải bộ cài ({size})',
        'footer': 'SigLink dùng giấy phép PolyForm Noncommercial 1.0.0: miễn phí cho mục đích phi thương mại; dùng thương mại cần xin phép BeeDSP qua GitHub. SigmaStudio là phần mềm của Analog Devices. esptool của Espressif Systems (GPLv2), đóng gói nguyên bản trong bộ cài. Mã nguồn: <a href="https://github.com/BeeDSP/SigLink">github.com/BeeDSP/SigLink</a>.',
    },
    'en': {
        'get': 'Download the installer for the {board}', 'dl': 'Download {zip}',
        'req': 'Plugin {plugin} · firmware {fw} · SigmaStudio {ss} · Windows 10/11 64-bit.',
        'extract': 'Extract the whole zip to a folder, then follow the steps below. That folder also holds an offline copy of this page (<code>index.en.html</code>).',
        'other': 'Another board? <a href="index.html">Pick your board</a>.',
        'card_off': '    <div class="card"><b>SigLink installer</b>The folder with <code>install.bat</code> (the folder this page is in).</div>',
        'card_web': '    <div class="card"><b>SigLink installer</b>Download it with the <a href="#get">button above</a> and extract it to a folder with <code>install.bat</code>.</div>',
        'title': 'SigLink {rel} – program the ADAU1701 from SigmaStudio over an ESP32',
        'lead': 'Program and tune an ADAU1701 from SigmaStudio {ss} through a cheap ESP32 board on USB, instead of a USBi programmer: Link-Compile-Download, sliders, Readback, and writing the program to the self-boot EEPROM. Pick the board you have: both installers share the same plugin, only the firmware and the wiring differ.',
        'guide': 'Guide', 'download': 'Download installer ({size})',
        'footer': 'SigLink is licensed under the PolyForm Noncommercial License 1.0.0: free for noncommercial use; commercial use needs permission from BeeDSP (ask through GitHub). SigmaStudio is software by Analog Devices. esptool by Espressif Systems (GPLv2), bundled unmodified in the installer. Source code: <a href="https://github.com/BeeDSP/SigLink">github.com/BeeDSP/SigLink</a>.',
    },
    'th': {
        'get': 'ดาวน์โหลดตัวติดตั้งสำหรับ {board}', 'dl': 'ดาวน์โหลด {zip}',
        'req': 'ปลั๊กอิน {plugin} · firmware {fw} · SigmaStudio {ss} · Windows 10/11 64-bit',
        'extract': 'แตกไฟล์ zip ทั้งหมดลงในโฟลเดอร์ แล้วทำตามขั้นตอนด้านล่าง ในโฟลเดอร์นั้นมีคู่มือแบบออฟไลน์ภาษาอังกฤษ (<code>index.en.html</code>) ด้วย โปรแกรมและตัวติดตั้งแสดงข้อความเป็นภาษาอังกฤษ',
        'other': 'ใช้บอร์ดอื่น? <a href="index.html">เลือกบอร์ด</a>',
        'card_web': '    <div class="card"><b>ตัวติดตั้ง SigLink</b>ดาวน์โหลดจาก<a href="#get">ปุ่มด้านบน</a> แล้วแตกไฟล์ลงในโฟลเดอร์ จะมี <code>install.bat</code> อยู่ข้างใน</div>',
        'title': 'SigLink {rel} – โปรแกรม ADAU1701 จาก SigmaStudio ผ่าน ESP32',
        'lead': 'โปรแกรมและปรับจูน ADAU1701 จาก SigmaStudio {ss} ผ่านบอร์ด ESP32 ราคาถูกที่เสียบ USB แทนเครื่องโปรแกรม USBi: Link-Compile-Download, เลื่อนสไลเดอร์, Readback และเขียนโปรแกรมลง EEPROM แบบ self-boot เลือกบอร์ดที่คุณมี: ตัวติดตั้งทั้งสองใช้ปลั๊กอินเดียวกัน ต่างกันเฉพาะเฟิร์มแวร์และการต่อสาย',
        'guide': 'คู่มือ', 'download': 'ดาวน์โหลดตัวติดตั้ง ({size})',
        'footer': 'SigLink ใช้สัญญาอนุญาต PolyForm Noncommercial License 1.0.0: ใช้ฟรีสำหรับวัตถุประสงค์ที่ไม่ใช่เชิงพาณิชย์ การใช้เชิงพาณิชย์ต้องขออนุญาตจาก BeeDSP ผ่าน GitHub · SigmaStudio เป็นซอฟต์แวร์ของ Analog Devices ส่วน esptool เป็นของ Espressif Systems (GPLv2) และรวมอยู่ในตัวติดตั้งโดยไม่มีการแก้ไข ซอร์สโค้ด: <a href="https://github.com/BeeDSP/SigLink">github.com/BeeDSP/SigLink</a>',
    },
}


REPO_URL = 'https://github.com/BeeDSP/SigLink'
# GitHub mark, from Primer Octicons (mark-github-16), MIT License, Copyright (c) GitHub Inc.
GH_ICON = ('<svg aria-hidden="true" width="16" height="16" viewBox="0 0 16 16" fill="currentColor">'
           '<path d="M6.766 11.328c-2.063-.25-3.516-1.734-3.516-3.656 0-.781.281-1.625.75-2.188-.203-.515-.172-1.609.063-2.062.625-.078 1.468.25 1.968.703.594-.187 1.219-.281 1.985-.281.765 0 1.39.094 1.953.265.484-.437 1.344-.765 1.969-.687.218.422.25 1.515.046 2.047.5.593.766 1.39.766 2.203 0 1.922-1.453 3.375-3.547 3.64.531.344.89 1.094.89 1.954v1.625c0 .468.391.734.86.547C13.781 14.359 16 11.53 16 8.03 16 3.61 12.406 0 7.984 0 3.563 0 0 3.61 0 8.031a7.88 7.88 0 0 0 5.172 7.422c.422.156.828-.125.828-.547v-1.25c-.219.094-.5.156-.75.156-1.031 0-1.64-.562-2.078-1.609-.172-.422-.36-.672-.719-.719-.187-.015-.25-.093-.25-.187 0-.188.313-.328.625-.328.453 0 .844.281 1.25.86.313.452.64.655 1.031.655s.641-.14 1-.5c.266-.265.47-.5.657-.656"/></svg>')


GH_TITLE = {'vi': 'Mã nguồn trên GitHub', 'en': 'Source code on GitHub', 'th': 'ซอร์สโค้ดบน GitHub'}


def github_link(lang):
    return '<a class="gh" href="%s" title="%s">%s<span>GitHub</span></a>' % (REPO_URL, GH_TITLE[lang], GH_ICON)


def nav_top(lang, page, web):
    """Top of a guide's sidebar: language links + GitHub link."""
    return lang_switch(lang, page, web) + '\n<div class="ghrow">%s</div>' % github_link(lang)


def lang_switch(lang, page, web):
    """Language links. Web: absolute URLs with ?lang= (the middleware remembers the choice)."""
    if web:
        links = {x: '%s%s?lang=%s' % ('/%s/' % WEB_DIR[x] if WEB_DIR[x] else '/', page, x) for x in LANGS}
    else:
        links = OFFLINE_NAME
    return '<div class="lang">%s</div>' % ' · '.join(
        LANG_NAME[x] if x == lang else '<a href="%s" hreflang="%s" lang="%s">%s</a>' % (url, x, x, LANG_NAME[x])
        for x, url in links.items())


def board_fragments(chip, lang):
    d = os.path.join(REL, 'boards', chip, *([] if lang == 'vi' else [lang]))
    frags = {}
    for name in os.listdir(os.path.join(REL, 'boards', chip)):
        if name.endswith('.html'):
            src = os.path.join(d, name)
            if not os.path.exists(src):
                sys.exit('missing %s fragment: %s' % (lang, src))
            frags[name[:-5].upper().replace('-', '_')] = read(src).rstrip('\n')
    return frags


def board_info(chip, lang):
    b = json.loads(read(os.path.join(REL, 'boards', chip, 'board.json')))
    if lang != 'vi':
        b.update(json.loads(read(os.path.join(REL, 'boards', chip, lang, 'board.json'))))
    return b


def mb(n):
    return '%.1f MB' % (n / 1e6)


def download_block(b, lang):
    t = T[lang]
    return f'''<div class="note tip" id="get"><strong>{html.escape(t["get"].format(board=b["board"]))}</strong>
  <p><a class="btn-dl" href="{b["zipUrl"]}">{t["dl"].format(zip=b["zipName"])}</a> ({mb(b["zipSize"])})<br>
  {t["req"].format(plugin=b["pluginVersion"], fw=b["firmwareVersion"], ss=b["sigmaStudioVersion"])}<br>
  {t["extract"]}<br>
  <span style="font-size:13px;color:var(--muted)">SHA-256: <code style="word-break:break-all">{b["zipSha256"]}</code></span></p>
  <p style="font-size:14px">{t["other"]}</p>
</div>
'''


def landing(cfg, boards, lang):
    t = T[lang]
    cards = []
    for b in boards:
        bl = board_info(b['chip'], lang)
        cards.append(f'''  <div class="board">
    <h2>{html.escape(b["board"])}</h2>
    <p>{html.escape(bl["summary"])}</p>
    <p><a class="btn" href="{b["chip"]}.html">{t["guide"]}</a>
       <a class="btn alt" href="{b["zipUrl"]}">{t["download"].format(size=mb(b["zipSize"]))}</a></p>
    <p class="meta">{b["zipName"]} · plugin {b["pluginVersion"]} · firmware {b["firmwareVersion"]}<br>SHA-256 <code>{b["zipSha256"]}</code></p>
  </div>''')
    return f'''<!DOCTYPE html>
<html lang="{lang}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
{FAVICON}
<title>{t["title"].format(rel=cfg["release"])}</title>
{social_meta(cfg, lang, '', t["title"].format(rel=cfg["release"]), DESC[lang][''])}
<style>
  :root {{ --bg:#fbfbfc; --fg:#1d2127; --muted:#5d6672; --line:#e3e6ea; --card:#fff; --accent:#1f6feb; }}
  @media (prefers-color-scheme: dark) {{ :root {{ --bg:#15171a; --fg:#e6e8eb; --muted:#9aa3ad; --line:#2b3036; --card:#1c1f23; --accent:#5b9dff; }} }}
  * {{ box-sizing: border-box; }}
  body {{ margin:0; background:var(--bg); color:var(--fg); font:16px/1.6 "Segoe UI", {'"Leelawadee UI", "Noto Sans Thai", ' if lang == 'th' else ''}system-ui, sans-serif; }}
  main {{ max-width: 980px; margin: 0 auto; padding: 40px 20px 60px; }}
  h1 {{ font-size: 32px; line-height: 1.25; margin: 0 0 10px; }}
  .lead {{ color: var(--muted); max-width: 72ch; margin: 0 0 28px; }}
  .boards {{ display: grid; grid-template-columns: repeat(auto-fit, minmax(300px, 1fr)); gap: 18px; }}
  .board {{ background: var(--card); border: 1px solid var(--line); border-radius: 12px; padding: 18px 22px; }}
  .board h2 {{ margin: 0 0 6px; font-size: 22px; }}
  .btn {{ display: inline-block; background: var(--accent); color: #fff; padding: 8px 16px; border-radius: 8px; text-decoration: none; font-weight: 600; margin: 4px 6px 4px 0; }}
  .btn.alt {{ background: transparent; color: var(--accent); border: 2px solid var(--accent); padding: 6px 14px; }}
  .meta {{ font-size: 13px; color: var(--muted); word-break: break-all; }}
  .top {{ float: right; display: flex; align-items: center; gap: 16px; font-size: 14px; color: var(--muted); }}
  .top a {{ color: var(--accent); }}
  .gh {{ display: inline-flex; align-items: center; gap: 6px; color: var(--fg) !important; text-decoration: none; font-weight: 600; border: 1px solid var(--line); border-radius: 8px; padding: 4px 10px; background: var(--card); }}
  .gh:hover {{ border-color: var(--accent); }}
  footer {{ margin-top: 36px; font-size: 13px; color: var(--muted); }}
</style>
</head>
<body>
<main>
  <div class="top">{lang_switch(lang, '', True)}{github_link(lang)}</div>
  <h1>SigLink {cfg["release"]}</h1>
  <p class="lead">{t["lead"].format(ss=cfg["sigmaStudioVersion"])}</p>
  <div class="boards">
{chr(10).join(cards)}
  </div>
  <footer>{t["footer"]}</footer>
</main>
</body>
</html>
'''


FAVICON = '<link rel="icon" type="image/x-icon" href="/favicon.ico">'

# Link previews (Facebook, X, Zalo, Slack...): release/og/og-<lang>.png, rendered by release/og/render.py
DESC = {
    'vi': {'': 'Nạp và tinh chỉnh ADAU1701 từ SigmaStudio qua một board ESP32-C3 hoặc ESP32-S2 cắm USB, '
               'thay cho mạch nạp USBi. Bộ cài miễn phí, hướng dẫn từng bước.',
           'board': 'Hướng dẫn từng bước cho {board}: nối 5 dây sang ADAU1701, chạy install.bat để cài plugin '
                    'SigmaStudio và nạp firmware, rồi Link-Compile-Download, Readback, ghi EEPROM self-boot.'},
    'en': {'': 'Program and tune an ADAU1701 from SigmaStudio through a USB ESP32-C3 or ESP32-S2 board, '
               'instead of a USBi programmer. Free installer, step-by-step guide.',
           'board': 'Step-by-step guide for the {board}: wire 5 wires to the ADAU1701, run install.bat to install '
                    'the SigmaStudio plugin and flash the firmware, then Link-Compile-Download, Readback, self-boot EEPROM.'},
    'th': {'': 'โปรแกรมและปรับจูน ADAU1701 จาก SigmaStudio ผ่านบอร์ด ESP32-C3 หรือ ESP32-S2 ที่เสียบ USB '
               'แทนเครื่องโปรแกรม USBi ตัวติดตั้งฟรี พร้อมคู่มือทีละขั้นตอน',
           'board': 'คู่มือทีละขั้นตอนสำหรับ {board}: ต่อสาย 5 เส้นไปยัง ADAU1701 รัน install.bat เพื่อติดตั้งปลั๊กอิน '
                    'SigmaStudio และแฟลชเฟิร์มแวร์ แล้วใช้ Link-Compile-Download, Readback และ EEPROM แบบ self-boot'},
}
OG_LOCALE = {'vi': 'vi_VN', 'en': 'en_US', 'th': 'th_TH'}
OG_ALT = {'vi': 'SigLink: nạp ADAU1701 từ SigmaStudio qua board ESP32 cắm USB',
          'en': 'SigLink: program the ADAU1701 from SigmaStudio through a USB ESP32 board',
          'th': 'SigLink: โปรแกรม ADAU1701 จาก SigmaStudio ผ่านบอร์ด ESP32 ที่เสียบ USB'}


def page_url(cfg, lang, page):
    return cfg['site']['url'] + ('/%s/' % WEB_DIR[lang] if WEB_DIR[lang] else '/') + page


def social_meta(cfg, lang, page, title, desc):
    """description, canonical + hreflang, Open Graph and X (Twitter) card tags."""
    e = lambda v: html.escape(v, quote=True)
    img = '%s/og/og-%s.png' % (cfg['site']['url'], lang)
    return '\n'.join([
        '<meta name="description" content="%s">' % e(desc),
        '<link rel="canonical" href="%s">' % page_url(cfg, lang, page),
        *['<link rel="alternate" hreflang="%s" href="%s">' % (x, page_url(cfg, x, page)) for x in LANGS],
        '<link rel="alternate" hreflang="x-default" href="%s">' % page_url(cfg, 'vi', page),
        '<meta property="og:type" content="website">',
        '<meta property="og:site_name" content="SigLink">',
        '<meta property="og:title" content="%s">' % e(title),
        '<meta property="og:description" content="%s">' % e(desc),
        '<meta property="og:url" content="%s">' % page_url(cfg, lang, page),
        '<meta property="og:image" content="%s">' % img,
        '<meta property="og:image:type" content="image/png">',
        '<meta property="og:image:width" content="1200">',
        '<meta property="og:image:height" content="630">',
        '<meta property="og:image:alt" content="%s">' % e(OG_ALT[lang]),
        '<meta property="og:locale" content="%s">' % OG_LOCALE[lang],
        *['<meta property="og:locale:alternate" content="%s">' % OG_LOCALE[x] for x in LANGS if x != lang],
        '<meta name="twitter:card" content="summary_large_image">',
        '<meta name="twitter:title" content="%s">' % e(title),
        '<meta name="twitter:description" content="%s">' % e(desc),
        '<meta name="twitter:image" content="%s">' % img,
        '<meta name="twitter:image:alt" content="%s">' % e(OG_ALT[lang]),
    ])


def web_page(text, lang, cfg, page, board):
    """A guide page on the site: favicon (the plugin's icon), link-preview tags, and from a
    site subfolder point its images back at the shared guide/ folder."""
    title = html.unescape(re.search(r'<title>(.*?)</title>', text).group(1))
    meta = social_meta(cfg, lang, page, title, DESC[lang]['board'].format(board=board))
    text = text.replace('<meta charset="utf-8">', '<meta charset="utf-8">\n' + FAVICON + '\n' + meta, 1)
    return text.replace('src="guide/', 'src="%sguide/' % UP[lang])


def zip_dir(src_dir, zip_path):
    base = os.path.dirname(src_dir)
    with zipfile.ZipFile(zip_path, 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
        for root, dirs, files in os.walk(src_dir):
            dirs.sort()
            for f in sorted(files):
                full = os.path.join(root, f)
                zf.write(full, os.path.relpath(full, base))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('--plugin-dll', default=os.path.join(REPO, 'plugin', 'SigLink', 'bin', 'x86', 'Release', 'SigLink.dll'))
    ap.add_argument('--plugin-version', help='default: <Version> of plugin/SigLink/SigLink.csproj')
    ap.add_argument('--skip-fw-build', action='store_true', help='reuse fw/build-<chip> as is')
    ap.add_argument('--packages-from', metavar='DIR',
                    help='publish the zips found in DIR (e.g. the assets of the GitHub release) instead of the '
                         'freshly built ones, so a site-only change keeps the released files byte-identical; '
                         'their manifest must match this build')
    args = ap.parse_args()

    cfg = json.loads(read(os.path.join(REL, 'release.json')))
    plugin_version, fw_version = versions()
    if args.plugin_version:
        plugin_version = args.plugin_version
    if not os.path.exists(args.plugin_dll):
        sys.exit('plugin DLL not found: %s\n(build it on Windows: dotnet build plugin/SigLink/SigLink.csproj '
                 '-c Release -p:Platform=x86, or pass --plugin-dll)' % args.plugin_dll)
    release = cfg['release']
    et = cfg['esptool']
    print('SigLink %s: plugin %s, firmware %s, esptool %s' % (release, plugin_version, fw_version, et['version']))

    esptool_dir = get_esptool(et)
    if os.path.exists(SITE):
        shutil.rmtree(SITE)
    assets = os.path.join(DIST, 'release-assets')
    if os.path.exists(assets):
        shutil.rmtree(assets)
    os.makedirs(assets)
    repo = cfg['github']['repo']
    tag = 'v' + release
    shutil.copytree(os.path.join(REL, 'package', 'guide'), os.path.join(SITE, 'guide'))
    shutil.copy2(os.path.join(REPO, 'plugin', 'SigLink', 'SigLink_16.ico'), os.path.join(SITE, 'favicon.ico'))
    os.makedirs(os.path.join(SITE, 'og'))
    for lang in LANGS:
        shutil.copy2(os.path.join(REL, 'og', 'og-%s.png' % lang), os.path.join(SITE, 'og'))

    templates = {lang: read(TEMPLATE[lang]) for lang in LANGS}
    for lang in LANGS:
        os.makedirs(os.path.join(SITE, WEB_DIR[lang]), exist_ok=True)
    readme_t = read(os.path.join(REL, 'package', 'README.txt'))
    built = []
    for chip in cfg['boards']:
        b = board_info(chip, 'vi')
        frags = {lang: board_fragments(chip, lang) for lang in LANGS}
        fw_file = 'siglink-%s-fw%s.bin' % (chip, fw_version)
        name = 'SigLink-%s-%s' % (release, chip)
        stage = os.path.join(DIST, name)
        step('package ' + name)
        if os.path.exists(stage):
            shutil.rmtree(stage)
        shutil.copytree(os.path.join(REL, 'package'), stage)
        for d in ('plugin', 'firmware', os.path.join('tools', 'esptool')):
            os.makedirs(os.path.join(stage, d), exist_ok=True)
        shutil.copy2(args.plugin_dll, os.path.join(stage, 'plugin', 'SigLink.dll'))
        build_firmware(chip, os.path.join(stage, 'firmware', fw_file), args.skip_fw_build)
        for f in ('esptool.exe', 'LICENSE', 'README.md'):
            shutil.copy2(os.path.join(esptool_dir, f), os.path.join(stage, 'tools', 'esptool', f))
        for src, dst in (('LICENSE.md', 'LICENSE.txt'), ('THIRD_PARTY_NOTICES.md', 'THIRD_PARTY_NOTICES.txt')):
            write(os.path.join(stage, dst), read(os.path.join(REPO, src)), crlf=True)
        write(os.path.join(stage, 'tools', 'esptool', 'SOURCE.txt'),
              'esptool %s, unmodified standalone build by Espressif Systems, GPLv2 (see LICENSE).\n'
              'Source: https://github.com/espressif/esptool/tree/%s\nBinary: %s\n' % (et['version'], et['version'], et['url']),
              crlf=True, encoding='ascii')

        manifest = {
            'release': release, 'chip': chip, 'board': b['board'],
            'pluginVersion': plugin_version, 'firmwareVersion': fw_version, 'firmwareFile': fw_file,
            'esptoolVersion': et['version'], 'sigmaStudioVersion': cfg['sigmaStudioVersion'],
        }
        write(os.path.join(stage, 'manifest.json'), json.dumps(manifest, indent=2) + '\n', encoding='ascii')

        values = {
            'RELEASE': release, 'PLUGIN_VERSION': plugin_version, 'FIRMWARE_VERSION': fw_version,
            'FIRMWARE_FILE': fw_file, 'ESPTOOL_VERSION': et['version'], 'SIGMASTUDIO_VERSION': cfg['sigmaStudioVersion'],
            'BOARD': b['board'], 'CHIP': b['chipName'], 'WIRING': b['wiring'], 'SITE_URL': cfg['site']['url'],
        }
        write(os.path.join(stage, 'README.txt'), fill(readme_t, values, {}), crlf=True, encoding='ascii')
        for lang in OFFLINE_NAME:
            offline = dict(frags[lang], DOWNLOAD='', PKG_CARD=T[lang]['card_off'],
                           LANG_SWITCH=nav_top(lang, chip, False))
            write(os.path.join(stage, OFFLINE_NAME[lang]), fill(templates[lang], values, offline))

        sums = []
        for root, dirs, files in os.walk(stage):
            dirs.sort()
            for f in sorted(files):
                full = os.path.join(root, f)
                rel = os.path.relpath(full, stage).replace('/', '\\')
                if rel != 'SHA256SUMS.txt':
                    sums.append('%s *%s' % (sha256(full), rel))
        write(os.path.join(stage, 'SHA256SUMS.txt'), '\n'.join(sums) + '\n', crlf=True, encoding='ascii')

        zip_path = os.path.join(assets, name + '.zip')
        zip_dir(stage, zip_path)
        if args.packages_from:
            released = os.path.join(args.packages_from, name + '.zip')
            if not os.path.exists(released):
                sys.exit('--packages-from: %s missing' % released)
            with zipfile.ZipFile(released) as zf:
                m = json.loads(zf.read(name + '/manifest.json'))
            keys = ('release', 'chip', 'pluginVersion', 'firmwareVersion', 'firmwareFile')
            if any(m.get(k) != manifest[k] for k in keys):
                sys.exit('--packages-from: %s does not match this build (%s)' % (released, {k: m.get(k) for k in keys}))
            shutil.copy2(released, zip_path)
            print('   using the released %s' % released)
        info = dict(b, zipName=name + '.zip', zipUrl='https://github.com/%s/releases/download/%s/%s.zip' % (repo, tag, name),
                    zipSize=os.path.getsize(zip_path), zipSha256=sha256(zip_path),
                    pluginVersion=plugin_version, firmwareVersion=fw_version,
                    sigmaStudioVersion=cfg['sigmaStudioVersion'])
        for lang in LANGS:
            web = dict(frags[lang], DOWNLOAD=download_block(info, lang), PKG_CARD=T[lang]['card_web'],
                       LANG_SWITCH=nav_top(lang, chip, True))
            write(os.path.join(SITE, WEB_DIR[lang], chip + '.html'), web_page(fill(templates[lang], values, web), lang, cfg, chip, b['board']))
        built.append(info)
        print('   %s  %s  %s' % (info['zipName'], mb(info['zipSize']), info['zipSha256']))

    for lang in LANGS:
        write(os.path.join(SITE, WEB_DIR[lang], 'index.html'), landing(cfg, built, lang))
    shutil.copytree(os.path.join(REL, 'functions'), os.path.join(DIST, 'functions'), dirs_exist_ok=True)
    # The first deployments hosted the zips under /download/: keep those URLs working.
    redirects = ['/download/%s %s 302' % (b['zipName'], b['zipUrl']) for b in built]
    redirects.append('/download/* https://github.com/%s/releases 302' % repo)
    write(os.path.join(SITE, '_redirects'), '\n'.join(redirects) + '\n')
    step('site ready: %s' % SITE)
    print('release assets (GitHub release %s of %s): %s' % (tag, repo, assets))
    print('deploy (from dist/, so Pages picks up dist/functions/ = the language middleware):')
    print('  cd dist && wrangler pages deploy site --project-name %s --branch main'
          % cfg['site']['cloudflarePagesProject'])


if __name__ == '__main__':
    main()
