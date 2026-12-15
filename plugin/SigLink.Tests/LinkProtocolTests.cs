using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace SigLink.Tests
{
    public class LinkProtocolTests
    {
        public LinkProtocolTests() { SigLink.Log.ToFile = false; }

        internal static byte[] Hex(string s) => s.Split(' ').Select(h => Convert.ToByte(h, 16)).ToArray();

        [Fact]
        public void Crc_check_value()
        {
            var b = System.Text.Encoding.ASCII.GetBytes("123456789");
            Assert.Equal(0x29B1, LinkProto.Crc16(b, 0, b.Length));
        }

        // docs/02 §10
        [Theory]
        [InlineData(1, 0x00, "", "A5 01 00 00 00 F2 74")]
        [InlineData(1, 0x00, "00 53 47 4C 4B 01 01 00 20 00", "A5 01 00 00 0A 00 53 47 4C 4B 01 01 00 20 00 3C AB")]
        [InlineData(2, 0x01, "34 08 1C 00 1C", "A5 02 01 00 05 34 08 1C 00 1C 3F 53")]
        [InlineData(2, 0x01, "00", "A5 02 01 00 01 00 10 0A")]
        [InlineData(3, 0x02, "34 08 1A 00 03", "A5 03 02 00 05 34 08 1A 00 03 4D 7B")]
        [InlineData(3, 0x02, "00 12 34 56", "A5 03 02 00 04 00 12 34 56 CE CF")]
        [InlineData(4, 0x01, "10", "A5 04 01 00 01 10 CF BE")]
        public void Encode_matches_test_vectors(int seq, int cmd, string payload, string expected)
        {
            var p = payload.Length == 0 ? new byte[0] : Hex(payload);
            Assert.Equal(Hex(expected), LinkProto.Encode((byte)seq, (byte)cmd, p));
        }

        private static List<LinkFrame> Drain(FrameParser p)
        {
            var l = new List<LinkFrame>();
            while (p.TryTake(out var f)) l.Add(f);
            return l;
        }

        [Fact]
        public void Parser_byte_by_byte()
        {
            var p = new FrameParser();
            var f = Hex("A5 03 02 00 04 00 12 34 56 CE CF");
            var got = new List<LinkFrame>();
            foreach (var b in f) { p.Feed(new[] { b }, 0, 1); got.AddRange(Drain(p)); }
            Assert.Single(got);
            Assert.Equal(3, got[0].Seq);
            Assert.Equal(Hex("00 12 34 56"), got[0].Payload);
        }

        [Fact]
        public void Parser_arbitrary_chunks_and_back_to_back()
        {
            var a = LinkProto.Encode(7, 2, Hex("00 01 02 03"));
            var b = LinkProto.Encode(8, 1, Hex("00"));
            var all = a.Concat(b).ToArray();
            for (int split = 1; split < all.Length; split++)
            {
                var p = new FrameParser();
                p.Feed(all, 0, split);
                var got = Drain(p);
                p.Feed(all, split, all.Length - split);
                got.AddRange(Drain(p));
                Assert.Equal(new byte[] { 7, 8 }, got.Select(x => x.Seq).ToArray());
            }
        }

        [Fact]
        public void Parser_skips_junk_and_stray_sof()
        {
            var p = new FrameParser();
            var junk = System.Text.Encoding.ASCII.GetBytes("ESP-ROM:esp32c3 \xA5\x00 boot\r\n").Select(c => (byte)c).ToArray();
            junk = junk.Concat(new byte[] { 0xA5, 0x00 }).ToArray();
            var f = LinkProto.Encode(9, 0, Hex("00 53"));
            p.Feed(junk, 0, junk.Length);
            p.Feed(f, 0, f.Length);
            var got = Drain(p);
            Assert.Single(got);
            Assert.Equal(9, got[0].Seq);
        }

        [Fact]
        public void Parser_drops_flipped_crc_then_finds_next()
        {
            var bad = LinkProto.Encode(1, 0, Hex("00"));
            bad[bad.Length - 1] ^= 1;
            var good = LinkProto.Encode(2, 0, Hex("00"));
            var p = new FrameParser();
            var all = bad.Concat(good).ToArray();
            p.Feed(all, 0, all.Length);
            var got = Drain(p);
            Assert.Single(got);
            Assert.Equal(2, got[0].Seq);
            Assert.True(p.Dropped >= 1);
        }

        [Fact]
        public void Parser_drops_len_over_max()
        {
            var p = new FrameParser();
            var hdr = new byte[] { 0xA5, 1, 0, (LinkProto.MaxPayload + 1) >> 8, (LinkProto.MaxPayload + 1) & 0xFF };
            var good = LinkProto.Encode(5, 0, Hex("00"));
            var all = hdr.Concat(good).ToArray();
            p.Feed(all, 0, all.Length);
            var got = Drain(p);
            Assert.Single(got);
            Assert.Equal(5, got[0].Seq);
        }

        [Fact]
        public void Parser_handles_sof_inside_payload_of_real_frame()
        {
            // a bad frame whose CRC fails must not swallow a real frame that starts inside it
            var real = LinkProto.Encode(0x42, 2, Hex("00 A5 A5 A5"));
            var p = new FrameParser();
            var all = new byte[] { 0xA5, 0x00 }.Concat(real).ToArray();
            p.Feed(all, 0, all.Length);
            var got = Drain(p);
            Assert.Single(got);
            Assert.Equal(0x42, got[0].Seq);
        }

        [Fact]
        public void Max_size_frame_round_trips()
        {
            var payload = Enumerable.Range(0, LinkProto.MaxPayload).Select(i => (byte)i).ToArray();
            var f = LinkProto.Encode(1, 2, payload);
            var p = new FrameParser();
            p.Feed(f, 0, f.Length);
            var got = Drain(p);
            Assert.Equal(payload, got.Single().Payload);
        }

        [Fact]
        public void Hello_parse_v10_and_v11()
        {
            Assert.True(SerialLinkTransport.TryParseHello(Hex("00 53 47 4C 4B 01 01 00 20 00"), out var proto, out var fw, out var max, out var caps));
            Assert.Equal(1, proto); Assert.Equal(0x0100, fw); Assert.Equal(8192, max); Assert.Equal(0, caps);
            Assert.True(SerialLinkTransport.TryParseHello(Hex("00 53 47 4C 4B 01 01 01 20 00 00 01"), out proto, out fw, out max, out caps));
            Assert.Equal(0x0101, fw); Assert.Equal(1, caps);
            Assert.False(SerialLinkTransport.TryParseHello(Hex("00 58 47 4C 4B 01 01 00 20 00"), out _, out _, out _, out _));
        }

        [Fact]
        public void Op_timeout_formula()
        {
            Assert.Equal(229, SerialLinkTransport.OpTimeoutMs(5123));   // docs/02 §6 example
            Assert.Equal(101, SerialLinkTransport.OpTimeoutMs(7));
        }
    }
}
