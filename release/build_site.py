#!/usr/bin/env python3
"""Build the SigLink download site: one install package per board + the online guides.

    dist/site/
      index.html                       pick your board
      esp32c3.html, esp32s2.html       online guide, with the download button
      guide/*.png                      screenshots shared by every guide
      download/SigLink-<rel>-<chip>.zip
      _headers                         Cloudflare Pages: zips download as attachments

Each zip holds SigLink-<rel>-<chip>/: install.bat, uninstall.bat, tools/siglink-setup.ps1,
tools/esptool/ (pinned, SHA-256 checked), plugin/SigLink.dll, firmware/*.bin (bootloader +
partition table + app merged at 0x0), manifest.json, README.txt, index.html (offline guide),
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
Deploy (Cloudflare Pages):
  wrangler pages deploy dist/site --project-name siglink --branch main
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


def board_fragments(chip):
    d = os.path.join(REL, 'boards', chip)
    frags = {}
    for name in os.listdir(d):
        if name.endswith('.html'):
            frags[name[:-5].upper().replace('-', '_')] = read(os.path.join(d, name)).rstrip('\n')
    return frags


def mb(n):
    return '%.1f MB' % (n / 1e6)


def download_block(b):
    return f'''<div class="note tip" id="get"><strong>Tải bộ cài cho {html.escape(b["board"])}</strong>
  <p><a class="btn-dl" href="download/{b["zipName"]}" download>Tải {b["zipName"]}</a> ({mb(b["zipSize"])})<br>
  Plugin {b["pluginVersion"]} · firmware {b["firmwareVersion"]} · SigmaStudio {b["sigmaStudioVersion"]} · Windows 10/11 64-bit.<br>
  Giải nén cả file zip ra một thư mục rồi làm theo các bước bên dưới. Trong thư mục đó cũng có bản offline của trang này (<code>index.html</code>).<br>
  <span style="font-size:13px;color:var(--muted)">SHA-256: <code style="word-break:break-all">{b["zipSha256"]}</code></span></p>
  <p style="font-size:14px">Dùng board khác? <a href="index.html">Chọn board</a>.</p>
</div>
'''


PKG_CARD_OFFLINE = '    <div class="card"><b>Bộ cài SigLink</b>Thư mục có <code>install.bat</code> (chính là thư mục chứa trang này).</div>'
PKG_CARD_WEB = '    <div class="card"><b>Bộ cài SigLink</b>Tải ở <a href="#get">nút phía trên</a>, giải nén ra một thư mục có <code>install.bat</code>.</div>'


def landing(cfg, boards):
    cards = []
    for b in boards:
        cards.append(f'''  <div class="board">
    <h2>{html.escape(b["board"])}</h2>
    <p>{html.escape(b["summary"])}</p>
    <p><a class="btn" href="{b["chip"]}.html">Hướng dẫn</a>
       <a class="btn alt" href="download/{b["zipName"]}" download>Tải bộ cài ({mb(b["zipSize"])})</a></p>
    <p class="meta">{b["zipName"]} · plugin {b["pluginVersion"]} · firmware {b["firmwareVersion"]}<br>SHA-256 <code>{b["zipSha256"]}</code></p>
  </div>''')
    return f'''<!DOCTYPE html>
<html lang="vi">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>SigLink {cfg["release"]} – nạp ADAU1701 từ SigmaStudio qua ESP32</title>
<style>
  :root {{ --bg:#fbfbfc; --fg:#1d2127; --muted:#5d6672; --line:#e3e6ea; --card:#fff; --accent:#1f6feb; }}
  @media (prefers-color-scheme: dark) {{ :root {{ --bg:#15171a; --fg:#e6e8eb; --muted:#9aa3ad; --line:#2b3036; --card:#1c1f23; --accent:#5b9dff; }} }}
  * {{ box-sizing: border-box; }}
  body {{ margin:0; background:var(--bg); color:var(--fg); font:16px/1.6 "Segoe UI", system-ui, sans-serif; }}
  main {{ max-width: 980px; margin: 0 auto; padding: 40px 20px 60px; }}
  h1 {{ font-size: 32px; line-height: 1.25; margin: 0 0 10px; }}
  .lead {{ color: var(--muted); max-width: 72ch; margin: 0 0 28px; }}
  .boards {{ display: grid; grid-template-columns: repeat(auto-fit, minmax(300px, 1fr)); gap: 18px; }}
  .board {{ background: var(--card); border: 1px solid var(--line); border-radius: 12px; padding: 18px 22px; }}
  .board h2 {{ margin: 0 0 6px; font-size: 22px; }}
  .btn {{ display: inline-block; background: var(--accent); color: #fff; padding: 8px 16px; border-radius: 8px; text-decoration: none; font-weight: 600; margin: 4px 6px 4px 0; }}
  .btn.alt {{ background: transparent; color: var(--accent); border: 2px solid var(--accent); padding: 6px 14px; }}
  .meta {{ font-size: 13px; color: var(--muted); word-break: break-all; }}
  footer {{ margin-top: 36px; font-size: 13px; color: var(--muted); }}
</style>
</head>
<body>
<main>
  <h1>SigLink {cfg["release"]}</h1>
  <p class="lead">Nạp và tinh chỉnh ADAU1701 từ SigmaStudio {cfg["sigmaStudioVersion"]} qua một board ESP32 giá rẻ cắm USB, thay cho mạch nạp USBi: Link-Compile-Download, kéo slider, Readback, và ghi chương trình vào EEPROM self-boot. Chọn đúng board bạn có: hai bộ cài dùng chung plugin, chỉ khác firmware và cách nối dây.</p>
  <div class="boards">
{chr(10).join(cards)}
  </div>
  <footer>SigmaStudio là phần mềm của Analog Devices. esptool của Espressif Systems (GPLv2), đóng gói nguyên bản trong bộ cài.</footer>
</main>
</body>
</html>
'''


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
    os.makedirs(os.path.join(SITE, 'download'))
    shutil.copytree(os.path.join(REL, 'package', 'guide'), os.path.join(SITE, 'guide'))

    template = read(os.path.join(REL, 'package', 'index.html'))
    readme_t = read(os.path.join(REL, 'package', 'README.txt'))
    built = []
    for chip in cfg['boards']:
        b = json.loads(read(os.path.join(REL, 'boards', chip, 'board.json')))
        frags = board_fragments(chip)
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
        offline = dict(frags, DOWNLOAD='', PKG_CARD=PKG_CARD_OFFLINE)
        write(os.path.join(stage, 'index.html'), fill(template, values, offline))

        sums = []
        for root, dirs, files in os.walk(stage):
            dirs.sort()
            for f in sorted(files):
                full = os.path.join(root, f)
                rel = os.path.relpath(full, stage).replace('/', '\\')
                if rel != 'SHA256SUMS.txt':
                    sums.append('%s *%s' % (sha256(full), rel))
        write(os.path.join(stage, 'SHA256SUMS.txt'), '\n'.join(sums) + '\n', crlf=True, encoding='ascii')

        zip_path = os.path.join(SITE, 'download', name + '.zip')
        zip_dir(stage, zip_path)
        info = dict(b, zipName=name + '.zip', zipSize=os.path.getsize(zip_path), zipSha256=sha256(zip_path),
                    pluginVersion=plugin_version, firmwareVersion=fw_version,
                    sigmaStudioVersion=cfg['sigmaStudioVersion'])
        web = dict(frags, DOWNLOAD=download_block(info), PKG_CARD=PKG_CARD_WEB)
        write(os.path.join(SITE, chip + '.html'), fill(template, values, web))
        built.append(info)
        print('   %s  %s  %s' % (info['zipName'], mb(info['zipSize']), info['zipSha256']))

    write(os.path.join(SITE, 'index.html'), landing(cfg, built))
    write(os.path.join(SITE, '_headers'),
          '/download/*\n  Content-Disposition: attachment\n  Cache-Control: public, max-age=300\n')
    step('site ready: %s' % SITE)
    print('deploy: wrangler pages deploy %s --project-name %s --branch main'
          % (os.path.relpath(SITE, REPO), cfg['site']['cloudflarePagesProject']))


if __name__ == '__main__':
    main()
