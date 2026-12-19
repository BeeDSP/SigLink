#!/usr/bin/env python3
"""Build the SigLink release: one install package per board, then the Starlight site.

    dist/release-assets/SigLink-<rel>-<chip>.zip   attach these to the GitHub release v<rel>
    dist/release-assets/esptool-<ver>-<platform>   attach these too: the bare native esptool binaries
                                                   (macos-arm64, macos-amd64, linux-amd64, linux-aarch64)
                                                   that install.sh downloads; extracted from the Espressif
                                                   archives in release.json esptoolNative (SHA-256 checked)
    site/src/data/release.json                     release data for the site (not committed)
    site/dist/                                     the built site (Astro Starlight, see site/)
      _redirects                                   old /download/<zip> URLs -> the GitHub release

The site does not host the zips: every download button points at the GitHub release asset
(https://github.com/<repo>/releases/download/v<rel>/<zip>), so create that release before
(or right after) deploying. The guide and wiki live in site/src/content/docs/ (MDX, one folder
per language); this script only supplies the release data (versions, zip sizes, SHA-256).

Each zip holds SigLink-<rel>-<chip>/: install.bat, uninstall.bat, tools/siglink-setup.ps1,
install.sh, uninstall.sh (macOS / Linux with Wine; mode 0755), tools/siglinkcli/ (SigLinkCli.exe,
SigLinkCli.exe.config, SigLink.dll), tools/esptool/ (pinned, SHA-256 checked), plugin/SigLink.dll, firmware/*.bin (bootloader +
partition table + app merged at 0x0), manifest.json, README.txt (points to the online guide),
SHA256SUMS.txt.

Inputs:
  release/release.json             release number, boards, site URL, pinned esptool
  release/package/                 files common to every package
  release/boards/<chip>/board.json chip, chipName, board, wiring
  plugin DLL                       --plugin-dll (default: plugin/SigLink/bin/x86/Release/SigLink.dll,
                                   built on Windows with: dotnet build plugin/SigLink/SigLink.csproj
                                   -c Release -p:Platform=x86). The plugin is the same for every board.
  SigLinkCli                       --cli-dir (default: plugin/SigLinkCli/bin/Release, built with:
                                   dotnet build plugin/SigLinkCli -c Release); its SigLinkCli.exe,
                                   SigLinkCli.exe.config and SigLink.dll go to tools/siglinkcli/
  firmware                         built here with ESP-IDF (run inside an ESP-IDF environment:
                                   export.sh / export.ps1), one build dir per chip: fw/build-<chip>
  Node.js + npm                    builds the site (npm ci runs when site/node_modules is missing)

Usage:
  python release/build_site.py --plugin-dll path/to/SigLink.dll
  python release/build_site.py --plugin-dll ... --skip-fw-build      # reuse fw/build-<chip>
  python release/build_site.py ... --packages-from DIR               # site-only change: keep released zips
  python release/build_site.py ... --skip-site                       # packages only (no release.json, no site build)
GitHub release (assets = dist/release-assets/*, the zips and the esptool-<ver>-<platform> binaries):
  gh release create v<rel> --repo BeeDSP/SigLink --title "SigLink <rel>" --notes-file NOTES dist/release-assets/*
Deploy (Cloudflare Pages; site/dist/ plus site/functions/_middleware.js, the language detection):
  cd site && npx wrangler pages deploy dist --project-name siglink --branch main
"""
import argparse
import hashlib
import io
import json
import os
import re
import shutil
import subprocess
import sys
import tarfile
import urllib.request
import zipfile

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
REL = os.path.join(REPO, 'release')
DIST = os.path.join(REPO, 'dist')
SITE = os.path.join(REPO, 'site')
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


NATIVE_PLATFORMS = ('macos-arm64', 'macos-amd64', 'linux-amd64', 'linux-aarch64')


def get_native_esptool(platform, cfg):
    """Path of the bare `esptool` binary of one Espressif archive (cfg = release.json esptoolNative).
    The archive is cached under CACHE and its SHA-256 checked; the binary is extracted once."""
    c = cfg[platform]
    os.makedirs(CACHE, exist_ok=True)
    arch = os.path.join(CACHE, c['archive'])
    if not os.path.exists(arch):
        step('download ' + c['url'])
        urllib.request.urlretrieve(c['url'], arch)
    if sha256(arch) != c['sha256']:
        os.remove(arch)
        sys.exit('esptool archive SHA-256 mismatch: %s' % c['archive'])
    d = os.path.join(CACHE, 'native-' + re.sub(r'(\.tar\.gz|\.tgz|\.zip)$', '', c['archive']))
    exe = os.path.join(d, 'esptool')
    if not os.path.exists(exe):
        os.makedirs(d, exist_ok=True)
        if arch.endswith('.zip'):
            with zipfile.ZipFile(arch) as zf:
                names = [n for n in zf.namelist() if n.split('/')[-1] == 'esptool' and not n.endswith('/')]
                data = zf.read(names[0]) if len(names) == 1 else None
        else:
            with tarfile.open(arch) as tf:
                members = [m for m in tf.getmembers() if m.isfile() and m.name.split('/')[-1] == 'esptool']
                data = tf.extractfile(members[0]).read() if len(members) == 1 else None
        if data is None:
            sys.exit('%s: expected exactly one file named esptool' % c['archive'])
        with open(exe + '.part', 'wb') as f:
            f.write(data)
        os.chmod(exe + '.part', 0o755)
        os.replace(exe + '.part', exe)
    return exe


def native_esptool_binaries(cfg):
    """{platform: path of the extracted binary} for every platform in cfg['esptoolNative']."""
    return {p: get_native_esptool(p, cfg['esptoolNative']) for p in NATIVE_PLATFORMS}


def write_esptool_assets(assets, cfg, binaries):
    """dist/release-assets/esptool-<ver>-<platform>: the bare binaries install.sh downloads."""
    for p, path in binaries.items():
        dst = os.path.join(assets, 'esptool-%s-%s' % (cfg['esptool']['version'], p))
        shutil.copyfile(path, dst)
        os.chmod(dst, 0o755)


def stage_shell_scripts(stage, cfg, binaries):
    """Fill install.sh (@KEY@, LF, mode 0755) and copy uninstall.sh into the stage dir."""
    repo = cfg['github']['repo']
    values = {
        'RELEASE': cfg['release'], 'SITE_URL': cfg['site']['url'], 'ESPTOOL_VERSION': cfg['esptool']['version'],
        # install.sh appends "/esptool-<version>-<platform>" itself: no trailing slash here
        'ESPTOOL_BASE_URL': 'https://github.com/%s/releases/download/v%s' % (repo, cfg['release']),
    }
    for p in NATIVE_PLATFORMS:
        values['ESPTOOL_SHA256_' + p.upper().replace('-', '_')] = sha256(binaries[p])
    text = fill_at(read(os.path.join(REL, 'package', 'install.sh')), values)
    write(os.path.join(stage, 'install.sh'), text.replace('\r', ''), crlf=False, encoding='ascii')
    write(os.path.join(stage, 'uninstall.sh'), read(os.path.join(REL, 'package', 'uninstall.sh')).replace('\r', ''),
          crlf=False, encoding='ascii')
    for n in ('install.sh', 'uninstall.sh'):
        os.chmod(os.path.join(stage, n), 0o755)


def fill_at(text, values):
    """Fill @KEY@ placeholders (shell scripts: {KEY} would clash with ${HOME}); exit on leftovers."""
    for k, v in values.items():
        text = text.replace('@%s@' % k, v)
    left = re.findall(r'@[A-Z0-9_]+@', text)
    if left:
        sys.exit('unfilled placeholder(s): %s' % sorted(set(left)))
    return text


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


def zip_dir(src_dir, zip_path):
    base = os.path.dirname(src_dir)
    with zipfile.ZipFile(zip_path, 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
        for root, dirs, files in os.walk(src_dir):
            dirs.sort()
            for f in sorted(files):
                full = os.path.join(root, f)
                mode = 0o100755 if f.endswith('.sh') else 0o100644
                zi = zipfile.ZipInfo.from_file(full, os.path.relpath(full, base))
                zi.external_attr = mode << 16
                zi.create_system = 3   # Unix: unzip and Archive Utility honour the mode (from_file on Windows sets 0)
                zi.compress_type = zipfile.ZIP_DEFLATED
                with open(full, 'rb') as fh:
                    zf.writestr(zi, fh.read(), zipfile.ZIP_DEFLATED, 9)


CLI_FILES = ('SigLinkCli.exe', 'SigLinkCli.exe.config', 'SigLink.dll')


def require_cli(args):
    """The built SigLinkCli goes into the packages; a site-only rebuild (--packages-from) does not need it."""
    if args.packages_from:
        return
    missing = [f for f in CLI_FILES if not os.path.exists(os.path.join(args.cli_dir, f))]
    if missing:
        sys.exit('SigLinkCli not built (missing %s in %s)\n(build it: dotnet build plugin/SigLinkCli -c Release, or pass --cli-dir)'
                 % (', '.join(missing), args.cli_dir))


def board_info(chip):
    return json.loads(read(os.path.join(REL, 'boards', chip, 'board.json')))


def mb(n):
    return '%.1f MB' % (n / 1e6)


def build_site(cfg, built, repo):
    """release.json for the site (shape: site/src/data/release.ts), _redirects (site/public), then astro build."""
    data = {
        'release': cfg['release'],
        'sigmaStudioVersion': cfg['sigmaStudioVersion'],
        'repo': 'https://github.com/' + repo,
        'boards': [{k: b[k] for k in ('chip', 'chipName', 'board', 'wiring', 'zipName', 'zipUrl', 'zipSize',
                                      'zipSha256', 'pluginVersion', 'firmwareVersion')} for b in built],
    }
    step('site/src/data/release.json')
    write(os.path.join(SITE, 'src', 'data', 'release.json'), json.dumps(data, indent=2, ensure_ascii=False) + '\n')
    # The first deployments hosted the zips under /download/: keep those URLs working.
    # Written to public/ so that every build (also a later `npm run build`) copies it into dist/.
    redirects = ['/download/%s %s 302' % (b['zipName'], b['zipUrl']) for b in built]
    redirects.append('/download/* https://github.com/%s/releases 302' % repo)
    write(os.path.join(SITE, 'public', '_redirects'), '\n'.join(redirects) + '\n')
    npm = shutil.which('npm') or shutil.which('npm.cmd')
    if not npm:
        sys.exit('npm not found: install Node.js to build the site (or pass --skip-site)')
    env = {k: v for k, v in os.environ.items() if k != 'SIGLINK_RELEASE_SAMPLE'}
    if not os.path.isdir(os.path.join(SITE, 'node_modules')):
        step('npm ci')
        if subprocess.run([npm, 'ci'], cwd=SITE, env=env).returncode != 0:
            sys.exit('npm ci failed')
    step('npm run build (site/)')
    if subprocess.run([npm, 'run', 'build'], cwd=SITE, env=env).returncode != 0:
        sys.exit('site build failed')


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('--plugin-dll', default=os.path.join(REPO, 'plugin', 'SigLink', 'bin', 'x86', 'Release', 'SigLink.dll'))
    ap.add_argument('--cli-dir', default=os.path.join(REPO, 'plugin', 'SigLinkCli', 'bin', 'Release'),
                    help='built SigLinkCli (SigLinkCli.exe, SigLinkCli.exe.config, SigLink.dll)')
    ap.add_argument('--plugin-version', help='default: <Version> of plugin/SigLink/SigLink.csproj')
    ap.add_argument('--skip-fw-build', action='store_true', help='reuse fw/build-<chip> as is')
    ap.add_argument('--skip-site', action='store_true', help='build the packages only (no release.json, no site build)')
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
    require_cli(args)
    release = cfg['release']
    et = cfg['esptool']
    print('SigLink %s: plugin %s, firmware %s, esptool %s' % (release, plugin_version, fw_version, et['version']))

    esptool_dir = get_esptool(et)
    native = None if args.packages_from else native_esptool_binaries(cfg)
    assets = os.path.join(DIST, 'release-assets')
    if os.path.exists(assets):
        shutil.rmtree(assets)
    os.makedirs(assets)
    if native:
        write_esptool_assets(assets, cfg, native)
    repo = cfg['github']['repo']
    tag = 'v' + release
    readme_t = read(os.path.join(REL, 'package', 'README.txt'))
    built = []
    for chip in cfg['boards']:
        b = board_info(chip)
        fw_file = 'siglink-%s-fw%s.bin' % (chip, fw_version)
        name = 'SigLink-%s-%s' % (release, chip)
        stage = os.path.join(DIST, name)
        step('package ' + name)
        if os.path.exists(stage):
            shutil.rmtree(stage)
        shutil.copytree(os.path.join(REL, 'package'), stage)
        for d in ('plugin', 'firmware', os.path.join('tools', 'esptool'), os.path.join('tools', 'siglinkcli')):
            os.makedirs(os.path.join(stage, d), exist_ok=True)
        shutil.copy2(args.plugin_dll, os.path.join(stage, 'plugin', 'SigLink.dll'))
        for f in ([] if args.packages_from else CLI_FILES):
            shutil.copy2(os.path.join(args.cli_dir, f), os.path.join(stage, 'tools', 'siglinkcli', f))
        build_firmware(chip, os.path.join(stage, 'firmware', fw_file), args.skip_fw_build)
        for f in ('esptool.exe', 'LICENSE', 'README.md'):
            shutil.copy2(os.path.join(esptool_dir, f), os.path.join(stage, 'tools', 'esptool', f))
        for src, dst in (('LICENSE.md', 'LICENSE.txt'), ('THIRD_PARTY_NOTICES.md', 'THIRD_PARTY_NOTICES.txt')):
            write(os.path.join(stage, dst), read(os.path.join(REPO, src)), crlf=True)
        write(os.path.join(stage, 'tools', 'esptool', 'SOURCE.txt'),
              'esptool %s, unmodified standalone build by Espressif Systems, GPLv2 (see LICENSE).\n'
              'Source: https://github.com/espressif/esptool/tree/%s\nBinary: %s\n'
              'Native builds (macOS, Linux) that install.sh downloads from the SigLink release, unmodified:\n%s\n'
              % (et['version'], et['version'], et['url'],
                 '\n'.join('  ' + cfg['esptoolNative'][p]['url'] for p in NATIVE_PLATFORMS)),
              crlf=True, encoding='ascii')
        if native:
            stage_shell_scripts(stage, cfg, native)
        # (--packages-from: the released zips replace this stage below; install.sh stays unfilled here)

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
                    pluginVersion=plugin_version, firmwareVersion=fw_version)
        built.append(info)
        print('   %s  %s  %s' % (info['zipName'], mb(info['zipSize']), info['zipSha256']))

    if not args.skip_site:
        build_site(cfg, built, repo)
        step('site ready: %s' % os.path.join(SITE, 'dist'))
    print('release assets (GitHub release %s of %s): %s' % (tag, repo, assets))
    if not args.skip_site:
        print('deploy (site/dist/ plus site/functions/_middleware.js = the language middleware):')
        print('  cd site && npx wrangler pages deploy dist --project-name %s --branch main'
              % cfg['site']['cloudflarePagesProject'])


if __name__ == '__main__':
    main()
