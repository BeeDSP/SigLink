using System;
using System.Threading;

namespace SigLink
{
    /// <summary>
    /// Process-wide state shared by every SigLinkChannel instance (README D11).
    /// - One transport: SigmaStudio can create extra channel objects (toolbox, copy/paste,
    ///   reload) and can have several projects open; separate transports would fight over the
    ///   single COM port. v1 supports one bridge (docs/02 §7.4).
    /// - One long-operation lock: EEPROM backup/restore/write from two blocks must not interleave.
    /// - Which driver (= project) last downloaded a program, so the other blocks can warn that
    ///   the DSP isn't running their project.
    /// </summary>
    internal static class TransportHub
    {
        private static readonly object Lock = new object();
        private static SerialLinkTransport _transport;
        private static int _refs;
        private static object _dspOwner;

        /// <summary>Held for the whole of one EEPROM / reset operation from any block.</summary>
        public static readonly SemaphoreSlim LongOp = new SemaphoreSlim(1, 1);

        /// <summary>Raised (any thread) when another driver downloads, or the DSP is reset.</summary>
        public static event Action DspOwnerChanged;

        public static ILinkTransport Acquire()
        {
            lock (Lock)
            {
                if (_transport == null)
                {
                    _transport = new SerialLinkTransport();
                    _transport.Start();
                }
                _refs++;
                return _transport;
            }
        }

        public static void Release(ILinkTransport t)
        {
            lock (Lock)
            {
                if (t == null || t != _transport) return;
                if (--_refs > 0) return;
                _transport = null;
            }
            t.Dispose();
        }

        /// <summary>The driver whose download is in the DSP (null = unknown, e.g. after a reset).</summary>
        public static object DspOwner => Volatile.Read(ref _dspOwner);

        public static void SetDspOwner(object driver)
        {
            if (ReferenceEquals(Interlocked.Exchange(ref _dspOwner, driver), driver)) return;
            try { DspOwnerChanged?.Invoke(); }
            catch (Exception e) { Log.Info("DspOwnerChanged handler threw " + e.Message); }
        }
    }
}
