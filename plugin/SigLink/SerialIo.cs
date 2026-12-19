using System;
using System.IO.Ports;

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
}
