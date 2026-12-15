using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace SigLink.Tests
{
    public class SelfBootTests
    {
        public SelfBootTests() { SigLink.Log.ToFile = false; }

        // A SigmaStudio 4.7 export of one project: "<name>_IC_1.h" (program/param/register defaults)
        // and "<name>_IC 2/E2Prom.bin" (its self-boot image). Not committed (user design);
        // the test is a no-op when the files are absent. Override with SIGLINK_E2PROM_SAMPLE=<dir>.
        private static readonly string SampleDir =
            Environment.GetEnvironmentVariable("SIGLINK_E2PROM_SAMPLE") ?? @"D:\Projects\Audio\Audio2";

        private static byte[] HArray(string h, string name)
        {
            int i = h.IndexOf(name, StringComparison.Ordinal);
            int open = h.IndexOf('{', i), close = h.IndexOf("};", open, StringComparison.Ordinal);
            return Regex.Matches(h.Substring(open, close - open), @"0x([0-9A-Fa-f]{2})")
                .Cast<Match>().Select(m => Convert.ToByte(m.Groups[1].Value, 16)).ToArray();
        }

        [Fact]
        public void Build_reproduces_SigmaStudio_E2Prom_bin()
        {
            var hFile = Path.Combine(SampleDir, "Design 1_IC_1.h");
            var binFile = Path.Combine(SampleDir, "Design 1_IC 2", "E2Prom.bin");
            if (!File.Exists(hFile) || !File.Exists(binFile)) return;

            var h = File.ReadAllText(hFile);
            var img = SelfBoot.Build(
                HArray(h, "R0_COREREGISTER_IC_1_Default["),
                HArray(h, "Program_Data_IC_1["),
                HArray(h, "Param_Data_IC_1["),
                HArray(h, "R3_HWCONFIGURATION_IC_1_Default["),
                HArray(h, "R4_COREREGISTER_IC_1_Default["));
            var expected = File.ReadAllBytes(binFile);

            Assert.Equal(expected.Take(img.Length).ToArray(), img);              // identical up to the End byte
            Assert.True(expected.Skip(img.Length).All(b => b == 0));             // SigmaStudio only zero-pads after it
        }

        [Fact]
        public void Message_layout()
        {
            var prog = Enumerable.Range(0, 1024).SelectMany(_ => new byte[] { 0, 0, 0, 0, 1 }).ToArray();
            prog[4] = 0x02;                                                       // word 0 not a NOP
            var param = new byte[4096]; param[7] = 0x11;                          // word 1 non-zero
            var hw = new byte[24]; hw[0] = 0x00; hw[1] = 0x18; hw[2] = 0x08; hw[23] = 0x01;
            var img = SelfBoot.Build(new byte[] { 0x00, 0x18 }, prog, param, hw, new byte[] { 0x00, 0x1C });

            Assert.Equal(new byte[] { 0x01, 0x00, 0x05, 0x00, 0x08, 0x1C, 0x00, 0x58 }, img.Take(8).ToArray());
            Assert.True(img.Skip(8).Take(18).All(b => b == SelfBoot.MsgNop));
            Assert.Equal(SelfBoot.MsgEnd, img.Last());

            var w = SelfBoot.Parse(img);
            Assert.Equal(new ushort[] { 0x081C, 0x0800, 0x0000, 0x0400, 0x081C, 0x081D, 0x081E, 0x081F, 0x0820, 0x0821,
                                        0x0822, 0x0823, 0x0824, 0x0825, 0x0826, 0x0827, 0x081C }, w.Select(x => x.Key).ToArray());
            Assert.Equal(8, w[2].Value.Length);                                   // param trimmed to last non-zero word
            Assert.Equal(64 * 5, w[3].Value.Length);                              // program rounded to 64 words
            Assert.Equal(new byte[] { 0x00, 0x1C }, w[4].Value);                  // HWConfig's 0x081C = final core value
            Assert.Equal(new byte[] { 0x08 }, w[5].Value);
            Assert.Equal(new byte[] { 0x00, 0x01 }, w[15].Value);
        }

        [Fact]
        public void Capture_tracks_download_and_live_param_writes()
        {
            var c = new DownloadCapture();
            Assert.Null(c.BuildImage());
            var prog = Enumerable.Range(0, 1024).SelectMany(_ => new byte[] { 0, 0, 0, 0, 1 }).ToArray();
            var param = new byte[4096];
            var hw = new byte[24]; hw[1] = 0x18;
            c.OnWrite("IC 1.CoreRegister", 0x081C, new byte[] { 0x00, 0x18 }, 0);
            c.OnWrite("Program Data", 0x0400, prog, 0);
            c.OnWrite("Param", 0x0000, param, 0);
            c.OnWrite("IC 1.HWConFiguration", 0x081C, hw, 0);
            c.OnWrite("IC 1.CoreRegister", 0x081C, new byte[] { 0x00, 0x1C }, 0);
            Assert.True(c.IsComplete);

            c.OnWrite("Gain1", 0x0004, new byte[] { 0x00, 0x65, 0xAC, 0x8C }, 0);                 // normal write
            c.OnWrite("Sine", 0x0001, new byte[] { 0x00, 0x00, 0x02, 0xAA, 0xAE }, 1);           // safeload (5 B)
            var w = SelfBoot.Parse(c.BuildImage());
            var p = w.First(x => x.Key == 0x0000).Value;
            Assert.Equal(new byte[] { 0x00, 0x02, 0xAA, 0xAE }, p.Skip(4).Take(4).ToArray());
            Assert.Equal(new byte[] { 0x00, 0x65, 0xAC, 0x8C }, p.Skip(16).Take(4).ToArray());
            Assert.Equal(new byte[] { 0x00, 0x1C }, w.Last().Value);
        }

        [Fact]
        public void Eeprom_detect_size_by_wraparound()
        {
            var all = new byte[Eeprom.AddressSpace];
            var rnd = new Random(1);
            var chip = new byte[32768];
            rnd.NextBytes(chip);
            for (int i = 0; i < all.Length; i++) all[i] = chip[i % chip.Length];
            Assert.Equal(32768, Eeprom.DetectSize(all));

            rnd.NextBytes(all);
            Assert.Equal(65536, Eeprom.DetectSize(all));
        }

        [Fact]
        public void Eeprom_dirty_pages()
        {
            var cur = new byte[100];
            var img = (byte[])cur.Clone();
            img[0] = 1; img[40] = 1; img[99] = 1;
            Assert.Equal(new[] { 0, 32, 96 }, Eeprom.DirtyPages(cur, img).ToArray());
            Assert.Empty(Eeprom.DirtyPages(cur, (byte[])cur.Clone()));
        }
    }
}
