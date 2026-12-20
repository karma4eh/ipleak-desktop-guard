using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace IPLeakWidget
{
    /// <summary>
    /// Modern Obsidian-Carbon selector for managing user-chosen Protected Apps
    /// whose real IP must never be exposed outside the verified VPN tunnel.
    /// </summary>
    public class ProtectedAppsForm : Form
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;
        private const int DWMWA_BORDER_COLOR = 34;

        private readonly List<ProtectedAppEntry> _workingList;
        private readonly Action<List<ProtectedAppEntry>> _onApply;

        private ListView _listView;
        private Button _btnAddRunning;
        private Button _btnBrowseExe;
        private Button _btnToggleEnable;
        private Button _btnToggleKill;
        private Button _btnRemove;
        private Button _btnSave;
        private Button _btnCancel;

        public ProtectedAppsForm(List<ProtectedAppEntry> currentApps, Action<List<ProtectedAppEntry>> onApply)
        {
            _onApply = onApply;
            _workingList = new List<ProtectedAppEntry>();
            if (currentApps != null)
            {
                foreach (ProtectedAppEntry app in currentApps)
                {
                    if (app != null)
                    {
                        _workingList.Add(new ProtectedAppEntry
                        {
                            Name = app.Name,
                            ProcessName = app.ProcessName,
                            ExecutablePath = app.ExecutablePath,
                            FolderPath = app.FolderPath,
                            Enabled = app.Enabled,
                            TerminateOnBlock = app.TerminateOnBlock
                        });
                    }
                }
            }

            this.Text = "NETGUARD // Aplicaciones Protegidas";
            this.Size = new Size(640, 460);
            this.MinimumSize = new Size(560, 400);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = UiTheme.ChassisBg;
            this.ForeColor = UiTheme.TextPrimary;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ShowInTaskbar = true;

            try
            {
                Icon exeIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (exeIcon != null) this.Icon = exeIcon;
            }
            catch { }

            BuildLayout();
            RefreshList();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int pref = DWMWCP_ROUND;
                DwmSetWindowAttribute(this.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
                Color border = UiTheme.BorderStrong;
                int colorRef = (border.B << 16) | (border.G << 8) | border.R;
                DwmSetWindowAttribute(this.Handle, DWMWA_BORDER_COLOR, ref colorRef, sizeof(int));
            }
            catch { }
        }

        private void BuildLayout()
        {
            Label lblTitle = new Label
            {
                Text = "APLICACIONES PROTEGIDAS (AISLAMIENTO DE IP REAL)",
                Font = UiTheme.MonoFont(9.5f, FontStyle.Bold),
                ForeColor = UiTheme.SignalCyan,
                Location = new Point(18, 14),
                AutoSize = true
            };

            Label lblSub = new Label
            {
                Text = "Las apps habilitadas se sellan en el Firewall (0 bytes) y se cierran si no hay túnel VPN en EE.UU.",
                Font = UiTheme.UiFont(8.4f, FontStyle.Regular),
                ForeColor = UiTheme.TextSecondary,
                Location = new Point(18, 36),
                AutoSize = true
            };

            _listView = new ListView
            {
                Location = new Point(18, 66),
                Size = new Size(588, 250),
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = false,
                BackColor = UiTheme.PanelBottom,
                ForeColor = UiTheme.TextHero,
                Font = UiTheme.UiFont(8.6f, FontStyle.Regular),
                BorderStyle = BorderStyle.FixedSingle
            };

            _listView.Columns.Add("Aplicación", 155);
            _listView.Columns.Add("Estado", 85);
            _listView.Columns.Add("Cerrar Proc.", 88);
            _listView.Columns.Add("Ruta / Carpeta protegida", 240);

            _btnAddRunning = CreateDarkButton("+ App abierta...", new Point(18, 330), new Size(125, 32), UiTheme.SignalCyan);
            _btnBrowseExe = CreateDarkButton("+ Examinar .exe...", new Point(151, 330), new Size(135, 32), UiTheme.SignalEmerald);
            _btnToggleEnable = CreateDarkButton("Activar / Pausar", new Point(294, 330), new Size(112, 32), UiTheme.TextPrimary);
            _btnToggleKill = CreateDarkButton("Cierre auto", new Point(414, 330), new Size(96, 32), UiTheme.TextPrimary);
            _btnRemove = CreateDarkButton("Quitar", new Point(518, 330), new Size(88, 32), UiTheme.SignalCrimson);

            _btnSave = CreateDarkButton("GUARDAR Y APLICAR", new Point(358, 376), new Size(155, 36), UiTheme.SignalEmerald);
            _btnCancel = CreateDarkButton("Cancelar", new Point(521, 376), new Size(85, 36), UiTheme.TextSecondary);

            _btnAddRunning.Click += OnAddRunningClick;
            _btnBrowseExe.Click += OnBrowseExeClick;
            _btnToggleEnable.Click += OnToggleEnableClick;
            _btnToggleKill.Click += OnToggleKillClick;
            _btnRemove.Click += OnRemoveClick;
            _btnSave.Click += (s, e) =>
            {
                if (_onApply != null) _onApply(_workingList);
                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            _btnCancel.Click += (s, e) =>
            {
                this.DialogResult = DialogResult.Cancel;
                this.Close();
            };

            this.Controls.AddRange(new Control[]
            {
                lblTitle, lblSub, _listView,
                _btnAddRunning, _btnBrowseExe, _btnToggleEnable, _btnToggleKill, _btnRemove,
                _btnSave, _btnCancel
            });
        }

        private Button CreateDarkButton(string text, Point loc, Size size, Color accent)
        {
            Button btn = new Button
            {
                Text = text,
                Location = loc,
                Size = size,
                FlatStyle = FlatStyle.Flat,
                BackColor = UiTheme.PanelTop,
                ForeColor = accent,
                Font = UiTheme.UiFont(8.3f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = UiTheme.BorderStrong;
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.MouseOverBackColor = UiTheme.PanelHoverTop;
            return btn;
        }

        private void RefreshList()
        {
            _listView.Items.Clear();
            foreach (ProtectedAppEntry app in _workingList)
            {
                ListViewItem item = new ListViewItem(string.IsNullOrEmpty(app.Name) ? app.ProcessName : app.Name);
                item.SubItems.Add(app.Enabled ? "PROTEGIDA" : "PAUSADA");
                item.SubItems.Add(app.TerminateOnBlock ? "SÍ (Cerrar)" : "NO (Solo FW)");
                string loc = !string.IsNullOrEmpty(app.FolderPath)
                    ? app.FolderPath + " (*.exe)"
                    : (!string.IsNullOrEmpty(app.ExecutablePath) ? app.ExecutablePath : app.ProcessName);
                item.SubItems.Add(loc);
                item.ForeColor = app.Enabled ? UiTheme.TextHero : UiTheme.TextMuted;
                _listView.Items.Add(item);
            }
        }

        private void OnAddRunningClick(object sender, EventArgs e)
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            Dictionary<string, string> candidates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            string sysRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            int myPid = Process.GetCurrentProcess().Id;

            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == myPid || p.Id <= 4) continue;
                    if (p.MainWindowHandle == IntPtr.Zero) continue; // User-facing desktop apps
                    string exe = KillSwitchManager.GetProcessImagePathFast(p.Id);
                    if (string.IsNullOrEmpty(exe)) continue;
                    if (exe.StartsWith(sysRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    string low = exe.ToLowerInvariant();
                    if (low.Contains("proton") || low.Contains("wireguard") || low.Contains("openvpn")) continue;

                    string key = p.ProcessName;
                    if (!candidates.ContainsKey(key))
                        candidates[key] = exe;
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }

            if (candidates.Count == 0)
            {
                ToolStripMenuItem empty = new ToolStripMenuItem("No hay otras apps de escritorio abiertas ahora");
                empty.Enabled = false;
                menu.Items.Add(empty);
            }
            else
            {
                foreach (var kv in candidates)
                {
                    string procName = kv.Key;
                    string exePath = kv.Value;
                    ToolStripMenuItem mi = new ToolStripMenuItem(procName + "  (" + Path.GetFileName(exePath) + ")");
                    mi.Click += (s2, e2) => AddAppFromExe(procName, exePath);
                    menu.Items.Add(mi);
                }
            }

            menu.Show(_btnAddRunning, new Point(0, _btnAddRunning.Height));
        }

        private void OnBrowseExeClick(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "Seleccionar ejecutable (.exe) a proteger contra exposición de IP real";
                ofd.Filter = "Aplicaciones (*.exe)|*.exe";
                ofd.CheckFileExists = true;
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    string name = Path.GetFileNameWithoutExtension(ofd.FileName);
                    AddAppFromExe(name, ofd.FileName);
                }
            }
        }

        private void AddAppFromExe(string displayName, string exePath)
        {
            string procName = Path.GetFileNameWithoutExtension(exePath);
            foreach (ProtectedAppEntry existing in _workingList)
            {
                if (string.Equals(existing.ExecutablePath, exePath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(existing.ProcessName, procName, StringComparison.OrdinalIgnoreCase))
                {
                    existing.Enabled = true;
                    RefreshList();
                    return;
                }
            }

            string dir = Path.GetDirectoryName(exePath);
            bool includeFolder = false;
            try
            {
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                    string progFiles86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                    string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                    string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

                    // Only ask/include folder when it's a dedicated app subfolder (not Desktop/Downloads/ProgramFiles root)
                    if (!string.Equals(dir, progFiles, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(dir, progFiles86, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(dir, desktop, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(dir, downloads, StringComparison.OrdinalIgnoreCase) &&
                        Directory.GetFiles(dir, "*.exe", SearchOption.AllDirectories).Length > 1)
                    {
                        DialogResult dr = MessageBox.Show(
                            this,
                            "La carpeta de '" + displayName + "' contiene múltiples ejecutables (por ejemplo procesos auxiliares o language servers).\n\n" +
                            "¿Deseas sellar toda la carpeta de la aplicación para bloquear también sus subprocesos?\n\n" +
                            "Carpeta: " + dir,
                            "NETGUARD // Subprocesos detectados",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Question);
                        includeFolder = (dr == DialogResult.Yes);
                    }
                }
            }
            catch { }

            _workingList.Add(new ProtectedAppEntry
            {
                Name = displayName,
                ProcessName = procName,
                ExecutablePath = exePath,
                FolderPath = includeFolder ? dir : "",
                Enabled = true,
                TerminateOnBlock = true
            });
            RefreshList();
        }

        private void OnToggleEnableClick(object sender, EventArgs e)
        {
            if (_listView.SelectedIndices.Count == 0) return;
            int idx = _listView.SelectedIndices[0];
            _workingList[idx].Enabled = !_workingList[idx].Enabled;
            RefreshList();
            _listView.Items[idx].Selected = true;
        }

        private void OnToggleKillClick(object sender, EventArgs e)
        {
            if (_listView.SelectedIndices.Count == 0) return;
            int idx = _listView.SelectedIndices[0];
            _workingList[idx].TerminateOnBlock = !_workingList[idx].TerminateOnBlock;
            RefreshList();
            _listView.Items[idx].Selected = true;
        }

        private void OnRemoveClick(object sender, EventArgs e)
        {
            if (_listView.SelectedIndices.Count == 0) return;
            int idx = _listView.SelectedIndices[0];
            _workingList.RemoveAt(idx);
            RefreshList();
        }
    }
}
