using System;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Microsoft.WindowsAPICodePack.Dialogs;
using fsm.Utils;

namespace fsm
{
    public partial class MainWindow : Window
    {
        private CancellationTokenSource _cts;
        private readonly Stopwatch _sw = new Stopwatch();
        private readonly DispatcherTimer _timer;
        private int _scannedCount = 0;

        // Date filter state
        private DateTime? _filterStart = null;
        private DateTime? _filterEnd = null;
        private string _filterField = "LastWrite";   // "LastWrite" | "LastAccess"
        private string _filterMode = null;           // null | "Before" | "After" | "Between"

        private const string EmbeddedScriptResourceName = "fsm.Resources.ugf.ps1";

        public MainWindow()
        {
            FormatDebug.Enable(); // log; popup kapalı (App.xaml.cs)

            InitializeComponent();

            txtOutput.Text = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                "output.csv");

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, __) =>
            {
                if (_sw.IsRunning)
                    txtElapsed.Text = _sw.Elapsed.ToString(@"hh\\:mm\\:ss");
            };

            this.Loaded += (_, __) =>
            {
                UpdateDateUI();
                ApplyDateState();
            };
        }

        // ===== Date UI helpers =====
        private void UpdateDateUI()
        {
            if (lblTo == null || dpEndDate == null || cbDateMode == null) return;

            var mode = (cbDateMode.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "";
            bool isBetween = string.Equals(mode, "Between", StringComparison.OrdinalIgnoreCase);

            lblTo.Visibility = isBetween ? Visibility.Visible : Visibility.Collapsed;
            dpEndDate.Visibility = isBetween ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ApplyDateState()
        {
            if (cbDateField == null || cbDateMode == null || dpStartDate == null || dpEndDate == null) return;

            var fieldItem = (cbDateField.SelectedItem as ComboBoxItem)?.Content?.ToString();
            _filterField = (string.Equals(fieldItem, "LastAccessDate", StringComparison.OrdinalIgnoreCase))
                           ? "LastAccess" : "LastWrite";

            _filterMode = (cbDateMode.SelectedItem as ComboBoxItem)?.Content?.ToString();

            _filterStart = dpStartDate.SelectedDate?.Date;
            _filterEnd = dpEndDate.SelectedDate?.Date;

            string summary;
            if (string.Equals(_filterMode, "Before", StringComparison.OrdinalIgnoreCase))
            {
                summary = _filterStart.HasValue
                    ? $"Filter: {_filterField} <= {_filterStart:dd.MM.yyyy} (inclusive)"
                    : "Filter disabled";
            }
            else if (string.Equals(_filterMode, "After", StringComparison.OrdinalIgnoreCase))
            {
                summary = _filterStart.HasValue
                    ? $"Filter: {_filterField} >= {_filterStart:dd.MM.yyyy} (inclusive)"
                    : "Filter disabled";
            }
            else if (string.Equals(_filterMode, "Between", StringComparison.OrdinalIgnoreCase))
            {
                if (_filterStart.HasValue && _filterEnd.HasValue)
                    summary = $"Filter: {_filterField} between {_filterStart:dd.MM.yyyy} .. {_filterEnd:dd.MM.yyyy} (inclusive)";
                else
                    summary = "Filter disabled";
            }
            else
            {
                summary = "Filter disabled";
            }

            txtCurrentFile.Text = summary;
        }

        private void DateMode_Changed(object sender, SelectionChangedEventArgs e)
        {
            UpdateDateUI();
            ApplyDateState();
        }

        private void DateInputs_Changed(object sender, RoutedEventArgs e)
        {
            ApplyDateState();
        }

        // ===== Diğer UI =====
        private void Back_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var start = new StartWindow();
                start.Show();
                this.Close();
            }
            catch { }
        }

        private void BrowsePath_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new CommonOpenFileDialog
            {
                IsFolderPicker = true,
                Multiselect = false,
                EnsurePathExists = true,
                Title = "Select folder to scan"
            };
            if (dlg.ShowDialog() == CommonFileDialogResult.Ok)
                txtPath.Text = dlg.FileName;
        }

        private void BrowseOutput_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new CommonSaveFileDialog
            {
                Title = "Save CSV As",
                DefaultExtension = "csv",
                AlwaysAppendDefaultExtension = true,
                DefaultFileName = "output.csv"
            };
            dlg.Filters.Add(new CommonFileDialogFilter("CSV", "*.csv"));
            if (dlg.ShowDialog() == CommonFileDialogResult.Ok)
                txtOutput.Text = dlg.FileName;
        }

        private async void Run_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(txtPath.Text) || string.IsNullOrWhiteSpace(txtOutput.Text))
            {
                MessageBox.Show("Path and Output are required.", "Validation",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string scriptText;
            try { scriptText = LoadEmbeddedScript(EmbeddedScriptResourceName); }
            catch (Exception ex)
            {
                MessageBox.Show("Embedded script yüklenemedi:\n" + ex.Message,
                    "Resource Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            btnRun.IsEnabled = false;
            btnCancel.IsEnabled = true;
            txtElapsed.Text = "00:00:00";
            _scannedCount = 0; txtScanned.Text = "0"; txtCurrentFile.Text = "-";

            _cts = new CancellationTokenSource();
            _sw.Restart();
            _timer.Start();

            try
            {
                await RunPowerShellAsync(scriptText, txtPath.Text, txtOutput.Text, _cts.Token);

                if (_cts != null && _cts.IsCancellationRequested)
                {
                    MessageBox.Show("Operation cancelled.", "Cancelled",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                if (File.Exists(txtOutput.Text))
                {
                    // 1) CSV'yi oku
                    var dt = LoadCsvToDataTable(txtOutput.Text);
                    // 2) Aynı tarih filtresini UI tarafında kesin uygula
                    var dv = ApplyClientSideDateFilter(dt);
                    grid.ItemsSource = dv;
                    // 3) Excel için de kesin olsun diye CSV'yi FİLTRELENMİŞ veriyle tekrar yaz
                    SaveDataViewToCsv(dv, txtOutput.Text);
                }
                else
                {
                    MessageBox.Show("CSV not found after script finished.", "Info",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _sw.Stop(); _timer.Stop();
                btnRun.IsEnabled = true; btnCancel.IsEnabled = false;
                _cts?.Dispose(); _cts = null;
                if (txtCurrentFile.Text == "-" || txtCurrentFile.Text == "") txtCurrentFile.Text = "Done.";
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

        private void OpenCsv_Click(object sender, RoutedEventArgs e)
        {
            if (File.Exists(txtOutput.Text))
                Process.Start("explorer.exe", txtOutput.Text);
        }

        private static string LoadEmbeddedScript(string resourceName)
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var stream = asm.GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                {
                    var names = string.Join(Environment.NewLine, asm.GetManifestResourceNames());
                    throw new InvalidOperationException(
                        $"Resource bulunamadı: {resourceName}\n\nBulunan resource'lar:\n{names}");
                }
                using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
            }
        }

        private Task RunPowerShellAsync(string scriptText, string path, string output, CancellationToken token)
        {
            return Task.Run(() =>
            {
                if (!Environment.Is64BitProcess)
                    throw new InvalidOperationException("The application is running as 32-bit. The ActiveDirectory module requires 64-bit PowerShell. Please build/run the application as x64.");

                if (!scriptText.TrimStart().StartsWith("param(", StringComparison.OrdinalIgnoreCase))
                    scriptText =
                        "param($Path,$Output,[ValidateSet('LastWrite','LastAccess')][string]$DateField='LastWrite',[ValidateSet('Before','After','Between')][string]$DateMode,[Nullable[datetime]]$StartDate,[Nullable[datetime]]$EndDate)\r\n"
                        + scriptText;

                var iss = InitialSessionState.CreateDefault();
                iss.ExecutionPolicy = Microsoft.PowerShell.ExecutionPolicy.Bypass;
                iss.LanguageMode = PSLanguageMode.FullLanguage;

                var sys32Modules = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    @"System32\WindowsPowerShell\v1.0\Modules");
                var cur = Environment.GetEnvironmentVariable("PSModulePath", EnvironmentVariableTarget.Process) ?? "";
                if (!cur.Split(';').Any(p => string.Equals(p, sys32Modules, StringComparison.OrdinalIgnoreCase)))
                    Environment.SetEnvironmentVariable("PSModulePath", sys32Modules + ";" + cur, EnvironmentVariableTarget.Process);

                iss.ImportPSModule(new[] { "ActiveDirectory" });

                using (var runspace = RunspaceFactory.CreateRunspace(iss))
                {
                    runspace.ApartmentState = ApartmentState.STA;
                    runspace.ThreadOptions = PSThreadOptions.ReuseThread;
                    runspace.Open();

                    using (var ps = PowerShell.Create())
                    {
                        ps.Runspace = runspace;

                        // ---- Parametreleri SAFE set et ----
                        runspace.SessionStateProxy.SetVariable("Path", path);
                        runspace.SessionStateProxy.SetVariable("Output", output);

                        // Field
                        var fieldToSend = (_filterField == "LastAccess") ? "LastAccess" : "LastWrite";
                        runspace.SessionStateProxy.SetVariable("DateField", fieldToSend);

                        // Mode: Eğer kullanıcı Start seçip mod seçmemişse "After" varsay
                        var modeToSend = _filterMode;
                        if (string.IsNullOrEmpty(modeToSend) && _filterStart.HasValue && !_filterEnd.HasValue)
                            modeToSend = "After";
                        if (string.IsNullOrEmpty(modeToSend) && _filterStart.HasValue && _filterEnd.HasValue)
                            modeToSend = "Between";

                        runspace.SessionStateProxy.SetVariable("DateMode", modeToSend);
                        runspace.SessionStateProxy.SetVariable("StartDate", _filterStart);
                        runspace.SessionStateProxy.SetVariable("EndDate", _filterEnd);

                        ps.AddScript(scriptText);

                        ps.AddParameter("Path", path);
                        ps.AddParameter("Output", output);
                        ps.AddParameter("DateField", fieldToSend);
                        if (!string.IsNullOrEmpty(modeToSend)) ps.AddParameter("DateMode", modeToSend);
                        if (_filterStart.HasValue) ps.AddParameter("StartDate", _filterStart.Value.Date);
                        if (_filterEnd.HasValue) ps.AddParameter("EndDate", _filterEnd.Value.Date);

                        // streams → UI
                        ps.Streams.Error.DataAdded += (s, e2) =>
                        {
                            try
                            {
                                var rec = ps.Streams.Error[e2.Index];
                                var msg = rec?.ToString();
                                if (string.IsNullOrWhiteSpace(msg))
                                {
                                    var ex = rec?.Exception;
                                    msg = ex?.Message ?? ex?.ToString() ?? "Unknown error.";
                                }
                                Dispatcher.Invoke(() =>
                                    MessageBox.Show(msg, "Script Error", MessageBoxButton.OK, MessageBoxImage.Error));
                            }
                            catch { }
                        };

                        ps.Streams.Progress.DataAdded += (s, e3) =>
                        {
                            try
                            {
                                var rec = ps.Streams.Progress[e3.Index];
                                var name = !string.IsNullOrEmpty(rec.StatusDescription) ? rec.StatusDescription : rec.CurrentOperation;
                                if (!string.IsNullOrWhiteSpace(name))
                                {
                                    Interlocked.Increment(ref _scannedCount);
                                    Dispatcher.Invoke(() =>
                                    {
                                        txtScanned.Text = _scannedCount.ToString();
                                        txtCurrentFile.Text = name;
                                    });
                                }
                            }
                            catch { }
                        };

                        ps.Streams.Information.DataAdded += (s, e4) =>
                        {
                            try
                            {
                                var info = ps.Streams.Information[e4.Index];
                                string msg = info.MessageData != null ? info.MessageData.ToString() : info.ToString();
                                bool isFileTag = false;
                                try { if (info.Tags != null) isFileTag = Array.IndexOf(info.Tags.ToArray(), "FILE") >= 0; } catch { }
                                if (isFileTag || (!string.IsNullOrEmpty(msg) && msg.Contains("\\")))
                                {
                                    Interlocked.Increment(ref _scannedCount);
                                    Dispatcher.Invoke(() =>
                                    {
                                        txtScanned.Text = _scannedCount.ToString();
                                        txtCurrentFile.Text = msg;
                                    });
                                }
                            }
                            catch { }
                        };

                        ps.Streams.Verbose.DataAdded += (s, e5) =>
                        {
                            try
                            {
                                var v = ps.Streams.Verbose[e5.Index];
                                if (v != null && !string.IsNullOrEmpty(v.Message))
                                    Dispatcher.Invoke(() => txtCurrentFile.Text = v.Message);
                            }
                            catch { }
                        };

                        var async = ps.BeginInvoke();
                        while (!async.IsCompleted)
                        {
                            if (token.IsCancellationRequested)
                            {
                                try { ps.Stop(); } catch { }
                                return;
                            }
                            Thread.Sleep(120);
                        }

                        try { ps.EndInvoke(async); }
                        catch (RuntimeException rex)
                        {
                            var msg = rex.Message;
                            if (rex.ErrorRecord?.InvocationInfo != null)
                                msg += Environment.NewLine + rex.ErrorRecord.InvocationInfo.PositionMessage;
                            if (rex.InnerException != null)
                                msg += Environment.NewLine + rex.InnerException.ToString();
                            throw new Exception(msg, rex);
                        }

                        if (ps.HadErrors)
                        {
                            var ers = ps.Streams.Error?.ToList() ?? new System.Collections.Generic.List<ErrorRecord>();
                            var materialErrors = ers
                                .Select(er =>
                                {
                                    var m = er?.Exception?.Message;
                                    if (string.IsNullOrWhiteSpace(m)) m = er?.ToString();
                                    if (string.IsNullOrWhiteSpace(m)) m = er?.ErrorDetails?.Message;
                                    return string.IsNullOrWhiteSpace(m) ? null : m.Trim();
                                })
                                .Where(m => !string.IsNullOrWhiteSpace(m))
                                .Distinct()
                                .ToList();

                            if (materialErrors.Count > 0)
                                throw new Exception("PowerShell error(s):" + Environment.NewLine +
                                                    string.Join(Environment.NewLine, materialErrors));
                            else
                                ps.Streams.Error.Clear();
                        }
                    }
                }
            }, token);
        }

        private static DataTable LoadCsvToDataTable(string csvPath)
        {
            var dt = new DataTable();
            using (var parser = new TextFieldParser(csvPath))
            {
                parser.SetDelimiters(new[] { "," });
                parser.HasFieldsEnclosedInQuotes = true;

                if (!parser.EndOfData)
                {
                    var headers = parser.ReadFields();
                    foreach (var h in headers) dt.Columns.Add(h);
                }
                while (!parser.EndOfData)
                {
                    var fields = parser.ReadFields();
                    var row = dt.NewRow();
                    for (int i = 0; i < dt.Columns.Count && i < fields.Length; i++)
                        row[i] = fields[i];
                    dt.Rows.Add(row);
                }
            }
            return dt;
        }

        // ===== UI tarafında ikinci güvenlik filtresi + CSV’yi yeniden yaz =====
        private DataView ApplyClientSideDateFilter(DataTable dt)
        {
            if (dt == null) return null;
            if (string.IsNullOrEmpty(_filterMode)) return dt.DefaultView;

            string col = _filterField == "LastAccess" ? "LastAccessDate" : "LastWriteDate";
            if (!dt.Columns.Contains(col)) return dt.DefaultView;

            var filtered = dt.Clone();
            foreach (DataRow r in dt.Rows)
            {
                var s = Convert.ToString(r[col]);
                if (string.IsNullOrWhiteSpace(s)) { filtered.ImportRow(r); continue; }

                if (!DateTime.TryParseExact(s, "dd-MM-yyyy", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var d))
                {
                    filtered.ImportRow(r); // parse edemediysek dışlamayalım
                    continue;
                }
                d = d.Date;

                bool keep = true;
                if (string.Equals(_filterMode, "Before", StringComparison.OrdinalIgnoreCase))
                    keep = !_filterStart.HasValue || d <= _filterStart.Value.Date;
                else if (string.Equals(_filterMode, "After", StringComparison.OrdinalIgnoreCase))
                    keep = !_filterStart.HasValue || d >= _filterStart.Value.Date;
                else if (string.Equals(_filterMode, "Between", StringComparison.OrdinalIgnoreCase))
                    keep = (_filterStart.HasValue && _filterEnd.HasValue)
                           ? (d >= _filterStart.Value.Date && d <= _filterEnd.Value.Date)
                           : true;

                if (keep) filtered.ImportRow(r);
            }
            return filtered.DefaultView;
        }

        private void SaveDataViewToCsv(DataView dv, string path)
        {
            if (dv == null) return;
            var table = dv.ToTable(); // DataView -> DataTable snapshot

            using (var sw = new StreamWriter(path, false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                // header
                var cols = table.Columns.Cast<DataColumn>().ToArray();
                sw.WriteLine(string.Join(",", cols.Select(c => EscapeCsv(c.ColumnName))));

                // rows
                foreach (DataRow row in table.Rows)
                {
                    var fields = cols.Select(c => EscapeCsv(Convert.ToString(row[c], CultureInfo.InvariantCulture)));
                    sw.WriteLine(string.Join(",", fields));
                }
            }
        }

        private static string EscapeCsv(string s)
        {
            if (s == null) return "";
            bool needs = s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0;
            var s2 = s.Replace("\"", "\"\"");
            return needs ? "\"" + s2 + "\"" : s2;
        }
    }
}
