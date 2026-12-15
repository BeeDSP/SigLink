using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace SigLink.Tests
{
    /// <summary>Records L2 ops; simulates the core-control readback register.</summary>
    internal sealed class FakeOps : ILinkOps
    {
        public readonly List<string> Log = new List<string>();
        public int MaxPayload { get; set; } = LinkProto.MaxPayload;
        public ushort Caps => 0;
        public byte[] Core = { 0x00, 0x1C };
        public Func<ushort, LinkStatus> FailWrite = a => LinkStatus.Ok;

        public LinkStatus Write(byte dev, ushort addr, byte[] data, int offset, int count)
        {
            var b = data.Skip(offset).Take(count).ToArray();
            Log.Add(string.Format("W {0:X2} {1:X4} {2}", dev, addr, BitConverter.ToString(b)));
            if (addr == Adau1701.CoreControl && count == 2) Core = b;
            return FailWrite(addr);
        }

        public LinkStatus Read(byte dev, ushort addr, int n, out byte[] data)
        {
            Log.Add(string.Format("R {0:X2} {1:X4} {2}", dev, addr, n));
            data = addr == Adau1701.CoreControl ? (byte[])Core.Clone() : Enumerable.Repeat((byte)0xFF, n).ToArray();
            return LinkStatus.Ok;
        }

        public LinkStatus DspReset() => LinkStatus.Ok;
        public LinkStatus Poll(byte dev) => LinkStatus.Ok;
        public LinkStatus SetEepromWriteProtect(bool protect, out int pinLevel) { pinLevel = protect ? 1 : 0; return LinkStatus.Ok; }
    }

    public class Adau1701Tests
    {
        public Adau1701Tests() { SigLink.Log.ToFile = false; }

        private static WriteItem P(uint addr, string hex, int mode = 1)
            => new WriteItem(addr, LinkProtocolTests.Hex(hex), mode, "p" + addr);

        [Fact]
        public void Safeload_sequence_matches_docs_03_5_3()
        {
            var ops = new FakeOps { Core = new byte[] { 0x00, 0x1C } };
            Assert.True(Adau1701.WriteItems(ops, 0x34, new[] { P(0x0012, "00 80 00 00"), P(0x0013, "0F 80 00 00") }));
            Assert.Equal(new[]
            {
                "W 34 0815 00-12",
                "W 34 0810 00-00-80-00-00",
                "W 34 0816 00-13",
                "W 34 0811 00-0F-80-00-00",
                "R 34 081C 2",
                "W 34 081C 00-3C",
            }, ops.Log);
        }

        [Fact]
        public void Safeload_groups_of_five_and_preserves_order_with_normal_writes()
        {
            var ops = new FakeOps();
            var items = new List<WriteItem>();
            for (uint i = 0; i < 7; i++) items.Add(P(i, "00 00 00 01"));
            items.Add(P(0x0100, "00 00 00 02", mode: 0));
            items.Add(P(0x0007, "00 00 00 03"));
            Assert.True(Adau1701.WriteItems(ops, 0x34, items));

            var ist = ops.Log.Select((l, i) => new { l, i }).Where(x => x.l.StartsWith("W 34 081C")).Select(x => x.i).ToList();
            Assert.Equal(3, ist.Count);                                             // 5 + 2, then 1
            int normal = ops.Log.FindIndex(l => l.StartsWith("W 34 0100"));
            Assert.True(ist[1] < normal && normal < ist[2]);                         // normal write between groups
            // the 6th param starts again at slot 0
            Assert.Equal("W 34 0815 00-05", ops.Log[ist[0] + 1]);
        }

        [Fact]
        public void Safeload_fallback_for_non_param_or_long_values()
        {
            var ops = new FakeOps();
            Assert.True(Adau1701.WriteItems(ops, 0x34, new[] { P(0x0400, "00 00 00 00 00 01") }));
            Assert.Equal(new[] { "W 34 0400 00-00-00-00-00-01" }, ops.Log);
        }

        [Fact]
        public void Mode_0_and_3_are_plain_writes()
        {
            var ops = new FakeOps();
            Assert.True(Adau1701.WriteItems(ops, 0x34, new[] { P(0x081C, "00 1C", 0), P(0x0000, "00 00 00 01", 3) }));
            Assert.Equal(new[] { "W 34 081C 00-1C", "W 34 0000 00-00-00-01" }, ops.Log);
        }

        [Fact]
        public void Stops_at_first_error()
        {
            var ops = new FakeOps { FailWrite = a => a == 0x0001 ? LinkStatus.I2cNack : LinkStatus.Ok };
            Assert.False(Adau1701.WriteItems(ops, 0x34, new[] { P(0, "01", 0), P(1, "02", 0), P(2, "03", 0) }));
            Assert.Equal(2, ops.Log.Count);
        }

        [Fact]
        public void WriteSplit_on_word_boundaries()
        {
            var ops = new FakeOps { MaxPayload = 3 + 12 };                         // room for 2 program words (10 B)
            var data = Enumerable.Range(0, 25).Select(i => (byte)i).ToArray();      // 5 program words
            Assert.True(Adau1701.WriteSplit(ops, 0x34, 0x0400, data));
            Assert.Equal(new[] { "W 34 0400", "W 34 0402", "W 34 0404" }, ops.Log.Select(l => l.Substring(0, 9)).ToArray());
        }

        [Fact]
        public void WriteSplit_refuses_oversized_register_block()
        {
            var ops = new FakeOps { MaxPayload = 10 };
            Assert.False(Adau1701.WriteSplit(ops, 0x34, 0x081C, new byte[24]));
            Assert.Empty(ops.Log);
        }

        [Fact]
        public void ReadSplit_joins_chunks()
        {
            var ops = new FakeOps { MaxPayload = 1 + 9 };                          // 2 param words per read
            var b = Adau1701.ReadSplit(ops, 0x34, 0x0010, 20);
            Assert.Equal(20, b.Length);
            Assert.Equal(new[] { "R 34 0010 8", "R 34 0012 8", "R 34 0014 4" }, ops.Log);
        }

        [Fact]
        public void Mask28_only_param_words()
        {
            var b = Enumerable.Repeat((byte)0xFF, 8).ToArray();
            Adau1701.Mask28(0x03FF, b);                                             // last param word + first program word
            Assert.Equal(new byte[] { 0x0F, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, b);

            var r = new byte[] { 0xFF, 0xFF, 0xFF };
            Adau1701.Mask28(0x081A, r);                                             // registers untouched
            Assert.Equal(new byte[] { 0xFF, 0xFF, 0xFF }, r);
        }

        [Fact]
        public void LeftPad5()
        {
            Assert.Equal(new byte[] { 0, 0, 0, 0, 7 }, Adau1701.LeftPad5(new byte[] { 7 }));
            Assert.Equal(new byte[] { 0, 1, 2, 3, 4 }, Adau1701.LeftPad5(new byte[] { 1, 2, 3, 4 }));
        }
    }
}
