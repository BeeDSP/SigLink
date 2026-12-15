using System;
using System.Collections.Generic;

namespace SigLink
{
    /// <summary>One write as SigmaStudio describes it (Package minus the SigmaStudio types).</summary>
    internal struct WriteItem
    {
        public uint Address;
        public byte[] Values;
        public int Mode;            // 1 = safeload, 0/3/-1 = normal (docs/01 §6.0)
        public string Name;         // parameterName, for logs only

        public WriteItem(uint address, byte[] values, int mode, string name = null)
        {
            Address = address; Values = values; Mode = mode; Name = name;
        }
    }

    /// <summary>
    /// ADAU1701 knowledge (docs/01 §6, docs/03 §4–§5): Package → sequence of L2 WRITE/READ.
    /// All methods run on the transport worker (inside ILinkTransport.Run).
    /// </summary>
    internal static class Adau1701
    {
        public const uint ParamEnd = 0x0400;            // Param RAM 0x0000-0x03FF, 4-byte words
        public const uint ProgramEnd = 0x0800;          // Program RAM 0x0400-0x07FF, 5-byte words
        public const ushort SafeloadData = 0x0810;      // slots 0-4, 5 bytes each
        public const ushort SafeloadAddr = 0x0815;      // slots 0-4, 2 bytes each
        public const ushort CoreControl = 0x081C;       // 2 bytes, IST = 0x0020
        public const int SafeloadSlots = 5;
        private const byte Ist = 0x20;

        public static int WordSize(uint addr) => addr < ParamEnd ? 4 : addr < ProgramEnd ? 5 : 0;

        // ── docs/01 §6.2: ordered list, consecutive safeloads grouped by ≤ 5 ──
        public static bool WriteItems(ILinkOps ops, byte dev, IList<WriteItem> items)
        {
            var group = new List<WriteItem>(SafeloadSlots);
            foreach (var it in items)
            {
                if (it.Mode == 1 && CanSafeload(it))
                {
                    group.Add(it);
                    if (group.Count == SafeloadSlots)
                    {
                        if (!Safeload(ops, dev, group)) return false;
                        group.Clear();
                    }
                    continue;
                }
                // Flush pending safeloads first so order is preserved (D8).
                if (group.Count > 0)
                {
                    if (!Safeload(ops, dev, group)) return false;
                    group.Clear();
                }
                if (it.Mode == 1)
                    Log.Info(string.Format("safeload not possible for '{0}' addr=0x{1:X4} len={2}: normal write",
                        it.Name, it.Address, it.Values?.Length ?? 0));
                else if (it.Mode != 0 && it.Mode != 3 && it.Mode != -1)   // -1: Readback packs (Q2)
                    Log.Once("mode" + it.Mode, "unexpected Package.mode=" + it.Mode + " ('" + it.Name + "'), treated as a normal write");
                if (!WriteSplit(ops, dev, it.Address, it.Values)) return false;
            }
            return group.Count == 0 || Safeload(ops, dev, group);
        }

        public static bool CanSafeload(WriteItem it)
            => it.Values != null && it.Values.Length >= 1 && it.Values.Length <= 5 && it.Address < ParamEnd;

        // ── docs/01 §6.5, docs/03 §5.3 ─────────────────────────────────────
        public static bool Safeload(ILinkOps ops, byte dev, IList<WriteItem> group)
        {
            if (group.Count < 1 || group.Count > SafeloadSlots) throw new ArgumentException("safeload group size " + group.Count);
            for (int i = 0; i < group.Count; i++)
            {
                var a = group[i].Address;
                if (ops.Write(dev, (ushort)(SafeloadAddr + i), new[] { (byte)(a >> 8), (byte)a }, 0, 2) != LinkStatus.Ok) return false;
                var d = LeftPad5(group[i].Values);
                if (ops.Write(dev, (ushort)(SafeloadData + i), d, 0, 5) != LinkStatus.Ok) return false;
            }
            if (ops.Read(dev, CoreControl, 2, out var cc) != LinkStatus.Ok) return false;
            return ops.Write(dev, CoreControl, new[] { cc[0], (byte)(cc[1] | Ist) }, 0, 2) == LinkStatus.Ok;
        }

        public static byte[] LeftPad5(byte[] v)
        {
            var d = new byte[5];
            Buffer.BlockCopy(v, 0, d, 5 - v.Length, v.Length);
            return d;
        }

        // ── docs/01 §6.6 ───────────────────────────────────────────────────
        public static bool WriteSplit(ILinkOps ops, byte dev, uint addr, byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                Log.Info(string.Format("empty write at 0x{0:X4} skipped", addr));
                return true;
            }
            int max = ops.MaxPayload - 3;
            if (data.Length <= max) return ops.Write(dev, (ushort)addr, data, 0, data.Length) == LinkStatus.Ok;

            int word = WordSize(addr);
            if (word == 0)
            {
                Log.Info(string.Format("register write at 0x{0:X4} len={1} exceeds MAX_PAYLOAD", addr, data.Length));
                return false;
            }
            int chunk = max / word * word;
            for (int off = 0; off < data.Length; off += chunk)
            {
                int n = Math.Min(chunk, data.Length - off);
                if (ops.Write(dev, (ushort)(addr + off / word), data, off, n) != LinkStatus.Ok) return false;
            }
            return true;
        }

        /// <returns>The bytes, or null on error.</returns>
        public static byte[] ReadSplit(ILinkOps ops, byte dev, uint addr, int n)
        {
            if (n < 1) return null;
            int max = ops.MaxPayload - 1;
            if (n <= max) return ops.Read(dev, (ushort)addr, n, out var d) == LinkStatus.Ok ? d : null;

            int word = WordSize(addr);
            if (word == 0) return null;
            int chunk = max / word * word;
            var all = new byte[n];
            for (int off = 0; off < n; off += chunk)
            {
                int k = Math.Min(chunk, n - off);
                if (ops.Read(dev, (ushort)(addr + off / word), k, out var part) != LinkStatus.Ok) return null;
                Buffer.BlockCopy(part, 0, all, off, k);
            }
            return all;
        }

        // ── docs/01 §6.7, docs/03 §4.3 ─────────────────────────────────────
        public static void Mask28(uint addr, byte[] bytes)
        {
            if (bytes == null || addr >= ParamEnd) return;
            if (bytes.Length % 4 != 0)
            {
                Log.Info(string.Format("Mask28: param read at 0x{0:X4} len={1} not a multiple of 4, not masked", addr, bytes.Length));
                return;
            }
            for (int k = 0; k < bytes.Length / 4 && addr + k < ParamEnd; k++)
                bytes[4 * k] &= 0x0F;
        }
    }
}
