using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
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
    /// COM port has to be mapped in the Wine prefix; "COMx" works too. /dev itself is never
    /// opened through Wine (docs/04 §9).
    /// </summary>
    internal sealed class WineSerialIo : ISerialIo
    {
        /// <summary>USB CDC device names: macOS, Linux.</summary>
        private static readonly string[] HostPatterns = { "cu.usbmodem*", "ttyACM*" };
        private const string HostShell = @"\\?\unix\bin\sh";
        private const int ListTimeoutMs = 2000;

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

        /// <summary>
        /// USB CDC devices on the host, e.g. /dev/cu.usbmodem14201, listed by the host's /bin/sh.
        /// Opening /dev through Wine can crash wineserver on macOS (docs/04 §9). Wine runs a
        /// non-PE image as a plain Unix process but hands back no process handle, so the list
        /// comes back through a temp file. Empty on any failure (logged once).
        /// </summary>
        public static List<string> HostPorts()
        {
            var dosOut = Path.Combine(Path.GetTempPath(), "siglink-ports-" + Process.GetCurrentProcess().Id);
            var unixOut = UnixPath(dosOut);
            if (unixOut == null)
            {
                Log.Once("wine-list-path", "transport: no host path for " + dosOut + ", can't list ports");
                return new List<string>();
            }
            TryDelete(dosOut);
            var si = new StartupInfo { cb = Marshal.SizeOf(typeof(StartupInfo)) };
            if (!CreateProcessW(HostShell, ListCommand(unixOut), IntPtr.Zero, IntPtr.Zero, false, 0,
                                IntPtr.Zero, null, ref si, out var pi))
            {
                Log.Once("wine-list-spawn", "transport: can't run " + HostShell + ": " +
                         new Win32Exception(Marshal.GetLastWin32Error()).Message);
                return new List<string>();
            }
            if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);

            var sw = Stopwatch.StartNew();
            while (!File.Exists(dosOut))
            {
                if (sw.ElapsedMilliseconds > ListTimeoutMs)
                {
                    Log.Once("wine-list-timeout", "transport: host port list timed out (" + ListTimeoutMs + " ms)");
                    return new List<string>();
                }
                Thread.Sleep(5);
            }
            string text;
            try { text = File.ReadAllText(dosOut); }
            catch (IOException) { return new List<string>(); }
            finally { TryDelete(dosOut); }
            return ParsePorts(text);
        }

        /// <summary>sh command line: list the patterns into unixOut, written whole (tmp + mv).</summary>
        internal static string ListCommand(string unixOut) =>
            "sh -c \"ls -d " + string.Join(" ", HostPatterns.Select(p => "/dev/" + p)) +
            " > " + ShQuote(unixOut + ".tmp") + " 2>/dev/null; mv " + ShQuote(unixOut + ".tmp") +
            " " + ShQuote(unixOut) + "\"";

        internal static List<string> ParsePorts(string text)
        {
            var list = text.Split('\n').Select(l => l.Trim())
                           .Where(l => l.StartsWith("/dev/", StringComparison.Ordinal))
                           .Distinct().ToList();
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        private static string ShQuote(string s) => "'" + s.Replace("'", @"'\''") + "'";

        // Not FindFirstFile: it opens /dev (docs/04 §9). GetFileAttributes on a tty fails under
        // Wine with ERROR_INVALID_PARAMETER; only "not found" means the device is gone.
        public static bool IsPresent(string name)
        {
            if (!IsHostDevice(name))
                return SerialPort.GetPortNames().Contains(name, StringComparer.OrdinalIgnoreCase);
            var attrs = GetFileAttributesW(Win32Path(name));
            return IsPresent(attrs, Marshal.GetLastWin32Error());
        }

        internal static bool IsPresent(uint attrs, int error) =>
            attrs != InvalidAttributes || (error != ErrorFileNotFound && error != ErrorPathNotFound);

        /// <summary>Host path of a Windows path (UTF-8 from Wine), or null.</summary>
        private static string UnixPath(string dosPath)
        {
            var p = wine_get_unix_file_name(dosPath);
            if (p == IntPtr.Zero) return null;
            try
            {
                int n = 0;
                while (Marshal.ReadByte(p, n) != 0) n++;
                var bytes = new byte[n];
                Marshal.Copy(p, bytes, 0, n);
                return Encoding.UTF8.GetString(bytes);
            }
            finally { HeapFree(GetProcessHeap(), 0, p); }
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // ── Win32 ──────────────────────────────────────────────────────────

        private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, OpenExisting = 3;
        private const uint SetRts = 3, ClrRts = 4, SetDtr = 5, ClrDtr = 6;
        private const uint PurgeRxAbort = 0x2, PurgeRxClear = 0x8;
        private const uint InvalidAttributes = 0xFFFFFFFF;
        private const int ErrorFileNotFound = 2, ErrorPathNotFound = 3;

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
        private struct StartupInfo
        {
            public int cb;
            public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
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
        private static extern uint GetFileAttributesW(string name);

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(string app, string cmdLine, IntPtr processAttrs, IntPtr threadAttrs,
            bool inherit, uint flags, IntPtr env, string dir, ref StartupInfo si, out ProcessInformation pi);

        [DllImport("kernel32")]
        private static extern bool CloseHandle(IntPtr h);

        /// <summary>Wine-only export; the result is allocated on the process heap.</summary>
        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        private static extern IntPtr wine_get_unix_file_name(string dosPath);

        [DllImport("kernel32")]
        private static extern IntPtr GetProcessHeap();

        [DllImport("kernel32")]
        private static extern bool HeapFree(IntPtr heap, uint flags, IntPtr mem);
    }
}
