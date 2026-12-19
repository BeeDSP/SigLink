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
    }
}
