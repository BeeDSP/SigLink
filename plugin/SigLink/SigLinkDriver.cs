using System;
using System.Threading;
using Analog.BaseLib.Channel;

namespace SigLink
{
    /// <summary>
    /// The HW driver SigmaStudio creates for an ADAU1701 wired to a SigLink channel
    /// (docs/01 §5). Only the 4 overloads SigmaStudio actually calls are implemented;
    /// everything else is logged as UNSUPPORTED.
    ///
    /// TEMPLATE STATE: the Package → L2 mapping (docs/01 §6) is not written yet.
    /// With <see cref="ProbeWhenDisconnected"/> on, the driver only logs what
    /// SigmaStudio sends and reports success. This is a probe for open questions
    /// Q2/Q3/Q5/Q6 before the bridge exists.
    /// </summary>
    [PCprotocol(SigLinkChannel.Protocol)]
    [PartProtocol("I2C")]
    [PartNumber(SigLinkChannel.DriverPartNumber)]
    public class SigLinkDriver : BaseHWdriver, IAsyncRead
    {
        /// <summary>
        /// true: when no bridge is connected, log every Package and pretend writes succeeded
        /// (so a whole Link-Compile-Download runs and gets logged). Set false once
        /// SerialLinkTransport exists, so SigmaStudio sees real failures.
        /// </summary>
        public static bool ProbeWhenDisconnected = true;

        /// <summary>Default ADAU1701 7-bit I2C address (ADDR0 = ADDR1 = 0), docs/03 §1.</summary>
        public const byte DefaultDev = 0x34;

        private volatile ILinkTransport _transport;
        private AsyncReadHandler _asyncRead;
        private readonly object _cbLock = new object();

        public SigLinkDriver() { }   // SigmaStudio uses the parameterless ctor

        internal void Attach(ILinkTransport transport)
        {
            _transport = transport;
            Log.Info("driver: transport " + (transport == null ? "detached" : "attached"));
        }

        public override bool DoCommunicationInit() => true;

        // ── docs/01 §6.1: one pack (Link-Compile-Download) ─────────────────
        public override bool Write(Package pack)
        {
            Log.FirstSeen("Write(Package)", pack);
            var t = _transport;
            if (t == null || !t.IsConnected) return ProbeWhenDisconnected;

            // TODO docs/01 §6.1: mode == 1 → Safeload([pack]) (§6.5), else WriteSplit (§6.6).
            return false;
        }

        // ── docs/01 §6.2: list (live tuning, safeload groups ≤ 5, keep order) ──
        public override bool Write(Package[] packs)
        {
            Log.FirstSeen("Write(Package[])", packs);
            var t = _transport;
            if (t == null || !t.IsConnected) return ProbeWhenDisconnected;

            // TODO docs/01 §6.2
            return false;
        }

        // ── docs/01 §6.3: read, async-callback model ──────────────────────
        public override PackageReturn Read(Package pack)
        {
            Log.FirstSeen("Read(Package)", pack);
            var t = _transport;
            if (t == null || !t.IsConnected)
            {
                DispatchReadFailed();
                return new PackageReturn();
            }

            // TODO docs/01 §6.3: queue ReadSplit + Mask28 on the transport worker,
            // then DispatchRead(pack, ret) via the ThreadPool.
            DispatchReadFailed();
            return new PackageReturn();
        }

        // ── docs/01 §6.4: readback (write capture address, then read) ──────
        public override PackageReturn ReadWrite(Package[] packs)
        {
            Log.FirstSeen("ReadWrite(Package[])", packs);
            var t = _transport;
            if (t == null || !t.IsConnected) return null;

            // TODO docs/01 §6.4: run packs in order, build PackageReturn (shape: Q2).
            return null;
        }

        // ── not used by SigmaStudio (docs/01 §5, README D9) ───────────────
        public override PackageReturn Read(Package[] packs)
        {
            Log.Info("UNSUPPORTED Read(Package[]) n=" + (packs?.Length ?? 0));
            Log.FirstSeen("Read(Package[])", packs);
            return null;
        }

        // ── IAsyncRead ────────────────────────────────────────────────────
        public void RegisterAsyncReadCallback(AsyncReadHandler handler)
        {
            lock (_cbLock) _asyncRead += handler;
            Log.Info("driver: async read callback registered");
        }

        // Callbacks go through the ThreadPool, never on the transport worker:
        // a handler that calls Write/ReadWrite would otherwise deadlock (docs/01 §6.3).
        private void DispatchRead(Package pack, PackageReturn ret)
        {
            AsyncReadHandler h;
            lock (_cbLock) h = _asyncRead;
            if (h != null) ThreadPool.QueueUserWorkItem(_ => h(null, new AsyncReadArgs(pack, ret)));
        }

        private void DispatchReadFailed()
        {
            AsyncReadHandler h;
            lock (_cbLock) h = _asyncRead;
            if (h != null) ThreadPool.QueueUserWorkItem(_ => h(null, new AsyncReadArgs(null, null)));
        }
    }
}
