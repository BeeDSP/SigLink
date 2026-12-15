using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Analog.BaseLib.Channel;
using Analog.BaseLib.IC;

namespace SigLink
{
    /// <summary>
    /// The HW driver SigmaStudio creates for an ADAU1701 wired to a SigLink channel
    /// (docs/01 §5). Only the 4 overloads SigmaStudio actually calls are implemented (D9);
    /// Read(Package[]) is logged as UNSUPPORTED.
    /// </summary>
    [PCprotocol(SigLinkChannel.Protocol)]
    [PartProtocol("I2C")]
    [PartNumber(SigLinkChannel.DriverPartNumber)]
    public class SigLinkDriver : BaseHWdriver, IAsyncRead
    {
        /// <summary>Default ADAU1701 7-bit I2C address (ADDR0 = ADDR1 = 0), docs/03 §1.</summary>
        public const byte DefaultDev = 0x34;

        private volatile ILinkTransport _transport;
        private AsyncReadHandler _asyncRead;
        private readonly object _cbLock = new object();
        private int _dev = -1;

        /// <summary>Last download + live param changes, for "Write Program" (self-boot EEPROM).</summary>
        internal readonly DownloadCapture Capture = new DownloadCapture();

        public SigLinkDriver() { }   // SigmaStudio uses the parameterless ctor

        internal void Attach(ILinkTransport transport)
        {
            _transport = transport;
            Log.Info("driver: transport " + (transport == null ? "detached" : "attached"));
        }

        public override bool DoCommunicationInit() => true;

        /// <summary>
        /// 7-bit I2C address. SigmaStudio's IC block may hold the 8-bit form (0x68..0x6E)
        /// or the 7-bit one; anything else falls back to 0x34.
        /// </summary>
        private byte Dev
        {
            get
            {
                if (_dev >= 0) return (byte)_dev;
                int ca = 0;
                try { ca = ChipAddress; } catch { }
                int dev = ca >= 0x68 && ca <= 0x6F ? ca >> 1
                        : ca >= 0x34 && ca <= 0x37 ? ca
                        : DefaultDev;
                _dev = dev;
                Log.Info(string.Format("driver: ChipAddress=0x{0:X2} -> I2C dev 0x{1:X2}", ca, dev));
                return (byte)dev;
            }
        }

        internal byte I2cDev => Dev;

        private static WriteItem Item(Package p) => new WriteItem(p.address, p.values, p.mode, p.parameterName);

        // Generous guard: the worker's own per-op timeouts always end a job first.
        private static int SyncTimeoutMs(IEnumerable<Package> packs)
            => 3000 + packs.Sum(p => 1500 + (p?.values?.Length ?? 0) / 10);

        private bool RunSync(string what, Func<ILinkOps, bool> job, int timeoutMs)
        {
            var t = _transport;
            if (t == null || !t.IsConnected)
            {
                Log.Info(what + ": not connected");
                return false;
            }
            var task = t.Run(job);
            try
            {
                if (!task.Wait(timeoutMs))
                {
                    Log.Info(what + ": timed out after " + timeoutMs + " ms");
                    return false;
                }
                if (!task.Result) Log.Info(what + ": failed");
                return task.Result;
            }
            catch (AggregateException e)
            {
                Log.Info(what + ": " + e.InnerException?.Message);
                return false;
            }
        }

        // ── docs/01 §6.1: one pack (Link-Compile-Download) ─────────────────
        public override bool Write(Package pack)
        {
            Log.FirstSeen("Write(Package)", pack);
            if (pack == null) return false;
            var dev = Dev;
            var items = new[] { Item(pack) };
            bool ok = RunSync("Write(Package) '" + pack.parameterName + "'",
                ops => Adau1701.WriteItems(ops, dev, items), SyncTimeoutMs(new[] { pack }));
            if (ok)
            {
                Capture.OnWrite(pack.parameterName, pack.address, pack.values, pack.mode);
                if (pack.parameterName == "Program Data") TransportHub.SetDspOwner(this);   // this project is now in the DSP
            }
            return ok;
        }

        // ── docs/01 §6.2: list (live tuning, safeload groups ≤ 5, keep order) ──
        public override bool Write(Package[] packs)
        {
            Log.FirstSeen("Write(Package[])", packs);
            if (packs == null || packs.Length == 0) return true;
            var dev = Dev;
            var items = packs.Where(p => p != null).Select(Item).ToList();
            bool ok = RunSync("Write(Package[]) n=" + packs.Length,
                ops => Adau1701.WriteItems(ops, dev, items), SyncTimeoutMs(packs));
            if (ok) foreach (var it in items) Capture.OnWrite(it.Name, it.Address, it.Values, it.Mode);
            return ok;
        }

        // ── docs/01 §6.3: read, async-callback model ──────────────────────
        public override PackageReturn Read(Package pack)
        {
            Log.FirstSeen("Read(Package)", pack);
            var t = _transport;
            int n = pack?.values?.Length ?? 0;
            if (t == null || !t.IsConnected || n == 0)
            {
                if (n == 0 && pack != null) Log.Info("Read(Package): no length (values empty)");
                DispatchRead(null, null);
                return new PackageReturn();
            }

            var dev = Dev;
            uint addr = pack.address;
            t.Run(ops =>
            {
                var b = Adau1701.ReadSplit(ops, dev, addr, n);
                Adau1701.Mask28(addr, b);
                return b;
            }).ContinueWith(task =>
            {
                // Thread pool, not the worker (docs/01 §6.3): the handler may call Write/ReadWrite.
                if (task.Status != TaskStatus.RanToCompletion || task.Result == null)
                {
                    Log.Info("Read(Package) '" + pack.parameterName + "' failed: " + task.Exception?.InnerException?.Message);
                    DispatchRead(null, null);
                    return;
                }
                PackageReturn ret;
                try { ret = Fill(pack, task.Result); }
                catch (Exception e)
                {
                    Log.Info("Read(Package): fill failed " + e.Message);
                    DispatchRead(null, null);
                    return;
                }
                DispatchRead(pack, ret);
            }, TaskScheduler.Default);

            return new PackageReturn();
        }

        private static PackageReturn Fill(Package pack, byte[] bytes)
        {
            var ret = new PackageReturn { Name = pack.parameterName, ReadAddress = pack.address };
            pack.status = ComStatus.Sent;
            if (pack is FixInt32Package f)
            {
                f.Values = bytes;
                ret.ReturnData = new double[] { f.TruncatedValue };
            }
            else
            {
                pack.values = bytes;
                ret.ReturnData = bytes;
                ret.ReturnBytes = bytes;
            }
            return ret;
        }

        // ── docs/01 §6.4: readback (write capture address, then read) ──────
        // SigmaStudio 4.7 (Q2, verified): 2 packs per Readback cell, [0] write 2 B capture setting
        // to 0x081A, [1] FixInt32Package read 3 B at 0x081A; both mode = -1, readwrite = true.
        // The cell only updates through the IAsyncRead callback (not the return value), so every
        // read pack is reported via DispatchRead, and a failure via DispatchRead(null, null) so
        // SigmaStudio never waits forever.
        public override PackageReturn ReadWrite(Package[] packs)
        {
            Log.FirstSeen("ReadWrite(Package[])", packs);
            if (packs == null || packs.Length == 0) return null;

            var dev = Dev;
            // Snapshot what the worker needs; results are applied on this thread afterwards.
            var ops_ = packs.Select(p => new { Read = p.read, Item = Item(p), N = p.values?.Length ?? 0 }).ToArray();
            var results = new byte[packs.Length][];
            bool ok = RunSync("ReadWrite n=" + packs.Length, ops =>
            {
                for (int i = 0; i < ops_.Length; i++)
                {
                    var o = ops_[i];
                    if (!o.Read)
                    {
                        if (!Adau1701.WriteItems(ops, dev, new[] { o.Item })) return false;
                    }
                    else
                    {
                        var b = Adau1701.ReadSplit(ops, dev, o.Item.Address, o.N);
                        if (b == null) return false;
                        Adau1701.Mask28(o.Item.Address, b);
                        results[i] = b;
                    }
                }
                return true;
            }, SyncTimeoutMs(packs));
            if (!ok)
            {
                DispatchRead(null, null);
                return null;
            }

            PackageReturn last = null;
            for (int j = 0; j < packs.Length; j++)
            {
                if (results[j] == null) continue;
                try
                {
                    last = Fill(packs[j], results[j]);
                }
                catch (Exception e)
                {
                    Log.Info("ReadWrite: fill failed " + e.Message);
                    DispatchRead(null, null);
                    return null;
                }
                if (Log.Verbose)
                    Log.Info("ReadWrite '" + packs[j].parameterName + "' -> " + BitConverter.ToString(results[j]) +
                             (last.ReturnData is double[] d ? " = " + d[0].ToString("G6") : ""));
                DispatchRead(packs[j], last);
            }
            return last;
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

        // Always called from the thread pool, never from the transport worker (docs/01 §6.3).
        private void DispatchRead(Package pack, PackageReturn ret)
        {
            AsyncReadHandler h;
            lock (_cbLock) h = _asyncRead;
            if (h == null) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { h(null, new AsyncReadArgs(pack, ret)); }
                catch (Exception e) { Log.Info("async read handler threw " + e.GetType().Name + ": " + e.Message); }
            });
        }
    }
}
