using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SigLink
{
    /// <summary>
    /// Backup / restore of the ADAU1701 self-boot EEPROM (24Cxx, 16-bit subaddress) through the
    /// bridge: plain L2 READ/WRITE + the EEPROM_WP extension (fw ≥ 1.2). All work is split into
    /// small transport jobs so SigmaStudio's own reads/writes can interleave.
    /// </summary>
    internal static class Eeprom
    {
        public const byte Dev = 0x50;               // A2..A0 = 0, the address the ADAU self-boots from
        public const int AddressSpace = 0x10000;    // 16-bit subaddress
        public const int PageSize = 32;             // smallest 24Cxx page (24C32/64); aligned, so safe for 64/128 B pages too
        private const int ReadChunk = 4096;
        private const int WriteCycleMaxMs = 100;    // datasheets: ≤ 5–10 ms; each NACKed poll is a full L2 round trip

        /// <summary>
        /// 24Cxx ignore the subaddress bits above their capacity, so reading the whole 64 KB space
        /// shows the content repeated. The smallest period (4 KB … 64 KB) is the usable size.
        /// A blank/periodic chip can look smaller than it is; the result is still an exact image
        /// of what the chip returns.
        /// </summary>
        public static int DetectSize(byte[] all)
        {
            for (int n = 4096; n < all.Length; n *= 2)
            {
                bool periodic = true;
                for (int k = n; k < all.Length && periodic; k++)
                    periodic = all[k] == all[k % n];
                if (periodic) return n;
            }
            return all.Length;
        }

        /// <summary>Start offsets of the PageSize pages where image differs from current.</summary>
        public static List<int> DirtyPages(byte[] current, byte[] image)
        {
            var pages = new List<int>();
            for (int off = 0; off < image.Length; off += PageSize)
            {
                int n = Math.Min(PageSize, image.Length - off);
                for (int i = 0; i < n; i++)
                {
                    if (current == null || off + i >= current.Length || current[off + i] != image[off + i])
                    {
                        pages.Add(off);
                        break;
                    }
                }
            }
            return pages;
        }

        /// <summary>.bin as is; .hex = SigmaStudio's "0x01, 0x00, …" text export.</summary>
        public static byte[] LoadImage(string path)
        {
            if (!path.EndsWith(".hex", StringComparison.OrdinalIgnoreCase)) return File.ReadAllBytes(path);
            var bytes = new List<byte>();
            foreach (Match m in Regex.Matches(File.ReadAllText(path), @"0x([0-9A-Fa-f]{2})\b"))
                bytes.Add(Convert.ToByte(m.Groups[1].Value, 16));
            return bytes.ToArray();
        }

        public static async Task<byte[]> ReadAsync(ILinkTransport t, int length, IProgress<string> progress, string what)
        {
            var buf = new byte[length];
            for (int off = 0; off < length; off += ReadChunk)
            {
                int o = off, n = Math.Min(ReadChunk, length - off);
                var part = await t.Run(ops => ops.Read(Dev, (ushort)o, n, out var d) == LinkStatus.Ok ? d : null).ConfigureAwait(false);
                if (part == null) throw new InvalidOperationException("EEPROM read failed at 0x" + o.ToString("X4") + " (no EEPROM at 0x50?)");
                Buffer.BlockCopy(part, 0, buf, o, n);
                progress?.Report(string.Format("{0} {1}%", what, (o + n) * 100 / length));
            }
            return buf;
        }

        /// <summary>Reads the whole EEPROM; returns the image trimmed to the detected size.</summary>
        public static async Task<byte[]> BackupAsync(ILinkTransport t, IProgress<string> progress)
        {
            var all = await ReadAsync(t, AddressSpace, progress, "Backup").ConfigureAwait(false);
            int size = DetectSize(all);
            var image = new byte[size];
            Buffer.BlockCopy(all, 0, image, 0, size);
            Log.Info("eeprom: backup " + size + " bytes");
            return image;
        }

        /// <returns>Number of pages written.</returns>
        public static async Task<int> RestoreAsync(ILinkTransport t, byte[] image, IProgress<string> progress)
        {
            if (image == null || image.Length == 0 || image.Length > AddressSpace)
                throw new ArgumentException("image must be 1..65536 bytes");

            var current = await ReadAsync(t, image.Length, progress, "Restore: reading").ConfigureAwait(false);
            var pages = DirtyPages(current, image);
            Log.Info("eeprom: restore " + image.Length + " bytes, " + pages.Count + " page(s) differ");

            if (pages.Count > 0)
            {
                var wp = await t.Run(ops => ops.SetEepromWriteProtect(false, out _)).ConfigureAwait(false);
                if (wp != LinkStatus.Ok)
                    throw new InvalidOperationException("cannot disable EEPROM write protect (" + wp + "); firmware ≥ 1.2 with a WP GPIO is required");
                try
                {
                    for (int i = 0; i < pages.Count; i++)
                    {
                        int off = pages[i];
                        int n = Math.Min(PageSize, image.Length - off);
                        var err = await t.Run(ops => WritePage(ops, off, image, n)).ConfigureAwait(false);
                        if (err != null)
                        {
                            Log.Info("eeprom: " + err + ", retrying the page");
                            err = await t.Run(ops => WritePage(ops, off, image, n)).ConfigureAwait(false);
                        }
                        if (err != null)
                            throw new InvalidOperationException(err + ".\nThe EEPROM is only partly written: run the same operation again " +
                                                                "(only the pages that still differ are rewritten).");
                        progress?.Report(string.Format("Restore: writing {0}%", (i + 1) * 100 / pages.Count));
                    }
                }
                finally
                {
                    // Best effort; the firmware also re-protects by itself after ~2 s idle.
                    try { await t.Run(ops => ops.SetEepromWriteProtect(true, out _)).ConfigureAwait(false); }
                    catch (Exception e) { Log.Info("eeprom: re-protect failed " + e.Message); }
                }
            }

            var check = await ReadAsync(t, image.Length, progress, "Restore: verifying").ConfigureAwait(false);
            for (int i = 0; i < image.Length; i++)
                if (check[i] != image[i])
                    throw new InvalidOperationException(string.Format(
                        "verify failed at 0x{0:X4} (wrote {1:X2}, read {2:X2}). Is the EEPROM smaller than the image, or WP not wired?",
                        i, image[i], check[i]));
            Log.Info("eeprom: restore verified");
            return pages.Count;
        }

        /// <summary>One page write + ACK polling (the EEPROM NACKs during its internal write cycle).</summary>
        private static string WritePage(ILinkOps ops, int off, byte[] image, int n)
        {
            var st = ops.Write(Dev, (ushort)off, image, off, n);
            if (st != LinkStatus.Ok) return "EEPROM write failed at 0x" + off.ToString("X4") + ": " + st;
            var sw = Stopwatch.StartNew();
            while (ops.Poll(Dev) != LinkStatus.Ok)
            {
                if (sw.ElapsedMilliseconds > WriteCycleMaxMs)
                    return "EEPROM write cycle did not finish at 0x" + off.ToString("X4");
            }
            return null;
        }
    }
}
