using System;
using System.Runtime.InteropServices;

namespace SigLink
{
    /// <summary>
    /// Detects SigmaStudio running under Wine (Linux / macOS). Environment.OSVersion and
    /// RuntimeInformation report Windows there; ntdll's Wine-only exports do not lie.
    /// </summary>
    internal static class WineHost
    {
        [DllImport("kernel32", CharSet = CharSet.Ansi)]
        private static extern IntPtr GetModuleHandle(string name);

        [DllImport("kernel32", CharSet = CharSet.Ansi, BestFitMapping = false)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr GetVersionFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void GetHostVersionFn(out IntPtr sysname, out IntPtr release);

        private static readonly Lazy<string> _description = new Lazy<string>(Detect);

        /// <summary>True when running under Wine.</summary>
        public static bool IsWine => _description.Value != null;

        /// <summary>null on real Windows, else e.g. "Wine 9.0 on Linux 6.8.0".</summary>
        public static string Description => _description.Value;

        private static string Detect()
        {
            try
            {
                var ntdll = GetModuleHandle("ntdll.dll");
                if (ntdll == IntPtr.Zero) return null;
                var pVer = GetProcAddress(ntdll, "wine_get_version");
                if (pVer == IntPtr.Zero) return null;

                var ver = Marshal.PtrToStringAnsi(
                    Marshal.GetDelegateForFunctionPointer<GetVersionFn>(pVer)()) ?? "?";
                var host = "unknown host";
                var pHost = GetProcAddress(ntdll, "wine_get_host_version");
                if (pHost != IntPtr.Zero)
                {
                    Marshal.GetDelegateForFunctionPointer<GetHostVersionFn>(pHost)(out var sys, out var rel);
                    host = (Marshal.PtrToStringAnsi(sys) ?? "?") + " " + (Marshal.PtrToStringAnsi(rel) ?? "");
                }
                return "Wine " + ver + " on " + host.Trim();
            }
            catch (Exception)
            {
                return null;                               // never let detection break the plugin
            }
        }
    }
}
