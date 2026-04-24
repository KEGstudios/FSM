using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.DirectoryServices;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.WindowsAPICodePack.Dialogs;

namespace fsm
{
    public partial class AdExportWindow : Window
    {
        public sealed class FieldDef
        {
            public string Display { get; private set; }
            public string Name { get; private set; }
            public string Kind { get; private set; }

            public FieldDef(string display, string name, string kind = null)
            {
                Display = display ?? "";
                Name = name ?? "";
                Kind = kind;
            }
        }

        private List<FieldDef> Fields;
        private readonly HashSet<string> _selectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<CheckBox> _visibleCheckBoxes = new List<CheckBox>();

        private readonly Stopwatch _sw = new Stopwatch();
        private readonly DispatcherTimer _timer;

        public AdExportWindow()
        {
            InitializeComponent();

            Fields = DefaultFields();

            InitDefaultOutput();
            RenderFields(null);

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) =>
            {
                if (_sw.IsRunning)
                    txtElapsed2.Text = _sw.Elapsed.ToString(@"hh\:mm\:ss");
            };
        }

        private void InitDefaultOutput()
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            txtOutput.Text = Path.Combine(desktop, "ADUsers.csv");
        }

        private static List<FieldDef> DefaultFields()
        {
            var list = new List<FieldDef>
            {
                new FieldDef("Employee ID",             "employeeID"),
                new FieldDef("Display Name (CN)",       "cn"),
                new FieldDef("Username",                "sAMAccountName"),
                new FieldDef("Title",                   "title"),
                new FieldDef("Extension Attribute 11",  "extensionAttribute11"),
                new FieldDef("UPN (Office 365)",        "userPrincipalName"),
                new FieldDef("Email",                   "mail"),
                new FieldDef("Department",              "department"),
                new FieldDef("Extension Attribute 6",   "extensionAttribute6"),
                new FieldDef("Manager",                 "manager", "computed:managerdisplayname"),
                new FieldDef("Description",             "description"),
                new FieldDef("Pager",                   "pager"),
                new FieldDef("Mobile Phone",            "mobile"),
                new FieldDef("Extension Attribute 1",   "extensionAttribute1"),
                new FieldDef("Fax / Company Phone",     "facsimileTelephoneNumber"),
                new FieldDef("Home Phone / Extension",  "homePhone"),
                new FieldDef("Extension Attribute 8",   "extensionAttribute8"),
                new FieldDef("Extension Attribute 9",   "extensionAttribute9"),
                new FieldDef("Extension Attribute 10",  "extensionAttribute10"),
                new FieldDef("OU Path",                 "distinguishedName", "computed:oupath"),
                new FieldDef("City / Location",         "city"),
                new FieldDef("Company",                 "company"),
                new FieldDef("Street Address",          "streetAddress"),
                new FieldDef("Postal Code",             "postalCode"),
                new FieldDef("District / Province (l)", "l"),
                new FieldDef("Country (co)",            "co"),
                new FieldDef("State (st)",              "st"),
            };
            return list;
        }

        private void RenderFields(string filterText)
        {
            _visibleCheckBoxes.Clear();
            LeftPanel.Children.Clear();
            MiddlePanel.Children.Clear(); // <-- 3. sütun temizlendi
            RightPanel.Children.Clear();

            List<FieldDef> items = Fields;
            if (!string.IsNullOrWhiteSpace(filterText))
            {
                var terms = filterText.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                items = Fields.Where(f =>
                {
                    string d = f.Display ?? "";
                    foreach (var t in terms)
                    {
                        if (d.IndexOf(t, StringComparison.CurrentCultureIgnoreCase) < 0)
                            return false;
                    }
                    return true;
                }).ToList();
            }

            // 3 sütuna eşit (veya mümkün olduğunca dengeli) böl
            int columns = 3;
            int perCol = items.Count == 0 ? 0 : (int)Math.Ceiling(items.Count / (double)columns);

            var col1 = items.Take(perCol);
            var col2 = items.Skip(perCol).Take(perCol);
            var col3 = items.Skip(perCol * 2);

            AddToPanel(col1, LeftPanel);
            AddToPanel(col2, MiddlePanel);
            AddToPanel(col3, RightPanel);
        }

        private void AddToPanel(IEnumerable<FieldDef> list, Panel panel)
        {
            foreach (var f in list)
            {
                var cb = new CheckBox
                {
                    Content = f.Display,
                    Tag = f.Name,
                    Margin = new Thickness(6, 6, 12, 6),
                    IsChecked = _selectedNames.Contains(f.Name)
                };
                cb.Checked += (s, e) => _selectedNames.Add(f.Name);
                cb.Unchecked += (s, e) => _selectedNames.Remove(f.Name);

                _visibleCheckBoxes.Add(cb);
                panel.Children.Add(cb);
            }
        }

        private void Filter_TextChanged(object sender, TextChangedEventArgs e)
        {
            RenderFields((txtFilter.Text ?? "").Trim());
        }

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var cb in _visibleCheckBoxes) cb.IsChecked = true;
        }

        private void ClearAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var cb in _visibleCheckBoxes) cb.IsChecked = false;
        }

        private void BrowseOutput_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new CommonSaveFileDialog
            {
                Title = "Save CSV As",
                DefaultExtension = "csv",
                AlwaysAppendDefaultExtension = true,
                DefaultFileName = "ADUsers.csv"
            };
            dlg.Filters.Add(new CommonFileDialogFilter("CSV", "*.csv"));
            if (dlg.ShowDialog() == CommonFileDialogResult.Ok)
                txtOutput.Text = dlg.FileName;
        }

        private async void Run_Click(object sender, RoutedEventArgs e)
        {
            var selected = Fields.Where(f => _selectedNames.Contains(f.Name)).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show("Please select at least one field.", "Info", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (string.IsNullOrWhiteSpace(txtOutput.Text))
            {
                MessageBox.Show("Please select an output CSV path.", "Info", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string outputPath = txtOutput.Text;
            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            txtScanned2.Text = "0";
            txtCurrent2.Text = "-";
            prg.IsIndeterminate = true;
            prg.Value = 0;

            _sw.Restart();
            _timer.Start();
            btnRun.IsEnabled = false;

            try
            {
                var progress = new Progress<StatusInfo>(st =>
                {
                    if (st.Total > 0)
                    {
                        prg.IsIndeterminate = false;
                        prg.Maximum = st.Total;
                    }
                    txtScanned2.Text = st.Scanned.ToString();
                    txtCurrent2.Text = string.IsNullOrEmpty(st.Current) ? "-" : st.Current;
                    if (!prg.IsIndeterminate) prg.Value = st.Scanned;
                });

                string csv = await BuildCsvAsync(selected, progress);
                await System.Threading.Tasks.Task.Run(() =>
                {
                    WriteAllTextWithRetry(outputPath, csv, 5, 250);
                });

                _sw.Stop();
                _timer.Stop();
                prg.IsIndeterminate = false;
                if (prg.Maximum > 0) prg.Value = prg.Maximum;
                txtCurrent2.Text = "Done";

                MessageBox.Show("Export completed.", "Info", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                _sw.Stop();
                _timer.Stop();
                MessageBox.Show(ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                btnRun.IsEnabled = true;
            }
        }

        private sealed class StatusInfo
        {
            public int Scanned { get; set; }
            public int Total { get; set; }
            public string Current { get; set; }
        }

        private async System.Threading.Tasks.Task<string> BuildCsvAsync(List<FieldDef> selected, IProgress<StatusInfo> progress)
        {
            return await System.Threading.Tasks.Task.Run(() =>
            {
                var sb = new StringBuilder();
                sb.AppendLine(string.Join(",", selected.Select(f => EscapeCsv(f.Display))));

                string defaultNc;
                using (var rootDse = new DirectoryEntry("LDAP://RootDSE"))
                {
                    defaultNc = rootDse.Properties["defaultNamingContext"]?.Value as string;
                }
                if (string.IsNullOrWhiteSpace(defaultNc))
                    throw new InvalidOperationException("Active Directory defaultNamingContext okunamadı.");

                using (var root = new DirectoryEntry("LDAP://" + defaultNc))
                using (var ds = new DirectorySearcher(root))
                {
                    ds.Filter = "(&(objectCategory=person)(objectClass=user))";
                    ds.PageSize = 1000;

                    var toLoad = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var f in selected)
                    {
                        foreach (var p in NeedsLdapProps(f))
                            toLoad.Add(p);
                    }
                    foreach (var p in toLoad)
                        ds.PropertiesToLoad.Add(p);

                    var results = ds.FindAll();
                    int total = results.Count;
                    int scanned = 0;
                    progress?.Report(new StatusInfo { Scanned = scanned, Total = total, Current = "" });

                    foreach (SearchResult r in results)
                    {
                        string currentName = GetProp(r, "sAMAccountName");
                        if (string.IsNullOrWhiteSpace(currentName))
                            currentName = GetProp(r, "cn");

                        var cells = new List<string>(selected.Count);
                        foreach (var f in selected)
                        {
                            string val = ResolveValue(r, f);
                            cells.Add(EscapeCsv(val ?? ""));
                        }
                        sb.AppendLine(string.Join(",", cells));

                        scanned++;
                        progress?.Report(new StatusInfo { Scanned = scanned, Total = total, Current = currentName });
                    }
                }

                return sb.ToString();
            });
        }

        private static IEnumerable<string> NeedsLdapProps(FieldDef f)
        {
            string kind = f.Kind?.ToLowerInvariant();
            if (kind == "computed:oupath")
                return new[] { "distinguishedName" };
            if (kind == "computed:managerdisplayname")
                return new[] { "manager" };
            return new[] { f.Name };
        }

        private string ResolveValue(SearchResult r, FieldDef f)
        {
            string kind = f.Kind?.ToLowerInvariant();
            if (kind == "computed:oupath")
            {
                string dn = GetProp(r, "distinguishedName");
                return ToOuPath(dn);
            }
            if (kind == "computed:managerdisplayname")
            {
                string mgrDn = GetProp(r, "manager");
                return string.IsNullOrWhiteSpace(mgrDn) ? "" : ResolveManagerDisplayName(mgrDn);
            }
            return GetProp(r, f.Name);
        }

        private static string GetProp(SearchResult r, string name)
        {
            if (r.Properties.Contains(name) && r.Properties[name] != null && r.Properties[name].Count > 0)
            {
                object v = r.Properties[name][0];
                return v == null ? "" : v.ToString();
            }
            return "";
        }

        private static string ToOuPath(string distinguishedName)
        {
            if (string.IsNullOrWhiteSpace(distinguishedName)) return "";
            string[] parts = distinguishedName.Split(',');
            var ou = parts.Where(p => p.TrimStart().StartsWith("OU=", StringComparison.OrdinalIgnoreCase))
                          .Select(p => p.Substring(3));
            return string.Join("/", ou);
        }

        private static string ResolveManagerDisplayName(string managerDn)
        {
            if (string.IsNullOrWhiteSpace(managerDn)) return "";
            try
            {
                using (var de = new DirectoryEntry("LDAP://" + managerDn))
                {
                    object display = de.Properties["displayName"]?.Value;
                    if (display is string s && !string.IsNullOrWhiteSpace(s)) return s;
                    object cn = de.Properties["cn"]?.Value;
                    if (cn is string s2 && !string.IsNullOrWhiteSpace(s2)) return s2;
                }
            }
            catch
            {
                try
                {
                    string first = managerDn.Split(',').FirstOrDefault();
                    if (!string.IsNullOrEmpty(first) && first.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
                        return first.Substring(3);
                }
                catch { }
            }
            return "";
        }

        private static string EscapeCsv(string s)
        {
            if (s == null) return "";
            if (s.IndexOf('"') >= 0 || s.IndexOf(',') >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        private static void WriteAllTextWithRetry(string path, string content, int maxRetries, int delayMs)
        {
            int attempt = 0;
            for (; ; )
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
                    using (var sw = new StreamWriter(fs, Encoding.UTF8))
                    {
                        sw.Write(content);
                        sw.Flush();
                        fs.Flush(true);
                    }
                    return;
                }
                catch (IOException)
                {
                    if (attempt < maxRetries)
                    {
                        System.Threading.Thread.Sleep(delayMs);
                        attempt++;
                        continue;
                    }
                    throw;
                }
            }
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            var start = new StartWindow();
            start.Show();
            this.Close();
        }

        private void OpenCsv_Click(object sender, RoutedEventArgs e)
        {
            if (File.Exists(txtOutput.Text))
                Process.Start("explorer.exe", txtOutput.Text);
        }
    }
}
