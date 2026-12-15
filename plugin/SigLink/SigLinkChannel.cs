using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.Serialization;
using System.Threading;
using System.Windows.Forms;
using Analog.BaseLib.Channel;
using Analog.BaseLib.IC;
using Northwoods.Go;

namespace SigLink
{
    /// <summary>
    /// The channel block shown in SigmaStudio's Toolbox › Channel (docs/01 §4).
    /// No OS-version check: serial I/O works on every Windows that runs .NET 4.7.2.
    /// </summary>
    [PCprotocol(Protocol)]
    [Category("Channel")]
    [Description("SigLink (ESP32-C3 USB)")]
    [Serializable]
    public class SigLinkChannel : BaseChannel
    {
        // The protocol string must match in 4 places, the part number in 2 (docs/01 §3).
        public const string Protocol = "SigLink";
        public const string DriverPartNumber = "SigLinkDriver";
        private const string SigmaFamily = "Sigma100";   // ADAU1701/1702/1401
        private const string NotConnectedText = "Not connected";

        [NonSerialized] private ILinkTransport _transport;
        [NonSerialized] private Label _status;
        [NonSerialized] private bool _disposed;

        public SigLinkChannel() : base()
        {
            Init();
        }

        // Used when a project that already contains the block is opened (docs/01 §4.2).
        public SigLinkChannel(SerializationInfo info, StreamingContext context) : base(info, context)
        {
            Init();
        }

        private void Init()
        {
            Log.Info("channel: init");
            _transport = new NullLinkTransport();   // TODO: SerialLinkTransport
            _transport.ConnectionChanged += OnConnectionChanged;
            _transport.Start();
        }

        public override int AllowedIC => 1;

        public override void FinishDeserialization() { }

        protected override string ForceHWdriver(int cs, string pcProtocol, string partNum)
        {
            if (pcProtocol == Protocol && partNum == SigmaFamily)
                return DriverPartNumber;
            return base.ForceHWdriver(cs, pcProtocol, partNum);
        }

        // v1: always report one device, like the earlier plugin (docs/01 §4.3, Q4).
        protected override int PCdevicesCount(string pcProtocol) => pcProtocol == Protocol ? 1 : 0;

        // The only place to hand the transport to the driver SigmaStudio created.
        protected override void SetHWDriverAndIC(HWdriverKey key, BaseHWdriver driver, BaseIC ic)
        {
            base.SetHWDriverAndIC(key, driver, ic);
            if (driver is SigLinkDriver d)
                d.Attach(_transport);
        }

        // Keep the transport alive here: SigmaStudio may attach a driver again later.
        // It is closed only in Dispose().
        public override BaseHWdriver CleanHWDriver(BaseIC ic) => base.CleanHWDriver(ic);

        public override bool UpdateComs(int cs) => true;

        public override bool OnContextClick(GoInputEventArgs evt, GoView view) => true;

        public override void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Log.Info("channel: dispose");
            var t = _transport;
            _transport = null;
            if (t != null)
            {
                t.ConnectionChanged -= OnConnectionChanged;
                t.Dispose();
            }
            base.Dispose();
        }

        /// <summary>Re-arm SigmaStudio's "communication error" dialog (call on reconnect).</summary>
        public void ResetCommunicationErrorState() => Interlocked.Exchange(ref _bShowCommsError, 1);

        // ── UI on the block (docs/01 §4.4) ─────────────────────────────────

        public override Control CreateCtrl(int i)
        {
            if (i == -1)
            {
                // Header. TODO: logo PictureBox from an embedded resource.
                return new Label
                {
                    Text = "SigLink",
                    Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold),
                    TextAlign = ContentAlignment.MiddleCenter,
                    Dock = DockStyle.Top,
                };
            }

            var connected = _transport?.IsConnected == true;
            _status = new Label
            {
                Text = connected ? "Connected" : NotConnectedText,
                ForeColor = connected ? Color.Green : Color.Gray,
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Top,
                AutoSize = false,
            };

            var panel = new Panel { Padding = new Padding(5), Size = new Size(140, 60) };
            panel.Controls.Add(_status);
            return panel;
        }

        private void OnConnectionChanged(bool connected, string name)
        {
            Log.Info("channel: " + (connected ? "connected " + name : "disconnected"));
            if (connected) ResetCommunicationErrorState();

            var label = _status;
            if (label == null || !label.IsHandleCreated) return;
            label.BeginInvoke((Action)(() =>
            {
                label.Text = connected ? name : NotConnectedText;
                label.ForeColor = connected ? Color.Green : Color.Gray;
            }));
        }
    }
}
