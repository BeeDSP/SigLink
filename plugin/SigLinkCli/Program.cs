using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace SigLink.Cli
{
    /// <summary>
    /// siglinkcli [--port COMx] [--dev 0x34] [-v] command ...
    ///   info                       connect and print the bridge name
    ///   scan                       list 7-bit addresses that ACK a 1-byte read at subaddress 0
    ///   read  ADDR N               L2 READ (hex dump; Param RAM words masked to 28 bit)
    ///   write ADDR HEXBYTES...     L2 WRITE (ADDR/N: 0x.. = hex, else decimal; data bytes always hex)
    ///   safeload ADDR HEXBYTES...  safeload one param (≤ 5 bytes) and read it back
    ///   reset                      pulse ADAU /RESET (fw ≥ 1.1)
    ///   wp on|off                  EEPROM write protect (fw ≥ 1.2; auto re-protect after ~2 s idle)
    ///   ewrite ADDR HEXBYTES...    EEPROM write (--dev 0x50 default here): WP off, write ≤ 1 page, poll, WP on
    ///   backup FILE                read the whole self-boot EEPROM (size auto-detected) into FILE
    ///   restore FILE               write FILE (.bin, or SigmaStudio E2Prom.Hex) to the EEPROM, verify
    ///   hello                      print "fw MAJ.MIN caps 0xCCCC max_payload N" (exit 0; no bridge: exit 1; transport error: exit 5)
    ///   probe ADDR                 ack | nack | bus-stuck (exit 0 | 1 | 3; no bridge: exit 4; transport error: exit 5). 0x34 reads reg 0x081C x2, else 1 byte at 0
    ///   bench                      time program/param reads and a 5120-byte program rewrite
    /// Close SigmaStudio first: only one program can own the COM port.
    /// </summary>
    internal static class Program
    {
        private static byte _dev = 0x34;
        private static bool _devGiven;

        private static int Main(string[] args)
        {
            string port = null;
            var a = args.ToList();
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i] == "--port") { port = a[i + 1]; a.RemoveRange(i, 2); i--; }
                else if (a[i] == "--dev") { _dev = (byte)ParseNum(a[i + 1]); _devGiven = true; a.RemoveRange(i, 2); i--; }
                else if (a[i] == "-v") { Log.Verbose = true; a.RemoveAt(i); i--; }
            }
            if (a.Count == 0) { Console.WriteLine("usage: siglinkcli [--port COMx] [--dev 0x34] info|scan|read|write|safeload|reset|bench|hello|probe ..."); return 2; }

            using (var t = new SerialLinkTransport(port))
            {
                var connected = new ManualResetEventSlim();
                t.ConnectionChanged += (c, n) => { if (c) connected.Set(); };
                t.Start();
                bool quiet = a[0] == "hello" || a[0] == "probe";   // one-line stdout contract for install.sh
                if (!connected.Wait(5000)) { Console.WriteLine("no SigLink bridge found"); return a[0] == "probe" ? 4 : 1; }
                if (!quiet) Console.WriteLine("connected: " + t.DeviceName);
                try { return Run(t, a); }
                catch (AggregateException e)
                {
                    // hello/probe: distinct exit 5 (transport error), nothing parseable on stdout; stderr only
                    if (quiet) { Console.Error.WriteLine("error: " + e.InnerException?.Message); return 5; }
                    Console.WriteLine("error: " + e.InnerException?.Message); return 1;
                }
                catch (Exception e) when (quiet)
                {
                    // any other exception: under Wine an unhandled one can open winedbg's crash dialog and block install.sh
                    Console.Error.WriteLine("error: " + e.Message); return 5;
                }
            }
        }

        private static int Run(ILinkTransport t, System.Collections.Generic.List<string> a)
        {
            switch (a[0])
            {
                case "info":
                    return 0;
                case "hello":
                {
                    var s = (SerialLinkTransport)t;
                    Console.WriteLine(string.Format("fw {0}.{1} caps 0x{2:X4} max_payload {3}", s.FirmwareVersion >> 8, s.FirmwareVersion & 0xFF, s.Caps, s.MaxPayload));
                    return 0;
                }
                case "probe":
                {
                    // Mirrors Test-Wiring in siglink-setup.ps1: ADAU1701 (0x34) reg 0x081C x2, anything else 1 byte at subaddress 0.
                    byte dev = (byte)ParseNum(a[1]);
                    var st = t.Run(ops => dev == 0x34 ? ops.Read(dev, 0x081C, 2, out _) : ops.Read(dev, 0, 1, out _)).Result;
                    if (st == LinkStatus.Ok) { Console.WriteLine("ack"); return 0; }
                    if (st == LinkStatus.I2cBus) { Console.WriteLine("bus-stuck"); return 3; }
                    Console.WriteLine("nack");
                    return 1;
                }
                case "scan":
                {
                    var found = t.Run(ops => Enumerable.Range(0x08, 0x70)
                        .Where(d => ops.Read((byte)d, 0, 1, out _) == LinkStatus.Ok).ToList()).Result;
                    Console.WriteLine("ACK: " + string.Join(" ", found.Select(d => "0x" + d.ToString("X2"))));
                    return 0;
                }
                case "read":
                {
                    uint addr = (uint)ParseNum(a[1]); int n = ParseNum(a[2]);
                    bool adau = _dev >= 0x34 && _dev <= 0x37;   // ADAU memory map: mask + word view; else raw bytes
                    var b = t.Run(ops =>
                    {
                        if (!adau) return ops.Read(_dev, (ushort)addr, n, out var raw) == LinkStatus.Ok ? raw : null;
                        var r = Adau1701.ReadSplit(ops, _dev, addr, n); Adau1701.Mask28(addr, r); return r;
                    }).Result;
                    Console.WriteLine(b == null ? "read failed" : adau ? Dump(addr, b) : HexRows(addr, b));
                    return b == null ? 1 : 0;
                }
                case "write":
                {
                    uint addr = (uint)ParseNum(a[1]); var data = a.Skip(2).Select(h => byte.Parse(h.Replace("0x", ""), NumberStyles.HexNumber)).ToArray();
                    bool ok = t.Run(ops => Adau1701.WriteSplit(ops, _dev, addr, data)).Result;
                    Console.WriteLine(ok ? "ok" : "write failed");
                    return ok ? 0 : 1;
                }
                case "safeload":
                {
                    uint addr = (uint)ParseNum(a[1]); var data = a.Skip(2).Select(h => byte.Parse(h.Replace("0x", ""), NumberStyles.HexNumber)).ToArray();
                    var sw = Stopwatch.StartNew();
                    bool ok = t.Run(ops => Adau1701.WriteItems(ops, _dev, new[] { new WriteItem(addr, data, 1, "cli") })).Result;
                    Console.WriteLine((ok ? "safeload ok" : "safeload failed") + " in " + sw.ElapsedMilliseconds + " ms");
                    Thread.Sleep(5);
                    var b = t.Run(ops => { var r = Adau1701.ReadSplit(ops, _dev, addr, 4); Adau1701.Mask28(addr, r); return r; }).Result;
                    Console.WriteLine("readback: " + (b == null ? "failed" : BitConverter.ToString(b)));
                    return ok ? 0 : 1;
                }
                case "reset":
                {
                    var st = t.Run(ops => ops.DspReset()).Result;
                    Console.WriteLine("reset: " + st);
                    return st == LinkStatus.Ok ? 0 : 1;
                }
                case "wp":
                {
                    bool protect = a[1] != "off";
                    var st = t.Run(ops => { var s = ops.SetEepromWriteProtect(protect, out var lvl); return s + " (WP pin=" + lvl + ")"; }).Result;
                    Console.WriteLine("wp " + (protect ? "on" : "off") + ": " + st);
                    return 0;
                }
                case "ewrite":
                {
                    byte dev = _devGiven ? _dev : (byte)0x50;
                    ushort addr = (ushort)ParseNum(a[1]);
                    var data = a.Skip(2).Select(h => byte.Parse(h.Replace("0x", ""), NumberStyles.HexNumber)).ToArray();
                    var msg = t.Run(ops =>
                    {
                        var s = ops.SetEepromWriteProtect(false, out _);
                        if (s != LinkStatus.Ok) return "WP off failed: " + s;
                        try
                        {
                            s = ops.Write(dev, addr, data, 0, data.Length);
                            if (s != LinkStatus.Ok) return "write failed: " + s;
                            // ACK polling: the EEPROM NACKs while its internal write cycle (≤ 5-10 ms) runs.
                            var sw = Stopwatch.StartNew();
                            while (ops.Read(dev, addr, 1, out _) != LinkStatus.Ok)
                                if (sw.ElapsedMilliseconds > 100) return "write cycle did not finish";
                            return "ok, write cycle " + sw.ElapsedMilliseconds + " ms";
                        }
                        finally { ops.SetEepromWriteProtect(true, out _); }
                    }).Result;
                    Console.WriteLine(msg);
                    return msg.StartsWith("ok") ? 0 : 1;
                }
                case "monitor":
                {
                    // monitor SECONDS [REBOOT_AT_SECONDS]: print link events; optionally reboot the C3 (USB re-enumerates)
                    int secs = ParseNum(a[1]);
                    int rebootAt = a.Count > 2 ? ParseNum(a[2]) : -1;
                    var t0 = Stopwatch.StartNew();
                    t.ConnectionChanged += (c, n) => Console.WriteLine(string.Format("{0,6:F2}s  {1} {2}", t0.Elapsed.TotalSeconds, c ? "CONNECTED" : "DISCONNECTED", n));
                    if (rebootAt >= 0)
                    {
                        Thread.Sleep(rebootAt * 1000);
                        Console.WriteLine(string.Format("{0,6:F2}s  rebooting the C3 (RTS pulse)", t0.Elapsed.TotalSeconds));
                        ((SerialLinkTransport)t).RebootBridgeAsync().Wait();
                    }
                    while (t0.Elapsed.TotalSeconds < secs) Thread.Sleep(50);
                    Console.WriteLine(string.Format("{0,6:F2}s  end, connected={1}", t0.Elapsed.TotalSeconds, t.IsConnected));
                    return 0;
                }
                case "backup":
                {
                    var sw = Stopwatch.StartNew();
                    var img = Eeprom.BackupAsync(t, new ConsoleProgress()).Result;
                    System.IO.File.WriteAllBytes(a[1], img);
                    Console.WriteLine("\nbackup: " + img.Length + " bytes -> " + a[1] + " in " + sw.ElapsedMilliseconds + " ms");
                    return 0;
                }
                case "restore":
                {
                    var img = Eeprom.LoadImage(a[1]);
                    var sw = Stopwatch.StartNew();
                    int pages = Eeprom.RestoreAsync(t, img, new ConsoleProgress()).Result;
                    Console.WriteLine("\nrestore: " + img.Length + " bytes, " + pages + " page(s) written, verified, in " + sw.ElapsedMilliseconds + " ms");
                    return 0;
                }
                case "bench":
                    return Bench(t);
            }
            Console.WriteLine("unknown command " + a[0]);
            return 2;
        }

        private static int Bench(ILinkTransport t)
        {
            var sw = Stopwatch.StartNew();
            int n = 200;
            for (int i = 0; i < n; i++) t.Run(ops => ops.Read(_dev, 0x081C, 2, out _)).Wait();
            Console.WriteLine(string.Format("small READ round trip: {0:F2} ms avg ({1} ops)", sw.Elapsed.TotalMilliseconds / n, n));

            sw.Restart();
            var prog = t.Run(ops => Adau1701.ReadSplit(ops, _dev, 0x0400, 5120)).Result;
            Console.WriteLine(string.Format("READ program RAM 5120 B: {0} ms", sw.ElapsedMilliseconds));
            if (prog == null) return 1;

            sw.Restart();
            var param = t.Run(ops => Adau1701.ReadSplit(ops, _dev, 0x0000, 4096)).Result;
            Console.WriteLine(string.Format("READ param RAM 4096 B: {0} ms", sw.ElapsedMilliseconds));

            // Rewrite the program RAM with its own content (harmless) to time a download-sized WRITE.
            sw.Restart();
            bool ok = t.Run(ops => Adau1701.WriteSplit(ops, _dev, 0x0400, prog)).Result;
            Console.WriteLine(string.Format("WRITE program RAM 5120 B (same content): {0} in {1} ms", ok ? "ok" : "FAILED", sw.ElapsedMilliseconds));
            var again = t.Run(ops => Adau1701.ReadSplit(ops, _dev, 0x0400, 5120)).Result;
            Console.WriteLine("program RAM unchanged after rewrite: " + (again != null && again.SequenceEqual(prog)));
            return ok ? 0 : 1;
        }

        private static string HexRows(uint addr, byte[] b)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < b.Length; i += 16)
                sb.AppendFormat("0x{0:X4}: {1}\n", addr + i, BitConverter.ToString(b, i, Math.Min(16, b.Length - i)).Replace('-', ' '));
            return sb.ToString().TrimEnd();
        }

        private static string Dump(uint addr, byte[] b)
        {
            int w = Adau1701.WordSize(addr);
            if (w == 0) return BitConverter.ToString(b).Replace('-', ' ');
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < b.Length; i += w)
                sb.AppendFormat("0x{0:X4}: {1}\n", addr + i / w, BitConverter.ToString(b, i, Math.Min(w, b.Length - i)).Replace('-', ' '));
            return sb.ToString().TrimEnd();
        }

        private static int ParseNum(string s)
            => s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? int.Parse(s.Substring(2), NumberStyles.HexNumber)
                : int.Parse(s);
    }

    internal sealed class ConsoleProgress : IProgress<string>
    {
        public void Report(string value) => Console.Write("\r" + value + "    ");
    }
}
