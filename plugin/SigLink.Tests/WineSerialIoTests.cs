using Xunit;

namespace SigLink.Tests
{
    public class WineSerialIoTests
    {
        [Theory]
        [InlineData("/dev/cu.usbmodem14201", @"\\?\unix\dev\cu.usbmodem14201")]
        [InlineData("/dev/ttyACM0", @"\\?\unix\dev\ttyACM0")]
        [InlineData("COM5", @"\\.\COM5")]
        [InlineData("com12", @"\\.\com12")]
        public void Win32Path_MapsHostDevicesAndComPorts(string name, string expected)
        {
            Assert.Equal(expected, WineSerialIo.Win32Path(name));
        }

        [Theory]
        [InlineData("/dev/cu.usbmodem14201", true)]
        [InlineData("COM5", false)]
        public void IsHostDevice(string name, bool expected)
        {
            Assert.Equal(expected, WineSerialIo.IsHostDevice(name));
        }

        [Fact]
        public void ListCommand_ListsBothPatternsIntoTheFileAtomically()
        {
            Assert.Equal(
                "sh -c \"ls -d /dev/cu.usbmodem* /dev/ttyACM* > '/tmp/p.tmp' 2>/dev/null; mv '/tmp/p.tmp' '/tmp/p'\"",
                WineSerialIo.ListCommand("/tmp/p"));
        }

        [Fact]
        public void ListCommand_QuotesSingleQuotesInThePath()
        {
            Assert.Contains(@"mv '/home/o'\''neil/p.tmp' '/home/o'\''neil/p'",
                            WineSerialIo.ListCommand("/home/o'neil/p"));
        }

        [Fact]
        public void ParsePorts_KeepsDevLinesSorted()
        {
            Assert.Equal(new[] { "/dev/cu.usbmodem1101", "/dev/cu.usbmodem14201" },
                         WineSerialIo.ParsePorts("/dev/cu.usbmodem14201\n/dev/cu.usbmodem1101\n\nls: junk\n"));
        }

        [Fact]
        public void ParsePorts_EmptyOutputIsNoPorts()
        {
            Assert.Empty(WineSerialIo.ParsePorts(""));
        }

        [Theory]
        [InlineData(0xFFFFFFFFu, 87, true)]    // a tty under Wine
        [InlineData(0xFFFFFFFFu, 2, false)]    // gone
        [InlineData(0xFFFFFFFFu, 3, false)]
        [InlineData(0x80u, 0, true)]
        public void IsPresent_OnlyNotFoundMeansGone(uint attrs, int error, bool expected)
        {
            Assert.Equal(expected, WineSerialIo.IsPresent(attrs, error));
        }
    }
}
