using System;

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
    }

    /// <summary>
    /// The L2 primitives the plugin needs (docs/02-link-protocol.md §4): one call = one
    /// request/response round trip, strictly one in flight. Implementations own device
    /// detection (§7), framing, CRC, timeouts and the single retry (§6).
    /// </summary>
    public interface ILinkTransport : IDisposable
    {
        /// <summary>(connected, display name e.g. "SigLink fw 1.0 (COM5)"). Raised on a background thread.</summary>
        event Action<bool, string> ConnectionChanged;

        bool IsConnected { get; }

        /// <summary>Start scanning for the bridge (docs/02 §7).</summary>
        void Start();

        /// <summary>L2 WRITE: one I2C write transaction of <paramref name="data"/> at 16-bit subaddress <paramref name="addr"/>.</summary>
        LinkStatus Write(byte dev, ushort addr, byte[] data);

        /// <summary>L2 READ: one I2C repeated-start read of <paramref name="n"/> bytes. Raw bytes, no masking.</summary>
        LinkStatus Read(byte dev, ushort addr, int n, out byte[] data);
    }

    /// <summary>
    /// Placeholder until the serial transport exists: never connected.
    /// TODO: replace with SerialLinkTransport (docs/01 §7, docs/02 §1–§8).
    /// </summary>
    internal sealed class NullLinkTransport : ILinkTransport
    {
        public event Action<bool, string> ConnectionChanged { add { } remove { } }
        public bool IsConnected => false;
        public void Start() { Log.Info("transport: NullLinkTransport (no bridge support yet)"); }
        public LinkStatus Write(byte dev, ushort addr, byte[] data) => LinkStatus.NotConnected;
        public LinkStatus Read(byte dev, ushort addr, int n, out byte[] data) { data = null; return LinkStatus.NotConnected; }
        public void Dispose() { }
    }
}
