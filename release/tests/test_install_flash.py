"""install.sh firmware flashing, version check and wiring check (stub esptool + wine, fake sysfs)."""
import os
import subprocess
import tempfile
import unittest

from helpers import esptool_stub, make_package, make_prefix, make_sysfs, stub, wine_stub


class FlashBase(unittest.TestCase):
    CHIP = 'esp32c3'

    def setUp(self):
        self._td = tempfile.TemporaryDirectory()
        self.addCleanup(self._td.cleanup)
        self.tmp = self._td.name
        self.bin = os.path.join(self.tmp, 'bin')
        self.log = os.path.join(self.tmp, 'stub.log')
        self.state = os.path.join(self.tmp, 'state')
        self.home = os.path.join(self.tmp, 'home')
        self.dev = os.path.join(self.tmp, 'dev')
        os.makedirs(self.dev)
        os.makedirs(self.home)
        self.pkg = make_package(self.tmp, self.CHIP)
        self.fw = os.path.join(self.pkg, 'firmware', 'siglink-%s-fw1.4.bin' % self.CHIP)
        self.prefix = make_prefix(self.tmp)
        self.ports = []

    def sysfs(self, ports):
        self.sys = make_sysfs(self.tmp, ports)
        for tty, _, _ in ports:
            open(os.path.join(self.dev, tty), 'w').close()

    def install(self, *args, stdin='', env=None, wine=True, esptool=True):
        if esptool:
            args = ('--esptool', os.path.join(self.bin, 'esptool')) + args
        e = dict(os.environ)
        e['PATH'] = self.bin + os.pathsep + e['PATH']
        e.update({'STUB_LOG': self.log, 'SIGLINK_WAIT_SCALE': '2', 'HOME': self.home, 'SIGLINK_DEV': self.dev,
                  'SIGLINK_SYSFS': self.sys, 'WINE': os.path.join(self.bin, 'wine') if wine else '/nonexistent/wine'})
        e.update(env or {})
        return subprocess.run(['bash', os.path.join(self.pkg, 'install.sh'), '--firmware-only',
                               '--prefix', self.prefix] + list(args), env=e, input=stdin,
                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                              universal_newlines=True, timeout=60)

    def calls(self, name):
        if not os.path.exists(self.log):
            return []
        with open(self.log) as f:
            return [c[len(name) + 1:] for c in f.read().splitlines() if c.startswith(name + ' ')]


class TestC3(FlashBase):
    def setUp(self):
        super().setUp()
        self.sysfs([('ttyACM3', '303a', '1001')])
        self.port = os.path.join(self.dev, 'ttyACM3')
        esptool_stub(self.bin, self.sys, self.state)

    def test_old_version_flashed_and_checked(self):
        wine_stub(self.bin, self.state, probe={'0x34': ('ack', 0), '0x50': ('nack', 1)})
        r = self.install()
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertEqual(self.calls('esptool'), [
            '--chip esp32c3 --port %s --baud 460800 --before default_reset --after hard_reset '
            'write_flash 0x0 %s' % (self.port, self.fw)])
        self.assertIn('currently running SigLink fw 1.3', r.stdout)
        self.assertRegex(r.stdout, r'OK +bridge answers: SigLink fw 1\.4 on ')
        self.assertIn('ADAU1701 answers at I2C 0x34', r.stdout)
        self.assertIn('no EEPROM at 0x50', r.stdout)
        wine = self.calls('wine')
        self.assertIn('%s --port %s hello' % (os.path.join(self.pkg, 'tools', 'siglinkcli', 'SigLinkCli.exe'),
                                              self.port), wine)
        self.assertIn('WINEPREFIX=' + self.prefix, open(self.log).read().splitlines())

    def test_firmware_only_waits_for_sigmastudio(self):
        wine_stub(self.bin, self.state)
        counter = os.path.join(self.tmp, 'ps-count')
        stub(self.bin, 'ps', 'n=$(cat "%s" 2>/dev/null || echo 0); echo $((n+1)) > "%s"\n'
             'if [ "$n" -lt 2 ]; then echo "C:\\\\SigmaStudio 4.7\\\\SStudio.exe"; fi' % (counter, counter))
        r = self.install()
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertIn('SigmaStudio is running', r.stdout)
        self.assertGreaterEqual(int(open(counter).read()), 3)
        self.assertLess(r.stdout.index('SigmaStudio is running'), r.stdout.index('flashing'))

    def test_c3_comes_back_on_another_port(self):
        wine_stub(self.bin, self.state)
        esptool_stub(self.bin, self.sys, self.state,
                     write_flash='rm_tty ttyACM3; add_tty ttyACM4 303a 1001')
        r = self.install()
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertRegex(r.stdout, r'OK +bridge answers: SigLink fw 1\.4 on .*ttyACM4')
        self.assertIn('--port %s hello' % os.path.join(self.dev, 'ttyACM4'),
                      '\n'.join(self.calls('wine')))

    def test_c3_old_path_reused_by_other_device_not_used(self):
        wine_stub(self.bin, self.state)
        esptool_stub(self.bin, self.sys, self.state,
                     write_flash='rm_tty ttyACM3; add_tty ttyACM3 10c4 ea60')
        r = self.install()
        self.assertEqual(r.returncode, 1, r.stdout)
        self.assertIn('did not answer', r.stdout)
        self.assertNotIn('%s --port %s hello' % (os.path.join(self.pkg, 'tools', 'siglinkcli', 'SigLinkCli.exe'),
                                                 self.port), '\n'.join(self.calls('wine')[1:]))

    def test_piped_prompt_ends_line(self):
        wine_stub(self.bin, self.state, before='fw 1.4 caps 0x0007 max_payload 64')
        r = self.install(stdin='n\n')
        self.assertRegex(r.stdout, r'\[y/N\] \n')

    def test_same_version_declined(self):
        wine_stub(self.bin, self.state, before='fw 1.4 caps 0x0007 max_payload 64')
        r = self.install(stdin='n\n')
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertEqual(self.calls('esptool'), [])
        self.assertIn('Flash it again anyway? [y/N]', r.stdout)
        self.assertIn('firmware already up to date', r.stdout)
        self.assertIn('ADAU1701 answers at I2C 0x34', r.stdout)

    def test_same_version_no_stdin_means_no(self):
        wine_stub(self.bin, self.state, before='fw 1.4 caps 0x0007 max_payload 64')
        r = self.install(stdin='')
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertEqual(self.calls('esptool'), [])

    def test_same_version_yes(self):
        wine_stub(self.bin, self.state, before='fw 1.4 caps 0x0007 max_payload 64')
        r = self.install(stdin='y\n')
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertEqual(len(self.calls('esptool')), 1)

    def test_force_flashes_without_asking(self):
        wine_stub(self.bin, self.state, before='fw 1.4 caps 0x0007 max_payload 64')
        r = self.install('--force')
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertNotIn('[y/N]', r.stdout)
        self.assertEqual(len(self.calls('esptool')), 1)

    def test_blank_board_flashed_without_asking(self):
        wine_stub(self.bin, self.state, hello_rc=1)
        r = self.install()
        # no SigLink answer before and after: the board never answers, so the wait ends in a failure
        self.assertEqual(len(self.calls('esptool')), 1)
        self.assertIn('no SigLink firmware on it yet', r.stdout)
        self.assertNotIn('[y/N]', r.stdout)

    def test_no_wine_warns_and_flashes(self):
        r = self.install(wine=False)
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertRegex(r.stdout, r'WARN .*version / wiring check skipped')
        self.assertEqual(len(self.calls('esptool')), 1)

    def test_prefix_unusable_warns_and_flashes(self):
        wine_stub(self.bin, self.state)
        r = self.install('--prefix', os.path.join(self.tmp, 'nothing'))
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertRegex(r.stdout, r'WARN .*version / wiring check skipped')
        self.assertEqual(self.calls('wine'), [])
        self.assertEqual(len(self.calls('esptool')), 1)

    def test_esptool_failure(self):
        wine_stub(self.bin, self.state)
        esptool_stub(self.bin, self.sys, self.state, rc={'write_flash': 2})
        r = self.install()
        self.assertEqual(r.returncode, 1, r.stdout)
        self.assertIn('FAILED', r.stdout)
        self.assertIn('exit 2', r.stdout)
        self.assertIn('Close every program', r.stdout)
        self.assertIn('BOOT', r.stdout)

    def test_bus_stuck(self):
        wine_stub(self.bin, self.state, probe={'0x34': ('bus-stuck', 3), '0x50': ('nack', 1)})
        r = self.install()
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertRegex(r.stdout, r'WARN .*I2C bus stuck low')

    def test_no_adau(self):
        wine_stub(self.bin, self.state, probe={'0x34': ('nack', 1), '0x50': ('ack', 0)})
        r = self.install()
        self.assertRegex(r.stdout, r'WARN .*No ADAU1701 at I2C 0x34')
        self.assertIn('self-boot EEPROM answers at I2C 0x50', r.stdout)

    def test_cli_failure_skips_checks(self):
        wine_stub(self.bin, self.state, probe={'0x34': ('', 5), '0x50': ('', 5)})
        r = self.install()
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertRegex(r.stdout, r'WARN .*wiring check skipped')


class TestS2(FlashBase):
    CHIP = 'esp32s2'

    def setUp(self):
        super().setUp()
        self.sysfs([('ttyACM3', '303a', '1001')])
        self.d3 = os.path.join(self.dev, 'ttyACM3')
        self.d4 = os.path.join(self.dev, 'ttyACM4')
        wine_stub(self.bin, self.state)

    def stubs(self, **kw):
        esptool_stub(self.bin, self.sys, self.state, **kw)

    def test_bridge_switched_and_flashed(self):
        self.stubs(chip_id='rm_tty ttyACM3; add_tty ttyACM4 303a 0002', rc={'chip_id': 2},
                   write_flash='rm_tty ttyACM4; add_tty ttyACM3 303a 1001')
        r = self.install()
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertEqual(self.calls('esptool'), [
            '--chip esp32s2 --port %s --before default_reset --after no_reset chip_id' % self.d3,
            '--chip esp32s2 --port %s --before no_reset --after hard_reset write_flash 0x0 %s' % (self.d4, self.fw)])
        self.assertRegex(r.stdout, r'OK +bridge answers: SigLink fw 1\.4 on ')
        self.assertIn('ADAU1701 answers', r.stdout)

    def test_still_in_rom_gets_watchdog_reset(self):
        self.stubs(chip_id='rm_tty ttyACM3; add_tty ttyACM4 303a 0002', rc={'chip_id': 2},
                   write_mem='rm_tty ttyACM4; add_tty ttyACM3 303a 1001')
        r = self.install()
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertEqual(self.calls('esptool')[-1],
                         '--chip esp32s2 --port %s --before no_reset --after watchdog_reset --no-stub '
                         'write_mem 0x3F408128 0 0x1' % self.d4)
        self.assertIn('still in download mode', r.stdout)

    def test_manual_download_mode(self):
        self.stubs(chip_id='( sleep 1.5; add_tty ttyACM4 303a 0002 ) >/dev/null 2>&1 &',
                   write_flash='rm_tty ttyACM4; add_tty ttyACM3 303a 1001')
        r = self.install(env={'SIGLINK_WAIT_SCALE': '5'})
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertIn('did not switch', r.stdout)
        for text in ('hold the button marked 0', 'press and release the button marked RST', 'release 0'):
            self.assertIn(text, r.stdout)
        self.assertIn('--before no_reset --after hard_reset write_flash', self.calls('esptool')[-1])

    def test_manual_mode_never_comes(self):
        self.stubs()
        r = self.install()
        self.assertEqual(r.returncode, 1, r.stdout)
        self.assertIn('No ESP32-S2 in download mode', r.stdout)

    def test_rom_only_attached(self):
        self.sys = make_sysfs(self.tmp, [('ttyACM4', '303a', '0002')], name='sys-rom')
        open(self.d4, 'w').close()
        os.remove(self.d3)
        self.stubs(write_flash='rm_tty ttyACM4; add_tty ttyACM3 303a 1001')
        r = self.install()
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertEqual(len(self.calls('esptool')), 1)
        self.assertIn('already in download mode', r.stdout)

    def test_same_version_declined_no_switch(self):
        wine_stub(self.bin, self.state, before='fw 1.4 caps 0x0007 max_payload 64')
        self.stubs()
        r = self.install(stdin='n\n')
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertEqual(self.calls('esptool'), [])
        self.assertIn('ADAU1701 answers', r.stdout)


class TestFullRun(FlashBase):
    def test_plugin_then_firmware_then_next_steps(self):
        self.sysfs([('ttyACM3', '303a', '1001')])
        esptool_stub(self.bin, self.sys, self.state)
        wine_stub(self.bin, self.state)
        stub(self.bin, 'ps', 'exit 0')
        e = dict(os.environ)
        e['PATH'] = self.bin + os.pathsep + e['PATH']
        e.update({'STUB_LOG': self.log, 'SIGLINK_WAIT_SCALE': '2', 'HOME': self.home, 'SIGLINK_DEV': self.dev,
                  'SIGLINK_SYSFS': self.sys, 'WINE': os.path.join(self.bin, 'wine')})
        r = subprocess.run(['bash', os.path.join(self.pkg, 'install.sh'), '--prefix', self.prefix,
                            '--esptool', os.path.join(self.bin, 'esptool')], env=e, stdin=subprocess.DEVNULL,
                           stdout=subprocess.PIPE, stderr=subprocess.STDOUT, universal_newlines=True, timeout=60)
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertLess(r.stdout.index('Plugin ->'), r.stdout.index('Firmware 1.4'))
        self.assertIn('SigmaStudio', r.stdout.split('Firmware 1.4')[-1])
        self.assertIn('guide/wine', r.stdout)
        self.assertIn('SigLink fw', r.stdout.split('Firmware 1.4')[-1])


if __name__ == '__main__':
    unittest.main()
