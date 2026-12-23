using System;
using System.IO.Ports;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SigLink
{
    /// <summary>
    /// The byte pipe SerialLinkTransport talks through: System.IO.Ports on Windows,
    /// WineSerialIo under Wine (docs/04 §5). Used by the transport worker thread only.
    /// </summary>
    internal interface ISerialIo : IDisposable
    {
        string Name { get; }
        void Write(byte[] frame);
        /// <summary>Read what arrives within timeoutMs into buf. 0 = timeout.</summary>
        int Read(byte[] buf, int timeoutMs);
        void DiscardInBuffer();
        void SetLines(bool rts, bool dtr);
    }

    internal sealed class DotNetSerialIo : ISerialIo
    {
        private readonly SerialPort _p;

        public DotNetSerialIo(string name, int readTimeoutMs)
        {
            _p = new SerialPort(name, 115200)
            {
                // docs/02 §1: DTR/RTS held off BEFORE Open(), or the C3 may reset.
                DtrEnable = false,
                RtsEnable = false,
                Handshake = Handshake.None,
                ReadTimeout = readTimeoutMs,
                WriteTimeout = 1000,
                ReadBufferSize = 65536,
                WriteBufferSize = 65536,
            };
            ComPortLines.ClearBeforeOpen(name);
            _p.Open();
        }

        public string Name => _p.PortName;

        public void Write(byte[] frame) => _p.Write(frame, 0, frame.Length);

        public int Read(byte[] buf, int timeoutMs)
        {
            _p.ReadTimeout = timeoutMs;
            try { return _p.Read(buf, 0, buf.Length); }
            catch (TimeoutException) { return 0; }
        }

        public void DiscardInBuffer() => _p.DiscardInBuffer();

        public void SetLines(bool rts, bool dtr)
        {
            // usbser.sys only sends SET_CONTROL_LINE_STATE when DTR is (re)written,
            // so rewrite DTR after each RTS change, like esptool does.
            _p.RtsEnable = rts;
            _p.DtrEnable = dtr;
        }

        public void Dispose() => _p.Close();
    }

    /// <summary>
    /// Clears DTR and RTS in one SetCommState before SerialPort.Open() (docs/05). Windows leaves
    /// RTS=1/DTR=0 on a freshly plugged CDC port, and Open() then writes DTR and RTS one after the
    /// other: ESP32-S2 firmware up to 1.4 takes that as a reset pulse and reboots on every open.
    /// </summary>
    internal static class ComPortLines
    {
        private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, OpenExisting = 3;
        private const uint DtrMask = 3u << 4, RtsMask = 3u << 12;    // DCB fDtrControl, fRtsControl

        /// <summary>Best effort: on any failure the port is left as is and Open() reports the error.</summary>
        public static void ClearBeforeOpen(string name)
        {
            using (var h = CreateFileW(@"\\.\" + name, GenericRead | GenericWrite, 0, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return;
                var d = new Dcb { DCBlength = (uint)Marshal.SizeOf(typeof(Dcb)) };
                if (!GetCommState(h, ref d) || (d.Flags & RtsMask) == 0) return;
                d.Flags = LinesOff(d.Flags);
                SetCommState(h, ref d);
            }
        }

        internal static uint LinesOff(uint dcbFlags) => dcbFlags & ~(DtrMask | RtsMask);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Dcb
        {
            public uint DCBlength, BaudRate, Flags;
            public ushort wReserved, XonLim, XoffLim;
            public byte ByteSize, Parity, StopBits;
            public sbyte XonChar, XoffChar, ErrorChar, EofChar, EvtChar;
            public ushort wReserved1;
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool GetCommState(SafeFileHandle h, ref Dcb dcb);

        [DllImport("kernel32", SetLastError = true)]
        private static extern bool SetCommState(SafeFileHandle h, ref Dcb dcb);
    }
}
