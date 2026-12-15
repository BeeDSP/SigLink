using System;

namespace SigLink
{
    /// <summary>L2 constants, CRC and framing (docs/02-link-protocol.md §2, §4).</summary>
    internal static class LinkProto
    {
        public const byte Sof = 0xA5;
        public const int Overhead = 7;                 // SOF SEQ CMD LEN(2) CRC(2)
        public const int MaxPayload = 8192;
        public const byte ProtoVersion = 1;

        public const byte CmdHello = 0x00;
        public const byte CmdWrite = 0x01;
        public const byte CmdRead = 0x02;
        public const byte CmdDspReset = 0x03;          // extension (docs/02 §9), HELLO caps bit0
        public const byte CmdEepromWp = 0x04;          // extension (docs/02 §9), HELLO caps bit1

        public const ushort CapDspReset = 0x0001;
        public const ushort CapEepromWp = 0x0002;

        /// <summary>CRC-16/CCITT-FALSE: poly 0x1021, init 0xFFFF, no reflection, xorout 0.</summary>
        public static ushort Crc16(byte[] buf, int offset, int count)
        {
            int crc = 0xFFFF;
            for (int i = offset; i < offset + count; i++)
            {
                crc ^= buf[i] << 8;
                for (int b = 0; b < 8; b++)
                    crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x1021) & 0xFFFF : (crc << 1) & 0xFFFF;
            }
            return (ushort)crc;
        }

        public static byte[] Encode(byte seq, byte cmd, byte[] payload, int offset, int count)
        {
            if (count > MaxPayload) throw new ArgumentOutOfRangeException(nameof(count));
            var f = new byte[Overhead + count];
            f[0] = Sof;
            f[1] = seq;
            f[2] = cmd;
            f[3] = (byte)(count >> 8);
            f[4] = (byte)count;
            if (count > 0) Buffer.BlockCopy(payload, offset, f, 5, count);
            var crc = Crc16(f, 1, 4 + count);
            f[5 + count] = (byte)(crc >> 8);
            f[6 + count] = (byte)crc;
            return f;
        }

        public static byte[] Encode(byte seq, byte cmd, byte[] payload)
            => Encode(seq, cmd, payload ?? new byte[0], 0, payload?.Length ?? 0);
    }

    internal struct LinkFrame
    {
        public byte Seq;
        public byte Cmd;
        public byte[] Payload;
    }

    /// <summary>
    /// Host-side frame parser (docs/02 §6): hunt SOF, read header, payload, CRC.
    /// Bad CRC or LEN &gt; MAX_PAYLOAD: rescan from the byte right after that SOF.
    /// Feed it any chunking; take frames out with TryTake.
    /// </summary>
    internal sealed class FrameParser
    {
        private byte[] _buf = new byte[2 * (LinkProto.MaxPayload + LinkProto.Overhead)];
        private int _start, _end;

        public int Dropped { get; private set; }

        public void Clear() { _start = _end = 0; }

        public void Feed(byte[] data, int offset, int count)
        {
            if (count <= 0) return;
            if (_end + count > _buf.Length)
            {
                // compact, then grow if still needed
                int live = _end - _start;
                if (live + count > _buf.Length) Array.Resize(ref _buf, Math.Max(_buf.Length * 2, live + count));
                Buffer.BlockCopy(_buf, _start, _buf, 0, live);
                _start = 0;
                _end = live;
            }
            Buffer.BlockCopy(data, offset, _buf, _end, count);
            _end += count;
        }

        public bool TryTake(out LinkFrame frame)
        {
            frame = default(LinkFrame);
            for (;;)
            {
                while (_start < _end && _buf[_start] != LinkProto.Sof) _start++;
                int avail = _end - _start;
                if (avail < 5) { Normalize(); return false; }
                int len = (_buf[_start + 3] << 8) | _buf[_start + 4];
                if (len > LinkProto.MaxPayload) { Dropped++; _start++; continue; }
                if (avail < LinkProto.Overhead + len)
                {
                    // A stray SOF with a plausible LEN would stall us until enough bytes arrive.
                    // If a complete, CRC-valid frame already starts at a later SOF, skip to it.
                    int k = FindLaterValidFrame();
                    if (k < 0) return false;
                    Dropped++;
                    _start = k;
                    continue;
                }
                int crc = (_buf[_start + 5 + len] << 8) | _buf[_start + 6 + len];
                if (crc != LinkProto.Crc16(_buf, _start + 1, 4 + len)) { Dropped++; _start++; continue; }

                var payload = new byte[len];
                Buffer.BlockCopy(_buf, _start + 5, payload, 0, len);
                frame = new LinkFrame { Seq = _buf[_start + 1], Cmd = _buf[_start + 2], Payload = payload };
                _start += LinkProto.Overhead + len;
                Normalize();
                return true;
            }
        }

        private int FindLaterValidFrame()
        {
            for (int k = _start + 1; k + LinkProto.Overhead <= _end; k++)
            {
                if (_buf[k] != LinkProto.Sof) continue;
                int len = (_buf[k + 3] << 8) | _buf[k + 4];
                if (len > LinkProto.MaxPayload || k + LinkProto.Overhead + len > _end) continue;
                int crc = (_buf[k + 5 + len] << 8) | _buf[k + 6 + len];
                if (crc == LinkProto.Crc16(_buf, k + 1, 4 + len)) return k;
            }
            return -1;
        }

        private void Normalize()
        {
            if (_start == _end) _start = _end = 0;
        }
    }
}
