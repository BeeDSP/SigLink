"""Shared helpers for the install.sh tests: fake package, fake Wine prefix, command stubs."""
import json
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
REL = os.path.dirname(HERE)
REPO = os.path.dirname(REL)
PKG_TEMPLATE = os.path.join(REL, 'package')
sys.path.insert(0, REL)

import build_site  # noqa: E402

SS_VERSION = '4.7'
DEFAULT_ADDINS = ('<?xml version="1.0" encoding="utf-8"?>\n<addins>\n'
                  '  <addin name="Other.dll" path="C:\\Other" Enabled="True" />\n</addins>\n')

FILL = {
    'RELEASE': '9.9.9',
    'SITE_URL': 'https://siglink.test',
    'ESPTOOL_VERSION': 'v4.14.0',
    'ESPTOOL_BASE_URL': 'https://example.invalid/releases/download/v9.9.9',
    'ESPTOOL_SHA256_MACOS_ARM64': 'a' * 64,
    'ESPTOOL_SHA256_MACOS_AMD64': 'b' * 64,
    'ESPTOOL_SHA256_LINUX_AMD64': 'c' * 64,
    'ESPTOOL_SHA256_LINUX_AARCH64': 'd' * 64,
}


def write_bytes(path, data):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, 'wb') as f:
        f.write(data)


def make_package(tmp, chip, dirname='SigLink-9.9.9-%s', fill=None):
    """Filled install.sh + uninstall.sh + manifest + dummy payload. Returns the package dir."""
    pkg = os.path.join(tmp, dirname % chip if '%s' in dirname else dirname)
    for name in ('install.sh', 'uninstall.sh'):
        with open(os.path.join(PKG_TEMPLATE, name), encoding='ascii', newline='') as f:
            text = f.read()
        data = build_site.fill_at(text, dict(FILL, **(fill or {}))).encode('ascii')
        write_bytes(os.path.join(pkg, name), data)
        os.chmod(os.path.join(pkg, name), 0o755)
    fw = 'siglink-%s-fw1.4.bin' % chip
    manifest = {'release': '9.9.9', 'chip': chip, 'board': 'Test board', 'pluginVersion': '1.2.3',
                'firmwareVersion': '1.4', 'firmwareFile': fw, 'esptoolVersion': 'v4.14.0',
                'sigmaStudioVersion': SS_VERSION}
    write_bytes(os.path.join(pkg, 'manifest.json'), (json.dumps(manifest, indent=2) + '\n').encode())
    write_bytes(os.path.join(pkg, 'plugin', 'SigLink.dll'), b'MZ-dummy-plugin')
    write_bytes(os.path.join(pkg, 'firmware', fw), b'\xe9firmware')
    write_bytes(os.path.join(pkg, 'tools', 'siglinkcli', 'SigLinkCli.exe'), b'MZ-dummy-cli')
    return pkg


def ss_dir(prefix, user):
    return os.path.join(prefix, 'drive_c', 'users', user, 'AppData', 'Roaming',
                        'Analog Devices', 'SigmaStudio ' + SS_VERSION)


def make_prefix(tmp, user='me', addins=DEFAULT_ADDINS, sigmastudio=True, name='prefix'):
    """Fake Wine prefix. addins is str or bytes (written as is), or None for no addins.xml."""
    prefix = os.path.join(tmp, name)
    os.makedirs(os.path.join(prefix, 'drive_c', 'users', 'Public'), exist_ok=True)
    os.makedirs(os.path.join(prefix, 'drive_c', 'users', user), exist_ok=True)
    if sigmastudio:
        write_bytes(os.path.join(prefix, 'drive_c', 'Program Files', 'Analog Devices',
                                 'SigmaStudio ' + SS_VERSION, 'SStudio.exe'), b'MZ')
    if addins is not None:
        data = addins if isinstance(addins, bytes) else addins.encode('utf-8')
        write_bytes(os.path.join(ss_dir(prefix, user), 'addins.xml'), data)
    return prefix


def make_sysfs(tmp, ports=(), name='sys'):
    """Fake Linux sysfs: class/tty/<tty>/device -> USB interface dir; idVendor/idProduct in its parent
    (the USB device dir), like the real tree. ports = [(tty name, vid, pid), ...]. Returns the root."""
    root = os.path.join(tmp, name)
    os.makedirs(os.path.join(root, 'class', 'tty'), exist_ok=True)
    for i, (tty, vid, pid) in enumerate(ports):
        usbdev = os.path.join(root, 'devices', 'pci0', 'usb3', '3-%d' % (i + 1))
        iface = os.path.join(usbdev, '3-%d:1.0' % (i + 1))
        os.makedirs(iface, exist_ok=True)
        write_bytes(os.path.join(usbdev, 'idVendor'), (vid + '\n').encode())
        write_bytes(os.path.join(usbdev, 'idProduct'), (pid + '\n').encode())
        ttydir = os.path.join(root, 'class', 'tty', tty)
        os.makedirs(ttydir, exist_ok=True)
        os.symlink(os.path.relpath(iface, ttydir), os.path.join(ttydir, 'device'))
    return root


def stub(bindir, name, script=''):
    """Executable stub `name` in bindir: logs 'name argv...' to $STUB_LOG, then runs script (bash)."""
    os.makedirs(bindir, exist_ok=True)
    path = os.path.join(bindir, name)
    body = ('#!/bin/bash\nprintf "%%s\\n" "%s $*" >> "${STUB_LOG:-/dev/null}"\n%s\n' % (name, script))
    with open(path, 'w') as f:
        f.write(body)
    os.chmod(path, 0o755)
    return path


def snapshot(root):
    """{relative path: bytes or None for dirs} of a tree, to assert nothing changed."""
    out = {}
    for d, dirs, files in os.walk(root):
        for n in dirs:
            out[os.path.relpath(os.path.join(d, n), root)] = None
        for n in files:
            with open(os.path.join(d, n), 'rb') as f:
                out[os.path.relpath(os.path.join(d, n), root)] = f.read()
    return out


def run_script(script, args, bindir=None, env=None, cwd=None, stdin=subprocess.DEVNULL):
    """Run `bash script args` with stubs first in PATH. Returns CompletedProcess (text, stderr merged)."""
    e = dict(os.environ)
    if bindir:
        e['PATH'] = bindir + os.pathsep + e['PATH']
    e.update(env or {})
    return subprocess.run(['bash', script] + list(args), env=e, cwd=cwd, stdin=stdin,
                          stdout=subprocess.PIPE, stderr=subprocess.STDOUT, universal_newlines=True,
                          timeout=60)
