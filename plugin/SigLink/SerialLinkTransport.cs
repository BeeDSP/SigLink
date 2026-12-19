using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SigLink
{
    /// <summary>
    /// L2 over the ESP32-C3 USB-Serial-JTAG COM port (docs/02, docs/01 §7).
    /// One worker thread owns the port: it scans for the bridge while disconnected and
    /// runs queued jobs strictly in FIFO order while connected (one request in flight).
    /// </summary>
    public sealed class SerialLinkTransport : ILinkTransport, ILinkOps
    {
        private const int HelloTimeoutMs = 300;
        private const int ScanIntervalMs = 1000;
        private const int MaxBackoffSeconds = 30;
        private const string UsbId = "VID_303A&PID_1001";

        private readonly string _fixedPort;                 // null = auto-detect (docs/02 §7)
        private readonly BlockingCollection<Action> _jobs = new BlockingCollection<Action>();
        private readonly Dictionary<string, Backoff> _backoff = new Dictionary<string, Backoff>(StringComparer.OrdinalIgnoreCase);
        private readonly FrameParser _parser = new FrameParser();
        private readonly byte[] _rx = new byte[16384];

        private Thread _thread;
        private volatile bool _stopping;
        private volatile bool _connected;
        private volatile string _deviceName;
        private ISerialIo _port;
        private byte _seq;
        private int _maxPayload = LinkProto.MaxPayload;
        private ushort _caps;

        private struct Backoff { public DateTime Next; public int Fails; }

        /// <param name="fixedPort">Use only this COM port (tools/tests). null = scan by VID/PID.</param>
        public SerialLinkTransport(string fixedPort = null)
        {
            _fixedPort = fixedPort;
        }

        public event Action<bool, string> ConnectionChanged;

        public bool IsConnected => _connected;
        public string DeviceName => _connected ? _deviceName : null;
        public int MaxPayload => _maxPayload;
        public ushort Caps => _caps;
        /// <summary>Raw firmware version from HELLO (major in the high byte, minor in the low byte).</summary>
        public ushort FirmwareVersion { get; private set; }

        public void Start()
        {
            if (_thread != null) return;
            _thread = new Thread(WorkerLoop) { IsBackground = true, Name = "SigLink transport" };
            _thread.Start();
            Log.Info("transport: started (" + (_fixedPort ?? "auto-detect " + UsbId) + ")");
        }

        public Task<T> Run<T>(Func<ILinkOps, T> job)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_connected || _stopping)
            {
                tcs.SetException(new LinkLostException("SigLink bridge not connected"));
                return tcs.Task;
            }
            try
            {
                _jobs.Add(() =>
                {
                    try { tcs.TrySetResult(job(this)); }
                    catch (Exception e) { tcs.TrySetException(e); }
                });
            }
            catch (InvalidOperationException)       // disposed
            {
                tcs.TrySetException(new LinkLostException("SigLink transport closed"));
            }
            return tcs.Task;
        }

        public void Dispose()
        {
            if (_stopping) return;
            _stopping = true;
            _jobs.CompleteAdding();
            var t = _thread;
            if (t != null && t != Thread.CurrentThread) t.Join(2000);
            ClosePort();
            Log.Info("transport: disposed");
        }

        // ── worker ─────────────────────────────────────────────────────────

        private void WorkerLoop()
        {
            while (!_stopping)
            {
                try
                {
                    if (!_connected)
                    {
                        TryConnect();
                        if (!_connected)
                        {
                            // Jobs queued in a race with the disconnect fail fast (ops throw).
                            if (_jobs.TryTake(out var stale, ScanIntervalMs)) stale();
                            continue;
                        }
                    }
                    if (_jobs.TryTake(out var job, IdleCheckMs)) job();
                    else IdleCheck();
                }
                catch (InvalidOperationException) when (_jobs.IsAddingCompleted) { break; }
                catch (Exception e)
                {
                    Log.Info("transport: worker error " + e.GetType().Name + ": " + e.Message);
                    Lost("worker error");
                    Thread.Sleep(200);
                }
            }
            // Fail whatever is left.
            while (_jobs.TryTake(out var left)) left();
        }

        // ── liveness while connected and idle ─────────────────────────────
        // An unplugged USB CDC port often doesn't error until the next I/O, so without this
        // the block would show "connected" until SigmaStudio's next write fails.

        private const int IdleCheckMs = 500;           // port still present?
        private const int HeartbeatMs = 2000;          // quiet HELLO (no I2C traffic)
        private int _lastHeartbeat = Environment.TickCount;
        private volatile bool _kick;

        /// <summary>Check the link / rescan right away (e.g. on a USB arrival/removal notification).</summary>
        public void CheckNow()
        {
            _kick = true;
            try { _jobs.Add(() => { }); } catch (InvalidOperationException) { }   // wake the worker
        }

        /// <summary>
        /// Test/debug: reboot the C3 through its USB-Serial-JTAG (RTS pulse with DTR low, like
        /// esptool's hard reset). The USB device re-enumerates, exactly like an unplug/replug.
        /// </summary>
        internal Task RebootBridgeAsync()
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _jobs.Add(() =>
            {
                try
                {
                    var p = _port;
                    if (p != null)
                    {
                        p.SetLines(rts: true, dtr: false);
                        Thread.Sleep(100);
                        p.SetLines(rts: false, dtr: false);
                    }
                    tcs.TrySetResult(true);
                }
                catch (Exception e) { tcs.TrySetException(e); }
            });
            return tcs.Task;
        }

        private void IdleCheck()
        {
            if (!_connected) return;
            var name = _port?.Name;
            bool present = name != null && (_fixedPort != null || IsPresent(name));
            if (!present)
            {
                Lost("port " + name + " disappeared");
                return;
            }
            if (!_kick && unchecked(Environment.TickCount - _lastHeartbeat) < HeartbeatMs) return;
            _kick = false;
            _lastHeartbeat = Environment.TickCount;
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    if (attempt > 0) Resync();
                    if (ExchangeOnce(LinkProto.CmdHello, new byte[0], HelloTimeoutMs, out var rsp) == LinkStatus.Ok &&
                        TryParseHello(rsp, out _, out _, out _, out _))
                        return;
                }
                Lost("heartbeat: no HELLO");
            }
            catch (LinkLostException) { /* PortFailed already reported the loss */ }
        }

        // ── detection (docs/02 §7) ─────────────────────────────────────────

        private void TryConnect()
        {
            if (_kick)
            {
                _kick = false;
                _backoff.Clear();                          // USB change: probe every candidate now
            }
            var ports = _fixedPort != null ? new List<string> { _fixedPort } : FindCandidatePorts();
            foreach (var gone in _backoff.Keys.Where(k => !ports.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList())
                _backoff.Remove(gone);                     // re-plugged ports are probed immediately

            foreach (var name in ports)
            {
                if (_stopping) return;
                // Back off ports that failed so we don't keep grabbing a port another tool
                // (idf.py flash/monitor) wants to use.
                if (_backoff.TryGetValue(name, out var b) && DateTime.UtcNow < b.Next) continue;
                if (Probe(name))
                {
                    _backoff.Remove(name);
                    return;
                }
                b.Fails = Math.Min(b.Fails + 1, 10);
                b.Next = DateTime.UtcNow.AddSeconds(Math.Min(MaxBackoffSeconds, 1 << (b.Fails - 1)));
                _backoff[name] = b;
            }
        }

        private static List<string> FindCandidatePorts()
        {
            if (WineHost.IsWine)
            {
                // Wine's WMI has no USB PnP tree: the VID/PID query returns nothing instead of
                // throwing. Wine maps no COM port for the board on macOS either, so list the host's
                // USB CDC devices and probe each with HELLO; the back-off keeps us off ports that
                // don't answer.
                var ports = WineSerialIo.HostPorts();
                Log.Once("wine", "transport: " + WineHost.Description + ", probing /dev/cu.usbmodem*, /dev/ttyACM*");
                Log.Once("wine-ports|" + string.Join(",", ports), "transport: host ports: " + (ports.Count > 0 ? string.Join(", ", ports) : "none"));
                return ports;
            }
            try
            {
                var list = new List<string>();
                using (var s = new ManagementObjectSearcher(
                    "SELECT Name FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB\\\\" + UsbId + "%'"))
                {
                    foreach (var o in s.Get())
                    {
                        var m = Regex.Match(o["Name"] as string ?? "", @"\((COM\d+)\)");
                        if (m.Success) list.Add(m.Groups[1].Value);
                    }
                }
                return list;
            }
            catch (Exception e)
            {
                Log.Info("transport: WMI failed (" + e.Message + "), trying every COM port");
                return SerialPort.GetPortNames().Distinct().ToList();
            }
        }

        private static bool IsPresent(string name) =>
            WineHost.IsWine ? WineSerialIo.IsPresent(name)
                            : SerialPort.GetPortNames().Contains(name, StringComparer.OrdinalIgnoreCase);

        private bool Probe(string name)
        {
            ISerialIo p = null;
            // Under Wine each serial call can stall where Windows never does; log every step
            // so a hang shows up as the last line in the log.
            Action<string> step = WineHost.IsWine ? (Action<string>)(m => Log.Info("probe " + name + ": " + m)) : _ => { };
            try
            {
                step("open");
                p = WineHost.IsWine ? (ISerialIo)new WineSerialIo(name) : new DotNetSerialIo(name, HelloTimeoutMs);
                step("opened, purge");
                p.DiscardInBuffer();
                _port = p;
                _parser.Clear();

                step("HELLO");
                var st = ExchangeOnce(LinkProto.CmdHello, new byte[0], HelloTimeoutMs, out var rsp);
                if (st == LinkStatus.Ok && TryParseHello(rsp, out var proto, out var fw, out var max, out var caps))
                {
                    if (proto != LinkProto.ProtoVersion)
                    {
                        Log.Info("transport: " + name + ": incompatible firmware (proto " + proto + ")");
                    }
                    else
                    {
                        _maxPayload = Math.Min(LinkProto.MaxPayload, max);
                        _caps = caps;
                        FirmwareVersion = fw;
                        _deviceName = string.Format("SigLink fw {0}.{1} ({2})", fw >> 8, fw & 0xFF, name);
                        _connected = true;
                        Log.Info("transport: connected " + _deviceName + " max_payload=" + _maxPayload + " caps=0x" + caps.ToString("X4"));
                        Raise(true, _deviceName);
                        return true;
                    }
                }
                else
                {
                    Log.Info("transport: " + name + ": no SigLink HELLO (" + st + ")");
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                                      e is InvalidOperationException || e is ArgumentException ||
                                      e is TimeoutException || e is LinkLostException)
            {
                Log.Info("transport: " + name + ": " + e.GetType().Name + " " + e.Message);
            }
            _port = null;
            try { p?.Dispose(); } catch { }
            return false;
        }

        internal static bool TryParseHello(byte[] rsp, out byte proto, out ushort fw, out int max, out ushort caps)
        {
            proto = 0; fw = 0; max = 0; caps = 0;
            // STATUS, "SGLK", proto, fw(2), max(2) [, caps(2)]
            if (rsp == null || rsp.Length < 10) return false;
            if (rsp[1] != 'S' || rsp[2] != 'G' || rsp[3] != 'L' || rsp[4] != 'K') return false;
            proto = rsp[5];
            fw = (ushort)((rsp[6] << 8) | rsp[7]);
            max = (rsp[8] << 8) | rsp[9];
            if (rsp.Length >= 12) caps = (ushort)((rsp[10] << 8) | rsp[11]);
            return max > 0;
        }

        private void Raise(bool connected, string name)
        {
            try { ConnectionChanged?.Invoke(connected, name); }
            catch (Exception e) { Log.Info("transport: ConnectionChanged handler threw " + e.Message); }
        }

        private void Lost(string why)
        {
            bool was = _connected;
            _connected = false;
            ClosePort();
            if (was)
            {
                Log.Info("transport: disconnected (" + why + ")");
                Raise(false, "");
            }
        }

        private void ClosePort()
        {
            var p = _port;
            _port = null;
            if (p == null) return;
            try { p.Dispose(); } catch { }
        }

        // ── L2 ops (worker thread only) ────────────────────────────────────

        public LinkStatus Write(byte dev, ushort addr, byte[] data, int offset, int count)
        {
            if (count < 1 || count + 3 > _maxPayload) return LinkStatus.BadLen;
            var p = new byte[3 + count];
            p[0] = dev;
            p[1] = (byte)(addr >> 8);
            p[2] = (byte)addr;
            Buffer.BlockCopy(data, offset, p, 3, count);
            var st = Exchange(LinkProto.CmdWrite, p, OpTimeoutMs(count + 3), out _);
            if (st != LinkStatus.Ok)
                Log.Info(string.Format("L2 WRITE dev=0x{0:X2} addr=0x{1:X4} n={2} failed: {3}", dev, addr, count, st));
            return st;
        }

        public LinkStatus Read(byte dev, ushort addr, int n, out byte[] data)
        {
            data = null;
            if (n < 1 || n > _maxPayload - 1) return LinkStatus.BadLen;
            var p = new byte[] { dev, (byte)(addr >> 8), (byte)addr, (byte)(n >> 8), (byte)n };
            var st = Exchange(LinkProto.CmdRead, p, OpTimeoutMs(n + 4), out var rsp);
            if (st == LinkStatus.Ok)
            {
                if (rsp.Length != 1 + n)
                {
                    st = LinkStatus.BadResponse;
                }
                else
                {
                    data = new byte[n];
                    Buffer.BlockCopy(rsp, 1, data, 0, n);
                }
            }
            if (st != LinkStatus.Ok)
                Log.Info(string.Format("L2 READ dev=0x{0:X2} addr=0x{1:X4} n={2} failed: {3}", dev, addr, n, st));
            return st;
        }

        public LinkStatus Poll(byte dev)
        {
            var st = ExchangeOnce(LinkProto.CmdRead, new byte[] { dev, 0, 0, 0, 1 }, OpTimeoutMs(5), out _);
            if (st == LinkStatus.LinkTimeout) Resync();
            return st;
        }

        public LinkStatus DspReset()
        {
            if ((_caps & LinkProto.CapDspReset) == 0) return LinkStatus.UnknownCmd;
            var st = Exchange(LinkProto.CmdDspReset, new byte[0], HelloTimeoutMs, out _);
            Log.Info("L2 DSP_RESET: " + st);
            return st;
        }

        public LinkStatus SetEepromWriteProtect(bool protect, out int pinLevel)
        {
            pinLevel = -1;
            if ((_caps & LinkProto.CapEepromWp) == 0) return LinkStatus.UnknownCmd;
            var st = Exchange(LinkProto.CmdEepromWp, new[] { (byte)(protect ? 1 : 0) }, HelloTimeoutMs, out var rsp);
            if (st == LinkStatus.Ok && rsp.Length >= 2) pinLevel = rsp[1];
            Log.Info("L2 EEPROM_WP " + (protect ? "protect" : "WRITABLE") + ": " + st + " pin=" + pinLevel);
            return st;
        }

        /// <summary>docs/02 §6: 100 ms + 0.025 ms per byte on the I2C bus.</summary>
        internal static int OpTimeoutMs(int bytesOnI2c) => 100 + (bytesOnI2c * 25 + 999) / 1000;

        /// <summary>
        /// One op with the docs/02 §6 policy: on timeout / I2C error, discard input and retry once
        /// with a new SEQ; still failing → check the link with HELLO; HELLO failing → disconnected.
        /// Protocol errors (0x01/0x02) are not retried.
        /// </summary>
        private LinkStatus Exchange(byte cmd, byte[] payload, int timeoutMs, out byte[] rsp)
        {
            LinkStatus st = LinkStatus.LinkTimeout;
            rsp = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0) Resync();
                st = ExchangeOnce(cmd, payload, timeoutMs, out rsp);
                if (st == LinkStatus.Ok || st == LinkStatus.UnknownCmd || st == LinkStatus.BadLen) return st;
            }
            if (cmd != LinkProto.CmdHello)
            {
                Resync();
                if (ExchangeOnce(LinkProto.CmdHello, new byte[0], HelloTimeoutMs, out _) != LinkStatus.Ok)
                {
                    Lost("no HELLO after " + st);
                    throw new LinkLostException("SigLink bridge stopped responding");
                }
            }
            return st;
        }

        private void Resync()
        {
            try { _port?.DiscardInBuffer(); } catch (Exception e) { PortFailed(e); }
            _parser.Clear();
        }

        /// <summary>Send one request, wait for the response with the same SEQ/CMD. Returns its STATUS.</summary>
        private LinkStatus ExchangeOnce(byte cmd, byte[] payload, int timeoutMs, out byte[] rsp)
        {
            rsp = null;
            var port = _port;
            if (port == null) throw new LinkLostException("SigLink bridge not connected");
            byte seq = ++_seq;
            var frame = LinkProto.Encode(seq, cmd, payload);
            try
            {
                port.Write(frame);
                var deadline = Environment.TickCount + timeoutMs;
                for (;;)
                {
                    while (_parser.TryTake(out var f))
                    {
                        if (f.Seq == seq && f.Cmd == cmd && f.Payload.Length >= 1)
                        {
                            rsp = f.Payload;
                            return (LinkStatus)f.Payload[0];
                        }
                        // stale response from before (docs/02 §3.4): discard, keep waiting
                    }
                    int left = deadline - Environment.TickCount;
                    if (left <= 0) return LinkStatus.LinkTimeout;
                    _parser.Feed(_rx, 0, port.Read(_rx, left));
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidOperationException)
            {
                PortFailed(e);
                throw;   // unreachable: PortFailed throws
            }
        }

        private void PortFailed(Exception e)
        {
            Lost("port error: " + e.GetType().Name + " " + e.Message);
            throw new LinkLostException("SigLink bridge lost: " + e.Message);
        }
    }
}
