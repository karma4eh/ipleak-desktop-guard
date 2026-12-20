using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Media;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace IPLeakWidget
{
    public class WidgetForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;

        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HT_CAPTION = 0x2;
        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_MINIMIZE = 0xF020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int GWLP_HWNDPARENT = -8;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;
        private const int DWMWA_BORDER_COLOR = 34;

        private const string StartupRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupValueName = "IPLeakDesktopWidget";
        public const string ScheduledTaskName = "IPLeakDesktopGuard";
        public const string VersionTag = "v1.3.2";

        private WidgetConfig _config;
        private ScanReport _report = new ScanReport();
        private bool _isScanning = false;
        private bool _pendingRescan = false;
        private bool _isFastRecoveryRunning = false;
        private bool _lastObservedTunnelUp = false;
        private DateTime _tunnelContinuousUpSinceUtc = DateTime.MinValue;
        private DateTime _stableUsaProtectedSinceUtc = DateTime.MinValue;
        private DateTime _lastFlapLockUtc = DateTime.MinValue;
        private int _recentFlapCount = 0;
        private bool _incidentLatchActive = false;
        private bool _sirenMutedForIncident = false;
        private DateTime _lastSirenStartUtc = DateTime.MinValue;
        private bool _isHeartbeatRunning = false;
        private int _isSyncingFirewall = 0;
        private bool _allowExit = false;
        private bool _isEmergencyAlertActive = false;
        private bool _manualPanicLock = false;
        private bool _manualOverrideActive = false;
        private bool _isManualAuditRunning = false;
        private bool _hadVerifiedUsaSession = false;
        private bool _wasTunnelDownDuringLocalMode = false;
        private string _lastVerifiedSafeUsaIp = "";
        private string _lastKnownIpv4 = "";
        private DateTime _lastAgyBlockNotice = DateTime.MinValue;
        private bool _agyBlockedAlertSent = false;
        private DateTime _startupGraceUntilUtc = DateTime.MinValue;
        private bool _lastObservedPhysicalUp = true;
        private DateTime _wifiReconnectGraceUntilUtc = DateTime.MinValue;
        private bool _isOfflineNoInternet = false;
        private CancellationTokenSource _scanCts;

        // Deterministic offscreen preview state for real screenshot generation
        private bool _previewOverride = false;
        private bool _previewIsAdmin = true;
        private bool _previewIsLocked = false;
        private int _previewBlockedCount = 0;
        private bool _previewTunnelUp = true;
        private string _previewTunnelName = "ProTUN";
        private long _previewRxBytes = 0;
        private long _previewTxBytes = 0;

        private NotifyIcon _trayIcon;
        private ContextMenuStrip _contextMenu;
        private UsaAlertForm _alertForm;

        private System.Windows.Forms.Timer _agyProcessBlockerTimer;
        private System.Windows.Forms.Timer _tunnelWatchdogTimer;
        private System.Windows.Forms.Timer _recoveryProbeTimer;
        private System.Windows.Forms.Timer _networkDebounceTimer;
        private System.Windows.Forms.Timer _heartbeatTimer;
        private System.Windows.Forms.Timer _sirenAutoStopTimer;
        private System.Windows.Forms.Timer _toastTimer;
        private string _toastText = "";

        private float _scale = 1.0f;

        private class HitAction
        {
            public Rectangle Rect;
            public string Id;
            public string CopyValue;
            public string Tooltip;
        }

        private readonly List<HitAction> _hitRegions = new List<HitAction>();
        private string _hoveredId = "";
        private ToolTip _toolTip;
        private string _lastTooltipText = "";

        public WidgetForm() : this(false)
        {
        }

        public WidgetForm(bool headlessScreenshotMode)
        {
            _config = WidgetConfig.Load();
            KillSwitchManager.SetConfiguredProtectedApps(_config.ProtectedApps);

            this.Text = "NETGUARD // IPLEAK TELEMETRY";
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.Manual;
            this.ShowInTaskbar = false;
            this.BackColor = UiTheme.ChassisBg;
            this.DoubleBuffered = true;
            this.SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            if (headlessScreenshotMode)
            {
                return;
            }

            this.TopMost = _config.TopMost;
            this.Opacity = _config.Opacity;

            try
            {
                Icon exeIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (exeIcon != null) this.Icon = exeIcon;
            }
            catch { }

            _toolTip = new ToolTip();
            _toolTip.InitialDelay = 220;
            _toolTip.ReshowDelay = 120;

            _alertForm = new UsaAlertForm(
                () => RunManualAlertAudit(),
                () =>
                {
                    _sirenMutedForIncident = true;
                    if (_sirenAutoStopTimer != null) _sirenAutoStopTimer.Stop();
                    ShowToast("Sirena silenciada (no volverá a sonar en estos reintentos)");
                },
                isSim => HandleManualUnlockClick(isSim),
                () => SwitchToLocalIpModeFromEmergency(),
                () => RelaunchAsAdministrator());

            if (_config.AutoStartWithWindows)
            {
                EnsureStartupEnabled();
            }

            InitTimers();
            InitTrayAndMenu();

            NetworkChange.NetworkAddressChanged += OnNetworkChangedImmediate;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChangedImmediate;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_SYSCOMMAND && ((int)m.WParam & 0xFFF0) == SC_MINIMIZE)
            {
                if (_config.AlwaysOnDesktop)
                {
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (Graphics g = this.CreateGraphics())
            {
                _scale = g.DpiX / 96f;
                if (_scale < 1f) _scale = 1f;
            }
            ApplyWindows11RoundedCorners(UiTheme.BorderSubtle);
            RecalculateWidgetSize();
            RestoreOrDefaultPosition();
            UpdateDesktopAnchorMode();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            if (KillSwitchManager.HasPendingCrashState)
            {
                KillSwitchManager.RestoreNetworkNow();
            }

            string physAdapter;
            bool physicalUp = LeakScanner.HasPhysicalInternetAdapter(out physAdapter);
            _lastObservedPhysicalUp = physicalUp;

            string tun;
            bool tunnelUp = LeakScanner.IsLocalVpnTunnelActive(out tun);
            _lastObservedTunnelUp = tunnelUp;
            _tunnelContinuousUpSinceUtc = tunnelUp ? DateTime.UtcNow.AddSeconds(-10) : DateTime.MinValue;

            if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
            {
                KillSwitchManager.ReleaseLockdown();
                KillSwitchManager.EngageAntigravityOnlyLock();
                _wasTunnelDownDuringLocalMode = !tunnelUp;
                EnforceAntigravityLaunchBlockIfApplicable();
            }
            else
            {
                KillSwitchManager.ReleaseAntigravityOnlyLock();
                if (!physicalUp)
                {
                    EnterOfflineNoInternetState("Sin conexión Wi-Fi/red física al iniciar · Antigravity sellado");
                }
                else if (_config.KillSwitchEnabled && _config.RequireVpnTunnelAdapter && !tunnelUp)
                {
                    // Boot/Startup grace (60s): let Windows & Proton VPN finish booting before sounding alarms
                    // or blocking all outbound traffic, while keeping Antigravity IDE sealed preventively.
                    _startupGraceUntilUtc = DateTime.UtcNow.AddSeconds(60);
                    KillSwitchManager.ReleaseLockdown();
                    KillSwitchManager.EngageAntigravityOnlyLock();
                    EnforceAntigravityLaunchBlockIfApplicable();
                }
                else
                {
                    KillSwitchManager.ReleaseLockdown();
                }
            }

            TriggerScan();
        }

        private static void SetWindowOwner(IntPtr hwnd, IntPtr owner)
        {
            try
            {
                if (IntPtr.Size == 8)
                    SetWindowLongPtr64(hwnd, GWLP_HWNDPARENT, owner);
                else
                    SetWindowLong32(hwnd, GWLP_HWNDPARENT, owner.ToInt32());
            }
            catch { }
        }

        private void UpdateDesktopAnchorMode()
        {
            if (!this.IsHandleCreated) return;
            try
            {
                SetWindowOwner(this.Handle, IntPtr.Zero);
                // Non-invasive: only stay TopMost when the user explicitly pins the widget
                this.TopMost = _config.TopMost;
            }
            catch { }
        }

        private void SendBehindWorkWindows()
        {
            if (!this.IsHandleCreated) return;
            try
            {
                this.TopMost = false;
                SetWindowPos(this.Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            catch { }
        }

        private void MinimizeToBackgroundTray()
        {
            SaveCurrentPosition();
            this.Hide();
            try
            {
                _trayIcon.ShowBalloonTip(
                    2200,
                    "NETGUARD // IPLEAK activo en 2º plano",
                    "Sigue protegiendo tu red (0.0% CPU). Haz clic en el escudo junto al reloj para abrirlo.",
                    ToolTipIcon.Info);
            }
            catch { }
        }

        private void ApplyWindows11RoundedCorners(Color borderCol)
        {
            if (!this.IsHandleCreated) return;
            try
            {
                int pref = DWMWCP_ROUND;
                DwmSetWindowAttribute(this.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));

                int borderColorRef = (borderCol.B << 16) | (borderCol.G << 8) | borderCol.R;
                DwmSetWindowAttribute(this.Handle, DWMWA_BORDER_COLOR, ref borderColorRef, sizeof(int));
            }
            catch { }
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _scale);
        }

        private void RestoreOrDefaultPosition()
        {
            Rectangle workArea = Screen.PrimaryScreen.WorkingArea;
            if (_config.X != -99999 && _config.Y != -99999)
            {
                Point savedPt = new Point(_config.X, _config.Y);
                Screen scr = Screen.FromPoint(savedPt);
                Rectangle wa = scr.WorkingArea;
                int x = Math.Max(wa.Left, Math.Min(savedPt.X, wa.Right - this.Width));
                int y = Math.Max(wa.Top, Math.Min(savedPt.Y, wa.Bottom - this.Height));
                this.Location = new Point(x, y);
            }
            else
            {
                int margin = S(20);
                this.Location = new Point(workArea.Right - this.Width - margin, workArea.Top + margin);
            }
        }

        private void InitTimers()
        {
            _agyProcessBlockerTimer = new System.Windows.Forms.Timer();
            _agyProcessBlockerTimer.Interval = 500;
            _agyProcessBlockerTimer.Tick += (s, e) => EnforceAntigravityLaunchBlockIfApplicable();
            _agyProcessBlockerTimer.Start();

            _tunnelWatchdogTimer = new System.Windows.Forms.Timer();
            _tunnelWatchdogTimer.Interval = 1000;
            _tunnelWatchdogTimer.Tick += (s, e) => OnTunnelWatchdogTick();
            _tunnelWatchdogTimer.Start();

            _recoveryProbeTimer = new System.Windows.Forms.Timer();
            _recoveryProbeTimer.Interval = 1500;
            _recoveryProbeTimer.Tick += async (s, e) =>
            {
                if ((KillSwitchManager.IsLocked || _isEmergencyAlertActive) && !_manualPanicLock)
                {
                    await TryFastUsaRecoveryAsync();
                }
            };
            _recoveryProbeTimer.Start();

            _networkDebounceTimer = new System.Windows.Forms.Timer();
            _networkDebounceTimer.Interval = 350;
            _networkDebounceTimer.Tick += (s, e) =>
            {
                _networkDebounceTimer.Stop();
                LeakScanner.FlushOsDnsCache();
                TriggerScan(true);
            };

            _heartbeatTimer = new System.Windows.Forms.Timer();
            UpdateHeartbeatTimer();
            _heartbeatTimer.Tick += async (s, e) => await RunLightweightHeartbeatAsync();

            _sirenAutoStopTimer = new System.Windows.Forms.Timer();
            _sirenAutoStopTimer.Interval = 10000;
            _sirenAutoStopTimer.Tick += (s, e) =>
            {
                _sirenAutoStopTimer.Stop();
                if (EmergencySiren.IsPlaying)
                {
                    EmergencySiren.StopSiren();
                    if (_alertForm != null && _alertForm.Visible) _alertForm.Invalidate();
                    this.Invalidate();
                }
            };

            _toastTimer = new System.Windows.Forms.Timer();
            _toastTimer.Interval = 2600;
            _toastTimer.Tick += (s, e) =>
            {
                _toastTimer.Stop();
                _toastText = "";
                this.Invalidate();
            };
        }

        private void EnforceAntigravityLaunchBlockIfApplicable()
        {
            bool shouldBlockAntigravity = false;

            if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
            {
                shouldBlockAntigravity = true;
                if (!KillSwitchManager.IsAntigravityFirewallRuleActive && KillSwitchManager.IsAdministrator())
                {
                    KillSwitchManager.EngageAntigravityOnlyLock();
                }
            }
            else if (_isOfflineNoInternet || IsInStartupGracePeriod() || IsInWifiReconnectGracePeriod() || KillSwitchManager.IsAntigravityFirewallRuleActive)
            {
                // Keep Antigravity closed and sealed whenever offline or waiting for VPN handshake
                shouldBlockAntigravity = true;
            }
            else if ((KillSwitchManager.IsLocked || _isEmergencyAlertActive) && !_manualPanicLock)
            {
                bool verifiedNonUsa = _report.Ipv4.Reachable &&
                                      !string.Equals(_report.Ipv4.CountryCode, "US", StringComparison.OrdinalIgnoreCase);
                string tun;
                bool tunDown = !LeakScanner.IsLocalVpnTunnelActive(out tun);
                if (verifiedNonUsa || tunDown)
                {
                    shouldBlockAntigravity = true;
                }
            }

            if (!shouldBlockAntigravity) return;

            if (KillSwitchManager.TerminateAntigravityProcesses())
            {
                // Notify at most once per incident/attempt (45s cooldown) so Electron child-process respawns never spam alerts.
                if (!_agyBlockedAlertSent || (DateTime.Now - _lastAgyBlockNotice).TotalSeconds >= 45)
                {
                    _agyBlockedAlertSent = true;
                    _lastAgyBlockNotice = DateTime.Now;
                    try { SystemSounds.Exclamation.Play(); } catch { }

                    ShowToast("Antigravity IDE sellado (Conecta túnel US primero)");
                    try
                    {
                        _trayIcon.ShowBalloonTip(
                            5000,
                            "Antigravity IDE Bloqueado por Política de IP",
                            "Estás operando con tu IP local fuera de EE.UU.\nConecta Proton VPN (USA) y activa el perfil 'US TUNNEL' antes de abrir el IDE.",
                            ToolTipIcon.Warning);
                    }
                    catch { }
                }
            }
        }

        private void ActivateLocalIpMode(bool askIfAntigravityRunning)
        {
            if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
                return;

            string physCheck;
            if (!LeakScanner.HasPhysicalInternetAdapter(out physCheck))
            {
                EnterOfflineNoInternetState("Sin conexión Wi-Fi/red física · Esperando internet (Antigravity sellado)");
                return;
            }

            if (askIfAntigravityRunning && KillSwitchManager.IsAntigravityCurrentlyRunning())
            {
                DialogResult dr = MessageBox.Show(
                    "Vas a cambiar al perfil 'DIRECT IP [APP-GUARD]' (Navegación sin VPN).\n\n" +
                    "• Todo tu sistema y navegadores operarán libremente con tu IP local.\n" +
                    "• Tus aplicaciones protegidas (" + KillSwitchManager.GetProtectedAppsSummary() + ") se cerrarán ordenadamente y quedarán selladas en Firewall (0 bytes) hasta volver a un túnel verificado en EE.UU.\n\n" +
                    "¿Cerrar y sellar las apps protegidas ahora?",
                    "NETGUARD // Activar Perfil Direct IP",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information);

                if (dr != DialogResult.Yes)
                    return;
            }

            _config.Mode = ProtectionMode.LocalIpBlockAntigravity;
            _config.Save();

            _manualPanicLock = false;
            _isEmergencyAlertActive = false;
            _startupGraceUntilUtc = DateTime.MinValue;
            _agyBlockedAlertSent = false;
            EmergencySiren.StopSiren();

            KillSwitchManager.EngageAntigravityOnlyLock();
            KillSwitchManager.TerminateAntigravityProcesses(true, 2500);
            KillSwitchManager.ReleaseLockdown();

            if (_alertForm != null && _alertForm.Visible)
                _alertForm.DismissAlert();

            string tun;
            _wasTunnelDownDuringLocalMode = !LeakScanner.IsLocalVpnTunnelActive(out tun);

            ApplyWindows11RoundedCorners(UiTheme.SignalCyan);
            UpdateDesktopAnchorMode();
            ShowToast("Perfil DIRECT IP activo · Antigravity sellado");
            TriggerScan();
        }

        private void SwitchToLocalIpModeFromEmergency()
        {
            ActivateLocalIpMode(false);
        }

        private void ActivateFullVpnGuardMode()
        {
            if (_config.Mode == ProtectionMode.FullVpnKillSwitch)
                return;

            _config.Mode = ProtectionMode.FullVpnKillSwitch;
            _config.Save();
            _wasTunnelDownDuringLocalMode = false;
            _manualOverrideActive = false;
            _startupGraceUntilUtc = DateTime.MinValue;
            _wifiReconnectGraceUntilUtc = DateTime.MinValue;
            _isOfflineNoInternet = false;
            _agyBlockedAlertSent = false;

            string tun;
            bool tunUp = LeakScanner.IsLocalVpnTunnelActive(out tun);

            if (_config.KillSwitchEnabled && _config.RequireVpnTunnelAdapter && !tunUp)
            {
                TripEmergencyLockdown(
                    "Perfil US TUNNEL activo · Conecta Proton VPN (USA) para liberar el tráfico y Antigravity.",
                    _report.Ipv4.Ip,
                    _report.Ipv4.CountryCode,
                    _report.Ipv4.ProviderSummary);
            }
            else
            {
                ApplyWindows11RoundedCorners(UiTheme.BorderSubtle);
                ShowToast("Auditando túnel US para habilitar Antigravity...");
                TriggerScan();
            }
        }

        private async void OnTunnelWatchdogTick()
        {
            try
            {
                string reloadSignal = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "IPLeakDesktopGuard",
                    "reload.signal");
                if (File.Exists(reloadSignal))
                {
                    File.Delete(reloadSignal);
                    string targetExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IPLeakWidget.exe");
                    if (!File.Exists(targetExe)) targetExe = Application.ExecutablePath;
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = targetExe,
                        Arguments = "--force-elevated",
                        UseShellExecute = true
                    });
                    ExitApp();
                    return;
                }
            }
            catch { }

            string physAdapter;
            bool physicalUp = LeakScanner.HasPhysicalInternetAdapter(out physAdapter);
            bool physicalJustDropped = !physicalUp && _lastObservedPhysicalUp;
            bool physicalJustReturned = physicalUp && !_lastObservedPhysicalUp;
            _lastObservedPhysicalUp = physicalUp;

            string tun;
            long tunBytesRx;
            bool tunUp = LeakScanner.IsLocalVpnTunnelActive(out tun, out tunBytesRx);
            bool tunnelJustCameUp = tunUp && !_lastObservedTunnelUp;
            if (tunnelJustCameUp)
            {
                _tunnelContinuousUpSinceUtc = DateTime.UtcNow;
            }
            else if (!tunUp)
            {
                _tunnelContinuousUpSinceUtc = DateTime.MinValue;
            }
            else if (_tunnelContinuousUpSinceUtc == DateTime.MinValue)
            {
                _tunnelContinuousUpSinceUtc = DateTime.UtcNow;
            }
            _lastObservedTunnelUp = tunUp;

            if (_incidentLatchActive &&
                !KillSwitchManager.IsLocked &&
                !_isEmergencyAlertActive &&
                tunUp &&
                _stableUsaProtectedSinceUtc != DateTime.MinValue &&
                (DateTime.UtcNow - _stableUsaProtectedSinceUtc).TotalSeconds >= 45)
            {
                _incidentLatchActive = false;
                _sirenMutedForIncident = false;
                _recentFlapCount = 0;
            }

            int desiredWatchdogMs = (KillSwitchManager.IsLocked || _isEmergencyAlertActive ||
                                     (tunUp && (_manualOverrideActive || _report.Level != LeakLevel.Safe ||
                                                IsInStartupGracePeriod() || IsInWifiReconnectGracePeriod() ||
                                                (_config.Mode == ProtectionMode.LocalIpBlockAntigravity && _config.AutoRearmVpnModeOnTunnelConnect))))
                ? 250
                : 1000;
            if (_tunnelWatchdogTimer.Interval != desiredWatchdogMs)
                _tunnelWatchdogTimer.Interval = desiredWatchdogMs;

            if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
            {
                if (!physicalUp)
                {
                    _wasTunnelDownDuringLocalMode = true;
                    if (physicalJustDropped && !_isScanning)
                    {
                        _report.StatusSubtitle = "Sin enlace Wi-Fi/red física · Antigravity sellado";
                        this.Invalidate();
                    }
                    return;
                }

                if (!tunUp)
                {
                    _wasTunnelDownDuringLocalMode = true;
                }
                else if ((_wasTunnelDownDuringLocalMode || tunnelJustCameUp) && _config.AutoRearmVpnModeOnTunnelConnect)
                {
                    if (tunnelJustCameUp) LeakScanner.FlushOsDnsCache();
                    await TryFastRearmFromDirectModeAsync();
                }
                return;
            }

            // Wi-Fi / Physical internet offline handling: NO alarms, NO global lockdown (cannot leak without internet),
            // keep Antigravity sealed preventively and wait cleanly for link recovery.
            if (!physicalUp)
            {
                if (physicalJustDropped || !_isOfflineNoInternet || KillSwitchManager.IsLocked || _isEmergencyAlertActive)
                {
                    EnterOfflineNoInternetState("Sin conexión Wi-Fi/red física · Esperando internet (Antigravity sellado)");
                }
                return;
            }

            if (physicalJustReturned)
            {
                _isOfflineNoInternet = false;
                if (!tunUp)
                {
                    // Give WireGuard / Proton VPN 15s to re-negotiate over the newly restored Wi-Fi without false alarms
                    _wifiReconnectGraceUntilUtc = DateTime.UtcNow.AddSeconds(15);
                    KillSwitchManager.EngageAntigravityOnlyLock();
                    EnforceAntigravityLaunchBlockIfApplicable();
                }
                LeakScanner.FlushOsDnsCache();
            }

            if (IsInWifiReconnectGracePeriod())
            {
                if (tunUp)
                {
                    if (tunnelJustCameUp) LeakScanner.FlushOsDnsCache();
                    await TryFastUsaRecoveryAsync();
                }
                else if (!_isScanning)
                {
                    int rem = Math.Max(1, (int)Math.Ceiling((_wifiReconnectGraceUntilUtc - DateTime.UtcNow).TotalSeconds));
                    _report.Level = LeakLevel.Warning;
                    _report.StatusTitle = "WI-FI RECONNECTED // SYNCING VPN";
                    _report.StatusSubtitle = "Wi-Fi restaurado · esperando túnel Proton VPN (" + rem + "s)";
                    this.Invalidate();
                }
                return;
            }

            if (_wifiReconnectGraceUntilUtc != DateTime.MinValue &&
                DateTime.UtcNow >= _wifiReconnectGraceUntilUtc &&
                !tunUp &&
                _hadVerifiedUsaSession &&
                !KillSwitchManager.IsLocked &&
                !_manualOverrideActive &&
                !_manualPanicLock &&
                _config.KillSwitchEnabled &&
                _config.RequireVpnTunnelAdapter)
            {
                _wifiReconnectGraceUntilUtc = DateTime.MinValue;
                TripEmergencyLockdown(
                    "Wi-Fi activo sin túnel VPN tras reconexión — Salida sellada.",
                    "SIN TÚNEL VPN",
                    "FUERA DE RUTA SEGURA",
                    "Wi-Fi activo sin Proton VPN");
                return;
            }

            if (_isOfflineNoInternet)
            {
                _isOfflineNoInternet = false;
                if (tunUp)
                {
                    LeakScanner.FlushOsDnsCache();
                    await TryFastUsaRecoveryAsync();
                }
                else
                {
                    TriggerScan(true);
                }
                return;
            }

            if (IsInStartupGracePeriod())
            {
                if (tunUp)
                {
                    if (tunnelJustCameUp) LeakScanner.FlushOsDnsCache();
                    await TryFastUsaRecoveryAsync();
                }
                else if (!_isScanning)
                {
                    int rem = Math.Max(1, (int)Math.Ceiling((_startupGraceUntilUtc - DateTime.UtcNow).TotalSeconds));
                    _report.Level = LeakLevel.Warning;
                    _report.StatusTitle = "BOOT GRACE // WAITING FOR VPN";
                    _report.StatusSubtitle = "Esperando arranque de Proton VPN (" + rem + "s) · Antigravity sellado";
                    this.Invalidate();
                }
                return;
            }

            // Grace period expired without a tunnel: now engage fail-closed protection
            if (_startupGraceUntilUtc != DateTime.MinValue &&
                DateTime.UtcNow >= _startupGraceUntilUtc &&
                !_hadVerifiedUsaSession &&
                !KillSwitchManager.IsLocked &&
                !_manualOverrideActive &&
                !_manualPanicLock &&
                _config.KillSwitchEnabled &&
                _config.RequireVpnTunnelAdapter &&
                !tunUp)
            {
                _startupGraceUntilUtc = DateTime.MinValue;
                TripEmergencyLockdown(
                    "Túnel VPN desconectado tras tiempo de espera de arranque — Salida bloqueada (o selecciona Modo Directo).",
                    "SIN TÚNEL VPN",
                    "FUERA DE RUTA SEGURA",
                    "Interfaz local sin túnel");
                return;
            }

            if (KillSwitchManager.IsLocked)
            {
                if (Interlocked.CompareExchange(ref _isSyncingFirewall, 1, 0) == 0)
                {
                    var unused = System.Threading.Tasks.Task.Run(() =>
                    {
                        try { KillSwitchManager.SyncNewlyLaunchedProcesses(); }
                        finally { Interlocked.Exchange(ref _isSyncingFirewall, 0); }
                    });
                }
            }

            if ((KillSwitchManager.IsLocked || _isEmergencyAlertActive || _manualOverrideActive ||
                 (!_hadVerifiedUsaSession && _report.Level != LeakLevel.Safe)) &&
                !_manualPanicLock && tunUp)
            {
                if (tunnelJustCameUp)
                {
                    LeakScanner.FlushOsDnsCache();
                }
                await TryFastUsaRecoveryAsync();
                return;
            }

            if (!_config.KillSwitchEnabled) return;

            if (_config.RequireVpnTunnelAdapter && _hadVerifiedUsaSession && !KillSwitchManager.IsLocked)
            {
                if (!tunUp)
                {
                    TripEmergencyLockdown(
                        "Caída de interfaz VPN detectada — Filtro WFP Fail-Closed activado al instante.",
                        "TÚNEL CAÍDO",
                        "EGRESO SELLADO",
                        "Tráfico bloqueado antes de exponer ISP");
                    TriggerScan(true);
                }
            }
        }

        private async System.Threading.Tasks.Task TryFastUsaRecoveryAsync()
        {
            if (_isFastRecoveryRunning || _manualPanicLock || _isManualAuditRunning) return;
            if (_config.Mode != ProtectionMode.FullVpnKillSwitch) return;

            string tunName;
            long rxBefore;
            bool tunUp = LeakScanner.IsLocalVpnTunnelActive(out tunName, out rxBefore);
            if (_config.RequireVpnTunnelAdapter && !tunUp)
                return;

            if (_config.RequireVpnTunnelAdapter)
            {
                double requiredHoldSec = _recentFlapCount >= 2 ? 4.0 : (_recentFlapCount == 1 ? 2.5 : 1.2);
                double upSec = _tunnelContinuousUpSinceUtc == DateTime.MinValue
                    ? 0
                    : (DateTime.UtcNow - _tunnelContinuousUpSinceUtc).TotalSeconds;

                if (upSec < requiredHoldSec)
                {
                    int rem = Math.Max(1, (int)Math.Ceiling(requiredHoldSec - upSec));
                    if (_alertForm != null && _alertForm.Visible)
                    {
                        _alertForm.UpdateLiveStatus(
                            null,
                            null,
                            "Interfaz " + tunName + " activa",
                            "VPN negociando handshake... verificando estabilidad (" + rem + "s)");
                    }
                    return;
                }
            }

            _isFastRecoveryRunning = true;
            try
            {
                LeakScanner.FlushOsDnsCache();
                IpDetails quick1 = await LeakScanner.QuickCheckIpv4Async();
                if (!quick1.Reachable) return;

                bool usa1 = !_config.RequireUsaIp ||
                            string.Equals(quick1.CountryCode, "US", StringComparison.OrdinalIgnoreCase);
                if (!usa1) return;

                // Ensure the probe actually traversed the VPN tunnel (RX bytes grew) and adapter stayed UP
                string tunMid;
                long rxMid;
                bool midUp = LeakScanner.IsLocalVpnTunnelActive(out tunMid, out rxMid);
                if (_config.RequireVpnTunnelAdapter && (!midUp || rxMid <= rxBefore || rxMid < 1024))
                    return;

                await System.Threading.Tasks.Task.Delay(250);

                string tunAfter;
                long rxAfter;
                bool stillUp = LeakScanner.IsLocalVpnTunnelActive(out tunAfter, out rxAfter);
                if (_config.RequireVpnTunnelAdapter && (!stillUp || _tunnelContinuousUpSinceUtc == DateTime.MinValue || rxAfter < rxMid))
                    return;

                IpDetails quick2 = await LeakScanner.QuickCheckIpv4Async();
                if (!quick2.Reachable) return;
                bool usa2 = !_config.RequireUsaIp ||
                            string.Equals(quick2.CountryCode, "US", StringComparison.OrdinalIgnoreCase);
                if (!usa2 || !string.Equals(quick1.Ip, quick2.Ip, StringComparison.OrdinalIgnoreCase))
                    return;

                IpDetails verified = quick2;

                if (_config.AutoUnlockWhenSafeUsa || !KillSwitchManager.IsLocked)
                {
                    ApplyVerifiedUsaRelease(verified, tunName);
                    TriggerScan(true);
                }
                else if (_alertForm != null && _alertForm.Visible)
                {
                    if (_sirenAutoStopTimer != null) _sirenAutoStopTimer.Stop();
                    EmergencySiren.StopSiren();
                    _alertForm.UpdateLiveStatus(
                        verified.Ip,
                        verified.CountryName + " [US]",
                        verified.ProviderSummary,
                        "HANDSHAKE US VERIFICADO — Pulsa 'FORZAR SALIDA' para liberar");
                }
            }
            catch { }
            finally
            {
                _isFastRecoveryRunning = false;
            }
        }

        private bool IsInStartupGracePeriod()
        {
            return _config.Mode == ProtectionMode.FullVpnKillSwitch &&
                   !_hadVerifiedUsaSession &&
                   !_manualPanicLock &&
                   !_manualOverrideActive &&
                   _startupGraceUntilUtc != DateTime.MinValue &&
                   DateTime.UtcNow < _startupGraceUntilUtc;
        }

        private bool IsInWifiReconnectGracePeriod()
        {
            return _config.Mode == ProtectionMode.FullVpnKillSwitch &&
                   !_manualPanicLock &&
                   !_manualOverrideActive &&
                   _wifiReconnectGraceUntilUtc != DateTime.MinValue &&
                   DateTime.UtcNow < _wifiReconnectGraceUntilUtc;
        }

        private void EnterOfflineNoInternetState(string subtitle)
        {
            _isOfflineNoInternet = true;
            _isEmergencyAlertActive = false;
            _wifiReconnectGraceUntilUtc = DateTime.MinValue;
            if (_sirenAutoStopTimer != null) _sirenAutoStopTimer.Stop();
            EmergencySiren.StopSiren();

            if (KillSwitchManager.IsLocked && !_manualPanicLock)
            {
                KillSwitchManager.ReleaseLockdown();
            }
            KillSwitchManager.EngageAntigravityOnlyLock();
            EnforceAntigravityLaunchBlockIfApplicable();

            if (_alertForm != null && _alertForm.Visible)
                _alertForm.DismissAlert();

            _report.Level = LeakLevel.Offline;
            _report.StatusTitle = "OFFLINE // NO INTERNET";
            _report.StatusSubtitle = subtitle;
            _report.Timestamp = DateTime.Now;

            ApplyWindows11RoundedCorners(UiTheme.BorderSubtle);
            UpdateDesktopAnchorMode();
            UpdateTrayTooltip();
            this.Invalidate();
        }

        private async System.Threading.Tasks.Task TryFastRearmFromDirectModeAsync()
        {
            if (_isFastRecoveryRunning || _config.Mode != ProtectionMode.LocalIpBlockAntigravity) return;

            string tunName;
            long rxBefore;
            bool tunUp = LeakScanner.IsLocalVpnTunnelActive(out tunName, out rxBefore);
            if (!tunUp) return;

            double upSec = _tunnelContinuousUpSinceUtc == DateTime.MinValue
                ? 0
                : (DateTime.UtcNow - _tunnelContinuousUpSinceUtc).TotalSeconds;
            if (upSec < 1.2) return;

            _isFastRecoveryRunning = true;
            try
            {
                LeakScanner.FlushOsDnsCache();
                IpDetails q1 = await LeakScanner.QuickCheckIpv4Async();
                if (!q1.Reachable || !string.Equals(q1.CountryCode, "US", StringComparison.OrdinalIgnoreCase))
                    return;

                string tunMid;
                long rxMid;
                if (!LeakScanner.IsLocalVpnTunnelActive(out tunMid, out rxMid) || rxMid <= rxBefore || rxMid < 1024)
                    return;

                await System.Threading.Tasks.Task.Delay(250);

                string tunAfter;
                long rxAfter;
                if (!LeakScanner.IsLocalVpnTunnelActive(out tunAfter, out rxAfter) || _tunnelContinuousUpSinceUtc == DateTime.MinValue)
                    return;

                IpDetails q2 = await LeakScanner.QuickCheckIpv4Async();
                if (!q2.Reachable || !string.Equals(q2.CountryCode, "US", StringComparison.OrdinalIgnoreCase))
                    return;
                if (!string.Equals(q1.Ip, q2.Ip, StringComparison.OrdinalIgnoreCase))
                    return;

                _wasTunnelDownDuringLocalMode = false;
                _config.Mode = ProtectionMode.FullVpnKillSwitch;
                _config.Save();
                ApplyVerifiedUsaRelease(q2, string.IsNullOrEmpty(tunAfter) ? tunName : tunAfter);
                try
                {
                    _trayIcon.ShowBalloonTip(
                        4000,
                        "VPN (USA) Estable — Apps Protegidas Habilitadas",
                        "Ruta verificada (" + q2.Ip + "). El filtro WFP volvió a armarse.",
                        ToolTipIcon.Info);
                }
                catch { }
                TriggerScan(true);
            }
            catch { }
            finally
            {
                _isFastRecoveryRunning = false;
            }
        }

        /// <summary>
        /// Single release path after a dual-probe US verification (used by background recovery and manual audit).
        /// </summary>
        private void ApplyVerifiedUsaRelease(IpDetails verified, string tunName)
        {
            _hadVerifiedUsaSession = true;
            _lastVerifiedSafeUsaIp = verified.Ip;
            _lastKnownIpv4 = verified.Ip;
            _stableUsaProtectedSinceUtc = DateTime.UtcNow;
            _manualOverrideActive = false;
            _startupGraceUntilUtc = DateTime.MinValue;
            _wifiReconnectGraceUntilUtc = DateTime.MinValue;
            _isOfflineNoInternet = false;
            _agyBlockedAlertSent = false;
            KillSwitchManager.ReleaseAntigravityOnlyLock();

            if (_sirenAutoStopTimer != null) _sirenAutoStopTimer.Stop();
            EmergencySiren.StopSiren();
            KillSwitchManager.ReleaseLockdown();
            _isEmergencyAlertActive = false;
            if (_alertForm != null && _alertForm.Visible)
                _alertForm.DismissAlert();

            _report.Ipv4 = verified;
            _report.IsUsaCompliant = true;
            _report.Level = LeakLevel.Safe;
            _report.StatusTitle = "TUNNEL VERIFIED // US EGRESS";
            _report.StatusSubtitle = (!string.IsNullOrEmpty(tunName) ? (tunName + " estable · ") : "") +
                                     "Ruta EE.UU. confirmada (" + verified.Ip + ")";
            _report.Timestamp = DateTime.Now;

            ApplyWindows11RoundedCorners(UiTheme.BorderSubtle);
            UpdateDesktopAnchorMode();
            UpdateTrayTooltip();
            ShowToast("Túnel US verificado (" + MaskIp(verified.Ip) + ") — Red liberada");
            this.Invalidate();
        }

        private void UpdateAlertStatus(string ip, string country, string provider, string recovery)
        {
            if (_alertForm != null && !_alertForm.IsDisposed && _alertForm.Visible)
                _alertForm.UpdateLiveStatus(ip, country, provider, recovery);
        }

        /// <summary>
        /// "AUDITAR AHORA": fast, user-visible audit (tunnel + dual Anycast IPv4 probe + RX growth).
        /// Releases WFP immediately when the US route is confirmed; otherwise explains exactly why it stays sealed.
        /// </summary>
        private void RunManualAlertAudit()
        {
            var unused = RunManualAlertAuditAsync();
        }

        private async System.Threading.Tasks.Task RunManualAlertAuditAsync()
        {
            if (_isManualAuditRunning) return;
            _isManualAuditRunning = true;
            if (_alertForm != null) _alertForm.SetAuditBusy(true);
            try
            {
                UpdateAlertStatus(null, null, null, "Auditoría manual: verificando interfaz VPN y egreso IPv4...");

                string tunName;
                long rx1;
                bool tunUp = LeakScanner.IsLocalVpnTunnelActive(out tunName, out rx1);
                if (_config.RequireVpnTunnelAdapter && !tunUp)
                {
                    UpdateAlertStatus("SIN TÚNEL ACTIVO", "NO VERIFICADO", "Ninguna interfaz VPN detectada",
                        "Resultado: sin túnel. Conecta Proton VPN (US) o usa MODO MI IP LOCAL.");
                    return;
                }

                LeakScanner.FlushOsDnsCache();
                IpDetails q1 = await LeakScanner.QuickCheckIpv4Async();
                if (!q1.Reachable)
                {
                    UpdateAlertStatus(null, null, tunUp ? ("Interfaz " + tunName + " activa") : null,
                        "Resultado: sin respuesta de verificación (el túnel aún no enruta). Reintenta.");
                    return;
                }

                string geo1 = q1.CountryName + " [" + q1.CountryCode + "]";
                bool us1 = !_config.RequireUsaIp ||
                           string.Equals(q1.CountryCode, "US", StringComparison.OrdinalIgnoreCase);
                if (!us1)
                {
                    UpdateAlertStatus(q1.Ip, geo1, q1.ProviderSummary,
                        "Resultado: egreso fuera de EE.UU. — el bloqueo se mantiene.");
                    return;
                }

                if (_manualPanicLock)
                {
                    UpdateAlertStatus(q1.Ip, geo1, q1.ProviderSummary,
                        "Ruta US OK · Bloqueo manual activo: usa FORZAR SALIDA para liberar.");
                    return;
                }

                UpdateAlertStatus(q1.Ip, geo1, q1.ProviderSummary, "Ruta US detectada · confirmando con 2ª sonda...");
                await System.Threading.Tasks.Task.Delay(900);

                string tun2;
                long rx2;
                bool stillUp = LeakScanner.IsLocalVpnTunnelActive(out tun2, out rx2);
                if (_config.RequireVpnTunnelAdapter && (!stillUp || rx2 <= rx1))
                {
                    UpdateAlertStatus(q1.Ip, geo1, q1.ProviderSummary,
                        "Resultado: el túnel no transmite de forma estable. Reintenta en unos segundos.");
                    return;
                }

                IpDetails q2 = await LeakScanner.QuickCheckIpv4Async();
                bool us2 = q2.Reachable && (!_config.RequireUsaIp ||
                           string.Equals(q2.CountryCode, "US", StringComparison.OrdinalIgnoreCase));
                if (!us2 || !string.Equals(q1.Ip, q2.Ip, StringComparison.OrdinalIgnoreCase))
                {
                    UpdateAlertStatus(q2.Reachable ? q2.Ip : q1.Ip, geo1, q1.ProviderSummary,
                        "Resultado: la IP cambió entre sondas (handshake inestable). Bloqueo mantenido.");
                    return;
                }

                ApplyVerifiedUsaRelease(q2, string.IsNullOrEmpty(tun2) ? tunName : tun2);
                TriggerScan(true);
            }
            catch (Exception ex)
            {
                UpdateAlertStatus(null, null, null, "Auditoría falló: " + ex.Message);
            }
            finally
            {
                _isManualAuditRunning = false;
                if (_alertForm != null && !_alertForm.IsDisposed) _alertForm.SetAuditBusy(false);
            }
        }

        private void UpdateHeartbeatTimer()
        {
            _heartbeatTimer.Stop();
            int secs = Math.Max(10, _config.HeartbeatSeconds);
            _heartbeatTimer.Interval = secs * 1000;
            _heartbeatTimer.Start();
        }

        private async System.Threading.Tasks.Task RunLightweightHeartbeatAsync()
        {
            if (_isScanning || _isHeartbeatRunning || KillSwitchManager.IsLocked) return;
            _isHeartbeatRunning = true;
            try
            {
                IpDetails quick = await LeakScanner.QuickCheckIpv4Async();
                if (!quick.Reachable)
                {
                    string phys;
                    if (!LeakScanner.HasPhysicalInternetAdapter(out phys))
                    {
                        EnterOfflineNoInternetState("Sin conexión Wi-Fi/red física · Esperando internet (Antigravity sellado)");
                        return;
                    }
                    // Physical adapter is UP but no internet reaches outside -> offline ISP/router, not a leak
                    if (_config.Mode == ProtectionMode.FullVpnKillSwitch && !KillSwitchManager.IsLocked)
                    {
                        string tun;
                        if (!LeakScanner.IsLocalVpnTunnelActive(out tun))
                        {
                            EnterOfflineNoInternetState("Sin salida a internet en la red · Antigravity sellado");
                        }
                    }
                    return;
                }

                if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
                {
                    bool changedInLocal = !string.Equals(quick.Ip, _lastKnownIpv4, StringComparison.OrdinalIgnoreCase);
                    if (changedInLocal)
                    {
                        TriggerScan();
                    }
                    else
                    {
                        _report.Timestamp = DateTime.Now;
                        this.Invalidate();
                    }
                    return;
                }

                bool nonUsaDetected = _config.RequireUsaIp &&
                                      !string.Equals(quick.CountryCode, "US", StringComparison.OrdinalIgnoreCase);

                bool ipChanged = !string.IsNullOrEmpty(_lastVerifiedSafeUsaIp) &&
                                 !string.Equals(quick.Ip, _lastVerifiedSafeUsaIp, StringComparison.OrdinalIgnoreCase);

                if (nonUsaDetected)
                {
                    TripEmergencyLockdown(
                        "Egreso detectado fuera de EE.UU. — Filtro WFP Fail-Closed activado.",
                        quick.Ip,
                        quick.CountryName + " [" + quick.CountryCode + "]",
                        quick.ProviderSummary);
                    TriggerScan();
                }
                else if (ipChanged && _config.LockOnAnyIpChange)
                {
                    TripEmergencyLockdown(
                        "Mutación de IP (" + _lastVerifiedSafeUsaIp + " -> " + quick.Ip + ") — Auditando ruta...",
                        quick.Ip,
                        quick.CountryName + " [" + quick.CountryCode + "]",
                        quick.ProviderSummary);
                    TriggerScan();
                }
                else
                {
                    _report.Timestamp = DateTime.Now;
                    this.Invalidate();
                }
            }
            catch { }
            finally
            {
                _isHeartbeatRunning = false;
            }
        }

        private void OnNetworkChangedImmediate(object sender, EventArgs e)
        {
            if (this.IsHandleCreated && !this.IsDisposed)
            {
                this.BeginInvoke((Action)(() =>
                {
                    string phys;
                    if (!LeakScanner.HasPhysicalInternetAdapter(out phys))
                    {
                        EnterOfflineNoInternetState("Sin conexión Wi-Fi/red física · Esperando internet (Antigravity sellado)");
                        return;
                    }

                    if (_config.Mode == ProtectionMode.FullVpnKillSwitch &&
                        _config.KillSwitchEnabled &&
                        _config.RequireVpnTunnelAdapter &&
                        _hadVerifiedUsaSession &&
                        !IsInStartupGracePeriod() &&
                        !IsInWifiReconnectGracePeriod() &&
                        !KillSwitchManager.IsLocked)
                    {
                        string tun;
                        if (!LeakScanner.IsLocalVpnTunnelActive(out tun))
                        {
                            TripEmergencyLockdown(
                                "Interfaz VPN desconectada — Bloqueo WFP aplicado en < 50 ms.",
                                "TÚNEL CAÍDO",
                                "WFP LOCKED",
                                "Esperando Proton VPN (USA)");
                        }
                    }

                    _networkDebounceTimer.Stop();
                    _networkDebounceTimer.Start();
                }));
            }
        }

        private void OnNetworkAvailabilityChangedImmediate(object sender, NetworkAvailabilityEventArgs e)
        {
            OnNetworkChangedImmediate(sender, EventArgs.Empty);
        }

        private void TripEmergencyLockdown(string reason, string ip, string country, string provider)
        {
            if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
                return;

            string physCheck;
            if (!LeakScanner.HasPhysicalInternetAdapter(out physCheck))
            {
                EnterOfflineNoInternetState("Sin conexión Wi-Fi/red física · Esperando internet (Antigravity sellado)");
                return;
            }

            // Operator forced egress: do not re-seal until a verified US tunnel re-arms protection.
            if (_manualOverrideActive && !_manualPanicLock)
            {
                _report.Level = LeakLevel.Warning;
                _report.StatusTitle = "MANUAL OVERRIDE // WFP DISARMED";
                _report.StatusSubtitle = "Salida forzada por el operador · se rearma al verificar túnel US";
                this.Invalidate();
                return;
            }

            bool wasAlreadyActive = _isEmergencyAlertActive;
            bool isRepeatedFlap = _incidentLatchActive;

            if (!wasAlreadyActive)
            {
                if ((DateTime.UtcNow - _lastFlapLockUtc).TotalSeconds < 60)
                    _recentFlapCount++;
                else
                    _recentFlapCount = 0;
                _lastFlapLockUtc = DateTime.UtcNow;
            }

            _incidentLatchActive = true;
            _stableUsaProtectedSinceUtc = DateTime.MinValue;

            bool lockEnforced = false;
            if (_config.KillSwitchEnabled)
            {
                lockEnforced = KillSwitchManager.EngageLockdown(reason);
            }

            EnforceAntigravityLaunchBlockIfApplicable();

            _isEmergencyAlertActive = true;
            _report.Level = LeakLevel.Leak;
            _report.StatusTitle = lockEnforced
                ? "FAIL-CLOSED // WFP LOCKDOWN"
                : (_config.KillSwitchEnabled && !KillSwitchManager.IsAdministrator()
                    ? "UNPRIVILEGED // NO WFP LOCK"
                    : "ROUTE ALERT // IP MUTATION");
            _report.StatusSubtitle = reason;

            ApplyWindows11RoundedCorners(UiTheme.SignalCrimson);
            UpdateDesktopAnchorMode();
            this.Invalidate();

            bool sirenCooldownPassed = (DateTime.UtcNow - _lastSirenStartUtc).TotalSeconds >= 45;
            if (!wasAlreadyActive && !isRepeatedFlap && !_sirenMutedForIncident && sirenCooldownPassed)
            {
                if (_config.AlertSoundEnabled)
                {
                    _lastSirenStartUtc = DateTime.UtcNow;
                    EmergencySiren.StartSiren();
                    if (_sirenAutoStopTimer != null)
                    {
                        _sirenAutoStopTimer.Stop();
                        _sirenAutoStopTimer.Start();
                    }
                }

                try
                {
                    string balloonTitle = lockEnforced
                        ? "NETGUARD // BLOQUEO FAIL-CLOSED ACTIVO"
                        : "NETGUARD // ALERTA DE RUTA (SIN ADMIN)";
                    _trayIcon.ShowBalloonTip(
                        8000,
                        balloonTitle,
                        reason + "\nEndpoint: " + ip + " (" + country + ")",
                        ToolTipIcon.Error);
                }
                catch { }
            }

            string recStatus = lockEnforced
                ? "Filtro saliente bloqueado · Esperando conexión estable de Proton VPN en EE.UU."
                : "Sin privilegios UAC: pulsa 'ELEVAR UAC' para habilitar el bloqueo WFP";
            if (_config.AlertPopupEnabled && _alertForm != null && !_alertForm.IsDisposed)
            {
                if (!wasAlreadyActive && !isRepeatedFlap)
                    _alertForm.ShowAlert(reason, ip, country, provider, recStatus, false);
                else if (_alertForm.Visible)
                    _alertForm.UpdateLiveStatus(ip, country, provider, recStatus);
            }
        }

        private void HandleManualUnlockClick(bool isSimulation)
        {
            HandleManualUnlockClick(isSimulation, false);
        }

        private void HandleManualUnlockClick(bool isSimulation, bool skipConfirm)
        {
            if (isSimulation)
            {
                EmergencySiren.StopSiren();
                _alertForm.DismissAlert();
                return;
            }

            bool currentlySafe = _report.Ipv4.Reachable &&
                                 _report.IsUsaCompliant &&
                                 _report.Level == LeakLevel.Safe;

            // Owner = visible TopMost console, so the confirmation never hides behind it.
            IWin32Window dlgOwner = (_alertForm != null && !_alertForm.IsDisposed && _alertForm.Visible)
                ? (IWin32Window)_alertForm
                : this;

            if (!currentlySafe && !_manualPanicLock && !skipConfirm)
            {
                DialogResult dr = MessageBox.Show(
                    dlgOwner,
                    "NOTA TÉCNICA: Si deseas usar tu conexión local sin VPN manteniendo protegido Antigravity IDE, cierra este cuadro y selecciona el botón:\n" +
                    "'PASAR A MODO MI IP LOCAL (SELLAR SOLO ANTIGRAVITY IDE)'.\n\n" +
                    "Forzar la liberación global expondrá todo el tráfico sin túnel US.\n" +
                    "¿Confirmas liberar todas las reglas WFP?",
                    "NETGUARD // Confirmar Liberación Manual WFP",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);

                if (dr != DialogResult.Yes)
                    return;
            }

            bool wasPanic = _manualPanicLock;
            _manualPanicLock = false;
            if (_sirenAutoStopTimer != null) _sirenAutoStopTimer.Stop();
            EmergencySiren.StopSiren();
            _sirenMutedForIncident = true;

            bool released = KillSwitchManager.ReleaseLockdown();
            if (!released && KillSwitchManager.IsAdministrator())
            {
                released = KillSwitchManager.RestoreNetworkNow();
                if (!released)
                {
                    MessageBox.Show(
                        dlgOwner,
                        "No se pudieron eliminar las reglas WFP:\n" + KillSwitchManager.LastError +
                        "\n\nRecuperación: ejecuta 'IPLeakWidget.exe --restore-network'.",
                        "NETGUARD // Error al liberar WFP",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                    return;
                }
            }

            // Persist the operator decision so watchdog / heartbeat / NetworkChange do not re-seal instantly.
            _manualOverrideActive = !wasPanic;
            _isEmergencyAlertActive = false;
            if (_alertForm != null && !_alertForm.IsDisposed) _alertForm.DismissAlert();

            if (_manualOverrideActive)
            {
                _report.Level = LeakLevel.Warning;
                _report.StatusTitle = "MANUAL OVERRIDE // WFP DISARMED";
                _report.StatusSubtitle = "Salida forzada por el operador · se rearma al verificar túnel US";
            }

            ApplyWindows11RoundedCorners(UiTheme.BorderSubtle);
            UpdateDesktopAnchorMode();
            if (!_config.TopMost) SendBehindWorkWindows();
            UpdateTrayTooltip();
            ShowToast(wasPanic ? "Bloqueo manual liberado" : "Salida forzada · WFP desarmado hasta túnel US");
            this.Invalidate();
            TriggerScan(false);
        }

        private void ToggleManualPanicLock()
        {
            if (KillSwitchManager.IsLocked)
            {
                HandleManualUnlockClick(false);
            }
            else
            {
                if (!KillSwitchManager.IsAdministrator())
                {
                    RelaunchAsAdministrator();
                    return;
                }
                _manualPanicLock = true;
                _manualOverrideActive = false;
                KillSwitchManager.EngageLockdown("Bloqueo manual activado por el operador.");
                _isEmergencyAlertActive = true;
                _report.Level = LeakLevel.Leak;
                _report.StatusTitle = "MANUAL LOCK // WFP SEALED";
                _report.StatusSubtitle = KillSwitchManager.BlockedAppsCount + " procesos sellados · Solo demonios VPN permitidos";
                ApplyWindows11RoundedCorners(UiTheme.SignalCrimson);
                UpdateDesktopAnchorMode();
                ShowToast("Tráfico sellado (" + KillSwitchManager.BlockedAppsCount + " procesos)");
                this.Invalidate();
            }
        }

        private void InitTrayAndMenu()
        {
            _contextMenu = new ContextMenuStrip();
            _contextMenu.Opening += (s, e) => RebuildContextMenu();

            _trayIcon = new NotifyIcon();
            _trayIcon.Text = "NETGUARD // IPLEAK Telemetry";
            _trayIcon.Icon = this.Icon ?? SystemIcons.Shield;
            _trayIcon.Visible = true;
            _trayIcon.ContextMenuStrip = _contextMenu;
            _trayIcon.BalloonTipClicked += (s, e) =>
            {
                this.Show();
                this.BringToFront();
            };
            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    if (this.Visible)
                    {
                        this.Hide();
                    }
                    else
                    {
                        this.Show();
                        UpdateDesktopAnchorMode();
                        this.BringToFront();
                        this.Activate();
                    }
                }
            };
            RebuildContextMenu();
        }

        private void RebuildContextMenu()
        {
            _contextMenu.Items.Clear();

            ToolStripMenuItem miToggleVis = new ToolStripMenuItem(
                this.Visible ? "Minimizar a segundo plano (Sigue activo)" : "Mostrar panel NETGUARD en escritorio");
            miToggleVis.Font = new Font(_contextMenu.Font, FontStyle.Bold);
            miToggleVis.Click += (s, e) =>
            {
                if (this.Visible)
                {
                    MinimizeToBackgroundTray();
                }
                else
                {
                    this.Show();
                    UpdateDesktopAnchorMode();
                    this.BringToFront();
                    this.Activate();
                }
            };
            _contextMenu.Items.Add(miToggleVis);

            if (this.Visible && !_config.TopMost && !KillSwitchManager.IsLocked)
            {
                ToolStripMenuItem miSendBack = new ToolStripMenuItem("Enviar detrás de mis ventanas de trabajo");
                miSendBack.Click += (s, e) => SendBehindWorkWindows();
                _contextMenu.Items.Add(miSendBack);
            }

            _contextMenu.Items.Add(new ToolStripSeparator());

            bool isAdmin = KillSwitchManager.IsAdministrator();
            if (!isAdmin)
            {
                ToolStripMenuItem miElev = new ToolStripMenuItem("Elevar privilegios UAC (Habilitar motor WFP)");
                miElev.Font = new Font(_contextMenu.Font, FontStyle.Bold);
                miElev.ForeColor = Color.DarkRed;
                miElev.Click += (s, e) => RelaunchAsAdministrator();
                _contextMenu.Items.Add(miElev);
                _contextMenu.Items.Add(new ToolStripSeparator());
            }

            ToolStripMenuItem miAppsSelector = new ToolStripMenuItem(
                "Elegir Apps Protegidas (" + KillSwitchManager.EnabledProtectedAppsCount + " activas)...");
            miAppsSelector.Font = new Font(_contextMenu.Font, FontStyle.Bold);
            miAppsSelector.Click += (s, e) => OpenProtectedAppsSelector();
            _contextMenu.Items.Add(miAppsSelector);

            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miVpnMode = new ToolStripMenuItem("Perfil 1: US TUNNEL [WFP Kill Switch + Apps libres en US]");
            miVpnMode.Checked = (_config.Mode == ProtectionMode.FullVpnKillSwitch);
            miVpnMode.Font = new Font(_contextMenu.Font, _config.Mode == ProtectionMode.FullVpnKillSwitch ? FontStyle.Bold : FontStyle.Regular);
            miVpnMode.Click += (s, e) => ActivateFullVpnGuardMode();
            _contextMenu.Items.Add(miVpnMode);

            ToolStripMenuItem miLocalMode = new ToolStripMenuItem("Perfil 2: DIRECT IP [Red libre · Sella Apps Protegidas]");
            miLocalMode.Checked = (_config.Mode == ProtectionMode.LocalIpBlockAntigravity);
            miLocalMode.Font = new Font(_contextMenu.Font, _config.Mode == ProtectionMode.LocalIpBlockAntigravity ? FontStyle.Bold : FontStyle.Regular);
            miLocalMode.Click += (s, e) => ActivateLocalIpMode(true);
            _contextMenu.Items.Add(miLocalMode);

            _contextMenu.Items.Add(new ToolStripSeparator());

            if (KillSwitchManager.IsLocked)
            {
                ToolStripMenuItem miUnlock = new ToolStripMenuItem("Liberar bloqueo WFP (" + KillSwitchManager.BlockedAppsCount + " procesos sellados)");
                miUnlock.Font = new Font(_contextMenu.Font, FontStyle.Bold);
                miUnlock.Click += (s, e) => HandleManualUnlockClick(false);
                _contextMenu.Items.Add(miUnlock);

                if (EmergencySiren.IsPlaying)
                {
                    ToolStripMenuItem miMute = new ToolStripMenuItem("Silenciar sirena PCM (Mantener bloqueo WFP)");
                    miMute.Click += (s, e) =>
                    {
                        _sirenMutedForIncident = true;
                        EmergencySiren.StopSiren();
                    };
                    _contextMenu.Items.Add(miMute);
                }
                _contextMenu.Items.Add(new ToolStripSeparator());
            }
            else
            {
                ToolStripMenuItem miPanic = new ToolStripMenuItem("Bloquear tráfico saliente AHORA (Lockdown manual)");
                miPanic.Click += (s, e) => ToggleManualPanicLock();
                _contextMenu.Items.Add(miPanic);
            }

            ToolStripMenuItem miRefresh = new ToolStripMenuItem(_isScanning ? "Ejecutando auditoría..." : "Ejecutar auditoría completa (IP + STUN + 21 sondas DNS)");
            miRefresh.Enabled = !_isScanning;
            miRefresh.Click += (s, e) => TriggerScan(true);
            _contextMenu.Items.Add(miRefresh);

            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miAutoRearm = new ToolStripMenuItem("Auto-rearmar perfil US TUNNEL al detectar Proton VPN estable en EE.UU.");
            miAutoRearm.Checked = _config.AutoRearmVpnModeOnTunnelConnect;
            miAutoRearm.Click += (s, e) =>
            {
                _config.AutoRearmVpnModeOnTunnelConnect = !_config.AutoRearmVpnModeOnTunnelConnect;
                _config.Save();
            };
            _contextMenu.Items.Add(miAutoRearm);

            ToolStripMenuItem miLockAnyChange = new ToolStripMenuItem("Bloquear preventivamente ante cualquier mutación de IP pública");
            miLockAnyChange.Checked = _config.LockOnAnyIpChange;
            miLockAnyChange.Click += (s, e) =>
            {
                _config.LockOnAnyIpChange = !_config.LockOnAnyIpChange;
                _config.Save();
            };
            _contextMenu.Items.Add(miLockAnyChange);

            ToolStripMenuItem miSound = new ToolStripMenuItem("Sirena acústica PCM de emergencia activa");
            miSound.Checked = _config.AlertSoundEnabled;
            miSound.Click += (s, e) =>
            {
                _config.AlertSoundEnabled = !_config.AlertSoundEnabled;
                if (!_config.AlertSoundEnabled) EmergencySiren.StopSiren();
                _config.Save();
            };
            _contextMenu.Items.Add(miSound);

            ToolStripMenuItem miTestAlert = new ToolStripMenuItem("Simular consola Fail-Closed y sirena PCM");
            miTestAlert.Click += (s, e) => TriggerSimulatedEmergency();
            _contextMenu.Items.Add(miTestAlert);

            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miCompact = new ToolStripMenuItem("Vista compacta de telemetría (Mini-HUD)");
            miCompact.Checked = _config.CompactMode;
            miCompact.Click += (s, e) => ToggleCompactMode();
            _contextMenu.Items.Add(miCompact);

            ToolStripMenuItem miTopMost = new ToolStripMenuItem("Fijar siempre encima de ventanas (TopMost)");
            miTopMost.Checked = _config.TopMost;
            miTopMost.Click += (s, e) => ToggleTopMost();
            _contextMenu.Items.Add(miTopMost);

            ToolStripMenuItem miPrivacy = new ToolStripMenuItem("Enmascarar octetos IP (Modo Streaming / Captura)");
            miPrivacy.Checked = _config.PrivacyMask;
            miPrivacy.Click += (s, e) => TogglePrivacyMask();
            _contextMenu.Items.Add(miPrivacy);

            ToolStripMenuItem miStartup = new ToolStripMenuItem("Ejecutar al iniciar sesión en Windows (Tarea elevada)");
            miStartup.Checked = IsStartupEnabled();
            miStartup.Click += (s, e) => ToggleStartup();
            _contextMenu.Items.Add(miStartup);

            ToolStripMenuItem miDesktopShortcut = new ToolStripMenuItem("Actualizar acceso directo en Escritorio");
            miDesktopShortcut.Click += (s, e) => CreateDesktopShortcut(true);
            _contextMenu.Items.Add(miDesktopShortcut);

            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miExit = new ToolStripMenuItem("Cerrar NETGUARD y restaurar políticas WFP");
            miExit.Click += (s, e) => ExitApp();
            _contextMenu.Items.Add(miExit);
        }

        public void TriggerScan()
        {
            TriggerScan(false);
        }

        public async void TriggerScan(bool cancelInFlight)
        {
            if (_suppressScansForTest) return;
            if (_isScanning)
            {
                _pendingRescan = true;
                if (cancelInFlight && _scanCts != null)
                {
                    try { _scanCts.Cancel(); } catch { }
                }
                return;
            }
            _isScanning = true;
            _pendingRescan = false;

            if (_scanCts != null)
            {
                try { _scanCts.Cancel(); } catch { }
                _scanCts.Dispose();
            }
            _scanCts = new CancellationTokenSource();
            CancellationToken token = _scanCts.Token;

            if (!KillSwitchManager.IsLocked && !_isEmergencyAlertActive)
            {
                _report.Level = LeakLevel.Checking;
                _report.StatusTitle = _config.Mode == ProtectionMode.LocalIpBlockAntigravity
                    ? "TELEMETRY // DIRECT ROUTE"
                    : "AUDITING // US TUNNEL & DNS";
                _report.StatusSubtitle = "Ejecutando sondas IPv4, IPv6, RFC 5389 STUN y DNS...";
            }
            this.Invalidate();

            try
            {
                bool enforceUsaVerdict = (_config.Mode == ProtectionMode.FullVpnKillSwitch) && _config.RequireUsaIp;
                ScanReport fresh = await LeakScanner.RunFullScanAsync(
                    enforceUsaVerdict,
                    msg =>
                    {
                        if (this.IsHandleCreated && !this.IsDisposed && !KillSwitchManager.IsLocked && !_isEmergencyAlertActive)
                        {
                            this.BeginInvoke((Action)(() =>
                            {
                                _report.StatusSubtitle = msg;
                                this.Invalidate();
                            }));
                        }
                    },
                    token);

                if (!token.IsCancellationRequested)
                {
                    string prevSafeIp = _lastVerifiedSafeUsaIp;
                    if (fresh.Ipv4.Reachable)
                        _lastKnownIpv4 = fresh.Ipv4.Ip;

                    _report = fresh;
                    EvaluateModeAndSafety(fresh, prevSafeIp);
                }
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    _report.Level = LeakLevel.Offline;
                    _report.StatusTitle = KillSwitchManager.IsLocked ? "FAIL-CLOSED // WFP LOCKED" : "SCAN ERROR // NO LINK";
                    _report.StatusSubtitle = ex.Message;
                }
            }
            finally
            {
                _isScanning = false;
                if (!this.IsDisposed)
                {
                    UpdateTrayTooltip();
                    RecalculateWidgetSize();
                    this.Invalidate();
                    GC.Collect(1, GCCollectionMode.Optimized);

                    if (_pendingRescan)
                    {
                        _pendingRescan = false;
                        this.BeginInvoke((Action)(() => TriggerScan(false)));
                    }
                }
            }
        }

        private void EvaluateModeAndSafety(ScanReport r, string prevSafeIp)
        {
            if (_manualPanicLock)
            {
                _report.Level = LeakLevel.Leak;
                _report.StatusTitle = "MANUAL LOCK // WFP SEALED";
                _report.StatusSubtitle = KillSwitchManager.BlockedAppsCount + " procesos sellados por el operador";
                return;
            }

            string tunName;
            long tunRxBytes;
            bool tunnelUp = LeakScanner.IsLocalVpnTunnelActive(out tunName, out tunRxBytes);
            double requiredHoldSec = _recentFlapCount >= 2 ? 4.5 : (_recentFlapCount == 1 ? 2.8 : 1.2);
            double tunnelUpSeconds = _tunnelContinuousUpSinceUtc == DateTime.MinValue
                ? 0
                : (DateTime.UtcNow - _tunnelContinuousUpSinceUtc).TotalSeconds;
            bool tunnelEstablishedAndStable = tunnelUp && tunnelUpSeconds >= requiredHoldSec && tunRxBytes > 512;

            if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
            {
                bool nowSafeUsaVpn = tunnelEstablishedAndStable &&
                                     r.Ipv4.Reachable &&
                                     string.Equals(r.Ipv4.CountryCode, "US", StringComparison.OrdinalIgnoreCase) &&
                                     r.Stun.MatchesIpv4;

                if (_wasTunnelDownDuringLocalMode && nowSafeUsaVpn && _config.AutoRearmVpnModeOnTunnelConnect)
                {
                    _wasTunnelDownDuringLocalMode = false;
                    _config.Mode = ProtectionMode.FullVpnKillSwitch;
                    _config.Save();
                    KillSwitchManager.ReleaseAntigravityOnlyLock();
                    _hadVerifiedUsaSession = true;
                    _lastVerifiedSafeUsaIp = r.Ipv4.Ip;
                    _stableUsaProtectedSinceUtc = DateTime.UtcNow;
                    r.Level = LeakLevel.Safe;
                    r.StatusTitle = "TUNNEL VERIFIED // US EGRESS";
                    r.StatusSubtitle = tunName + " estable · Kill Switch WFP rearmado automáticamente";
                    ApplyWindows11RoundedCorners(UiTheme.BorderSubtle);
                    ShowToast("Túnel US detectado — Antigravity habilitado");
                    try
                    {
                        _trayIcon.ShowBalloonTip(
                            4000,
                            "Proton VPN (USA) Estable — Antigravity Habilitado",
                            "Ruta verificada (" + r.Ipv4.Ip + "). El filtro WFP volvió a armarse.",
                            ToolTipIcon.Info);
                    }
                    catch { }
                    return;
                }

                KillSwitchManager.EngageAntigravityOnlyLock();
                EnforceAntigravityLaunchBlockIfApplicable();

                r.Level = LeakLevel.LocalIpMode;
                r.StatusTitle = "DIRECT ROUTE // IDE SEALED";
                r.StatusSubtitle = "Tráfico local libre · Antigravity IDE sellado (0 B)";
                return;
            }

            bool recoveringFromIncident = KillSwitchManager.IsLocked || _isEmergencyAlertActive ||
                                          !_hadVerifiedUsaSession || IsInStartupGracePeriod() ||
                                          IsInWifiReconnectGracePeriod() || _isOfflineNoInternet;
            bool tunnelOk = !_config.RequireVpnTunnelAdapter ||
                            (recoveringFromIncident ? tunnelEstablishedAndStable : tunnelUp);
            bool isCompletelySafeUsa =
                r.Ipv4.Reachable &&
                r.IsUsaCompliant &&
                (!_config.RequireUsaIp || string.Equals(r.Ipv4.CountryCode, "US", StringComparison.OrdinalIgnoreCase)) &&
                r.Stun.MatchesIpv4 &&
                tunnelOk &&
                r.Level != LeakLevel.Leak;

            if (!isCompletelySafeUsa && recoveringFromIncident && _config.RequireVpnTunnelAdapter && tunnelUp && !tunnelEstablishedAndStable)
            {
                r.Level = LeakLevel.Leak;
                r.StatusTitle = KillSwitchManager.IsLocked ? "WFP LOCKED // VERIFYING TUNNEL" : "HANDSHAKE // VERIFYING TUNNEL";
                r.StatusSubtitle = "Esperando estabilidad de " + tunName + " antes de liberar reglas WFP...";
                return;
            }

            bool ipChangedFromPrevSafe =
                !string.IsNullOrEmpty(prevSafeIp) &&
                r.Ipv4.Reachable &&
                !string.Equals(prevSafeIp, r.Ipv4.Ip, StringComparison.OrdinalIgnoreCase);

            if (!isCompletelySafeUsa && IsInStartupGracePeriod())
            {
                int rem = Math.Max(1, (int)Math.Ceiling((_startupGraceUntilUtc - DateTime.UtcNow).TotalSeconds));
                KillSwitchManager.EngageAntigravityOnlyLock();
                EnforceAntigravityLaunchBlockIfApplicable();
                r.Level = LeakLevel.Warning;
                r.StatusTitle = "BOOT GRACE // WAITING FOR VPN";
                r.StatusSubtitle = "Esperando arranque de Proton VPN (" + rem + "s) · Antigravity sellado";
                return;
            }

            if (!isCompletelySafeUsa && IsInWifiReconnectGracePeriod())
            {
                int rem = Math.Max(1, (int)Math.Ceiling((_wifiReconnectGraceUntilUtc - DateTime.UtcNow).TotalSeconds));
                KillSwitchManager.EngageAntigravityOnlyLock();
                EnforceAntigravityLaunchBlockIfApplicable();
                r.Level = LeakLevel.Warning;
                r.StatusTitle = "WI-FI RECONNECTED // SYNCING VPN";
                r.StatusSubtitle = "Wi-Fi restaurado · esperando túnel Proton VPN (" + rem + "s)";
                return;
            }

            if (!isCompletelySafeUsa && !r.Ipv4.Reachable && !KillSwitchManager.IsLocked)
            {
                string phys;
                bool physUp = LeakScanner.HasPhysicalInternetAdapter(out phys);
                EnterOfflineNoInternetState(physUp
                    ? "Sin salida a internet en la red · Antigravity sellado"
                    : "Sin conexión Wi-Fi/red física · Esperando internet (Antigravity sellado)");
                return;
            }

            if (!isCompletelySafeUsa)
            {
                string reason;
                string shownIp = r.Ipv4.Reachable ? r.Ipv4.Ip : "SIN TÚNEL ACTIVO";
                string shownCountry = r.Ipv4.Reachable
                    ? (r.Ipv4.CountryName + " [" + r.Ipv4.CountryCode + "]")
                    : "DESCONECTADO";
                string shownProv = r.Ipv4.Reachable ? r.Ipv4.ProviderSummary : "Sin VPN";

                if (!r.IsUsaCompliant)
                {
                    reason = r.NonUsaReason;
                    if (!string.IsNullOrEmpty(r.DetectedForeignIp)) shownIp = r.DetectedForeignIp;
                    if (!string.IsNullOrEmpty(r.DetectedForeignCountry)) shownCountry = r.DetectedForeignCountry;
                    if (!string.IsNullOrEmpty(r.DetectedForeignProvider)) shownProv = r.DetectedForeignProvider;
                }
                else if (!tunnelOk)
                {
                    reason = "Interfaz ProTUN inactiva — Tráfico sellado (o cambia a perfil DIRECT IP).";
                }
                else if (!r.Ipv4.Reachable)
                {
                    if (!_hadVerifiedUsaSession && !KillSwitchManager.IsLocked)
                        return;
                    reason = "Sin alcance tras sesión VPN — Manteniendo sello preventivo WFP.";
                }
                else
                {
                    reason = r.StatusSubtitle;
                }

                TripEmergencyLockdown(reason, shownIp, shownCountry, shownProv);
                return;
            }

            _hadVerifiedUsaSession = true;
            _manualOverrideActive = false;
            _lastVerifiedSafeUsaIp = r.Ipv4.Ip;
            if (_stableUsaProtectedSinceUtc == DateTime.MinValue)
                _stableUsaProtectedSinceUtc = DateTime.UtcNow;
            KillSwitchManager.ReleaseAntigravityOnlyLock();

            r.StatusTitle = "TUNNEL VERIFIED // US EGRESS";
            r.StatusSubtitle = (!string.IsNullOrEmpty(tunName) ? (tunName + " · ") : "") +
                               "IPv4 US, RFC 5389 STUN y " + r.DnsServers.Count + " DNS consistentes";

            if (KillSwitchManager.IsLocked || _isEmergencyAlertActive)
            {
                if (_config.AutoUnlockWhenSafeUsa || !KillSwitchManager.IsLocked)
                {
                    if (_sirenAutoStopTimer != null) _sirenAutoStopTimer.Stop();
                    EmergencySiren.StopSiren();
                    KillSwitchManager.ReleaseLockdown();
                    _isEmergencyAlertActive = false;
                    if (_alertForm != null && _alertForm.Visible)
                        _alertForm.DismissAlert();

                    ApplyWindows11RoundedCorners(UiTheme.BorderSubtle);
                    UpdateDesktopAnchorMode();

                    string msg = ipChangedFromPrevSafe
                        ? ("Nueva IP US verificada (" + MaskIp(r.Ipv4.Ip) + ") — Red liberada")
                        : ("Túnel US restaurado (" + MaskIp(r.Ipv4.Ip) + ") — Antigravity libre");
                    ShowToast(msg);

                    try
                    {
                        _trayIcon.ShowBalloonTip(
                            4000,
                            "Túnel EE.UU. Verificado — Tráfico Restaurado",
                            "Interfaz " + tunName + " verificada en EE.UU. (" + r.Ipv4.Ip + ") sin fugas.",
                            ToolTipIcon.Info);
                    }
                    catch { }
                }
                else
                {
                    EmergencySiren.StopSiren();
                    if (_alertForm != null && _alertForm.Visible)
                    {
                        _alertForm.UpdateLiveStatus(
                            r.Ipv4.Ip,
                            r.Ipv4.CountryName + " [US]",
                            r.Ipv4.ProviderSummary,
                            "RUTA US 100% VERIFICADA — Pulsa 'FORZAR SALIDA' para liberar");
                    }
                }
            }
            else if (ipChangedFromPrevSafe)
            {
                ShowToast("Cambio de nodo US verificado: " + MaskIp(r.Ipv4.Ip));
            }
        }

        private void TriggerSimulatedEmergency()
        {
            if (_config.AlertSoundEnabled)
            {
                EmergencySiren.StartSiren();
                if (_sirenAutoStopTimer != null)
                {
                    _sirenAutoStopTimer.Stop();
                    _sirenAutoStopTimer.Start();
                }
            }

            _alertForm.ShowAlert(
                "Simulación de caída de túnel: filtro WFP Fail-Closed + sirena PCM armónica.",
                "203.0.113.88 (RFC-5737 TEST)",
                "Colombia [CO] (Fuera de US)",
                "ISP Residencial (Sellado a 0 B)",
                "Simulacro activo — Tu sesión real Proton VPN continúa intacta",
                true);
        }

        private void RelaunchAsAdministrator()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    Arguments = "--force-elevated",
                    Verb = "runas",
                    UseShellExecute = true
                };
                Process.Start(psi);
                ExitApp();
            }
            catch
            {
                ShowToast("Elevación UAC cancelada");
            }
        }

        private void UpdateTrayTooltip()
        {
            try
            {
                bool isLocked = KillSwitchManager.IsLocked;
                string prefix = isLocked
                    ? "[WFP:LOCKED] "
                    : (_config.Mode == ProtectionMode.LocalIpBlockAntigravity ? "[DIRECT / IDE:0B] " : "[US TUNNEL] ");
                string ipShown = _config.PrivacyMask ? MaskIp(_report.Ipv4.Ip) : _report.Ipv4.Ip;
                if (string.IsNullOrEmpty(ipShown)) ipShown = "NO-LINK";
                string cc = !string.IsNullOrEmpty(_report.Ipv4.CountryCode) ? ("[" + _report.Ipv4.CountryCode + "] ") : "";
                string text = "NETGUARD " + prefix + cc + ipShown;
                if (text.Length > 63) text = text.Substring(0, 63);
                _trayIcon.Text = text;
            }
            catch { }
        }

        private float S(float v)
        {
            return v * _scale;
        }

        private int ComputeLogicalHeight()
        {
            if (_config.CompactMode)
            {
                // Header (36) + Switcher (30) + Gap (7) + Compact Card (48) + Pad (8) + Footer (22)
                return 151;
            }
            int visibleDnsRows = Math.Max(1, Math.Min(6, _report.DnsServers.Count));
            bool hasExtraDns = _report.DnsServers.Count > 6;
            // Header(36) + Switch(30) + Gap(8) + Status(54) + Gap(8) + IPv4(88) + Gap(8) + Matrix(96) + Gap(8) + DNS(32 + rows*36 + extra) + Pad(10) + Footer(22)
            return 36 + 30 + 8 + 54 + 8 + 88 + 8 + 96 + 8 + 34 + (visibleDnsRows * 36) + (hasExtraDns ? 20 : 0) + 10 + 22;
        }

        private void RecalculateWidgetSize()
        {
            int width = S(396);
            int height = S(ComputeLogicalHeight());

            if (this.Width != width || this.Height != height)
            {
                this.Size = new Size(width, height);
            }
        }

        private void OpenProtectedAppsSelector()
        {
            using (ProtectedAppsForm dlg = new ProtectedAppsForm(_config.ProtectedApps, updated =>
            {
                _config.ProtectedApps = updated ?? new List<ProtectedAppEntry>();
                _config.HasInitializedProtectedApps = true;
                _config.Save();
                KillSwitchManager.SetConfiguredProtectedApps(_config.ProtectedApps);

                if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity ||
                    _isOfflineNoInternet ||
                    IsInStartupGracePeriod() ||
                    IsInWifiReconnectGracePeriod())
                {
                    KillSwitchManager.EngageAntigravityOnlyLock();
                    EnforceAntigravityLaunchBlockIfApplicable();
                }

                ShowToast("Apps protegidas actualizadas (" + KillSwitchManager.EnabledProtectedAppsCount + " activas)");
                this.Invalidate();
            }))
            {
                dlg.ShowDialog(this);
            }
        }

        private void ToggleCompactMode()
        {
            _config.CompactMode = !_config.CompactMode;
            _config.Save();
            RecalculateWidgetSize();
            this.Invalidate();
        }

        private void ToggleTopMost()
        {
            _config.TopMost = !_config.TopMost;
            _config.Save();
            UpdateDesktopAnchorMode();
            if (!_config.TopMost && !_isEmergencyAlertActive && !KillSwitchManager.IsLocked)
            {
                SendBehindWorkWindows();
            }
            ShowToast(_config.TopMost ? "Fijado encima de ventanas" : "Detrás de tus ventanas de trabajo");
            this.Invalidate();
        }

        private void TogglePrivacyMask()
        {
            _config.PrivacyMask = !_config.PrivacyMask;
            _config.Save();
            UpdateTrayTooltip();
            this.Invalidate();
        }

        private void ShowToast(string msg)
        {
            _toastText = msg;
            if (_toastTimer == null) return;
            _toastTimer.Stop();
            _toastTimer.Start();
            this.Invalidate();
        }

        private string MaskIp(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return "";
            if (!_config.PrivacyMask) return ip;

            if (ip.Contains("."))
            {
                string[] parts = ip.Split('.');
                if (parts.Length == 4)
                    return parts[0] + "." + parts[1] + ".•••.•••";
            }
            if (ip.Contains(":"))
            {
                int idx = ip.IndexOf(':');
                return ip.Substring(0, Math.Min(ip.Length, idx + 3)) + "••••:••••";
            }
            return "•••.•••.•••.•••";
        }

        // =====================================================================
        // AUTOMATED VERIFICATION OF ALERT CONSOLE BUTTONS (no firewall changes)
        // =====================================================================
        private bool _suppressScansForTest = false;

        public System.Collections.Generic.List<string> RunAlertButtonSelfTest()
        {
            var log = new System.Collections.Generic.List<string>();
            Action<string, bool, string> rec = (n, ok, d) => log.Add((ok ? "[PASS] " : "[FAIL] ") + n + " -> " + d);

            _suppressScansForTest = true;
            _config.KillSwitchEnabled = false;          // in-memory only: never touches WFP
            _config.AlertSoundEnabled = false;
            _config.AlertPopupEnabled = false;
            _config.Mode = ProtectionMode.FullVpnKillSwitch;

            // A) Simulated incident -> FORZAR SALIDA
            _hadVerifiedUsaSession = true;
            _isEmergencyAlertActive = true;
            _incidentLatchActive = true;
            HandleManualUnlockClick(false, true);
            rec("A1. FORZAR SALIDA libera el incidente", !_isEmergencyAlertActive && _manualOverrideActive,
                "AlertActive=" + _isEmergencyAlertActive + ", Override=" + _manualOverrideActive);

            // B) Watchdog / NetworkChange / heartbeat try to re-seal right after
            TripEmergencyLockdown("watchdog test", "TÚNEL CAÍDO", "EGRESO SELLADO", "test");
            TripEmergencyLockdown("heartbeat test", "SIN RESPUESTA", "VERIFICANDO", "test");
            rec("A2. No se re-bloquea al instante tras FORZAR SALIDA", !_isEmergencyAlertActive,
                "AlertActive=" + _isEmergencyAlertActive + ", Status=" + _report.StatusTitle);

            // C) Panic lock re-arms protection and clears override
            _manualPanicLock = true; _manualOverrideActive = false; _isEmergencyAlertActive = true;
            HandleManualUnlockClick(false, true);
            rec("A3. Liberar bloqueo manual no deja override residual", !_manualOverrideActive && !_manualPanicLock,
                "Override=" + _manualOverrideActive + ", Panic=" + _manualPanicLock);

            // D) AUDITAR AHORA under a simulated lock, with the real network
            _isEmergencyAlertActive = true;
            _manualOverrideActive = false;
            Stopwatch sw = Stopwatch.StartNew();
            var prevCtx = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                var auditTask = RunManualAlertAuditAsync();
                if (!auditTask.Wait(15000))
                {
                    rec("A4. AUDITAR AHORA timeout (>15s)", false, "Timeout esperando respuesta de red");
                }
                else
                {
                    sw.Stop();
                    string tn;
                    bool tunUp = LeakScanner.IsLocalVpnTunnelActive(out tn);
                    bool expectRelease = tunUp || !_config.RequireVpnTunnelAdapter;
                    bool auditOk = expectRelease
                        ? (!_isEmergencyAlertActive && _report.Level == LeakLevel.Safe)
                        : _isEmergencyAlertActive;
                    rec("A4. AUDITAR AHORA verifica y actúa (" + (expectRelease ? "túnel US -> libera" : "sin túnel -> mantiene") + ")", auditOk,
                        sw.ElapsedMilliseconds + " ms, Tunnel=" + tn + ", IP=" + _report.Ipv4.Ip + " [" + _report.Ipv4.CountryCode + "], AlertActive=" + _isEmergencyAlertActive);
                }
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prevCtx);
                sw.Stop();
            }

            // E) After a verified US release, protection is armed again (override cleared)
            rec("A5. Protección rearmada tras verificación US", !_manualOverrideActive, "Override=" + _manualOverrideActive);

            _suppressScansForTest = false;
            return log;
        }

        // =====================================================================
        // REAL OFFSCREEN PIXEL RENDERER FOR GITHUB SHOWCASE SCREENSHOTS
        // =====================================================================
        public Bitmap RenderShowcaseBitmap(
            float renderScale,
            ProtectionMode mode,
            ScanReport mockReport,
            bool mockLocked,
            int mockBlockedCount,
            bool mockTunnelUp,
            string mockTunnelName,
            long mockRx,
            long mockTx)
        {
            _scale = renderScale;
            _previewOverride = true;
            _previewIsAdmin = true;
            _previewIsLocked = mockLocked;
            _previewBlockedCount = mockBlockedCount;
            _previewTunnelUp = mockTunnelUp;
            _previewTunnelName = mockTunnelName;
            _previewRxBytes = mockRx;
            _previewTxBytes = mockTx;

            _config.Mode = mode;
            _config.CompactMode = false;
            _config.PrivacyMask = false;
            _config.KillSwitchEnabled = true;
            _report = mockReport;
            _isEmergencyAlertActive = mockLocked;

            int w = S(396);
            int h = S(ComputeLogicalHeight());
            Bitmap bmp = new Bitmap(w, h);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                PaintWidgetSurface(g, w, h);
            }

            _previewOverride = false;
            return bmp;
        }

        // =====================================================================
        // PRECISION SYSTEMS-ENGINEERING GDI+ RENDERING PIPELINE
        // =====================================================================
        protected override void OnPaint(PaintEventArgs e)
        {
            PaintWidgetSurface(e.Graphics, this.Width, this.Height);
        }

        private void PaintWidgetSurface(Graphics g, int width, int height)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            _hitRegions.Clear();

            bool isLocked = _previewOverride ? _previewIsLocked : KillSwitchManager.IsLocked;
            bool lockedOrAlert = (_isEmergencyAlertActive || isLocked) &&
                                 _config.Mode == ProtectionMode.FullVpnKillSwitch;

            Color bgCol = lockedOrAlert ? UiTheme.ChassisAlertBg : UiTheme.ChassisBg;
            Color outerBorder = lockedOrAlert
                ? UiTheme.SignalCrimson
                : (_config.Mode == ProtectionMode.LocalIpBlockAntigravity ? Color.FromArgb(14, 116, 144) : UiTheme.BorderSubtle);

            using (SolidBrush bgBrush = new SolidBrush(bgCol))
            {
                g.FillRectangle(bgBrush, 0, 0, width, height);
            }

            int pad = S(11);
            int contentW = width - pad * 2;

            DrawHeaderBar(g, width, pad);
            int nextY = DrawModeSwitcherBar(g, pad, S(38), contentW) + S(8);

            if (_config.CompactMode)
            {
                DrawCompactBody(g, pad, nextY, contentW);
            }
            else
            {
                int y = nextY;
                y = DrawVerdictModule(g, pad, y, contentW) + S(8);
                y = DrawIpv4Module(g, pad, y, contentW) + S(8);
                y = DrawProtocolMatrixModule(g, pad, y, contentW) + S(8);
                DrawDnsResolversModule(g, pad, y, contentW);
            }

            DrawFooterTelemetryBar(g, width, height);

            // Outer Precision Anodized Frame
            using (Pen borderPen = new Pen(outerBorder, lockedOrAlert ? 1.6f : 1f))
            {
                g.DrawRectangle(borderPen, 0, 0, width - 1, height - 1);
            }

            if (!string.IsNullOrEmpty(_toastText))
            {
                DrawToast(g, width, height);
            }
        }

        private void DrawHeaderBar(Graphics g, int width, int pad)
        {
            int hdrH = S(34);
            using (SolidBrush well = new SolidBrush(UiTheme.HeaderWellBg))
            using (Pen div = new Pen(UiTheme.DividerLine, 1f))
            {
                g.FillRectangle(well, 0, 0, width, hdrH);
                g.DrawLine(div, 0, hdrH, width, hdrH);
            }

            bool isLocked = _previewOverride ? _previewIsLocked : KillSwitchManager.IsLocked;
            bool isAdmin = _previewOverride ? _previewIsAdmin : KillSwitchManager.IsAdministrator();
            Color statusCol = isLocked ? UiTheme.SignalCrimson : GetLevelColor(_report.Level);

            // Vector Shield Brand Mark
            VectorIcon brandIcon = isLocked
                ? VectorIcon.ShieldAlert
                : (_config.Mode == ProtectionMode.LocalIpBlockAntigravity ? VectorIcon.ShieldLock : VectorIcon.ShieldCheck);
            UiTheme.DrawVectorIcon(g, brandIcon, new RectangleF(pad, S(8), S(17), S(17)), statusCol, 1.55f * _scale);

            using (Font brandFont = UiTheme.UiFont(8.2f, FontStyle.Bold))
            using (SolidBrush brandBrush = new SolidBrush(UiTheme.TextHero))
            {
                g.DrawString("NETGUARD", brandFont, brandBrush, pad + S(20), S(9));
            }

            // WFP Kernel / Privilege Micro-Tag
            Rectangle ksPill = new Rectangle(pad + S(86), S(8), S(72), S(17));
            Color pillCol;
            string pillText;
            string pillTip;

            if (!isAdmin)
            {
                pillCol = UiTheme.SignalAmber;
                pillText = "UAC:REQ";
                pillTip = "Haz clic para elevar permisos UAC y armar el filtro WFP";
            }
            else if (isLocked)
            {
                pillCol = UiTheme.SignalCrimson;
                pillText = "WFP:LOCK";
                int cnt = _previewOverride ? _previewBlockedCount : KillSwitchManager.BlockedAppsCount;
                pillTip = cnt + " procesos bloqueados por Windows Filtering Platform";
            }
            else if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
            {
                pillCol = UiTheme.SignalCyan;
                pillText = "APP:0B";
                pillTip = "Apps protegidas selladas en Firewall (0 B) y Process Guard · Clic para configurar";
            }
            else if (_config.KillSwitchEnabled)
            {
                pillCol = UiTheme.SignalEmerald;
                pillText = "WFP:ARMED";
                pillTip = "Filtro WFP Fail-Closed armado sobre túnel US";
            }
            else
            {
                pillCol = UiTheme.TextMuted;
                pillText = "WFP:OFF";
                pillTip = "Kill Switch desactivado (Clic para armar)";
            }

            UiTheme.DrawTechTag(g, ksPill, pillText, pillCol, isLocked);
            _hitRegions.Add(new HitAction
            {
                Rect = ksPill,
                Id = !isAdmin ? "btn_elevate" : "btn_ks_badge",
                Tooltip = pillTip
            });

            // 7 Geometric Vector Toolbar Buttons (Zero Emojis!)
            int btnSize = S(21);
            int gap = S(2);
            int bx = width - pad - btnSize;
            int by = S(6);

            DrawVectorToolbarButton(g, new Rectangle(bx, by, btnSize, btnSize), "btn_minimize", VectorIcon.Minimize, "Minimizar a 2º plano (sigue activo en el escudo junto al reloj)", false, false);
            bx -= (btnSize + gap);
            DrawVectorToolbarButton(g, new Rectangle(bx, by, btnSize, btnSize), "btn_menu", VectorIcon.Sliders, "Opciones técnicas, perfiles y prueba de alarma", false, false);
            bx -= (btnSize + gap);
            DrawVectorToolbarButton(g, new Rectangle(bx, by, btnSize, btnSize), "btn_apps", VectorIcon.TerminalLock, "Elegir aplicaciones protegidas (" + KillSwitchManager.EnabledProtectedAppsCount + " activas)", _config.Mode == ProtectionMode.LocalIpBlockAntigravity, false);
            bx -= (btnSize + gap);
            DrawVectorToolbarButton(g, new Rectangle(bx, by, btnSize, btnSize), "btn_compact", _config.CompactMode ? VectorIcon.ChevronDown : VectorIcon.ChevronUp, _config.CompactMode ? "Expandir matriz completa" : "Contraer a Mini-HUD", _config.CompactMode, false);
            bx -= (btnSize + gap);
            DrawVectorToolbarButton(g, new Rectangle(bx, by, btnSize, btnSize), "btn_pin", VectorIcon.Pin, _config.TopMost ? "TopMost ACTIVO (Clic para enviar detrás de tus ventanas)" : "Detrás de ventanas de trabajo (Clic para fijar encima)", _config.TopMost, false);
            bx -= (btnSize + gap);
            DrawVectorToolbarButton(g, new Rectangle(bx, by, btnSize, btnSize), "btn_panic", isLocked ? VectorIcon.Unlock : VectorIcon.Lock, isLocked ? "Liberar bloqueo WFP" : "Activar bloqueo WFP manual (Lockdown)", isLocked, isLocked);
            bx -= (btnSize + gap);
            DrawVectorToolbarButton(g, new Rectangle(bx, by, btnSize, btnSize), "btn_privacy", _config.PrivacyMask ? VectorIcon.EyeOff : VectorIcon.Eye, _config.PrivacyMask ? "Mostrar direcciones IP completas" : "Enmascarar octetos IP", _config.PrivacyMask, false);
            bx -= (btnSize + gap);
            DrawVectorToolbarButton(g, new Rectangle(bx, by, btnSize, btnSize), "btn_refresh", VectorIcon.Refresh, "Ejecutar auditoría completa ahora", _isScanning, false);
        }

        private void DrawVectorToolbarButton(Graphics g, Rectangle rect, string id, VectorIcon icon, string tooltip, bool active, bool dangerActive)
        {
            bool hovered = (_hoveredId == id);
            if (hovered || active)
            {
                Color bg = dangerActive
                    ? Color.FromArgb(135, 18, 42)
                    : (active ? Color.FromArgb(20, 42, 58) : UiTheme.PanelHoverTop);
                Color border = dangerActive
                    ? UiTheme.SignalCrimson
                    : (active ? Color.FromArgb(90, UiTheme.SignalCyan) : UiTheme.BorderStrong);

                using (GraphicsPath path = UiTheme.RoundedRect(rect, S(4)))
                using (SolidBrush b = new SolidBrush(bg))
                using (Pen p = new Pen(border, 1f))
                {
                    g.FillPath(b, path);
                    g.DrawPath(p, path);
                }
            }

            Color fg = dangerActive
                ? Color.White
                : (active ? UiTheme.SignalCyan : (hovered ? UiTheme.TextHero : UiTheme.TextSecondary));

            float pad = S(3);
            RectangleF iconBox = new RectangleF(rect.X + pad, rect.Y + pad, rect.Width - pad * 2f, rect.Height - pad * 2f);
            UiTheme.DrawVectorIcon(g, icon, iconBox, fg, 1.4f * _scale);

            _hitRegions.Add(new HitAction { Rect = rect, Id = id, Tooltip = tooltip });
        }

        private int DrawModeSwitcherBar(Graphics g, int x, int y, int w)
        {
            int h = S(28);
            Rectangle track = new Rectangle(x, y, w, h);
            using (GraphicsPath cp = UiTheme.RoundedRect(track, S(5)))
            using (SolidBrush cb = new SolidBrush(UiTheme.RecessedWell))
            using (Pen cpen = new Pen(UiTheme.BorderSubtle, 1f))
            {
                g.FillPath(cb, cp);
                g.DrawPath(cpen, cp);
            }

            int halfW = (w - S(6)) / 2;
            Rectangle leftSeg = new Rectangle(x + S(2), y + S(2), halfW, h - S(4));
            Rectangle rightSeg = new Rectangle(x + S(4) + halfW, y + S(2), w - halfW - S(6), h - S(4));

            bool isVpnMode = (_config.Mode == ProtectionMode.FullVpnKillSwitch);
            bool isLocked = _previewOverride ? _previewIsLocked : KillSwitchManager.IsLocked;

            DrawModeSegment(
                g,
                leftSeg,
                VectorIcon.ShieldCheck,
                "US TUNNEL [WFP]",
                isVpnMode,
                _hoveredId == "mode_vpn",
                isLocked ? UiTheme.SignalCrimson : UiTheme.SignalEmerald);

            DrawModeSegment(
                g,
                rightSeg,
                VectorIcon.TerminalLock,
                "DIRECT IP [APP-GUARD]",
                !isVpnMode,
                _hoveredId == "mode_local",
                UiTheme.SignalCyan);

            _hitRegions.Add(new HitAction
            {
                Rect = leftSeg,
                Id = "mode_vpn",
                Tooltip = "Perfil US TUNNEL: Exige túnel verificado en EE.UU. · Apps libres · Kill Switch Fail-Closed activo"
            });

            _hitRegions.Add(new HitAction
            {
                Rect = rightSeg,
                Id = "mode_local",
                Tooltip = "Perfil DIRECT IP: Navegación normal con tu IP local · Sella tus Apps Protegidas (Firewall 0 B + cierre automático)"
            });

            return y + h;
        }

        private void DrawModeSegment(Graphics g, Rectangle seg, VectorIcon icon, string label, bool active, bool hovered, Color ledColor)
        {
            if (active)
            {
                using (GraphicsPath p = UiTheme.RoundedRect(seg, S(4)))
                using (LinearGradientBrush b = new LinearGradientBrush(seg, UiTheme.PanelHoverTop, UiTheme.PanelBottom, LinearGradientMode.Vertical))
                using (Pen border = new Pen(Color.FromArgb(110, ledColor), 1f))
                {
                    g.FillPath(b, p);
                    g.DrawPath(border, p);

                    // Precision 2px bottom LED indicator bar inside active tab
                    Region prevClip = g.Clip;
                    g.SetClip(p, CombineMode.Intersect);
                    using (SolidBrush ledBar = new SolidBrush(ledColor))
                    {
                        g.FillRectangle(ledBar, seg.X + S(10), seg.Bottom - S(2), seg.Width - S(20), S(2));
                    }
                    g.Clip = prevClip;
                }
            }
            else if (hovered)
            {
                using (GraphicsPath p = UiTheme.RoundedRect(seg, S(4)))
                using (SolidBrush b = new SolidBrush(UiTheme.PanelTop))
                {
                    g.FillPath(b, p);
                }
            }

            Color fg = active ? UiTheme.TextHero : (hovered ? UiTheme.TextPrimary : UiTheme.TextMuted);
            Color icCol = active ? ledColor : fg;

            using (Font f = UiTheme.MonoFont(7.2f, active ? FontStyle.Bold : FontStyle.Regular))
            using (SolidBrush fb = new SolidBrush(fg))
            {
                SizeF sz = g.MeasureString(label, f);
                float icS = S(12);
                float totalW = icS + S(5) + sz.Width;
                float sx = seg.X + (seg.Width - totalW) / 2f;
                float iy = seg.Y + (seg.Height - icS) / 2f - (active ? 0.5f : 0f);

                UiTheme.DrawVectorIcon(g, icon, new RectangleF(sx, iy, icS, icS), icCol, 1.4f * _scale);
                g.DrawString(label, f, fb, sx + icS + S(4), seg.Y + (seg.Height - sz.Height) / 2f);
            }
        }

        private void DrawCompactBody(Graphics g, int x, int y, int w)
        {
            int h = S(48);
            Rectangle card = new Rectangle(x, y, w, h);
            bool isLocked = _previewOverride ? _previewIsLocked : KillSwitchManager.IsLocked;
            Color accent = isLocked ? UiTheme.SignalCrimson : GetLevelColor(_report.Level);

            UiTheme.DrawModuleCard(g, card, S(6), false, accent, isLocked);
            UiTheme.DrawStatusLed(g, x + S(14), y + S(16), S(3.2f), accent, true);

            string cc = !string.IsNullOrEmpty(_report.Ipv4.CountryCode) ? ("[" + _report.Ipv4.CountryCode + "] ") : "";
            int cnt = _previewOverride ? _previewBlockedCount : KillSwitchManager.BlockedAppsCount;
            string ipText = isLocked
                ? ("WFP LOCKDOWN · " + cnt + " PROCS SEALED")
                : (_report.Ipv4.Reachable ? (cc + MaskIp(_report.Ipv4.Ip)) : (_isScanning ? "AUDITING..." : "NO EGRESS"));

            using (Font ipFont = UiTheme.MonoFont(9.8f, FontStyle.Bold))
            using (SolidBrush ipBrush = new SolidBrush(UiTheme.TextHero))
            {
                g.DrawString(ipText, ipFont, ipBrush, x + S(24), y + S(6));
            }

            using (Font subFont = UiTheme.UiFont(7.5f, FontStyle.Regular))
            using (SolidBrush subBrush = new SolidBrush(accent))
            {
                g.DrawString(TruncateToFit(g, _report.StatusTitle, subFont, w - S(34)), subFont, subBrush, x + S(24), y + S(26));
            }
        }

        private int DrawVerdictModule(Graphics g, int x, int y, int w)
        {
            int h = S(54);
            Rectangle rect = new Rectangle(x, y, w, h);
            bool locked = _previewOverride ? _previewIsLocked : KillSwitchManager.IsLocked;
            Color accent = locked ? UiTheme.SignalCrimson : GetLevelColor(_report.Level);

            UiTheme.DrawModuleCard(g, rect, S(6), false, accent, locked);

            // Left Vector Instrument Emblem inside Circular Recessed Ring
            Rectangle ring = new Rectangle(x + S(13), y + S(13), S(28), S(28));
            using (SolidBrush rb = new SolidBrush(Color.FromArgb(26, accent)))
            using (Pen rp = new Pen(Color.FromArgb(85, accent), 1f))
            {
                g.FillEllipse(rb, ring);
                g.DrawEllipse(rp, ring);
            }

            VectorIcon vIcon = locked ? VectorIcon.Lock
                             : _report.Level == LeakLevel.LocalIpMode ? VectorIcon.TerminalLock
                             : _report.Level == LeakLevel.Safe ? VectorIcon.ShieldCheck
                             : _report.Level == LeakLevel.Checking ? VectorIcon.Refresh
                             : VectorIcon.ShieldAlert;

            UiTheme.DrawVectorIcon(g, vIcon, new RectangleF(ring.X + S(5), ring.Y + S(5), ring.Width - S(10), ring.Height - S(10)), accent, 1.55f * _scale);

            int cnt = _previewOverride ? _previewBlockedCount : KillSwitchManager.BlockedAppsCount;
            string title = locked
                ? ("FAIL-CLOSED // WFP LOCKDOWN [" + cnt + "]")
                : _report.StatusTitle;

            using (Font titleFont = UiTheme.MonoFont(8.4f, FontStyle.Bold))
            using (SolidBrush titleBrush = new SolidBrush(accent))
            {
                g.DrawString(TruncateToFit(g, title, titleFont, w - S(58)), titleFont, titleBrush, x + S(49), y + S(9));
            }

            string subTxt = locked
                ? (EmergencySiren.IsPlaying ? "Sirena PCM activa · Clic para abrir consola WFP / silenciar" : "Salida bloqueada · Esperando handshake US estable en Proton VPN")
                : _report.StatusSubtitle;

            using (Font subFont = UiTheme.UiFont(7.6f, FontStyle.Regular))
            using (SolidBrush subBrush = new SolidBrush(UiTheme.TextPrimary))
            {
                g.DrawString(TruncateToFit(g, subTxt, subFont, w - S(58)), subFont, subBrush, x + S(49), y + S(29));
            }

            if (locked)
            {
                _hitRegions.Add(new HitAction
                {
                    Rect = rect,
                    Id = "btn_show_lock_panel",
                    Tooltip = "Abrir consola de control Fail-Closed WFP"
                });
            }

            return y + h;
        }

        private int DrawIpv4Module(Graphics g, int x, int y, int w)
        {
            int h = S(88);
            Rectangle rect = new Rectangle(x, y, w, h);
            bool hovered = (_hoveredId == "copy_ipv4");

            bool isNonUsIpv4 = (_config.Mode == ProtectionMode.FullVpnKillSwitch) &&
                               _config.RequireUsaIp &&
                               _report.Ipv4.Reachable &&
                               !string.Equals(_report.Ipv4.CountryCode, "US", StringComparison.OrdinalIgnoreCase);

            Color? rail = isNonUsIpv4 ? (Color?)UiTheme.SignalCrimson : null;
            UiTheme.DrawModuleCard(g, rect, S(6), hovered, rail, isNonUsIpv4);

            using (Font hdrFont = UiTheme.MonoFont(6.9f, FontStyle.Bold))
            using (SolidBrush hdrBrush = new SolidBrush(UiTheme.TextMuted))
            {
                g.DrawString("EGRESS IPv4 ENDPOINT", hdrFont, hdrBrush, x + S(12), y + S(8));
            }

            int rightCursor = x + w - S(10);
            if (_report.Ipv4.Reachable && hovered)
            {
                RectangleF copyBox = new RectangleF(rightCursor - S(14), y + S(7), S(13), S(13));
                UiTheme.DrawVectorIcon(g, VectorIcon.Copy, copyBox, UiTheme.SignalCyan, 1.3f * _scale);
                rightCursor -= S(19);
            }

            if (_report.Ipv4.IsTor)
            {
                Rectangle torRect = new Rectangle(rightCursor - S(42), y + S(6), S(42), S(16));
                UiTheme.DrawTechTag(g, torRect, "TOR", UiTheme.SignalAmber, false);
                rightCursor -= S(46);
            }

            if (!string.IsNullOrEmpty(_report.Ipv4.CountryCode))
            {
                Color ccCol = isNonUsIpv4
                    ? UiTheme.SignalCrimson
                    : (string.Equals(_report.Ipv4.CountryCode, "US", StringComparison.OrdinalIgnoreCase) ? UiTheme.SignalEmerald : UiTheme.SignalCyan);
                Rectangle ccRect = new Rectangle(rightCursor - S(38), y + S(6), S(38), S(16));
                UiTheme.DrawTechTag(g, ccRect, "ISO:" + _report.Ipv4.CountryCode, ccCol, false);
            }

            string ipText = _report.Ipv4.Reachable
                ? MaskIp(_report.Ipv4.Ip)
                : (_isScanning ? "PROBING..." : "NO ROUTE");

            Color ipCol = !_report.Ipv4.Reachable
                ? UiTheme.TextMuted
                : (isNonUsIpv4 ? UiTheme.SignalCrimson : UiTheme.TextHero);

            using (Font ipFont = UiTheme.MonoFont(13.8f, FontStyle.Bold))
            using (SolidBrush ipBrush = new SolidBrush(ipCol))
            {
                g.DrawString(ipText, ipFont, ipBrush, x + S(11), y + S(23));
            }

            // Structured 2-Row Key-Value Engineering Metadata
            string loc = _report.Ipv4.Reachable ? _report.Ipv4.LocationSummary : "Esperando telemetría de red";
            string isp = _report.Ipv4.Reachable ? _report.Ipv4.ProviderSummary : "—";

            DrawKeyValLine(g, x + S(12), y + S(51), "GEO", loc, UiTheme.TextPrimary, w - S(24));
            DrawKeyValLine(g, x + S(12), y + S(67), "ASN", isp, UiTheme.TextSecondary, w - S(24));

            if (_report.Ipv4.Reachable)
            {
                _hitRegions.Add(new HitAction
                {
                    Rect = rect,
                    Id = "copy_ipv4",
                    CopyValue = _report.Ipv4.Ip,
                    Tooltip = "Clic para copiar endpoint IPv4 (" + _report.Ipv4.Ip + ")"
                });
            }

            return y + h;
        }

        private void DrawKeyValLine(Graphics g, int x, int y, string key, string val, Color valCol, int maxW)
        {
            using (Font kf = UiTheme.MonoFont(6.8f, FontStyle.Bold))
            using (SolidBrush kb = new SolidBrush(UiTheme.TextMuted))
            using (Font vf = UiTheme.UiFont(7.6f, FontStyle.Regular))
            using (SolidBrush vb = new SolidBrush(valCol))
            {
                g.DrawString(key, kf, kb, x, y + 1);
                g.DrawString(TruncateToFit(g, val, vf, maxW - S(34)), vf, vb, x + S(32), y);
            }
        }

        private int DrawProtocolMatrixModule(Graphics g, int x, int y, int w)
        {
            int h = S(96);
            Rectangle rect = new Rectangle(x, y, w, h);
            UiTheme.DrawModuleCard(g, rect, S(6), false, null, false);

            // Row 1: IPv6 Dual-Stack Audit
            Color v6Led;
            string v6Val;
            string v6Tag;

            if (_isScanning && !_report.Stun.Checked && !_previewOverride)
            {
                v6Led = UiTheme.TextMuted;
                v6Val = "Sondeando pila IPv6...";
                v6Tag = "WAIT";
            }
            else if (!_report.Ipv6.Reachable)
            {
                v6Led = UiTheme.SignalEmerald;
                v6Val = "Deshabilitada / Sin ruta externa";
                v6Tag = "NO-LEAK";
            }
            else
            {
                bool okCountry = (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
                    ? true
                    : (!_config.RequireUsaIp
                        ? string.Equals(_report.Ipv4.CountryCode, _report.Ipv6.CountryCode, StringComparison.OrdinalIgnoreCase)
                        : string.Equals(_report.Ipv6.CountryCode, "US", StringComparison.OrdinalIgnoreCase));
                v6Led = okCountry ? UiTheme.SignalCyan : UiTheme.SignalCrimson;
                v6Val = "[" + _report.Ipv6.CountryCode + "] " + MaskIp(_report.Ipv6.Ip);
                v6Tag = okCountry ? "ACTIVE" : "LEAK";
            }

            DrawMatrixRow(g, x, y + S(7), w, "IPv6 STACK", v6Led, v6Val, v6Tag, true);

            using (Pen div = new Pen(UiTheme.DividerLine, 1f))
            {
                g.DrawLine(div, x + S(12), y + S(33), x + w - S(12), y + S(33));
                g.DrawLine(div, x + S(12), y + S(63), x + w - S(12), y + S(63));
            }

            // Row 2: RFC 5389 UDP STUN Audit
            Color stunLed;
            string stunVal;
            string stunTag;

            if (!_report.Stun.Checked && !_previewOverride)
            {
                stunLed = UiTheme.TextMuted;
                stunVal = "Trama UDP 20-B RFC 5389...";
                stunTag = "PROBE";
            }
            else if (string.IsNullOrEmpty(_report.Stun.PublicUdpIp))
            {
                stunLed = UiTheme.SignalEmerald;
                stunVal = "UDP STUN filtrado (0 exposición)";
                stunTag = "SEALED";
            }
            else if (_report.Stun.MatchesIpv4)
            {
                stunLed = UiTheme.SignalEmerald;
                stunVal = MaskIp(_report.Stun.PublicUdpIp) + " == IPv4";
                stunTag = "MATCH";
            }
            else
            {
                stunLed = UiTheme.SignalCrimson;
                stunVal = "MISMATCH " + MaskIp(_report.Stun.PublicUdpIp);
                stunTag = "LEAK";
            }

            DrawMatrixRow(g, x, y + S(37), w, "RFC5389 UDP", stunLed, stunVal, stunTag, true);

            // Row 3: Live Kernel Adapter & Throughput Telemetry (0 network cost!)
            string tunName;
            long rxB, txB;
            bool tunActive;
            if (_previewOverride)
            {
                tunActive = _previewTunnelUp;
                tunName = _previewTunnelName;
                rxB = _previewRxBytes;
                txB = _previewTxBytes;
            }
            else
            {
                tunActive = LeakScanner.IsLocalVpnTunnelActive(out tunName, out rxB, out txB);
            }

            Color nicLed;
            string nicVal;
            string nicTag;

            if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
            {
                nicLed = UiTheme.SignalCyan;
                nicVal = KillSwitchManager.GetProtectedAppsSummary();
                nicTag = "APP:0B";
            }
            else if (tunActive)
            {
                nicLed = UiTheme.SignalEmerald;
                nicVal = tunName + " · RX " + UiTheme.FormatBytes(rxB) + " / TX " + UiTheme.FormatBytes(txB);
                nicTag = "TUN:UP";
            }
            else
            {
                nicLed = UiTheme.SignalCrimson;
                nicVal = "Ninguna interfaz túnel detectada";
                nicTag = "DOWN";
            }

            DrawMatrixRow(g, x, y + S(67), w, "INTERFACE", nicLed, nicVal, nicTag, true);

            return y + h;
        }

        private void DrawMatrixRow(Graphics g, int x, int rowY, int w, string key, Color ledCol, string val, string tag, bool monoVal)
        {
            using (Font kf = UiTheme.MonoFont(6.9f, FontStyle.Bold))
            using (SolidBrush kb = new SolidBrush(UiTheme.TextMuted))
            {
                g.DrawString(key, kf, kb, x + S(12), rowY + S(3));
            }

            UiTheme.DrawStatusLed(g, x + S(91), rowY + S(9), S(2.8f), ledCol, false);

            int tagW = S(52);
            Rectangle tagRect = new Rectangle(x + w - tagW - S(10), rowY + S(1), tagW, S(16));
            UiTheme.DrawTechTag(g, tagRect, tag, ledCol, false);

            int maxValW = tagRect.Left - (x + S(100)) - S(6);
            using (Font vf = monoVal ? UiTheme.MonoFont(7.5f, FontStyle.Regular) : UiTheme.UiFont(7.6f, FontStyle.Regular))
            using (SolidBrush vb = new SolidBrush(UiTheme.TextPrimary))
            {
                g.DrawString(TruncateToFit(g, val, vf, maxValW), vf, vb, x + S(100), rowY + S(2));
            }
        }

        private void DrawDnsResolversModule(Graphics g, int x, int y, int w)
        {
            int visibleRows = Math.Max(1, Math.Min(6, _report.DnsServers.Count));
            bool hasExtra = _report.DnsServers.Count > 6;
            int h = S(34 + visibleRows * 36 + (hasExtra ? 20 : 2));

            Rectangle rect = new Rectangle(x, y, w, h);
            UiTheme.DrawModuleCard(g, rect, S(6), false, null, false);

            string hdr = "RECURSIVE DNS RESOLVERS [" + _report.DnsServers.Count + "]";
            using (Font hdrFont = UiTheme.MonoFont(6.9f, FontStyle.Bold))
            using (SolidBrush hdrBrush = new SolidBrush(UiTheme.TextMuted))
            {
                g.DrawString(hdr, hdrFont, hdrBrush, x + S(12), y + S(8));
            }

            string rightSpec = _report.DnsProbesSent > 0
                ? (_report.DnsProbesSent + " PROBES")
                : (_config.HeartbeatSeconds + "s PULSE");
            using (Font pFont = UiTheme.MonoFont(6.8f, FontStyle.Regular))
            using (SolidBrush pBrush = new SolidBrush(UiTheme.TextMuted))
            {
                SizeF sz = g.MeasureString(rightSpec, pFont);
                g.DrawString(rightSpec, pFont, pBrush, x + w - sz.Width - S(11), y + S(8));
            }

            int ry = y + S(29);
            if (_report.DnsServers.Count == 0)
            {
                string emptyMsg = _isScanning
                    ? "Despachando sondas de entropía DNS..."
                    : "Sin resolutores recursivos externos registrados.";
                using (Font f = UiTheme.UiFont(7.7f, FontStyle.Regular))
                using (SolidBrush b = new SolidBrush(UiTheme.TextMuted))
                {
                    g.DrawString(emptyMsg, f, b, x + S(12), ry + S(7));
                }
                return;
            }

            for (int i = 0; i < Math.Min(6, _report.DnsServers.Count); i++)
            {
                DnsServerEntry dns = _report.DnsServers[i];
                string hitId = "copy_dns_" + i;
                Rectangle rowRect = new Rectangle(x + S(5), ry, w - S(10), S(34));

                if (i > 0)
                {
                    using (Pen div = new Pen(UiTheme.DividerLine, 1f))
                    {
                        g.DrawLine(div, x + S(12), ry, x + w - S(12), ry);
                    }
                }

                if (_hoveredId == hitId)
                {
                    using (GraphicsPath rp = UiTheme.RoundedRect(rowRect, S(4)))
                    using (SolidBrush hb = new SolidBrush(UiTheme.PanelHoverTop))
                    {
                        g.FillPath(hb, rp);
                    }
                }

                bool nonUsDns = (_config.Mode == ProtectionMode.FullVpnKillSwitch) &&
                                _config.RequireUsaIp &&
                                !string.IsNullOrEmpty(dns.CountryCode) &&
                                !string.Equals(dns.CountryCode, "US", StringComparison.OrdinalIgnoreCase);

                Color dotColor = (dns.IsSuspicious && nonUsDns)
                    ? UiTheme.SignalCrimson
                    : (dns.IsSuspicious ? UiTheme.SignalAmber : UiTheme.SignalEmerald);

                UiTheme.DrawStatusLed(g, x + S(15), ry + S(11), S(2.7f), dotColor, false);

                string ipTxt = MaskIp(dns.Ip);
                using (Font ipFont = UiTheme.MonoFont(8.4f, FontStyle.Bold))
                using (SolidBrush ipBrush = new SolidBrush(UiTheme.TextHero))
                {
                    g.DrawString(ipTxt, ipFont, ipBrush, x + S(25), ry + S(2));
                }

                if (!string.IsNullOrEmpty(dns.CountryCode))
                {
                    Rectangle ccRect = new Rectangle(x + w - S(43), ry + S(3), S(32), S(14));
                    Color badgeCol = nonUsDns ? (dns.IsSuspicious ? UiTheme.SignalCrimson : UiTheme.SignalAmber) : UiTheme.SignalEmerald;
                    UiTheme.DrawTechTag(g, ccRect, dns.CountryCode, badgeCol, false);
                }

                string provider = "";
                if (!string.IsNullOrEmpty(dns.Asn)) provider = dns.Asn + " · ";
                provider += !string.IsNullOrEmpty(dns.IspName) ? dns.IspName : "Recursive Resolver";
                if (!string.IsNullOrEmpty(dns.CountryName) && string.IsNullOrEmpty(dns.CountryCode))
                    provider += " · " + dns.CountryName;

                using (Font provFont = UiTheme.UiFont(7.2f, FontStyle.Regular))
                using (SolidBrush provBrush = new SolidBrush(dns.IsSuspicious ? UiTheme.SignalAmber : UiTheme.TextSecondary))
                {
                    g.DrawString(TruncateToFit(g, provider, provFont, w - S(42)), provFont, provBrush, x + S(25), ry + S(18));
                }

                _hitRegions.Add(new HitAction
                {
                    Rect = rowRect,
                    Id = hitId,
                    CopyValue = dns.Ip,
                    Tooltip = "Clic para copiar resolutor DNS (" + dns.Ip + ")"
                });

                ry += S(36);
            }

            if (hasExtra)
            {
                int extra = _report.DnsServers.Count - 6;
                using (Font ef = UiTheme.MonoFont(6.9f, FontStyle.Regular))
                using (SolidBrush eb = new SolidBrush(UiTheme.TextMuted))
                {
                    g.DrawString("+" + extra + " RESOLUTOR(ES) ADICIONAL(ES) EN EL MISMO GRUPO ASN", ef, eb, x + S(14), ry + S(2));
                }
            }
        }

        private void DrawFooterTelemetryBar(Graphics g, int width, int height)
        {
            int fh = S(21);
            int fy = height - fh;

            using (SolidBrush bg = new SolidBrush(UiTheme.RecessedWell))
            using (Pen topLine = new Pen(UiTheme.DividerLine, 1f))
            {
                g.FillRectangle(bg, 0, fy, width, fh);
                g.DrawLine(topLine, 0, fy, width, fy);
            }

            bool isLocked = _previewOverride ? _previewIsLocked : KillSwitchManager.IsLocked;
            string leftStatus = isLocked
                ? "ENGINE: WFP DEFAULT=BLOCK [FAIL-CLOSED]"
                : (_config.Mode == ProtectionMode.LocalIpBlockAntigravity
                    ? "ENGINE: IDE GUARD [500ms + WFP]"
                    : "ENGINE: WFP ARMED · WATCHDOG 1.0s");

            string rightTime = (_isScanning ? "SCANNING" : ("SYNC " + _report.Timestamp.ToString("HH:mm:ss"))) + " · " + VersionTag;

            using (Font f = UiTheme.MonoFont(6.7f, FontStyle.Regular))
            using (SolidBrush lb = new SolidBrush(isLocked ? UiTheme.SignalCrimson : UiTheme.TextMuted))
            using (SolidBrush rb = new SolidBrush(UiTheme.TextMuted))
            {
                g.DrawString(leftStatus, f, lb, S(11), fy + S(4));
                SizeF rsz = g.MeasureString(rightTime, f);
                g.DrawString(rightTime, f, rb, width - rsz.Width - S(11), fy + S(4));
            }
        }

        private void DrawToast(Graphics g, int width, int height)
        {
            using (Font f = UiTheme.MonoFont(7.5f, FontStyle.Bold))
            {
                SizeF sz = g.MeasureString(_toastText, f);
                int tw = Math.Min(width - S(24), (int)sz.Width + S(24));
                int th = S(26);
                Rectangle tr = new Rectangle((width - tw) / 2, height - th - S(28), tw, th);

                using (GraphicsPath p = UiTheme.RoundedRect(tr, S(5)))
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(245, 13, 28, 38)))
                using (Pen border = new Pen(UiTheme.SignalCyan, 1f))
                using (SolidBrush fg = new SolidBrush(UiTheme.TextHero))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillPath(bg, p);
                    g.DrawPath(border, p);
                    g.DrawString(TruncateToFit(g, _toastText, f, tw - S(12)), f, fg, tr, sf);
                }
            }
        }

        private static string TruncateToFit(Graphics g, string text, Font font, float maxWidth)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (g.MeasureString(text, font).Width <= maxWidth) return text;

            string ellipsis = "...";
            int len = text.Length;
            while (len > 4)
            {
                len -= 2;
                string candidate = text.Substring(0, len).TrimEnd() + ellipsis;
                if (g.MeasureString(candidate, font).Width <= maxWidth)
                    return candidate;
            }
            return text;
        }

        private static Color GetLevelColor(LeakLevel lvl)
        {
            switch (lvl)
            {
                case LeakLevel.Safe: return UiTheme.SignalEmerald;
                case LeakLevel.Warning: return UiTheme.SignalAmber;
                case LeakLevel.Leak: return UiTheme.SignalCrimson;
                case LeakLevel.LocalIpMode: return UiTheme.SignalCyan;
                case LeakLevel.Checking: return UiTheme.SignalCyan;
                default: return UiTheme.TextMuted;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string foundId = "";
            string foundTip = "";
            foreach (HitAction ha in _hitRegions)
            {
                if (ha.Rect.Contains(e.Location))
                {
                    foundId = ha.Id;
                    foundTip = ha.Tooltip ?? "";
                    break;
                }
            }

            if (foundId != _hoveredId)
            {
                _hoveredId = foundId;
                this.Cursor = string.IsNullOrEmpty(foundId) ? Cursors.SizeAll : Cursors.Hand;
                this.Invalidate();
            }

            if (foundTip != _lastTooltipText)
            {
                _lastTooltipText = foundTip;
                _toolTip.SetToolTip(this, foundTip);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!string.IsNullOrEmpty(_hoveredId))
            {
                _hoveredId = "";
                this.Cursor = Cursors.Default;
                this.Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);

            if (e.Button == MouseButtons.Right)
            {
                _contextMenu.Show(this, e.Location);
                return;
            }

            if (e.Button == MouseButtons.Left)
            {
                foreach (HitAction ha in _hitRegions)
                {
                    if (ha.Rect.Contains(e.Location))
                    {
                        HandleHitClick(ha, e.Location);
                        return;
                    }
                }

                ReleaseCapture();
                SendMessage(this.Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
                SaveCurrentPosition();
            }
        }

        private void HandleHitClick(HitAction ha, Point pt)
        {
            switch (ha.Id)
            {
                case "mode_vpn":
                    ActivateFullVpnGuardMode();
                    break;
                case "mode_local":
                    ActivateLocalIpMode(true);
                    break;
                case "btn_refresh":
                    TriggerScan(true);
                    break;
                case "btn_elevate":
                    RelaunchAsAdministrator();
                    break;
                case "btn_ks_badge":
                    if (KillSwitchManager.IsLocked && _alertForm != null)
                    {
                        _alertForm.ShowAlert(
                            KillSwitchManager.LockReason,
                            _report.Ipv4.Ip,
                            _report.Ipv4.CountryCode,
                            _report.Ipv4.ProviderSummary,
                            "Filtro WFP activo · Reconecta Proton VPN (US) o pasa a DIRECT IP",
                            false);
                    }
                    else if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
                    {
                        OpenProtectedAppsSelector();
                    }
                    else
                    {
                        _config.KillSwitchEnabled = !_config.KillSwitchEnabled;
                        _config.Save();
                        ShowToast(_config.KillSwitchEnabled ? "Motor WFP Fail-Closed ARMADO" : "Motor WFP desactivado");
                        this.Invalidate();
                    }
                    break;
                case "btn_show_lock_panel":
                    if (_alertForm != null)
                    {
                        _alertForm.ShowAlert(
                            KillSwitchManager.LockReason,
                            _report.Ipv4.Ip,
                            _report.Ipv4.CountryCode,
                            _report.Ipv4.ProviderSummary,
                            "Filtro WFP activo · Reconecta Proton VPN (US) o pasa a DIRECT IP",
                            false);
                    }
                    break;
                case "btn_panic":
                    ToggleManualPanicLock();
                    break;
                case "btn_pin":
                    ToggleTopMost();
                    break;
                case "btn_minimize":
                    MinimizeToBackgroundTray();
                    break;
                case "btn_privacy":
                    TogglePrivacyMask();
                    break;
                case "btn_compact":
                    ToggleCompactMode();
                    break;
                case "btn_apps":
                    OpenProtectedAppsSelector();
                    break;
                case "btn_menu":
                    _contextMenu.Show(this, new Point(pt.X, pt.Y + S(10)));
                    break;
                default:
                    if (!string.IsNullOrEmpty(ha.CopyValue))
                    {
                        try
                        {
                            Clipboard.SetText(ha.CopyValue);
                            ShowToast("COPIED // " + MaskIp(ha.CopyValue));
                        }
                        catch { }
                    }
                    break;
            }
        }

        private void SaveCurrentPosition()
        {
            _config.X = this.Left;
            _config.Y = this.Top;
            _config.Save();
        }

        public static void CreateDesktopShortcutStatic(string exePath)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string shortcutPath = Path.Combine(desktop, "IPLeak Widget.lnk");
            string workDir = Path.GetDirectoryName(exePath);

            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType != null)
            {
                object shell = Activator.CreateInstance(shellType);
                object shortcut = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
                Type scType = shortcut.GetType();
                scType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { exePath });
                scType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { workDir });
                scType.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { "NETGUARD // IPLEAK Telemetry & WFP Kill Switch" });
                scType.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { exePath + ",0" });
                scType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
            }
        }

        private void CreateDesktopShortcut(bool notify)
        {
            try
            {
                CreateDesktopShortcutStatic(Application.ExecutablePath);
                if (notify) ShowToast("Acceso directo actualizado en Escritorio");
            }
            catch (Exception ex)
            {
                if (notify)
                    MessageBox.Show("No se pudo crear el acceso directo: " + ex.Message, "NETGUARD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        public static bool IsStartupEnabled()
        {
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(StartupRegistryKey, false))
                {
                    if (rk == null) return false;
                    object val = rk.GetValue(StartupValueName);
                    return val != null && val.ToString().IndexOf(Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch
            {
                return false;
            }
        }

        public static void EnsureStartupEnabled()
        {
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(StartupRegistryKey, true))
                {
                    if (rk != null)
                    {
                        rk.SetValue(StartupValueName, "\"" + Application.ExecutablePath + "\"");
                    }
                }

                if (KillSwitchManager.IsAdministrator())
                {
                    string userId = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
                    string exeEsc = System.Security.SecurityElement.Escape(Application.ExecutablePath);
                    string userEsc = System.Security.SecurityElement.Escape(userId);
                    string workDirEsc = System.Security.SecurityElement.Escape(Path.GetDirectoryName(Application.ExecutablePath) ?? "");

                    string xml =
                        "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                        "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                        "  <Triggers>\r\n" +
                        "    <LogonTrigger>\r\n" +
                        "      <Enabled>true</Enabled>\r\n" +
                        "      <UserId>" + userEsc + "</UserId>\r\n" +
                        "    </LogonTrigger>\r\n" +
                        "  </Triggers>\r\n" +
                        "  <Principals>\r\n" +
                        "    <Principal id=\"Author\">\r\n" +
                        "      <UserId>" + userEsc + "</UserId>\r\n" +
                        "      <LogonType>InteractiveToken</LogonType>\r\n" +
                        "      <RunLevel>HighestAvailable</RunLevel>\r\n" +
                        "    </Principal>\r\n" +
                        "  </Principals>\r\n" +
                        "  <Settings>\r\n" +
                        "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                        "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                        "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                        "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                        "    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
                        "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                        "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                        "    <Enabled>true</Enabled>\r\n" +
                        "    <Hidden>false</Hidden>\r\n" +
                        "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                        "    <Priority>7</Priority>\r\n" +
                        "  </Settings>\r\n" +
                        "  <Actions Context=\"Author\">\r\n" +
                        "    <Exec>\r\n" +
                        "      <Command>" + exeEsc + "</Command>\r\n" +
                        "      <Arguments>--from-task</Arguments>\r\n" +
                        "      <WorkingDirectory>" + workDirEsc + "</WorkingDirectory>\r\n" +
                        "    </Exec>\r\n" +
                        "  </Actions>\r\n" +
                        "</Task>";

                    string xmlPath = Path.Combine(Path.GetTempPath(), "IPLeakDesktopGuard_Task.xml");
                    File.WriteAllText(xmlPath, xml, System.Text.Encoding.Unicode);
                    try
                    {
                        ProcessStartInfo psi = new ProcessStartInfo
                        {
                            FileName = "schtasks.exe",
                            Arguments = "/Create /TN \"" + ScheduledTaskName + "\" /XML \"" + xmlPath + "\" /F",
                            CreateNoWindow = true,
                            UseShellExecute = false
                        };
                        using (Process p = Process.Start(psi))
                        {
                            if (p != null) p.WaitForExit(4000);
                        }
                    }
                    finally
                    {
                        try { File.Delete(xmlPath); } catch { }
                    }
                }
            }
            catch { }
        }

        private void ToggleStartup()
        {
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(StartupRegistryKey, true))
                {
                    if (rk == null) return;
                    if (IsStartupEnabled())
                    {
                        rk.DeleteValue(StartupValueName, false);
                        if (KillSwitchManager.IsAdministrator())
                        {
                            try
                            {
                                Process.Start(new ProcessStartInfo("schtasks.exe", "/Delete /TN \"" + ScheduledTaskName + "\" /F")
                                {
                                    CreateNoWindow = true,
                                    UseShellExecute = false
                                });
                            }
                            catch { }
                        }
                        _config.AutoStartWithWindows = false;
                        _config.Save();
                        ShowToast("Inicio automático desactivado");
                    }
                    else
                    {
                        _config.AutoStartWithWindows = true;
                        _config.Save();
                        EnsureStartupEnabled();
                        ShowToast("Inicio automático elevado activado");
                    }
                }
            }
            catch { }
        }

        private void ExitApp()
        {
            _allowExit = true;
            EmergencySiren.StopSiren();
            KillSwitchManager.ReleaseAllRulesOnExit();

            SaveCurrentPosition();
            NetworkChange.NetworkAddressChanged -= OnNetworkChangedImmediate;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChangedImmediate;

            if (_alertForm != null && !_alertForm.IsDisposed)
            {
                _alertForm.Close();
            }
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            Application.Exit();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowExit && e.CloseReason == CloseReason.UserClosing && _config.AlwaysOnDesktop)
            {
                e.Cancel = true;
                ShowToast("Protección activa (usa Menú -> Cerrar NETGUARD)");
                return;
            }

            EmergencySiren.StopSiren();
            SaveCurrentPosition();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
            }
            base.OnFormClosing(e);
        }
    }
}
