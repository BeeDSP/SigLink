"""build_site packaging: native esptool extraction, zip modes, filled install.sh. No network."""
import argparse
import hashlib
import io
import os
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import unittest
import zipfile

import helpers  # noqa: F401  (puts release/ on sys.path)
import build_site

PLATFORMS = ('macos-arm64', 'macos-amd64', 'linux-amd64', 'linux-aarch64')


def sha(data):
    return hashlib.sha256(data).hexdigest()


def make_tgz(path, member, data):
    with tarfile.open(path, 'w:gz') as tf:
        info = tarfile.TarInfo(member)
        info.size = len(data)
        tf.addfile(info, io.BytesIO(data))
        other = tarfile.TarInfo(os.path.dirname(member) + '/espefuse')
        other.size = 3
        tf.addfile(other, io.BytesIO(b'xxx'))


def make_zip(path, member, data):
    with zipfile.ZipFile(path, 'w') as zf:
        zf.writestr(member, data)
        zf.writestr(os.path.dirname(member) + '/espefuse', b'xxx')


class NativeEsptoolBase(unittest.TestCase):
    def setUp(self):
        self._td = tempfile.TemporaryDirectory()
        self.addCleanup(self._td.cleanup)
        self.tmp = self._td.name
        self.old_cache = build_site.CACHE
        build_site.CACHE = os.path.join(self.tmp, 'cache')
        os.makedirs(build_site.CACHE)
        self.addCleanup(setattr, build_site, 'CACHE', self.old_cache)

    def fake_cfg(self):
        """esptoolNative config whose archives already sit in the cache (so nothing is downloaded)."""
        native, bins = {}, {}
        for i, p in enumerate(PLATFORMS):
            data = ('binary-%s-' % p).encode() * 50
            name = 'esptool-v9-%s.tar.gz' % p
            arch = os.path.join(build_site.CACHE, name)
            make_tgz(arch, 'esptool-%s/esptool' % p, data)
            native[p] = {'archive': name, 'url': 'https://example.invalid/' + name, 'sha256': sha(open(arch, 'rb').read())}
            bins[p] = data
        return native, bins


class TestGetNativeEsptool(NativeEsptoolBase):
    def test_extracts_from_tar_gz(self):
        native, bins = self.fake_cfg()
        for p in PLATFORMS:
            path = build_site.get_native_esptool(p, native)
            with open(path, 'rb') as f:
                self.assertEqual(f.read(), bins[p])
            self.assertEqual(os.path.basename(path), 'esptool')

    def test_extracts_from_zip(self):
        arch = os.path.join(build_site.CACHE, 'esptool-v9-linux-amd64.zip')
        make_zip(arch, 'esptool-linux-amd64/esptool', b'zipbin')
        cfg = {'linux-amd64': {'archive': os.path.basename(arch), 'url': 'https://example.invalid/x',
                               'sha256': sha(open(arch, 'rb').read())}}
        with open(build_site.get_native_esptool('linux-amd64', cfg), 'rb') as f:
            self.assertEqual(f.read(), b'zipbin')

    def test_cache_depends_on_archive(self):
        cfgs = []
        for ver in ('v1', 'v2'):
            name = 'esptool-%s-linux-amd64.tar.gz' % ver
            arch = os.path.join(build_site.CACHE, name)
            make_tgz(arch, 'esptool-linux-amd64/esptool', ver.encode())
            cfgs.append({'linux-amd64': {'archive': name, 'url': 'https://example.invalid/' + name,
                                         'sha256': sha(open(arch, 'rb').read())}})
        outs = []
        for c in cfgs:
            with open(build_site.get_native_esptool('linux-amd64', c), 'rb') as f:
                outs.append(f.read())
        self.assertEqual(outs, [b'v1', b'v2'])

    def test_wrong_archive_hash_exits(self):
        native, _ = self.fake_cfg()
        native['linux-amd64']['sha256'] = '0' * 64
        with self.assertRaises(SystemExit):
            build_site.get_native_esptool('linux-amd64', native)
        self.assertFalse(os.path.exists(os.path.join(build_site.CACHE, native['linux-amd64']['archive'])))


class TestZipDir(unittest.TestCase):
    def test_modes_independent_of_disk(self):
        with tempfile.TemporaryDirectory() as tmp:
            src = os.path.join(tmp, 'pkg')
            os.makedirs(os.path.join(src, 'tools'))
            for n, mode in (('install.sh', 0o644), ('uninstall.sh', 0o600), ('a.txt', 0o755), ('tools/b.sh', 0o644)):
                p = os.path.join(src, n)
                with open(p, 'w') as f:
                    f.write('x\n')
                os.chmod(p, mode)
            z = os.path.join(tmp, 'o.zip')
            build_site.zip_dir(src, z)
            with zipfile.ZipFile(z) as zf:
                modes = {i.filename: i.external_attr >> 16 for i in zf.infolist()}
        self.assertEqual(modes['pkg/install.sh'], 0o100755)
        self.assertEqual(modes['pkg/uninstall.sh'], 0o100755)
        self.assertEqual(modes['pkg/tools/b.sh'], 0o100755)
        self.assertEqual(modes['pkg/a.txt'], 0o100644)

    def test_unix_create_system_and_unzip_exec_bit(self):
        with tempfile.TemporaryDirectory() as tmp:
            src = os.path.join(tmp, 'pkg')
            os.makedirs(src)
            for n in ('install.sh', 'a.txt'):
                with open(os.path.join(src, n), 'w') as f:
                    f.write('x\n')
            z = os.path.join(tmp, 'o.zip')
            build_site.zip_dir(src, z)
            with zipfile.ZipFile(z) as zf:
                self.assertEqual({i.create_system for i in zf.infolist()}, {3})
            if shutil.which('unzip'):
                out = os.path.join(tmp, 'out')
                subprocess.run(['unzip', '-q', z, '-d', out], check=True)
                self.assertTrue(os.access(os.path.join(out, 'pkg', 'install.sh'), os.X_OK))
                self.assertFalse(os.access(os.path.join(out, 'pkg', 'a.txt'), os.X_OK))


class TestMainEndToEnd(NativeEsptoolBase):
    def test_main_stages_zip_with_scripts_and_cli(self):
        from unittest import mock
        dist = os.path.join(self.tmp, 'dist')
        plugin = os.path.join(self.tmp, 'SigLink.dll')
        cli = os.path.join(self.tmp, 'cli')
        et = os.path.join(self.tmp, 'et')
        os.makedirs(cli)
        os.makedirs(et)
        for p, d in ((plugin, b'MZ-plugin'), (os.path.join(et, 'esptool.exe'), b'MZ'), (os.path.join(et, 'LICENSE'), b'l'),
                     (os.path.join(et, 'README.md'), b'r')) + tuple(
                         (os.path.join(cli, n), b'cli-' + n.encode()) for n in build_site.CLI_FILES):
            with open(p, 'wb') as f:
                f.write(d)
        native = {}
        for p in PLATFORMS:
            native[p] = os.path.join(self.tmp, 'native-' + p)
            with open(native[p], 'wb') as f:
                f.write(b'bin-' + p.encode())

        def fake_fw(chip, out_bin, skip):
            with open(out_bin, 'wb') as f:
                f.write(b'fw')

        argv = ['build_site.py', '--plugin-dll', plugin, '--cli-dir', cli, '--skip-fw-build', '--skip-site']
        with mock.patch.object(build_site, 'DIST', dist), mock.patch.object(sys, 'argv', argv), \
                mock.patch.object(build_site, 'build_firmware', fake_fw), \
                mock.patch.object(build_site, 'get_esptool', lambda cfg: et), \
                mock.patch.object(build_site, 'native_esptool_binaries', lambda cfg: native):
            build_site.main()
        zips = [n for n in os.listdir(os.path.join(dist, 'release-assets')) if n.endswith('.zip')]
        self.assertTrue(zips)
        for z in zips:
            with zipfile.ZipFile(os.path.join(dist, 'release-assets', z)) as zf:
                info = {i.filename: i for i in zf.infolist()}
            top = z[:-4]
            self.assertEqual(info[top + '/install.sh'].external_attr >> 16, 0o100755)
            self.assertIn(top + '/tools/siglinkcli/SigLinkCli.exe', info)


class TestRequireCli(unittest.TestCase):
    def test_skipped_with_packages_from(self):
        ns = argparse.Namespace(cli_dir='/nonexistent/cli', packages_from='/some/dir')
        build_site.require_cli(ns)  # must not exit

    def test_missing_cli_exits(self):
        ns = argparse.Namespace(cli_dir='/nonexistent/cli', packages_from=None)
        with self.assertRaises(SystemExit):
            build_site.require_cli(ns)


class TestStageShellScripts(NativeEsptoolBase):
    def test_install_sh_filled(self):
        native, bins = self.fake_cfg()
        cfg = {'release': '7.8.9', 'site': {'url': 'https://siglink.test'}, 'github': {'repo': 'BeeDSP/SigLink'},
               'esptool': {'version': 'v9'}, 'esptoolNative': native}
        stage = os.path.join(self.tmp, 'stage')
        os.makedirs(stage)
        assets = os.path.join(self.tmp, 'assets')
        os.makedirs(assets)
        paths = build_site.native_esptool_binaries(cfg)
        build_site.stage_shell_scripts(stage, cfg, paths)
        with open(os.path.join(stage, 'install.sh'), 'rb') as f:
            raw = f.read()
        self.assertNotIn(b'\r', raw)
        with open(os.path.join(stage, 'uninstall.sh'), 'rb') as f:
            self.assertNotIn(b'\r', f.read())
        text = raw.decode('ascii')
        self.assertEqual(re.findall(r'@[A-Z0-9_]+@', text), [])
        self.assertIn("ESPTOOL_BASE_URL='https://github.com/BeeDSP/SigLink/releases/download/v7.8.9'", text)
        self.assertIn("SigLink 7.8.9 setup", text)
        for key, p in (('MACOS_ARM64', 'macos-arm64'), ('MACOS_AMD64', 'macos-amd64'),
                       ('LINUX_AMD64', 'linux-amd64'), ('LINUX_AARCH64', 'linux-aarch64')):
            self.assertIn("ESPTOOL_SHA256_%s='%s'" % (key, sha(bins[p])), text)
        self.assertTrue(os.path.exists(os.path.join(stage, 'uninstall.sh')))
        self.assertTrue(os.access(os.path.join(stage, 'install.sh'), os.X_OK))
        build_site.write_esptool_assets(assets, cfg, paths)
        for p in PLATFORMS:
            with open(os.path.join(assets, 'esptool-v9-' + p), 'rb') as f:
                self.assertEqual(f.read(), bins[p])


if __name__ == '__main__':
    unittest.main()
