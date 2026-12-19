import hashlib
import subprocess
import os
import shutil
import stat
import tempfile
import unittest

from helpers import make_package, make_sysfs, run_script, stub

HERE = os.path.dirname(os.path.abspath(__file__))
FIXTURE_BIN = b'#!/bin/bash\nexit 0\n' + b'# fake esptool\n' * 50
GOOD_SHA = hashlib.sha256(FIXTURE_BIN).hexdigest()


class DetectBase(unittest.TestCase):
    def setUp(self):
        self._td = tempfile.TemporaryDirectory()
        self.addCleanup(self._td.cleanup)
        self.tmp = self._td.name
        self.bin = os.path.join(self.tmp, 'bin')
        self.log = os.path.join(self.tmp, 'stub.log')
        self.home = os.path.join(self.tmp, 'home')
        self.dev = os.path.join(self.tmp, 'dev')
        os.makedirs(self.dev)
        os.makedirs(self.home)
        self.fixture = os.path.join(self.tmp, 'esptool.fixture')
        with open(self.fixture, 'wb') as f:
            f.write(FIXTURE_BIN)
        stub(self.bin, 'uname', 'case "$1" in -s) echo Linux;; -m) echo x86_64;; esac')
        self.curl_stub()
        self.pkg = make_package(self.tmp, 'esp32c3', fill={
            'ESPTOOL_SHA256_LINUX_AMD64': GOOD_SHA, 'ESPTOOL_SHA256_MACOS_ARM64': GOOD_SHA})

    def curl_stub(self):
        stub(self.bin, 'curl', 'while [ $# -gt 0 ]; do [ "$1" = -o ] && out="$2"; shift; done; '
             'cp "%s" "$out"' % self.fixture)

    def uname(self, s, m):
        stub(self.bin, 'uname', 'case "$1" in -s) echo %s;; -m) echo %s;; esac' % (s, m))

    def node(self, name, mode=0o600):
        p = os.path.join(self.dev, name)
        with open(p, 'w'):
            pass
        os.chmod(p, mode)
        return p

    def run_install(self, *extra, env=None, stdin=None, bindir=True):
        e = {'STUB_LOG': self.log, 'SIGLINK_WAIT_SCALE': '1', 'HOME': self.home,
             'XDG_CACHE_HOME': os.path.join(self.home, '.cache'), 'SIGLINK_DEV': self.dev}
        e.update(env or {})
        return self._run(['--firmware-only'] + list(extra), e, bindir, stdin)

    def _run(self, args, env, bindir, stdin):
        e = dict(os.environ)
        if bindir:
            e['PATH'] = self.bin + os.pathsep + e['PATH']
        e.update(env)
        return subprocess.run(['bash', os.path.join(self.pkg, 'install.sh')] + args, env=e,
                              input=stdin, stdin=None if stdin is not None else subprocess.DEVNULL,
                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                              universal_newlines=True, timeout=60)

    def calls(self):
        if not os.path.exists(self.log):
            return []
        with open(self.log) as f:
            return [c for c in f.read().splitlines() if not c.startswith('uname ')]

    def cache_linux(self):
        return os.path.join(self.home, '.cache', 'siglink', 'esptool-v4.14.0')


class TestLinuxDetect(DetectBase):
    def test_only_303a_bridge_is_used(self):
        sysfs = make_sysfs(self.tmp, [('ttyACM0', 'cafe', '4012'), ('ttyUSB0', '10c4', 'ea60'),
                                      ('ttyACM3', '303a', '1001')])
        for n in ('ttyACM0', 'ttyUSB0', 'ttyACM3'):
            self.node(n)
        r = self.run_install(env={'SIGLINK_SYSFS': sysfs})
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertIn(os.path.join(self.dev, 'ttyACM3'), r.stdout)
        self.assertNotIn('ttyACM0', r.stdout)
        self.assertNotIn('ttyUSB0', r.stdout)
        for c in self.calls():
            self.assertNotIn('ttyACM0', c)
            self.assertNotIn('ttyUSB0', c)

    def test_no_board(self):
        sysfs = make_sysfs(self.tmp, [('ttyACM0', 'cafe', '4012'), ('ttyUSB0', '10c4', 'ea60')])
        stub(self.bin, 'wine', '')
        r = self.run_install(env={'SIGLINK_SYSFS': sysfs})
        self.assertEqual(r.returncode, 1, r.stdout)
        self.assertIn('FAILED', r.stdout)
        self.assertIn('no SigLink board found', r.stdout)
        self.assertIn('DATA cable', r.stdout)
        self.assertEqual(self.calls(), [])

    def test_two_bridges_pick_second(self):
        sysfs = make_sysfs(self.tmp, [('ttyACM1', '303a', '1001'), ('ttyACM2', '303a', '1001')])
        self.node('ttyACM1')
        self.node('ttyACM2')
        r = self.run_install(env={'SIGLINK_SYSFS': sysfs}, stdin='2\n')
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertIn('[2]', r.stdout)
        self.assertIn('Which one', r.stdout)
        self.assertTrue(r.stdout.rstrip().splitlines()[-2].strip().endswith('ttyACM2') or
                        'ttyACM2' in r.stdout.split('Which one')[-1])

    def test_two_bridges_bad_answer(self):
        sysfs = make_sysfs(self.tmp, [('ttyACM1', '303a', '1001'), ('ttyACM2', '303a', '1001')])
        r = self.run_install(env={'SIGLINK_SYSFS': sysfs}, stdin='x\n')
        self.assertEqual(r.returncode, 1, r.stdout)
        self.assertIn('Cancelled', r.stdout)

    def test_port_missing(self):
        sysfs = make_sysfs(self.tmp, [])
        r = self.run_install('--port', os.path.join(self.dev, 'nope'), env={'SIGLINK_SYSFS': sysfs})
        self.assertEqual(r.returncode, 1, r.stdout)
        self.assertIn('FAILED', r.stdout)
        self.assertIn('nope', r.stdout)

    def test_port_skips_detection(self):
        sysfs = make_sysfs(self.tmp, [('ttyACM1', '303a', '1001'), ('ttyACM2', '303a', '1001')])
        p = self.node('ttyACM2')
        r = self.run_install('--port', p, env={'SIGLINK_SYSFS': sysfs})
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertNotIn('Which one', r.stdout)

    @unittest.skipIf(os.geteuid() == 0, 'root can open anything')
    def test_permission(self):
        sysfs = make_sysfs(self.tmp, [('ttyACM3', '303a', '1001')])
        self.node('ttyACM3', 0o000)
        r = self.run_install(env={'SIGLINK_SYSFS': sysfs})
        self.assertEqual(r.returncode, 1, r.stdout)
        self.assertIn('usermod -aG dialout', r.stdout)
        self.assertIn('log out', r.stdout)

    def test_s2_rom_reported(self):
        sysfs = make_sysfs(self.tmp, [('ttyACM0', '303a', '0002')])
        self.node('ttyACM0')
        self.pkg = make_package(self.tmp, 'esp32s2', dirname='s2pkg', fill={'ESPTOOL_SHA256_LINUX_AMD64': GOOD_SHA})
        r = self.run_install(env={'SIGLINK_SYSFS': sysfs})  # the S2 never comes back here: only the report is checked
        self.assertIn('download mode', r.stdout)
        self.assertIn('ttyACM0', r.stdout)


class TestMacDetect(DetectBase):
    def mac(self, fixture):
        self.uname('Darwin', 'arm64')
        stub(self.bin, 'ioreg', 'cat "%s"' % os.path.join(HERE, 'fixtures', fixture))
        stub(self.bin, 'xattr', '')

    def test_c3(self):
        self.mac('ioreg-c3.txt')
        r = self.run_install()  # the fake /dev/cu.* node does not exist, so the flash wait ends in a failure
        self.assertIn('/dev/cu.usbmodem14201', r.stdout)

    def test_duplicate_listing_is_one_board(self):
        self.uname('Darwin', 'arm64')
        one = os.path.join(HERE, 'fixtures', 'ioreg-c3.txt')
        stub(self.bin, 'ioreg', 'cat "%s" "%s"' % (one, one))
        stub(self.bin, 'xattr', '')
        r = self.run_install(stdin='')
        self.assertNotIn('Several boards', r.stdout)

    def test_s2_rom(self):
        self.mac('ioreg-s2rom.txt')
        self.pkg = make_package(self.tmp, 'esp32s2', dirname='s2pkg', fill={'ESPTOOL_SHA256_MACOS_ARM64': GOOD_SHA})
        r = self.run_install()
        self.assertIn('download mode', r.stdout)
        self.assertIn('/dev/cu.usbmodem01', r.stdout)

    def test_cache_and_quarantine(self):
        self.mac('ioreg-c3.txt')
        r = self.run_install()
        exe = os.path.join(self.home, 'Library', 'Caches', 'SigLink', 'esptool-v4.14.0', 'esptool')
        self.assertTrue(os.path.isfile(exe), r.stdout)
        self.assertIn('xattr -d com.apple.quarantine', '\n'.join(self.calls()))
        self.assertIn('esptool: ' + exe, r.stdout)

    def test_xattr_failure_ignored(self):
        self.mac('ioreg-c3.txt')
        stub(self.bin, 'xattr', 'exit 1')
        r = self.run_install()
        self.assertIn('esptool: ', r.stdout)
        self.assertNotIn('Cannot', r.stdout)


class TestEsptool(DetectBase):
    def setUp(self):
        super().setUp()
        self.sysfs = make_sysfs(self.tmp, [('ttyACM3', '303a', '1001')])
        self.node('ttyACM3')
        self.env = {'SIGLINK_SYSFS': self.sysfs}

    def exe(self):
        return os.path.join(self.cache_linux(), 'esptool')

    def curl_calls(self):
        return [c for c in self.calls() if c.startswith('curl ')]

    def test_download_and_cache(self):
        r = self.run_install(env=self.env)
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertEqual(len(self.curl_calls()), 1)
        self.assertIn('https://example.invalid/releases/download/v9.9.9/esptool-v4.14.0-linux-amd64',
                      self.curl_calls()[0])
        self.assertTrue(os.stat(self.exe()).st_mode & stat.S_IXUSR)
        self.assertFalse(os.path.exists(os.path.join(self.cache_linux(), 'esptool.part')))
        self.assertIn('esptool: ' + self.exe(), r.stdout)

    def test_second_run_no_download(self):
        self.run_install(env=self.env)
        r = self.run_install(env=self.env)
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertEqual(len(self.curl_calls()), 1)

    def test_truncated_cache_redownloaded(self):
        os.makedirs(self.cache_linux())
        with open(self.exe(), 'wb') as f:
            f.write(FIXTURE_BIN[:10])
        r = self.run_install(env=self.env)
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertEqual(len(self.curl_calls()), 1)
        with open(self.exe(), 'rb') as f:
            self.assertEqual(f.read(), FIXTURE_BIN)

    def test_bad_hash(self):
        self.pkg = make_package(self.tmp, 'esp32c3', dirname='bad', fill={'ESPTOOL_SHA256_LINUX_AMD64': 'e' * 64})
        r = self.run_install(env=self.env)
        self.assertEqual(r.returncode, 1, r.stdout)
        self.assertIn('SHA-256', r.stdout)
        self.assertFalse(os.path.exists(self.exe()))
        self.assertFalse(os.path.exists(os.path.join(self.cache_linux(), 'esptool.part')))

    def test_esptool_option(self):
        mine = os.path.join(self.tmp, 'my esptool')
        stub(self.tmp, 'my esptool', '')
        r = self.run_install('--esptool', mine, env=self.env)
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertEqual(self.curl_calls(), [])
        self.assertIn('esptool: ' + mine, r.stdout)

    def test_esptool_option_missing(self):
        r = self.run_install('--esptool', os.path.join(self.tmp, 'none'), env=self.env)
        self.assertEqual(r.returncode, 1, r.stdout)
        self.assertIn('--esptool', r.stdout)

    def test_unsupported_platform(self):
        self.uname('Linux', 'armv7l')
        r = self.run_install(env=self.env)
        self.assertEqual(r.returncode, 1, r.stdout)
        self.assertIn('--esptool', r.stdout)
        self.assertEqual(self.curl_calls(), [])

    def test_wget_fallback(self):
        os.remove(os.path.join(self.bin, 'curl'))
        stub(self.bin, 'wget', 'while [ $# -gt 0 ]; do [ "$1" = -O ] && out="$2"; shift; done; '
             'cp "%s" "$out"' % self.fixture)
        tools = os.path.join(self.tmp, 'tools')
        os.makedirs(tools)
        for t in ('bash', 'awk', 'sed', 'head', 'tail', 'cat', 'grep', 'tr', 'cp', 'mv', 'rm', 'mkdir',
                  'chmod', 'dirname', 'basename', 'sleep', 'wc', 'sha256sum', 'shasum', 'ls', 'cut'):
            p = shutil.which(t)
            if p:
                os.symlink(p, os.path.join(tools, t))
        e = dict(self.env, PATH=self.bin + os.pathsep + tools, STUB_LOG=self.log, HOME=self.home,
                 XDG_CACHE_HOME=os.path.join(self.home, '.cache'), SIGLINK_DEV=self.dev,
                 SIGLINK_WAIT_SCALE='1')
        r = subprocess.run([os.path.join(tools, 'bash'), os.path.join(self.pkg, 'install.sh'), '--firmware-only'],
                           env=e, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                           universal_newlines=True, timeout=60)
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertTrue(any(c.startswith('wget -O') for c in self.calls()), self.calls())
        self.assertTrue(os.path.isfile(self.exe()))


if __name__ == '__main__':
    unittest.main()
