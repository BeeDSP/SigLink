using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SigLink
{
    /// <summary>
    /// Serial port under Wine through plain Win32 calls (docs/04 §5). System.IO.Ports can't be
    /// used there, for two reasons found on Wine 11.0 / macOS:
    /// - Its overlapped reads set ReadInterval = ReadMultiplier = MAXDWORD ("any byte or the
    ///   timeout"). Wine doesn't special-case that: the read waits for the full buffer, forever.
    ///   A synchronous handle with a 1 ms interval timeout behaves correctly.
    /// - Open() calls SetCommState, and Wine drops DTR before RTS. With RTS still high, the
    ///   C3 USB-Serial-JTAG takes DTR=0/RTS=1 as a chip reset. Dropping RTS first avoids it.
    /// Names are host devices ("/dev/cu.usbmodem14201", opened as \\?\unix\dev\...), so no
    /// COM port has to be mapped in the Wine prefix; "COMx" works too.
    /// </summary>
    internal sealed class WineSerialIo : ISerialIo
    {
        /// <summary>USB CDC device names: macOS, Linux.</summary>
        private static readonly string[] HostPatterns = { "cu.usbmodem*", "ttyACM*" };

        private readonly SafeFileHandle _h;
        private int _readTimeoutMs = -1;

        public WineSerialIo(string name)
        {
            Name = name;
            _h = CreateFileW(Win32Path(name), GenericRead | GenericWrite, 0, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (_h.IsInvalid) throw Error("open");
            try
            {
                if (!EscapeCommFunction(_h, ClrRts)) throw Error("CLRRTS");
                var dcb = new Dcb { DCBlength = (uint)Marshal.SizeOf(typeof(Dcb)) };
                if (!GetCommState(_h, ref dcb)) throw Error("GetCommState");
                dcb.BaudRate = 115200;
                dcb.Flags = 1;                             // fBinary; DTR/RTS disabled, no flow control
                dcb.ByteSize = 8;
                dcb.Parity = 0;
                dcb.StopBits = 0;
                if (!SetCommState(_h, ref dcb)) throw Error("SetCommState");
                SetReadTimeout(300);
                DiscardInBuffer();
            }
            catch
            {
                _h.Dispose();
                throw;
            }
        }

        public string Name { get; }

        public void Write(byte[] frame)
        {
            if (!WriteFile(_h, frame, frame.Length, out var n, IntPtr.Zero)) throw Error("write");
            if (n != frame.Length) throw new TimeoutException(Name + ": write timed out");
        }

        public int Read(byte[] buf, int timeoutMs)
        {
            SetReadTimeout(timeoutMs);
            if (!ReadFile(_h, buf, buf.Length, out var n, IntPtr.Zero)) throw Error("read");
            return n;
        }

        public void DiscardInBuffer()
        {
            if (!PurgeComm(_h, PurgeRxAbort | PurgeRxClear)) throw Error("PurgeComm");
        }

        public void SetLines(bool rts, bool dtr)
        {
            if (!EscapeCommFunction(_h, rts ? SetRts : ClrRts) ||
                !EscapeCommFunction(_h, dtr ? SetDtr : ClrDtr)) throw Error("EscapeCommFunction");
        }

        public void Dispose() => _h.Dispose();

        private void SetReadTimeout(int ms)
        {
            if (ms == _readTimeoutMs) return;
            var t = new CommTimeouts { ReadInterval = 1, ReadTotalConstant = (uint)Math.Max(1, ms), WriteTotalConstant = 1000 };
            if (!SetCommTimeouts(_h, ref t)) throw Error("SetCommTimeouts");
            _readTimeoutMs = ms;
        }

        private IOException Error(string what)
        {
            var code = Marshal.GetLastWin32Error();
            return new IOException(Name + ": " + what + " failed: " + new Win32Exception(code).Message);
        }

        // ── names ──────────────────────────────────────────────────────────

        internal static bool IsHostDevice(string name) => name.StartsWith("/", StringComparison.Ordinal);

        internal static string Win32Path(string name) =>
            IsHostDevice(name) ? @"\\?\unix" + name.Replace('/', '\\') : @"\\.\" + name;

        /// <summary>USB CDC devices on the host, e.g. /dev/cu.usbmodem14201. Listing /dev opens nothing.</summary>
        public static List<string> HostPorts()
        {
            var list = HostPatterns.SelectMany(p => FindInDev(p)).ToList();
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        // GetFileAttributes fails on a tty under Wine (ERROR_INVALID_PARAMETER); FindFirstFile works.
        public static bool IsPresent(string name) =>
            IsHostDevice(name)
                ? FindInDev(name.Substring("/dev/".Length)).Any()
                : SerialPort.GetPortNames().Contains(name, StringComparer.OrdinalIgnoreCase);

        private static List<string> FindInDev(string pattern)
        {
            var list = new List<string>();
            var f = FindFirstFileW(Win32Path("/dev/" + pattern), out var d);
            if (f == InvalidHandle) return list;
            try
            {
                do list.Add("/dev/" + d.FileName); while (FindNextFileW(f, out d));
            }
            finally { FindClose(f); }
            return list;
        }

        // ── Win32 ──────────────────────────────────────────────────────────

        private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, OpenExisting = 3;
        private const uint SetRts = 3, ClrRts = 4, SetDtr = 5, ClrDtr = 6;
        private const uint PurgeRxAbort = 0x2, PurgeRxClear = 0x8;
        private static readonly IntPtr InvalidHandle = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct Dcb
        {
            public uint DCBlength, BaudRate, Flags;
            public ushort wReserved, XonLim, XoffLim;
            public byte ByteSize, Parity, StopBits;
            public sbyte XonChar, XoffChar, ErrorChar, EofChar, EvtChar;
            public ushort wReserved1;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CommTimeouts
        {
            public uint ReadInterval, ReadTotalMultiplier, ReadTotalConstant, WriteTotalMultiplier, WriteTotalConstant;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FindData
        {
            public uint Attributes;
            public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
            public uint SizeHigh, SizeLow, Reserved0, Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string FileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string AlternateFileName;
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool GetCommState(SafeFileHandle h, ref Dcb dcb);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool SetCommState(SafeFileHandle h, ref Dcb dcb);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool SetCommTimeouts(SafeFileHandle h, ref CommTimeouts t);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool EscapeCommFunction(SafeFileHandle h, uint func);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool PurgeComm(SafeFileHandle h, uint flags);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool ReadFile(SafeFileHandle h, byte[] buf, int count, out int read, IntPtr overlapped);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool WriteFile(SafeFileHandle h, byte[] buf, int count, out int written, IntPtr overlapped);

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstFileW(string pattern, out FindData data);

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool FindNextFileW(IntPtr h, out FindData data);

        [DllImport("kernel32")]
        private static extern bool FindClose(IntPtr h);
    }
}
