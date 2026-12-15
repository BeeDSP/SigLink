using System;
using System.Threading.Tasks;

namespace SigLink
{
    /// <summary>
    /// L2 status codes (docs/02-link-protocol.md §5), plus host-side codes (0xF0+)
    /// that never travel on the wire.
    /// </summary>
    public enum LinkStatus : byte
    {
        Ok            = 0x00,
        UnknownCmd    = 0x01,
        BadLen        = 0x02,
        I2cNack       = 0x10,
        I2cTimeout    = 0x11,
        I2cBus        = 0x12,

        // host-side only
        LinkTimeout   = 0xF0,   // no matching response in time (after the retry, docs/02 §6)
        NotConnected  = 0xF1,   // no bridge found / port lost
        BadResponse   = 0xF2,   // response with the wrong shape (e.g. READ data length)
    }

    /// <summary>
    /// The L2 primitives (docs/02 §4). One call = one request/response round trip
    /// (+ the single retry of docs/02 §6). Only valid inside a job passed to
    /// <see cref="ILinkTransport.Run{T}"/>, i.e. on the transport worker thread.
    /// </summary>
    public interface ILinkOps
    {
        /// <summary>min(plugin, device) MAX_PAYLOAD from HELLO.</summary>
        int MaxPayload { get; }

        /// <summary>HELLO caps of the connected firmware (0 for fw 1.0).</summary>
        ushort Caps { get; }

        /// <summary>L2 WRITE: one I2C write transaction of data[offset..offset+count) at 16-bit subaddress addr.</summary>
        LinkStatus Write(byte dev, ushort addr, byte[] data, int offset, int count);

        /// <summary>L2 READ: one I2C repeated-start read of n bytes. Raw bytes, no masking.</summary>
        LinkStatus Read(byte dev, ushort addr, int n, out byte[] data);

        /// <summary>
        /// One quiet READ of 1 byte at subaddress 0: no retry, no HELLO check, no log. For ACK
        /// polling a device that NACKs while busy (EEPROM write cycle).
        /// </summary>
        LinkStatus Poll(byte dev);

        /// <summary>Extension CMD 0x03: pulse the DSP /RESET line (only when Caps has CapDspReset).</summary>
        LinkStatus DspReset();

        /// <summary>
        /// Extension CMD 0x04: drive the self-boot EEPROM WP pin (only when Caps has CapEepromWp).
        /// protect=false makes the EEPROM writable; the firmware re-protects it by itself after
        /// ~2 s without any request. pinLevel = WP level read back by the firmware (1 = protected).
        /// </summary>
        LinkStatus SetEepromWriteProtect(bool protect, out int pinLevel);
    }

    /// <summary>
    /// Owns the COM port, device detection (docs/02 §7) and the single worker thread +
    /// FIFO that serialises every L2 op (docs/01 §7).
    /// </summary>
    public interface ILinkTransport : IDisposable
    {
        /// <summary>(connected, display name e.g. "SigLink fw 1.1 (COM5)"). Raised on a background thread.</summary>
        event Action<bool, string> ConnectionChanged;

        bool IsConnected { get; }

        /// <summary>Display name of the connected bridge, or null.</summary>
        string DeviceName { get; }

        /// <summary>Start scanning for the bridge.</summary>
        void Start();

        /// <summary>Re-check the link now (connected) or rescan without back-off (disconnected).</summary>
        void CheckNow();

        /// <summary>
        /// Queue a job on the worker. The task completes on a thread-pool thread, never on the
        /// worker, so continuations may call Run again. Faults with <see cref="LinkLostException"/>
        /// when not connected or when the port is lost.
        /// </summary>
        Task<T> Run<T>(Func<ILinkOps, T> job);
    }

    public sealed class LinkLostException : Exception
    {
        public LinkLostException(string message) : base(message) { }
    }
}
