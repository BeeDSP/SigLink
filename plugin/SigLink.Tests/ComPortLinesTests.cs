using System.Runtime.InteropServices;
using Xunit;

namespace SigLink.Tests
{
    public class ComPortLinesTests
    {
        [Theory]
        [InlineData(0x1011u, 0x0001u)]    // DTR + RTS on
        [InlineData(0x1001u, 0x0001u)]    // RTS only: what Windows leaves after plug-in
        [InlineData(0x3021u, 0x0001u)]    // handshake / toggle modes
        [InlineData(0xFFFFFFFFu, 0xFFFFCFCFu)]    // other bits untouched
        public void LinesOff_ClearsOnlyDtrAndRtsControl(uint flags, uint expected)
        {
            Assert.Equal(expected, ComPortLines.LinesOff(flags));
        }

        [Fact]
        public void Dcb_HasTheWin32Size()
        {
            Assert.Equal(28, Marshal.SizeOf(typeof(ComPortLines.Dcb)));
        }

        [Fact]
        public void ClearBeforeOpen_MissingPortIsIgnored()
        {
            ComPortLines.ClearBeforeOpen("COM250");
        }
    }
}
