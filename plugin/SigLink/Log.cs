using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Analog.BaseLib.Channel;

namespace SigLink
{
    /// <summary>
    /// Plugin log (docs/01 §8): %LOCALAPPDATA%\SigLink\log.txt + Debug output.
    /// FirstSeen() dumps a Package array the first time each (method, name, type) key
    /// appears. That is how the open questions Q2/Q3/Q5/Q6 get answered from a real run.
    /// </summary>
    internal static class Log
    {
        /// <summary>When true, dump every call, not only the first of each kind.</summary>
        public static bool Verbose = false;

        private static readonly object Lock = new object();
        private static readonly HashSet<string> Seen = new HashSet<string>();
        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SigLink", "log.txt");

        public static void Info(string msg)
        {
            var line = DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg;
            Debug.WriteLine("[SigLink] " + line);
            lock (Lock)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    File.AppendAllText(FilePath, line + Environment.NewLine);
                }
                catch { /* logging must never break SigmaStudio */ }
            }
        }

        public static void FirstSeen(string method, params Package[] packs)
        {
            if (packs == null) { Info(method + " packs=null"); return; }
            var p0 = packs.Length > 0 ? packs[0] : null;
            var key = method + "|" + (p0?.parameterName ?? "") + "|" + (p0?.GetType().Name ?? "") + "|" + packs.Length;
            bool first;
            lock (Lock) first = Seen.Add(key);
            if (!first && !Verbose) return;

            var sb = new StringBuilder();
            sb.Append(method).Append(" n=").Append(packs.Length);
            for (int i = 0; i < packs.Length; i++)
                sb.Append(Environment.NewLine).Append("    [").Append(i).Append("] ").Append(Describe(packs[i]));
            Info(sb.ToString());
        }

        public static string Describe(Package p)
        {
            if (p == null) return "null";
            var v = p.values;
            var n = v?.Length ?? 0;
            var hex = new StringBuilder();
            for (int i = 0; i < Math.Min(n, 16); i++) hex.Append(v[i].ToString("X2")).Append(' ');
            if (n > 16) hex.Append("...");
            return string.Format("{0} name='{1}' addr=0x{2:X4} len={3} read={4} mode={5} data={6}",
                p.GetType().Name, p.parameterName, p.address, n, p.read, p.mode, hex.ToString().TrimEnd());
        }
    }
}
