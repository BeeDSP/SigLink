using System;
using System.Collections.Generic;
using System.IO;

namespace SigLink
{
    /// <summary>
    /// What the driver saw of the last Link-Compile-Download, kept up to date with live param
    /// writes, so "Write Program" can put exactly what is running now into the self-boot EEPROM.
    /// SigmaStudio 4.7 download = Write(Package) × 5: CoreRegister (00 18), Program Data,
    /// Param, HWConFiguration (24 B at 0x081C), CoreRegister (00 1C).
    /// </summary>
    internal sealed class DownloadCapture
    {
        private readonly object _lock = new object();
        private byte[] _coreFirst, _program, _param, _hwConfig, _coreLast;
        private bool _afterHw;

        /// <summary>Feed every successfully written pack (in order).</summary>
        public void OnWrite(string name, uint address, byte[] values, int mode)
        {
            if (values == null || values.Length == 0) return;
            name = name ?? "";
            lock (_lock)
            {
                if (name.EndsWith("CoreRegister") && address == Adau1701.CoreControl && values.Length == 2)
                {
                    if (_afterHw) { _coreLast = (byte[])values.Clone(); _afterHw = false; }
                    else _coreFirst = (byte[])values.Clone();
                    return;
                }
                if (name == "Program Data" && address == Adau1701.ParamEnd)
                {
                    _program = (byte[])values.Clone();
                    _param = null; _hwConfig = null; _coreLast = null; _afterHw = false;
                    return;
                }
                if (name == "Param" && address == 0)
                {
                    _param = new byte[4096];
                    Buffer.BlockCopy(values, 0, _param, 0, Math.Min(values.Length, _param.Length));
                    return;
                }
                if (name.EndsWith("HWConFiguration") && address == Adau1701.CoreControl)
                {
                    _hwConfig = (byte[])values.Clone();
                    _afterHw = true;
                    return;
                }
                // Live tuning: keep the param image current (normal or safeload write).
                if (_param != null && address < Adau1701.ParamEnd)
                {
                    if (mode == 1)
                    {
                        // safeload value: 1..5 B, right-aligned in the 4-byte param word
                        var w = new byte[4];
                        int n = Math.Min(4, values.Length);
                        Buffer.BlockCopy(values, values.Length - n, w, 4 - n, n);
                        Buffer.BlockCopy(w, 0, _param, (int)address * 4, 4);
                    }
                    else
                    {
                        int off = (int)address * 4;
                        Buffer.BlockCopy(values, 0, _param, off, Math.Min(values.Length, _param.Length - off));
                    }
                }
            }
        }

        public bool IsComplete
        {
            get { lock (_lock) return _program != null && _param != null && _hwConfig != null && _coreFirst != null; }
        }

        /// <summary>The program bytes the self-boot image writes (for the post-boot check).</summary>
        public byte[] ProgramForCheck()
        {
            lock (_lock)
            {
                if (_program == null) return null;
                var r = new byte[SelfBoot.TrimProgram(_program)];
                Buffer.BlockCopy(_program, 0, r, 0, r.Length);
                return r;
            }
        }

        public byte[] BuildImage()
        {
            lock (_lock)
            {
                if (!IsComplete) return null;
                // Final core value: the last CoreRegister write; if it wasn't seen, the HWConfig's
                // own core value with the run bit (0x04) that SigmaStudio's final write sets.
                var last = _coreLast ?? new[] { _hwConfig[0], (byte)(_hwConfig[1] | 0x04) };
                return SelfBoot.Build(_coreFirst, _program, _param, _hwConfig, last);
            }
        }
    }

    /// <summary>
    /// ADAU1701 self-boot EEPROM image, laid out exactly like SigmaStudio 4.7's own E2Prom.bin
    /// export (verified byte-for-byte against one, see SelfBootTests):
    ///   0x01 LEN(2, BE) CHIP(0x00) SUBADDR(2, BE) DATA…   write; LEN = 3 + data length
    ///   0x03                                             no-op
    ///   0x06                                             end
    /// </summary>
    internal static class SelfBoot
    {
        public const byte MsgWrite = 0x01;
        public const byte MsgNop = 0x03;
        public const byte MsgEnd = 0x06;
        private const int NopsAfterFirstCore = 18;
        private const int ProgramRoundWords = 64;   // program written in whole blocks of 64 words

        /// <summary>Register widths of the 24-byte HWConFiguration block starting at 0x081C.</summary>
        public static readonly int[] HwConfigWidths = { 2, 1, 2, 1, 3, 3, 2, 2, 2, 2, 2, 2 };

        public static byte[] Build(byte[] coreFirst, byte[] program, byte[] param, byte[] hwConfig, byte[] coreLast)
        {
            var ms = new MemoryStream();
            Write(ms, Adau1701.CoreControl, new[] { coreFirst[0], (byte)(coreFirst[1] | 0x40) });
            for (int i = 0; i < NopsAfterFirstCore; i++) ms.WriteByte(MsgNop);
            Write(ms, 0x0800, new byte[32]);                                  // interface registers 0x0800-0x0807

            int paramLen = TrimParam(param);
            if (paramLen > 0) Write(ms, 0x0000, Slice(param, paramLen));
            Write(ms, (ushort)Adau1701.ParamEnd, Slice(program, TrimProgram(program)));

            int off = 0;
            ushort reg = Adau1701.CoreControl;
            foreach (var w in HwConfigWidths)
            {
                if (off + w > hwConfig.Length) break;
                var d = reg == Adau1701.CoreControl ? (byte[])coreLast.Clone() : Slice(hwConfig, off, w);
                Write(ms, reg, d);
                off += w;
                reg++;
            }
            Write(ms, Adau1701.CoreControl, coreLast);
            ms.WriteByte(MsgEnd);
            return ms.ToArray();
        }

        /// <summary>Bytes up to the last non-zero param word (the reset clears Param RAM).</summary>
        public static int TrimParam(byte[] param)
        {
            for (int w = param.Length / 4 - 1; w >= 0; w--)
                for (int b = 0; b < 4; b++)
                    if (param[w * 4 + b] != 0) return (w + 1) * 4;
            return 0;
        }

        /// <summary>Words up to the last non-NOP, rounded up to a multiple of 64 words.</summary>
        public static int TrimProgram(byte[] program)
        {
            int words = program.Length / 5, last = -1;
            for (int w = 0; w < words; w++)
            {
                bool nop = program[w * 5] == 0 && program[w * 5 + 1] == 0 && program[w * 5 + 2] == 0 &&
                           program[w * 5 + 3] == 0 && (program[w * 5 + 4] == 1 || program[w * 5 + 4] == 0);
                if (!nop) last = w;
            }
            int n = Math.Max(1, (last + 1 + ProgramRoundWords - 1) / ProgramRoundWords) * ProgramRoundWords;
            return Math.Min(words, n) * 5;
        }

        private static void Write(Stream s, ushort addr, byte[] data)
        {
            int len = 3 + data.Length;
            s.WriteByte(MsgWrite);
            s.WriteByte((byte)(len >> 8));
            s.WriteByte((byte)len);
            s.WriteByte(0x00);                                               // chip address byte
            s.WriteByte((byte)(addr >> 8));
            s.WriteByte((byte)addr);
            s.Write(data, 0, data.Length);
        }

        private static byte[] Slice(byte[] a, int n) => Slice(a, 0, n);

        private static byte[] Slice(byte[] a, int off, int n)
        {
            var r = new byte[n];
            Buffer.BlockCopy(a, off, r, 0, n);
            return r;
        }

        /// <summary>Parse an image back into (addr, data) writes, for logs/tests. Stops at End.</summary>
        public static List<KeyValuePair<ushort, byte[]>> Parse(byte[] img)
        {
            var list = new List<KeyValuePair<ushort, byte[]>>();
            int i = 0;
            while (i < img.Length)
            {
                byte t = img[i];
                if (t == MsgNop) { i++; continue; }
                if (t != MsgWrite) break;
                int len = (img[i + 1] << 8) | img[i + 2];
                var addr = (ushort)((img[i + 4] << 8) | img[i + 5]);
                list.Add(new KeyValuePair<ushort, byte[]>(addr, Slice(img, i + 6, len - 3)));
                i += 3 + len;
            }
            return list;
        }
    }
}
