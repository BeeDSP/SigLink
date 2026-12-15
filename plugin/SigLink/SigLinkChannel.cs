using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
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
    [ToolboxBitmap(typeof(SigLinkChannel), "SigLink_16.ico")]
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
        [NonSerialized] private Button _reset;
        [NonSerialized] private SigLinkDriver _driver;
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
            _transport = TransportHub.Acquire();
            _transport.ConnectionChanged += OnConnectionChanged;
            TransportHub.DspOwnerChanged += OnDspOwnerChanged;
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
            {
                d.Attach(_transport);
                _driver = d;
            }
        }

        // Keep the transport alive here: SigmaStudio may attach a driver again later.
        // It is closed only in Dispose().
        public override BaseHWdriver CleanHWDriver(BaseIC ic) => base.CleanHWDriver(ic);

        public override bool UpdateComs(int cs) => true;

        // Copy/paste clones fields memberwise: give the copy its own transport reference and UI.
        public override GoObject CopyObject(GoCopyDictionary env)
        {
            var obj = base.CopyObject(env);
            if (obj is SigLinkChannel copy && !ReferenceEquals(copy, this))
            {
                copy._disposed = false;
                copy._status = null;
                copy._reset = null;
                copy._writeProgram = copy._backup = copy._restore = null;
                copy._busy = false;
                copy.Init();
            }
            return obj;
        }

        public override bool OnContextClick(GoInputEventArgs evt, GoView view) => true;

        // SigmaStudio's USB arrival/removal hook: re-check right away instead of waiting for the
        // transport's own 0.5 s port check / 2 s heartbeat.
        public override void UsbDeviceNotification(bool newDeviceFound)
        {
            Log.Info("channel: USB device notification (new=" + newDeviceFound + ")");
            _transport?.CheckNow();
            base.UsbDeviceNotification(newDeviceFound);
        }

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
                TransportHub.DspOwnerChanged -= OnDspOwnerChanged;
                TransportHub.Release(t);
            }
            base.Dispose();
        }

        /// <summary>Re-arm SigmaStudio's "communication error" dialog (call on reconnect).</summary>
        public void ResetCommunicationErrorState() => Interlocked.Exchange(ref _bShowCommsError, 1);

        // ── UI on the block (docs/01 §4.4) ─────────────────────────────────

        [NonSerialized] private Button _writeProgram, _backup, _restore;
        [NonSerialized] private bool _busy;

        public override Control CreateCtrl(int i)
        {
            if (i == -1)
            {
                return new Label
                {
                    Text = "SigLink",
                    Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold),
                    TextAlign = ContentAlignment.MiddleCenter,
                    Dock = DockStyle.Top,
                };
            }

            var name = _transport?.DeviceName;
            var connected = name != null;
            _status = new Label
            {
                Text = connected ? name : NotConnectedText,
                ForeColor = connected ? Color.Green : Color.Gray,
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Top,
                AutoSize = false,
                Height = 30,
            };
            _reset = MakeButton("Reset DSP", OnResetClick);
            _writeProgram = MakeButton("Write Program", OnWriteProgramClick);
            _backup = MakeButton("Backup", OnBackupClick);
            _restore = MakeButton("Restore", OnRestoreClick);

            var grid = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, Dock = DockStyle.Top, Height = 56 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            grid.Controls.Add(_reset, 0, 0);
            grid.Controls.Add(_writeProgram, 1, 0);
            grid.Controls.Add(_backup, 0, 1);
            grid.Controls.Add(_restore, 1, 1);

            var tip = new ToolTip();
            tip.SetToolTip(_reset, "Pulse the ADAU1701 /RESET line (the DSP restarts / self-boots)");
            tip.SetToolTip(_writeProgram, "Write the last Link-Compile-Download (with current parameter values) to the self-boot EEPROM");
            tip.SetToolTip(_backup, "Read the whole self-boot EEPROM into a .bin file");
            tip.SetToolTip(_restore, "Write a .bin (or SigmaStudio E2Prom.bin / E2Prom.Hex) file into the self-boot EEPROM");

            // The bridge may connect before this label has a window handle (opening a project:
            // controls are built ~100 ms before they're shown). OnConnectionChanged can't update
            // a label without a handle, so re-sync from the live state once the handle exists.
            _status.HandleCreated += (s, e) => RefreshStatus();

            var panel = new Panel { Padding = new Padding(4), Size = new Size(200, 96) };
            panel.Controls.Add(grid);        // docked Top in reverse order: label above the buttons
            panel.Controls.Add(_status);
            UpdateButtons(connected);
            return panel;
        }

        private static Button MakeButton(string text, EventHandler click)
        {
            var b = new Button { Text = text, Dock = DockStyle.Fill, Margin = new Padding(1) };
            b.Click += click;
            return b;
        }

        private void UpdateButtons(bool connected)
        {
            foreach (var b in new[] { _reset, _writeProgram, _backup, _restore })
                if (b != null) b.Enabled = connected && !_busy;
        }

        private void OnConnectionChanged(bool connected, string name)
        {
            Log.Info("channel: " + (connected ? "connected " + name : "disconnected"));
            if (connected) ResetCommunicationErrorState();

            var label = _status;
            if (label == null || !label.IsHandleCreated) return;    // HandleCreated → RefreshStatus covers it
            try { label.BeginInvoke((Action)RefreshStatus); }
            catch (InvalidOperationException) { /* handle destroyed meanwhile */ }
        }

        private void OnDspOwnerChanged()
        {
            var label = _status;
            if (label == null || !label.IsHandleCreated) return;
            try { label.BeginInvoke((Action)RefreshStatus); }
            catch (InvalidOperationException) { }
        }

        /// <summary>
        /// True when another open project (another driver in this SigmaStudio) downloaded last:
        /// this project's sliders would then write into someone else's program.
        /// </summary>
        private bool DspRunsOtherProject
        {
            get
            {
                var owner = TransportHub.DspOwner;
                return owner != null && _driver != null && !ReferenceEquals(owner, _driver);
            }
        }

        /// <summary>UI thread: show the transport's current state (not the last event).</summary>
        private void RefreshStatus()
        {
            var label = _status;
            var name = _transport?.DeviceName;
            if (label != null && !_busy)
            {
                if (name != null && DspRunsOtherProject)
                {
                    label.Text = name + "\nDSP: other project";
                    label.ForeColor = Color.DarkOrange;
                }
                else
                {
                    label.Text = name ?? NotConnectedText;
                    label.ForeColor = name != null ? Color.Green : Color.Gray;
                }
            }
            UpdateButtons(name != null);
        }

        private static void Info(string msg) => MessageBox.Show(msg, "SigLink", MessageBoxButtons.OK, MessageBoxIcon.Information);
        private static void Error(string msg) => MessageBox.Show(msg, "SigLink", MessageBoxButtons.OK, MessageBoxIcon.Error);

        /// <summary>Runs a long EEPROM job with progress on the status label; one at a time.</summary>
        private async Task RunBusy(string what, Func<ILinkTransport, IProgress<string>, Task> job)
        {
            var t = _transport;
            if (t == null || !t.IsConnected || _busy) return;
            if (!TransportHub.LongOp.Wait(0))
            {
                Info("Another SigLink block (other open project) is busy with an EEPROM/reset operation.\nTry again when it has finished.");
                return;
            }
            _busy = true;
            UpdateButtons(true);
            var label = _status;
            var progress = new Progress<string>(m => { if (label != null) { label.Text = m; label.ForeColor = Color.DarkOrange; } });
            try
            {
                await job(t, progress);
            }
            catch (Exception e)
            {
                var msg = (e as AggregateException)?.InnerException?.Message ?? e.Message;
                Log.Info("channel: " + what + " failed: " + msg);
                Error(what + " failed:\n" + msg);
            }
            finally
            {
                _busy = false;
                TransportHub.LongOp.Release();
                RefreshStatus();
            }
        }

        // Pulses the ADAU1701 /RESET line through the bridge (fw >= 1.1, L2 CMD 0x03).
        // The DSP then restarts (and self-boots from its EEPROM if the board is set up for it).
        private async void OnResetClick(object sender, EventArgs e)
        {
            await RunBusy("Reset DSP", async (t, p) =>
            {
                var st = await t.Run(ops => ops.DspReset());
                Log.Info("channel: Reset DSP -> " + st);
                if (st == LinkStatus.Ok) TransportHub.SetDspOwner(null);
                if (st == LinkStatus.UnknownCmd) Error("This SigLink firmware has no DSP reset line configured.");
                else if (st != LinkStatus.Ok) Error("Reset DSP failed: " + st);
            });
        }

        private async void OnBackupClick(object sender, EventArgs e)
        {
            string path;
            using (var dlg = new SaveFileDialog
            {
                Title = "Backup self-boot EEPROM",
                Filter = "EEPROM image (*.bin)|*.bin|All files (*.*)|*.*",
                FileName = "SigLink-EEPROM-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bin",
            })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                path = dlg.FileName;
            }
            await RunBusy("Backup", async (t, p) =>
            {
                var img = await Eeprom.BackupAsync(t, p);
                File.WriteAllBytes(path, img);
                Info(string.Format("EEPROM backed up: {0} bytes ({1} KB detected)\n{2}", img.Length, img.Length / 1024, path));
            });
        }

        private async void OnRestoreClick(object sender, EventArgs e)
        {
            string path;
            using (var dlg = new OpenFileDialog
            {
                Title = "Restore self-boot EEPROM",
                Filter = "EEPROM image (*.bin;*.hex)|*.bin;*.hex|All files (*.*)|*.*",
            })
            {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                path = dlg.FileName;
            }
            byte[] img;
            try { img = Eeprom.LoadImage(path); }
            catch (Exception ex) { Error("Cannot read " + path + ":\n" + ex.Message); return; }
            if (img.Length == 0 || img.Length > Eeprom.AddressSpace) { Error("Image size " + img.Length + " is not 1..65536 bytes."); return; }
            if (MessageBox.Show(string.Format("Overwrite the self-boot EEPROM with {0} bytes from\n{1}?", img.Length, path),
                    "SigLink", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;

            await RunBusy("Restore", async (t, p) =>
            {
                int pages = await Eeprom.RestoreAsync(t, img, p);
                Info(string.Format("EEPROM restored and verified ({0} bytes, {1} page(s) changed).", img.Length, pages));
            });
        }

        // Builds the ADAU1701 self-boot image from the last download (+ live param changes),
        // writes and verifies it, then offers a DSP reset to boot from it.
        private async void OnWriteProgramClick(object sender, EventArgs e)
        {
            var d = _driver;
            var img = d?.Capture.BuildImage();
            if (img == null)
            {
                Info("Nothing to write yet: run Link-Compile-Download through SigLink first.\n" +
                     "SigLink builds the self-boot image from the last download (with the current parameter values).");
                return;
            }
            if (MessageBox.Show(string.Format(
                    "Write the current program as a self-boot image ({0} bytes) into the EEPROM?\nThe current EEPROM content is overwritten (use Backup first if you need it).", img.Length),
                    "SigLink", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;

            bool reset = false;
            await RunBusy("Write Program", async (t, p) =>
            {
                int pages = await Eeprom.RestoreAsync(t, img, p);
                Log.Info("channel: Write Program ok, " + img.Length + " bytes, " + pages + " page(s)");
                reset = MessageBox.Show("Self-boot image written and verified (" + img.Length + " bytes).\n\n" +
                                        "Reset the DSP now so it boots from the EEPROM?", "SigLink",
                                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
                if (!reset) return;

                p.Report("Resetting DSP…");
                var st = await t.Run(ops => ops.DspReset());
                if (st != LinkStatus.Ok) { Error("Reset DSP failed: " + st); return; }
                await Task.Delay(1000);                                   // self-boot: ADAU is I2C master for a while
                var expected = d.Capture.ProgramForCheck();
                var dev = d.I2cDev;
                var got = await t.Run(ops => Adau1701.ReadSplit(ops, dev, Adau1701.ParamEnd, expected.Length));
                bool booted = got != null && got.SequenceEqual(expected);
                TransportHub.SetDspOwner(booted ? d : null);                // booted = this project's image runs
                if (booted)
                    Info("The DSP booted from the EEPROM: its Program RAM matches the written program.");
                else
                    Error("After the reset the DSP's Program RAM does not match the written program.\n" +
                          "Check that the board is in self-boot mode (SELFBOOT pin high) and the EEPROM is at 0x50.");
            });
        }
    }
}
