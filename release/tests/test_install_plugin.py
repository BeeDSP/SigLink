import os
import subprocess
import tempfile
import unittest

import helpers
from helpers import (REPO, PKG_TEMPLATE, make_package, make_prefix, run_script, snapshot, ss_dir,
                     stub)

ENTRY = '<addin name="SigLink.dll" path="C:\\users\\me\\AppData\\Local\\SigLink\\plugin" Enabled="True" />'


class InstallBase(unittest.TestCase):
    def setUp(self):
        self._td = tempfile.TemporaryDirectory()
        self.addCleanup(self._td.cleanup)
        self.tmp = self._td.name
        self.bin = os.path.join(self.tmp, 'bin')
        self.log = os.path.join(self.tmp, 'stub.log')
        stub(self.bin, 'ps', '')    # no SigmaStudio running unless a test says so
        self.pkg = make_package(self.tmp, 'esp32c3')

    def run_install(self, prefix, *extra, script='install.sh', env=None, cwd=None):
        e = {'STUB_LOG': self.log, 'SIGLINK_WAIT_SCALE': '1'}
        e.update(env or {})
        return run_script(os.path.join(self.pkg, script), ['--plugin-only', '--prefix', prefix] + list(extra),
                          bindir=self.bin, env=e, cwd=cwd)

    def addins_path(self, prefix, user='me'):
        return os.path.join(ss_dir(prefix, user), 'addins.xml')

    def read(self, path):
        with open(path, 'rb') as f:
            return f.read()

    def dll(self, prefix, user='me'):
        return os.path.join(prefix, 'drive_c', 'users', user, 'AppData', 'Local', 'SigLink', 'plugin', 'SigLink.dll')


class TestInstall(InstallBase):
    def test_fresh_install(self):
        prefix = make_prefix(self.tmp)
        original = self.read(self.addins_path(prefix))
        r = self.run_install(prefix)
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertIn('OK', r.stdout)
        text = self.read(self.addins_path(prefix)).decode()
        self.assertIn('  ' + ENTRY + '\n</addins>', text)
        self.assertIn('Other.dll', text)
        self.assertEqual(self.read(self.dll(prefix)), b'MZ-dummy-plugin')
        self.assertEqual(self.read(self.addins_path(prefix) + '.siglink-backup'), original)

    def test_second_run_identical(self):
        prefix = make_prefix(self.tmp)
        self.assertEqual(self.run_install(prefix).returncode, 0)
        first = self.read(self.addins_path(prefix))
        r = self.run_install(prefix)
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertEqual(self.read(self.addins_path(prefix)), first)
        self.assertEqual(first.count(b'SigLink.dll'), 1)

    def test_replaces_manual_entry(self):
        src = ('<?xml version="1.0" encoding="utf-8"?>\n<addins>\n'
               '  <addin name="siglink.dll" path="C:\\SigLink" Enabled="False" />\n'
               '  <addin name="Other.dll" path="C:\\Other" Enabled="True" />\n'
               '  <addin Enabled="False" path="C:\\Old" name="SIGLINK.DLL"/>\n</addins>\n')
        prefix = make_prefix(self.tmp, addins=src)
        r = self.run_install(prefix)
        self.assertEqual(r.returncode, 0, r.stdout)
        text = self.read(self.addins_path(prefix)).decode()
        self.assertEqual(text.lower().count('siglink.dll'), 1)
        self.assertIn(ENTRY, text)
        self.assertNotIn('C:\\SigLink', text)
        self.assertNotIn('C:\\Old', text)
        self.assertIn('  <addin name="Other.dll" path="C:\\Other" Enabled="True" />\n', text)

    def test_crlf_bom_preserved(self):
        src = (b'\xef\xbb\xbf<?xml version="1.0" encoding="utf-8"?>\r\n<addins>\r\n'
               b'  <addin name="Other.dll" path="C:\\Other" Enabled="True" />\r\n</addins>\r\n')
        prefix = make_prefix(self.tmp, addins=src)
        r = self.run_install(prefix)
        self.assertEqual(r.returncode, 0, r.stdout)
        data = self.read(self.addins_path(prefix))
        self.assertTrue(data.startswith(b'\xef\xbb\xbf<?xml'))
        self.assertEqual(data.count(b'\n'), data.count(b'\r\n'))
        self.assertEqual(data.count(b'\n'), 5)
        self.assertIn(b'  <addin name="Other.dll" path="C:\\Other" Enabled="True" />\r\n', data)
        self.assertIn(ENTRY.encode() + b'\r\n</addins>\r\n', data)
        self.assertEqual(self.run_install(prefix).returncode, 0)
        self.assertEqual(self.read(self.addins_path(prefix)), data)

    def test_spaces_in_paths(self):
        pkg_dir = os.path.join(self.tmp, 'my downloads')
        os.makedirs(pkg_dir)
        self.pkg = make_package(pkg_dir, 'esp32c3', dirname='SigLink pkg')
        prefix = make_prefix(self.tmp, user='Jane Doe', name='My Wine')
        elsewhere = os.path.join(self.tmp, 'other cwd')
        os.makedirs(elsewhere)
        r = self.run_install(prefix, cwd=elsewhere)
        self.assertEqual(r.returncode, 0, r.stdout)
        text = self.read(self.addins_path(prefix, 'Jane Doe')).decode()
        self.assertIn('path="C:\\users\\Jane Doe\\AppData\\Local\\SigLink\\plugin"', text)
        self.assertTrue(os.path.isfile(self.dll(prefix, 'Jane Doe')))

    def test_no_sigmastudio(self):
        prefix = make_prefix(self.tmp, sigmastudio=False)
        before = snapshot(prefix)
        r = self.run_install(prefix)
        self.assertEqual(r.returncode, 1)
        self.assertIn('FAILED', r.stdout)
        self.assertIn('/en/guide/wine/', r.stdout)
        self.assertEqual(snapshot(prefix), before)

    def test_no_addins(self):
        prefix = make_prefix(self.tmp, addins=None)
        before = snapshot(prefix)
        r = self.run_install(prefix)
        self.assertEqual(r.returncode, 1)
        self.assertIn('FAILED', r.stdout)
        self.assertIn('Start SigmaStudio once', r.stdout)
        self.assertEqual(snapshot(prefix), before)

    def test_waits_for_sigmastudio(self):
        counter = os.path.join(self.tmp, 'ps-count')
        stub(self.bin, 'ps', 'n=$(cat "%s" 2>/dev/null || echo 0); echo $((n+1)) > "%s"\n'
             'if [ "$n" -lt 2 ]; then echo "C:\\\\Program Files\\\\Analog Devices\\\\SigmaStudio 4.7\\\\SStudio.exe"; fi' % (counter, counter))
        prefix = make_prefix(self.tmp)
        r = self.run_install(prefix)
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertIn('SigmaStudio is running', r.stdout)
        self.assertGreaterEqual(int(self.read(counter)), 3)
        self.assertTrue(os.path.isfile(self.dll(prefix)))

    def test_bad_option_and_help(self):
        r = run_script(os.path.join(self.pkg, 'install.sh'), ['--nope'], bindir=self.bin)
        self.assertEqual(r.returncode, 1)
        self.assertIn('Usage', r.stdout)
        r = run_script(os.path.join(self.pkg, 'install.sh'), ['-h'], bindir=self.bin)
        self.assertEqual(r.returncode, 0)
        self.assertIn('--plugin-only', r.stdout)
        r = run_script(os.path.join(self.pkg, 'install.sh'), ['--plugin-only', '--firmware-only'], bindir=self.bin)
        self.assertEqual(r.returncode, 1)

    def test_runs_under_sh(self):
        # dash parses the whole script up to main, so a bash-only construct fails it before any option
        prefix = make_prefix(self.tmp)
        e = dict(os.environ, PATH=self.bin + os.pathsep + os.environ['PATH'], SIGLINK_WAIT_SCALE='1')
        r = subprocess.run(['/bin/sh', os.path.join(self.pkg, 'install.sh'), '--plugin-only', '--prefix', prefix],
                           env=e, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                           universal_newlines=True, timeout=30)
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertTrue(os.path.isfile(self.dll(prefix)))

    def test_no_final_newline(self):
        for eol in (b'\n', b'\r\n'):
            src = (b'<addins>' + eol + b'  <addin name="Other.dll" path="C:\\Other" Enabled="True" />' + eol
                   + b'  <addin name="SigLink.dll" path="C:\\Old" Enabled="True" />' + eol + b'</addins>')
            prefix = make_prefix(self.tmp, addins=src, name='p' + str(len(eol)))
            r = self.run_install(prefix)
            self.assertEqual(r.returncode, 0, r.stdout)
            data = self.read(self.addins_path(prefix))
            self.assertTrue(data.endswith(b'</addins>'), data)
            self.assertEqual(data.count(b'\n'), data.count(eol) if eol == b'\r\n' else data.count(b'\n'))
            self.assertEqual(data.count(b'\n'), 3)
            self.assertIn(ENTRY.encode() + eol + b'</addins>', data)
            r = run_script(os.path.join(self.pkg, 'install.sh'), ['--uninstall', '--prefix', prefix],
                           bindir=self.bin, env={'SIGLINK_WAIT_SCALE': '1'})
            self.assertEqual(r.returncode, 0, r.stdout)
            data = self.read(self.addins_path(prefix))
            self.assertEqual(data, b'<addins>' + eol + b'  <addin name="Other.dll" path="C:\\Other" Enabled="True" />'
                             + eol + b'</addins>')

    def test_commented_entry_fails_untouched(self):
        src = ('<addins>\n  <!-- <addin name="SigLink.dll" path="C:\\x" Enabled="True" />\n'
               '  -->\n</addins>\n')
        prefix = make_prefix(self.tmp, addins=src)
        before = snapshot(prefix)
        r = self.run_install(prefix)
        self.assertEqual(r.returncode, 1)
        self.assertIn('FAILED', r.stdout)
        self.assertEqual(snapshot(prefix), before)

    def test_two_addins_on_one_line_fails_untouched(self):
        src = ('<addins>\n  <addin name="Other.dll" path="C:\\o" /><addin name="SigLink.dll" path="C:\\x" />\n'
               '</addins>\n')
        prefix = make_prefix(self.tmp, addins=src)
        before = snapshot(prefix)
        r = self.run_install(prefix)
        self.assertEqual(r.returncode, 1)
        self.assertIn('FAILED', r.stdout)
        self.assertEqual(snapshot(prefix), before)

    def test_orphan_name_line_fails_untouched(self):
        src = ('<addins>\n  <addin\n     name="SigLink.dll"\n     path="C:\\x" />\n</addins>\n')
        prefix = make_prefix(self.tmp, addins=src)
        before = snapshot(prefix)
        r = self.run_install(prefix)
        self.assertEqual(r.returncode, 1)
        self.assertIn('FAILED', r.stdout)
        self.assertEqual(snapshot(prefix), before)


class TestUninstall(InstallBase):
    def check_uninstalled(self, prefix, r):
        self.assertEqual(r.returncode, 0, r.stdout)
        text = self.read(self.addins_path(prefix)).decode()
        self.assertNotIn('SigLink.dll', text)
        self.assertIn('Other.dll', text)
        self.assertFalse(os.path.exists(os.path.dirname(self.dll(prefix))))
        self.assertTrue(os.path.isfile(self.addins_path(prefix) + '.siglink-backup'))

    def test_uninstall(self):
        prefix = make_prefix(self.tmp)
        self.assertEqual(self.run_install(prefix).returncode, 0)
        r = run_script(os.path.join(self.pkg, 'install.sh'), ['--uninstall', '--prefix', prefix],
                       bindir=self.bin, env={'SIGLINK_WAIT_SCALE': '1'})
        self.check_uninstalled(prefix, r)

    def test_uninstall_sh(self):
        prefix = make_prefix(self.tmp)
        self.assertEqual(self.run_install(prefix).returncode, 0)
        r = run_script(os.path.join(self.pkg, 'uninstall.sh'), ['--prefix', prefix],
                       bindir=self.bin, env={'SIGLINK_WAIT_SCALE': '1'}, cwd=self.tmp)
        self.check_uninstalled(prefix, r)


class TestGuardsAndStatic(unittest.TestCase):
    def test_template_guard(self):
        r = subprocess.run(['bash', os.path.join(PKG_TEMPLATE, 'install.sh')], stdin=subprocess.DEVNULL,
                           stdout=subprocess.PIPE, stderr=subprocess.STDOUT, universal_newlines=True)
        self.assertEqual(r.returncode, 1)
        self.assertIn('build_site.py', r.stdout)

    def test_fill_at(self):
        import build_site
        self.assertEqual(build_site.fill_at('v@RELEASE@ ${HOME} "$@"', {'RELEASE': '1.2'}), 'v1.2 ${HOME} "$@"')
        with self.assertRaises(SystemExit) as cm:
            build_site.fill_at('x @FOO@', {'RELEASE': '1'})
        self.assertIn('unfilled placeholder', str(cm.exception))

    def test_static(self):
        for name in ('install.sh', 'uninstall.sh'):
            path = os.path.join(PKG_TEMPLATE, name)
            with open(path, 'rb') as f:
                data = f.read()
            data.decode('ascii')
            self.assertNotIn(b'\r', data)
            self.assertEqual(subprocess.run(['bash', '-n', path]).returncode, 0)
            out = subprocess.run(['git', 'ls-files', '-s', path], cwd=REPO, stdout=subprocess.PIPE,
                                 universal_newlines=True).stdout
            self.assertTrue(out.startswith('100755'), '%s not mode 100755 in git: %r' % (name, out))
        import shutil
        if shutil.which('shellcheck'):
            for name in ('install.sh', 'uninstall.sh'):
                r = subprocess.run(['shellcheck', '-s', 'bash', os.path.join(PKG_TEMPLATE, name)],
                                   stdout=subprocess.PIPE, stderr=subprocess.STDOUT, universal_newlines=True)
                self.assertEqual(r.returncode, 0, r.stdout)
        else:
            print('shellcheck not installed: skipped')


if __name__ == '__main__':
    unittest.main()
