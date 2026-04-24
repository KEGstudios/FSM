using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;

namespace fsm.Utils
{
    public static class FormatDebug
    {
        private static bool _enabled;
        private static readonly object _sync = new object();
        private static readonly string _logPath =
            Path.Combine(Path.GetTempPath(), "format_exception.log");

        /// <summary>
        /// FormatException’lar için first-chance ve unhandled yakalayıcıları açar.
        /// </summary>
        public static void Enable()
        {
            if (_enabled) return;
            lock (_sync)
            {
                if (_enabled) return;

                // 1) First-chance: tüm throw anında gelir (try/catch olsa bile)
                AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;

                // 2) Unhandled: UI-thread & background (App.xaml.cs içinde Dispatcher için de handle ediyoruz)
                AppDomain.CurrentDomain.UnhandledException += OnUnhandled;

                _enabled = true;
                SafeAppend($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] FormatDebug ENABLED. Log: {_logPath}");
            }
        }

        private static void OnFirstChance(object sender, FirstChanceExceptionEventArgs e)
        {
            if (e?.Exception is FormatException fe)
            {
                WriteReport("FIRST_CHANCE", fe);
            }
        }

        private static void OnUnhandled(object sender, UnhandledExceptionEventArgs e)
        {
            if (e?.ExceptionObject is Exception ex)
            {
                if (ex is FormatException fe)
                {
                    WriteReport("UNHANDLED", fe);
                    // Uygulamayı çökertmesin istersen buradan swallow edemezsin; unhandled döngüdür.
                    // WPF UI tarafını App.xaml.cs'te DispatcherUnhandledException ile ele alıyoruz.
                }
            }
        }

        private static void WriteReport(string stage, Exception ex)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("==================================================");
                sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {stage} FormatException");
                sb.AppendLine($"Message : {ex.Message}");
                sb.AppendLine($"Source  : {ex.Source}");
                sb.AppendLine($"Target  : {ex.TargetSite}");
                sb.AppendLine("Stack   :");
                sb.AppendLine(ex.StackTrace ?? "(no stack)");

                // Bizim assembly satırlarını üstte vurgula
                var ours = (ex.StackTrace ?? "")
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Where(l => l.IndexOf("fsm", StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();
                if (ours.Count > 0)
                {
                    sb.AppendLine("---- Project frames (fsm*) ----");
                    foreach (var l in ours) sb.AppendLine(l);
                }

                SafeAppend(sb.ToString());
            }
            catch { /* logging never throws */ }
        }

        private static void SafeAppend(string text)
        {
            try
            {
                File.AppendAllText(_logPath, text + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // yedek: Debug penceresine yaz
                try { Debug.WriteLine(text); } catch { }
            }
        }
    }
}
