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

        private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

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

        // Palette
        private static readonly Color ColBg = Color.FromArgb(15, 23, 42);
        private static readonly Color ColCard = Color.FromArgb(26, 37, 58);
        private static readonly Color ColCardHover = Color.FromArgb(34, 48, 74);
        private static readonly Color ColBorder = Color.FromArgb(51, 65, 85);
        private static readonly Color ColTextPrimary = Color.FromArgb(241, 245, 249);
        private static readonly Color ColTextMuted = Color.FromArgb(148, 163, 184);
        private static readonly Color ColTextSubtle = Color.FromArgb(100, 116, 139);
        private static readonly Color ColAccent = Color.FromArgb(56, 189, 248);
        private static readonly Color ColGreen = Color.FromArgb(34, 197, 94);
        private static readonly Color ColGreenBg = Color.FromArgb(8, 47, 32);
        private static readonly Color ColAmber = Color.FromArgb(245, 158, 11);
        private static readonly Color ColAmberBg = Color.FromArgb(62, 31, 8);
        private static readonly Color ColRed = Color.FromArgb(239, 68, 68);
        private static readonly Color ColRedBg = Color.FromArgb(65, 14, 20);
        private static readonly Color ColBlueBg = Color.FromArgb(14, 46, 74);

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
        private bool _hadVerifiedUsaSession = false;
        private bool _wasTunnelDownDuringLocalMode = false;
        private string _lastVerifiedSafeUsaIp = "";
        private string _lastKnownIpv4 = "";
        private DateTime _lastAgyBlockNotice = DateTime.MinValue;
        private CancellationTokenSource _scanCts;

        private NotifyIcon _trayIcon;
        private ContextMenuStrip _contextMenu;
        private UsaAlertForm _alertForm;

        private System.Windows.Forms.Timer _agyProcessBlockerTimer; // 500ms ultra-fast Antigravity launch blocker
        private System.Windows.Forms.Timer _tunnelWatchdogTimer;    // 1.0s local VPN tunnel & firewall sync
        private System.Windows.Forms.Timer _recoveryProbeTimer;     // 4.0s probe while locked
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

        public WidgetForm()
        {
            _config = WidgetConfig.Load();

            this.Text = "IPLeak Desktop Guard + Kill Switch (USA)";
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.Manual;
            this.ShowInTaskbar = false;
            this.BackColor = ColBg;
            this.DoubleBuffered = true;
            this.SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            this.TopMost = _config.TopMost;
            this.Opacity = _config.Opacity;

            try
            {
                Icon exeIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (exeIcon != null) this.Icon = exeIcon;
            }
            catch { }

            _toolTip = new ToolTip();
            _toolTip.InitialDelay = 250;
            _toolTip.ReshowDelay = 150;

            _alertForm = new UsaAlertForm(
                () => TriggerScan(true),
                () =>
                {
                    _sirenMutedForIncident = true;
                    if (_sirenAutoStopTimer != null) _sirenAutoStopTimer.Stop();
                    ShowToast("Sirena silenciada (no volverá a sonar durante estos reintentos)");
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
            ApplyWindows11RoundedCorners(ColBorder);
            RecalculateWidgetSize();
            RestoreOrDefaultPosition();
            UpdateDesktopAnchorMode();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            // Recover cleanly if a previous session crashed while Firewall DefaultOutboundAction was BLOCK
            if (KillSwitchManager.HasPendingCrashState)
            {
                KillSwitchManager.RestoreNetworkNow();
            }

            string tun;
            bool tunnelUp = LeakScanner.IsLocalVpnTunnelActive(out tun);
            _lastObservedTunnelUp = tunnelUp;
            _tunnelContinuousUpSinceUtc = tunnelUp ? DateTime.UtcNow.AddSeconds(-10) : DateTime.MinValue;

            if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
            {
                // Start directly in Local IP Mode: normal internet free, Antigravity locked!
                KillSwitchManager.ReleaseLockdown();
                KillSwitchManager.EngageAntigravityOnlyLock();
                _wasTunnelDownDuringLocalMode = !tunnelUp;
                EnforceAntigravityLaunchBlockIfApplicable();
            }
            else
            {
                KillSwitchManager.ReleaseAntigravityOnlyLock();
                if (_config.KillSwitchEnabled && _config.RequireVpnTunnelAdapter && !tunnelUp)
                {
                    TripEmergencyLockdown(
                        "¡Túnel VPN (Proton) desconectado al iniciar! Procesos bloqueados (o elige 'Usar mi IP sin VPN').",
                        "Sin túnel VPN",
                        "Fuera de túnel seguro",
                        "Adaptador local sin VPN");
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
                bool shouldForceTop = _config.TopMost || _isEmergencyAlertActive || KillSwitchManager.IsLocked;
                if (shouldForceTop)
                {
                    this.TopMost = true;
                }
                else
                {
                    // Normal non-intrusive desktop mode: never float above the user's work windows!
                    this.TopMost = false;
                }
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
                    "IPLeak Guard sigue protegiéndote en 2º plano",
                    "Haz clic en el ícono de escudo junto al reloj cuando quieras volver a ver el widget.",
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
            // 500ms ultra-lightweight Antigravity IDE Launch Blocker (<0.2ms, 0% CPU)
            _agyProcessBlockerTimer = new System.Windows.Forms.Timer();
            _agyProcessBlockerTimer.Interval = 500;
            _agyProcessBlockerTimer.Tick += (s, e) => EnforceAntigravityLaunchBlockIfApplicable();
            _agyProcessBlockerTimer.Start();

            // 1-second local tunnel & firewall sync watchdog
            _tunnelWatchdogTimer = new System.Windows.Forms.Timer();
            _tunnelWatchdogTimer.Interval = 1000;
            _tunnelWatchdogTimer.Tick += (s, e) => OnTunnelWatchdogTick();
            _tunnelWatchdogTimer.Start();

            // 1.5-second fast recovery probe whenever locked OR emergency alert is active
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

            // Auto-silence loud continuous siren after 10 seconds so prolonged VPN outages don't drive user crazy
            // while keeping Firewall lockdown and Red Alert 100% active!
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

        /// <summary>
        /// Prevents opening Antigravity IDE whenever:
        /// 1) User is in "Modo Mi IP Local (Bloquear Antigravity)", OR
        /// 2) Global Kill Switch is currently tripped / IP is verified outside USA!
        /// </summary>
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
            else if (KillSwitchManager.IsLocked && !_manualPanicLock)
            {
                // Also prevent launching new Antigravity windows while emergency Kill Switch is tripped!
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
                if ((DateTime.Now - _lastAgyBlockNotice).TotalSeconds > 2.5)
                {
                    _lastAgyBlockNotice = DateTime.Now;
                    try { SystemSounds.Exclamation.Play(); } catch { }

                    ShowToast("🛑 Antigravity bloqueado (Conecta VPN USA primero)");
                    try
                    {
                        _trayIcon.ShowBalloonTip(
                            5000,
                            "🛑 Antigravity IDE Bloqueado por Seguridad IP",
                            "Estás usando tu IP local sin VPN de EE.UU.\nConecta Proton VPN a USA y activa el 'Modo VPN USA' antes de abrir Antigravity.",
                            ToolTipIcon.Warning);
                    }
                    catch { }
                }
            }
        }

        /// <summary>
        /// Switches to "Modo Usar mi IP Local": normal apps/browsers work 100% freely without VPN or siren,
        /// while Antigravity IDE is closed, Firewall-blocked, and prevented from opening!
        /// </summary>
        private void ActivateLocalIpMode(bool askIfAntigravityRunning)
        {
            if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
                return;

            if (askIfAntigravityRunning && KillSwitchManager.IsAntigravityCurrentlyRunning())
            {
                DialogResult dr = MessageBox.Show(
                    "Vas a activar el modo '🌐 Usar mi IP Local (Sin VPN)'.\n\n" +
                    "• Todo tu internet normal (navegadores, juegos, apps) funcionará libremente con tu IP.\n" +
                    "• Para proteger tu cuenta, Antigravity IDE se cerrará ahora mismo y no podrá abrirse ni conectarse hasta que vuelvas a activar el Modo VPN USA.\n\n" +
                    "¿Cerrar y bloquear Antigravity IDE ahora?",
                    "Activar Modo Mi IP Local — Protección Antigravity",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information);

                if (dr != DialogResult.Yes)
                    return;
            }

            _config.Mode = ProtectionMode.LocalIpBlockAntigravity;
            _config.Save();

            _manualPanicLock = false;
            _isEmergencyAlertActive = false;
            EmergencySiren.StopSiren();

            // 1. Lock Antigravity in Windows Firewall FIRST (0-byte leak guarantee), then gracefully close Antigravity, then lift global lock!
            KillSwitchManager.EngageAntigravityOnlyLock();
            KillSwitchManager.TerminateAntigravityProcesses(true, 2500);
            KillSwitchManager.ReleaseLockdown();

            if (_alertForm != null && _alertForm.Visible)
                _alertForm.DismissAlert();

            string tun;
            _wasTunnelDownDuringLocalMode = !LeakScanner.IsLocalVpnTunnelActive(out tun);

            ApplyWindows11RoundedCorners(ColAccent);
            UpdateDesktopAnchorMode();
            ShowToast("🌐 Modo Mi IP activo · Antigravity bloqueado 🛑");
            TriggerScan();
        }

        private void SwitchToLocalIpModeFromEmergency()
        {
            // From Emergency Popup, user explicitly chose to browse with their own IP and block only Antigravity
            ActivateLocalIpMode(false);
        }

        /// <summary>
        /// Switches back to Full USA VPN Kill Switch Mode (unlocks Antigravity once USA VPN is verified).
        /// </summary>
        private void ActivateFullVpnGuardMode()
        {
            if (_config.Mode == ProtectionMode.FullVpnKillSwitch)
                return;

            _config.Mode = ProtectionMode.FullVpnKillSwitch;
            _config.Save();
            _wasTunnelDownDuringLocalMode = false;

            string tun;
            bool tunUp = LeakScanner.IsLocalVpnTunnelActive(out tun);

            if (_config.KillSwitchEnabled && _config.RequireVpnTunnelAdapter && !tunUp)
            {
                // Tunnel isn't up yet -> engage global Kill Switch until Proton VPN finishes connecting to USA!
                TripEmergencyLockdown(
                    "Modo VPN USA activado · Conecta Proton VPN a EE.UU. para desbloquear Antigravity e internet.",
                    _report.Ipv4.Ip,
                    _report.Ipv4.CountryCode,
                    _report.Ipv4.ProviderSummary);
            }
            else
            {
                ApplyWindows11RoundedCorners(ColBorder);
                ShowToast("🛡 Verificando VPN USA para habilitar Antigravity...");
                TriggerScan();
            }
        }

        private async void OnTunnelWatchdogTick()
        {
            // Check for hot-reload signal file so updates can restart the elevated widget cleanly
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

            // Reset incident/siren-mute latch ONLY after 45 seconds of uninterrupted stable USA protection!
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

            // Boost local adapter polling to 250ms while locked for instant reaction; 1000ms when idle (0.0% CPU)
            int desiredWatchdogMs = (KillSwitchManager.IsLocked || _isEmergencyAlertActive) ? 250 : 1000;
            if (_tunnelWatchdogTimer.Interval != desiredWatchdogMs)
                _tunnelWatchdogTimer.Interval = desiredWatchdogMs;

            if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
            {
                if (!tunUp)
                {
                    _wasTunnelDownDuringLocalMode = true;
                }
                else if ((_wasTunnelDownDuringLocalMode || tunnelJustCameUp) && _config.AutoRearmVpnModeOnTunnelConnect)
                {
                    LeakScanner.FlushOsDnsCache();
                    TriggerScan(tunnelJustCameUp);
                }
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

            // Instant recovery check the exact second the VPN tunnel comes UP while in alert/lockdown!
            if ((KillSwitchManager.IsLocked || _isEmergencyAlertActive) && !_manualPanicLock && tunUp)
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
                        "¡Caída repentina del túnel VPN (Proton) detectada! Todos los procesos fueron bloqueados al instante.",
                        "Túnel caído (Protegiendo IP real)",
                        "Esperando reconexión EE.UU.",
                        "Tráfico cortado antes de exponer tu ISP");
                    TriggerScan(true);
                }
            }
        }

        /// <summary>
        /// Anti-Flap USA Recovery Check:
        /// Prevents false "Protected -> Beeping -> Protected" loops when Proton VPN is failing/retrying servers:
        ///   1) Requires the VPN tunnel interface to stay continuously Up for a stability hold window
        ///      (3.5s normal, scaling up to 7s if recent flaps occurred).
        ///   2) Verifies real inbound tunnel bytes increased across the check (rejects dead WireGuard handshakes).
        ///   3) Confirms two consecutive USA IP probes 1.2s apart with uninterrupted tunnel state.
        /// </summary>
        private async System.Threading.Tasks.Task TryFastUsaRecoveryAsync()
        {
            if (_isFastRecoveryRunning || _manualPanicLock) return;
            if (_config.Mode != ProtectionMode.FullVpnKillSwitch) return;

            string tunName;
            long rxBefore;
            bool tunUp = LeakScanner.IsLocalVpnTunnelActive(out tunName, out rxBefore);
            if (_config.RequireVpnTunnelAdapter && !tunUp)
                return;

            // Anti-flap stability hold: wait for tunnel to remain continuously Up before testing unlock
            if (_config.RequireVpnTunnelAdapter)
            {
                double requiredHoldSec = _recentFlapCount >= 2 ? 7.0 : (_recentFlapCount == 1 ? 5.0 : 3.2);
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
                            "Túnel " + tunName + " detectado",
                            "⏳ Proton VPN conectando... verificando estabilidad (" + rem + "s)");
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

                // Wait 1.1s and verify tunnel did NOT drop and inbound tunnel traffic actually flowed (real WireGuard handshake!)
                await System.Threading.Tasks.Task.Delay(1100);

                string tunAfter;
                long rxAfter;
                bool stillUp = LeakScanner.IsLocalVpnTunnelActive(out tunAfter, out rxAfter);
                if (_config.RequireVpnTunnelAdapter)
                {
                    if (!stillUp || _tunnelContinuousUpSinceUtc == DateTime.MinValue)
                        return;
                    // Reject half-open dead WireGuard interfaces that received zero return packets
                    if (rxAfter <= 1024 || rxAfter <= rxBefore)
                        return;
                }

                IpDetails quick2 = await LeakScanner.QuickCheckIpv4Async();
                if (!quick2.Reachable) return;
                bool usa2 = !_config.RequireUsaIp ||
                            string.Equals(quick2.CountryCode, "US", StringComparison.OrdinalIgnoreCase);
                if (!usa2 || !string.Equals(quick1.Ip, quick2.Ip, StringComparison.OrdinalIgnoreCase))
                    return;

                // Stable, handshake-verified USA VPN tunnel confirmed!
                _hadVerifiedUsaSession = true;
                _lastVerifiedSafeUsaIp = quick2.Ip;
                _lastKnownIpv4 = quick2.Ip;
                _stableUsaProtectedSinceUtc = DateTime.UtcNow;
                KillSwitchManager.ReleaseAntigravityOnlyLock();

                if (_config.AutoUnlockWhenSafeUsa || !KillSwitchManager.IsLocked)
                {
                    if (_sirenAutoStopTimer != null) _sirenAutoStopTimer.Stop();
                    EmergencySiren.StopSiren();
                    KillSwitchManager.ReleaseLockdown();
                    _isEmergencyAlertActive = false;
                    if (_alertForm != null && _alertForm.Visible)
                        _alertForm.DismissAlert();

                    _report.Ipv4 = quick2;
                    _report.IsUsaCompliant = true;
                    _report.Level = LeakLevel.Safe;
                    _report.StatusTitle = "PROTEGIDO EN USA (ANTIGRAVITY LIBRE)";
                    _report.StatusSubtitle = (!string.IsNullOrEmpty(tunName) ? ("Túnel " + tunName + " estable · ") : "") +
                                             "Conexión EE.UU. verificada (" + quick2.Ip + ")";
                    _report.Timestamp = DateTime.Now;

                    ApplyWindows11RoundedCorners(ColBorder);
                    UpdateDesktopAnchorMode();
                    UpdateTrayTooltip();
                    ShowToast("✔ VPN USA estable (" + MaskIp(quick2.Ip) + ") — Protegido");
                    this.Invalidate();

                    TriggerScan(true);
                }
                else if (_alertForm != null && _alertForm.Visible)
                {
                    if (_sirenAutoStopTimer != null) _sirenAutoStopTimer.Stop();
                    EmergencySiren.StopSiren();
                    _alertForm.UpdateLiveStatus(
                        quick2.Ip,
                        quick2.CountryName + " [US]",
                        quick2.ProviderSummary,
                        "✔ CONEXIÓN ESTABLE EN USA — Haz clic en 'Desbloquear Todo'");
                }
            }
            catch { }
            finally
            {
                _isFastRecoveryRunning = false;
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
                    if (_config.Mode == ProtectionMode.FullVpnKillSwitch && _config.KillSwitchEnabled && _hadVerifiedUsaSession)
                    {
                        string tun;
                        if (!LeakScanner.IsLocalVpnTunnelActive(out tun))
                        {
                            TripEmergencyLockdown(
                                "¡Pérdida de túnel/conexión VPN! Internet bloqueado preventivamente.",
                                "Sin respuesta del túnel",
                                "Verificando...",
                                "Bloqueo preventivo activo");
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
                        this.Invalidate(new Rectangle(0, 0, this.Width, S(36)));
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
                        "¡Tu IP cambió fuera de Estados Unidos! Todos los procesos fueron bloqueados.",
                        quick.Ip,
                        quick.CountryName + " [" + quick.CountryCode + "]",
                        quick.ProviderSummary);
                    TriggerScan();
                }
                else if (ipChanged && _config.LockOnAnyIpChange)
                {
                    TripEmergencyLockdown(
                        "¡Cambio de IP detectado (" + _lastVerifiedSafeUsaIp + " → " + quick.Ip + ")! Bloqueando procesos hasta verificar seguridad 100%...",
                        quick.Ip,
                        quick.CountryName + " [" + quick.CountryCode + "]",
                        quick.ProviderSummary);
                    TriggerScan();
                }
                else
                {
                    _report.Timestamp = DateTime.Now;
                    this.Invalidate(new Rectangle(0, 0, this.Width, S(36)));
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
                    if (_config.Mode == ProtectionMode.FullVpnKillSwitch &&
                        _config.KillSwitchEnabled &&
                        _config.RequireVpnTunnelAdapter &&
                        _hadVerifiedUsaSession &&
                        !KillSwitchManager.IsLocked)
                    {
                        string tun;
                        if (!LeakScanner.IsLocalVpnTunnelActive(out tun))
                        {
                            TripEmergencyLockdown(
                                "¡Interfaz VPN desconectada! Internet bloqueado en milisegundos para proteger tu IP.",
                                "Túnel desconectado",
                                "Bloqueo activo",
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

            // Also close Antigravity immediately if IP is outside USA or VPN tunnel dropped!
            EnforceAntigravityLaunchBlockIfApplicable();

            _isEmergencyAlertActive = true;
            _report.Level = LeakLevel.Leak;
            _report.StatusTitle = lockEnforced
                ? "🔒 INTERNET BLOQUEADO (KILL-SW)"
                : (_config.KillSwitchEnabled && !KillSwitchManager.IsAdministrator()
                    ? "⚠ SIN ADMIN: KILL-SW NO BLOQUEA"
                    : "¡ALERTA DE CAMBIO DE IP!");
            _report.StatusSubtitle = reason;

            ApplyWindows11RoundedCorners(ColRed);
            UpdateDesktopAnchorMode();

            if (!isRepeatedFlap)
            {
                if (!this.Visible) this.Show();
                this.BringToFront();
            }
            this.Invalidate();

            // Only sound siren & balloon ONCE per incident (never re-scream during Proton VPN retry flaps or after user muted!)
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
                        ? "🚨 KILL SWITCH ACTIVADO — PROCESOS BLOQUEADOS"
                        : "⚠ ALERTA IP (Sin permiso Admin para bloquear Firewall)";
                    _trayIcon.ShowBalloonTip(
                        8000,
                        balloonTitle,
                        reason + "\nIP: " + ip + " (" + country + ")",
                        ToolTipIcon.Error);
                }
                catch { }
            }

            string recStatus = lockEnforced
                ? "Bloqueando salida · Esperando conexión ESTABLE de Proton VPN en USA..."
                : "⚠ Sin permiso de Administrador: haz clic en 'Activar Admin' arriba para bloquear el Firewall";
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
            if (isSimulation)
            {
                EmergencySiren.StopSiren();
                _alertForm.DismissAlert();
                return;
            }

            bool currentlySafe = _report.Ipv4.Reachable &&
                                 _report.IsUsaCompliant &&
                                 _report.Level == LeakLevel.Safe;

            if (!currentlySafe && !_manualPanicLock)
            {
                DialogResult dr = MessageBox.Show(
                    "💡 CONSEJO: Si quieres navegar con tu IP real pero seguir protegiendo Antigravity, cierra este aviso y pulsa el botón azul:\n" +
                    "'🌐 Usar mi IP sin VPN (Cerrar/bloquear SOLO Antigravity)'.\n\n" +
                    "⚠ Si fuerzas 'Desbloquear Todo' ahora, quedarás sin VPN de EE.UU. y sin bloqueo.\n" +
                    "¿Estás seguro de desbloquear TODO bajo tu propio riesgo?",
                    "Confirmar Desbloqueo Total — IPLeak Kill Switch",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);

                if (dr != DialogResult.Yes)
                    return;
            }

            _manualPanicLock = false;
            EmergencySiren.StopSiren();
            KillSwitchManager.ReleaseLockdown();
            _isEmergencyAlertActive = false;
            _alertForm.DismissAlert();
            ApplyWindows11RoundedCorners(ColBorder);
            UpdateDesktopAnchorMode();
            ShowToast("🔓 Firewall desbloqueado manualmente");
            this.Invalidate();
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
                KillSwitchManager.EngageLockdown("Bloqueo manual activado por el usuario (Modo Pánico).");
                _isEmergencyAlertActive = true;
                _report.Level = LeakLevel.Leak;
                _report.StatusTitle = "🔒 BLOQUEO MANUAL ACTIVO";
                _report.StatusSubtitle = KillSwitchManager.BlockedAppsCount + " procesos bloqueados · Solo Proton VPN permitido";
                ApplyWindows11RoundedCorners(ColRed);
                UpdateDesktopAnchorMode();
                ShowToast("🔒 Todos los procesos bloqueados (" + KillSwitchManager.BlockedAppsCount + ")");
                this.Invalidate();
            }
        }

        private void InitTrayAndMenu()
        {
            _contextMenu = new ContextMenuStrip();
            _contextMenu.Opening += (s, e) => RebuildContextMenu();

            _trayIcon = new NotifyIcon();
            _trayIcon.Text = "IPLeak Guard + Kill Switch (USA)";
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
                this.Visible ? "— Minimizar a segundo plano (Sigue protegiendo)" : "▣ Mostrar widget en pantalla");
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
                ToolStripMenuItem miSendBack = new ToolStripMenuItem("⬇ Enviar detrás de mis ventanas de trabajo");
                miSendBack.Click += (s, e) => SendBehindWorkWindows();
                _contextMenu.Items.Add(miSendBack);
            }

            _contextMenu.Items.Add(new ToolStripSeparator());

            bool isAdmin = KillSwitchManager.IsAdministrator();
            if (!isAdmin)
            {
                ToolStripMenuItem miElev = new ToolStripMenuItem("🛡️ ELEVAR A ADMINISTRADOR (Requerido para Firewall)");
                miElev.Font = new Font(_contextMenu.Font, FontStyle.Bold);
                miElev.ForeColor = Color.DarkRed;
                miElev.Click += (s, e) => RelaunchAsAdministrator();
                _contextMenu.Items.Add(miElev);
                _contextMenu.Items.Add(new ToolStripSeparator());
            }

            // QUICK MODE SWITCHER IN MENU TOO
            ToolStripMenuItem miVpnMode = new ToolStripMenuItem("🛡️ Modo VPN USA (Kill Switch Total + Antigravity permitido en USA)");
            miVpnMode.Checked = (_config.Mode == ProtectionMode.FullVpnKillSwitch);
            miVpnMode.Font = new Font(_contextMenu.Font, _config.Mode == ProtectionMode.FullVpnKillSwitch ? FontStyle.Bold : FontStyle.Regular);
            miVpnMode.Click += (s, e) => ActivateFullVpnGuardMode();
            _contextMenu.Items.Add(miVpnMode);

            ToolStripMenuItem miLocalMode = new ToolStripMenuItem("🌐 Modo Usar mi IP Local (Todo libre · BLOQUEA abrir Antigravity)");
            miLocalMode.Checked = (_config.Mode == ProtectionMode.LocalIpBlockAntigravity);
            miLocalMode.Font = new Font(_contextMenu.Font, _config.Mode == ProtectionMode.LocalIpBlockAntigravity ? FontStyle.Bold : FontStyle.Regular);
            miLocalMode.Click += (s, e) => ActivateLocalIpMode(true);
            _contextMenu.Items.Add(miLocalMode);

            _contextMenu.Items.Add(new ToolStripSeparator());

            if (KillSwitchManager.IsLocked)
            {
                ToolStripMenuItem miUnlock = new ToolStripMenuItem("🔓 DESBLOQUEAR INTERNET (" + KillSwitchManager.BlockedAppsCount + " procesos bloqueados)");
                miUnlock.Font = new Font(_contextMenu.Font, FontStyle.Bold);
                miUnlock.Click += (s, e) => HandleManualUnlockClick(false);
                _contextMenu.Items.Add(miUnlock);

                if (EmergencySiren.IsPlaying)
                {
                    ToolStripMenuItem miMute = new ToolStripMenuItem("🔇 Silenciar Sirena de Emergencia (Mantener bloqueo)");
                    miMute.Click += (s, e) => EmergencySiren.StopSiren();
                    _contextMenu.Items.Add(miMute);
                }
                _contextMenu.Items.Add(new ToolStripSeparator());
            }
            else
            {
                ToolStripMenuItem miPanic = new ToolStripMenuItem("🔒 Bloquear todos los procesos AHORA (Modo Pánico)");
                miPanic.Click += (s, e) => ToggleManualPanicLock();
                _contextMenu.Items.Add(miPanic);
            }

            ToolStripMenuItem miRefresh = new ToolStripMenuItem(_isScanning ? "Verificando seguridad..." : "⟳ Auditar IP, STUN y DNS ahora");
            miRefresh.Enabled = !_isScanning;
            miRefresh.Click += (s, e) => TriggerScan();
            _contextMenu.Items.Add(miRefresh);

            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miAutoRearm = new ToolStripMenuItem("🔄 Al reconectar Proton VPN (USA), volver a Modo VPN USA automáticamente");
            miAutoRearm.Checked = _config.AutoRearmVpnModeOnTunnelConnect;
            miAutoRearm.Click += (s, e) =>
            {
                _config.AutoRearmVpnModeOnTunnelConnect = !_config.AutoRearmVpnModeOnTunnelConnect;
                _config.Save();
            };
            _contextMenu.Items.Add(miAutoRearm);

            ToolStripMenuItem miLockAnyChange = new ToolStripMenuItem("⚡ En Modo VPN: Bloquear en cualquier cambio de IP hasta verificar");
            miLockAnyChange.Checked = _config.LockOnAnyIpChange;
            miLockAnyChange.Click += (s, e) =>
            {
                _config.LockOnAnyIpChange = !_config.LockOnAnyIpChange;
                _config.Save();
            };
            _contextMenu.Items.Add(miLockAnyChange);

            ToolStripMenuItem miSound = new ToolStripMenuItem("🚨 Sirena de alarma de emergencia activa");
            miSound.Checked = _config.AlertSoundEnabled;
            miSound.Click += (s, e) =>
            {
                _config.AlertSoundEnabled = !_config.AlertSoundEnabled;
                if (!_config.AlertSoundEnabled) EmergencySiren.StopSiren();
                _config.Save();
            };
            _contextMenu.Items.Add(miSound);

            ToolStripMenuItem miTestAlert = new ToolStripMenuItem("🔊 Probar Sirena de Emergencia y Pantalla Kill Switch");
            miTestAlert.Click += (s, e) => TriggerSimulatedEmergency();
            _contextMenu.Items.Add(miTestAlert);

            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miCompact = new ToolStripMenuItem("▣ Modo Mini-Widget (Compacto)");
            miCompact.Checked = _config.CompactMode;
            miCompact.Click += (s, e) => ToggleCompactMode();
            _contextMenu.Items.Add(miCompact);

            ToolStripMenuItem miTopMost = new ToolStripMenuItem("📌 Flotar encima de todas las ventanas");
            miTopMost.Checked = _config.TopMost;
            miTopMost.Click += (s, e) => ToggleTopMost();
            _contextMenu.Items.Add(miTopMost);

            ToolStripMenuItem miPrivacy = new ToolStripMenuItem("👁️ Ocultar dígitos de IP (Modo Privacidad)");
            miPrivacy.Checked = _config.PrivacyMask;
            miPrivacy.Click += (s, e) => TogglePrivacyMask();
            _contextMenu.Items.Add(miPrivacy);

            ToolStripMenuItem miStartup = new ToolStripMenuItem("🚀 Iniciar automáticamente con Windows (Elevado)");
            miStartup.Checked = IsStartupEnabled();
            miStartup.Click += (s, e) => ToggleStartup();
            _contextMenu.Items.Add(miStartup);

            ToolStripMenuItem miDesktopShortcut = new ToolStripMenuItem("🔗 Crear/actualizar acceso directo en Escritorio");
            miDesktopShortcut.Click += (s, e) => CreateDesktopShortcut(true);
            _contextMenu.Items.Add(miDesktopShortcut);

            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miExit = new ToolStripMenuItem("✕ Salir y Restaurar Red (Detener vigilancia)");
            miExit.Click += (s, e) => ExitApp();
            _contextMenu.Items.Add(miExit);
        }

        public void TriggerScan()
        {
            TriggerScan(false);
        }

        public async void TriggerScan(bool cancelInFlight)
        {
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
                    ? "ACTUALIZANDO ESTADO (MODO MI IP)..."
                    : "AUDITANDO SEGURIDAD IP USA...";
                _report.StatusSubtitle = "Comprobando IPv4, IPv6, STUN y DNS...";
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

                // Ignore stale result if a newer network transition cancelled this scan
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
                    _report.StatusTitle = KillSwitchManager.IsLocked ? "🔒 INTERNET BLOQUEADO" : "ERROR DE ESCANEO";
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
                _report.StatusTitle = "🔒 BLOQUEO MANUAL ACTIVO";
                _report.StatusSubtitle = KillSwitchManager.BlockedAppsCount + " procesos bloqueados por usuario";
                return;
            }

            string tunName;
            long tunRxBytes;
            bool tunnelUp = LeakScanner.IsLocalVpnTunnelActive(out tunName, out tunRxBytes);
            double requiredHoldSec = _recentFlapCount >= 2 ? 7.0 : (_recentFlapCount == 1 ? 5.0 : 3.2);
            double tunnelUpSeconds = _tunnelContinuousUpSinceUtc == DateTime.MinValue
                ? 0
                : (DateTime.UtcNow - _tunnelContinuousUpSinceUtc).TotalSeconds;
            bool tunnelEstablishedAndStable = tunnelUp && tunnelUpSeconds >= requiredHoldSec && tunRxBytes > 1024;

            // =========================================================================
            // MODE 2: LOCAL IP MODE (Everything normal, ONLY Antigravity IDE is blocked)
            // =========================================================================
            if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
            {
                // Require stable established tunnel (not a 2-second failed Proton handshake!) before auto-rearming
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
                    r.StatusTitle = "PROTEGIDO EN USA (ANTIGRAVITY LIBRE)";
                    r.StatusSubtitle = "Túnel " + tunName + " estable · Kill Switch rearmado automáticamente";
                    ApplyWindows11RoundedCorners(ColBorder);
                    ShowToast("✔ VPN USA estable — Antigravity desbloqueado");
                    try
                    {
                        _trayIcon.ShowBalloonTip(
                            4000,
                            "✔ Proton VPN (USA) Estable — Antigravity Habilitado",
                            "Ya puedes abrir Antigravity con seguridad (" + r.Ipv4.Ip + "). El Kill Switch volvió a armarse.",
                            ToolTipIcon.Info);
                    }
                    catch { }
                    return;
                }

                // Stay in Local IP Mode: ensure Antigravity stays locked and normal internet stays free!
                KillSwitchManager.EngageAntigravityOnlyLock();
                EnforceAntigravityLaunchBlockIfApplicable();

                r.Level = LeakLevel.LocalIpMode;
                r.StatusTitle = "🌐 MODO MI IP · ANTIGRAVITY BLOQUEADO";
                r.StatusSubtitle = "Internet normal libre · Antigravity IDE impedido de abrirse";
                return;
            }

            // =========================================================================
            // MODE 1: FULL USA VPN KILL SWITCH MODE
            // =========================================================================
            bool recoveringFromIncident = KillSwitchManager.IsLocked || _isEmergencyAlertActive;
            bool tunnelOk = !_config.RequireVpnTunnelAdapter ||
                            (recoveringFromIncident ? tunnelEstablishedAndStable : tunnelUp);
            bool isCompletelySafeUsa =
                r.Ipv4.Reachable &&
                r.IsUsaCompliant &&
                (!_config.RequireUsaIp || string.Equals(r.Ipv4.CountryCode, "US", StringComparison.OrdinalIgnoreCase)) &&
                r.Stun.MatchesIpv4 &&
                tunnelOk &&
                r.Level != LeakLevel.Leak;

            // If tunnel just came up during an incident and is still within the stability hold window, wait calmly without re-screaming
            if (!isCompletelySafeUsa && recoveringFromIncident && _config.RequireVpnTunnelAdapter && tunnelUp && !tunnelEstablishedAndStable)
            {
                r.Level = LeakLevel.Leak;
                r.StatusTitle = KillSwitchManager.IsLocked ? "🔒 VERIFICANDO ESTABILIDAD VPN..." : "⏳ CONECTANDO PROTON VPN...";
                r.StatusSubtitle = "Esperando handshake estable de " + tunName + " antes de desbloquear...";
                return;
            }

            bool ipChangedFromPrevSafe =
                !string.IsNullOrEmpty(prevSafeIp) &&
                r.Ipv4.Reachable &&
                !string.Equals(prevSafeIp, r.Ipv4.Ip, StringComparison.OrdinalIgnoreCase);

            if (!isCompletelySafeUsa)
            {
                string reason;
                string shownIp = r.Ipv4.Reachable ? r.Ipv4.Ip : "Sin túnel activo";
                string shownCountry = r.Ipv4.Reachable
                    ? (r.Ipv4.CountryName + " [" + r.Ipv4.CountryCode + "]")
                    : "Desconectado";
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
                    reason = "¡Túnel VPN (ProTUN) desconectado! Procesos bloqueados (o elige 'Usar mi IP sin VPN').";
                }
                else if (!r.Ipv4.Reachable)
                {
                    if (!_hadVerifiedUsaSession && !KillSwitchManager.IsLocked)
                        return;
                    reason = "Conexión caída tras sesión VPN — manteniendo bloqueo preventivo.";
                }
                else
                {
                    reason = r.StatusSubtitle;
                }

                TripEmergencyLockdown(reason, shownIp, shownCountry, shownProv);
                return;
            }

            // 100% Verified Safe in USA -> Release any Antigravity-only or Global Firewall locks!
            _hadVerifiedUsaSession = true;
            _lastVerifiedSafeUsaIp = r.Ipv4.Ip;
            if (_stableUsaProtectedSinceUtc == DateTime.MinValue)
                _stableUsaProtectedSinceUtc = DateTime.UtcNow;
            KillSwitchManager.ReleaseAntigravityOnlyLock();

            r.StatusTitle = "PROTEGIDO EN USA (ANTIGRAVITY LIBRE)";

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

                    ApplyWindows11RoundedCorners(ColBorder);
                    UpdateDesktopAnchorMode();

                    string msg = ipChangedFromPrevSafe
                        ? ("✔ Nueva IP USA segura (" + MaskIp(r.Ipv4.Ip) + ") — Red desbloqueada")
                        : ("✔ Túnel USA restaurado (" + MaskIp(r.Ipv4.Ip) + ") — Antigravity libre");
                    ShowToast(msg);

                    try
                    {
                        _trayIcon.ShowBalloonTip(
                            4000,
                            "✔ Conexión USA Segura — Internet y Antigravity Habilitados",
                            "Verificado túnel " + tunName + " en EE.UU. (" + r.Ipv4.Ip + ") sin fugas.",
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
                            "✔ CONEXIÓN 100% SEGURA EN USA — Haz clic en 'Desbloquear Todo'");
                    }
                }
            }
            else if (ipChangedFromPrevSafe)
            {
                ShowToast("✔ Nueva IP USA verificada segura: " + MaskIp(r.Ipv4.Ip));
            }
        }

        private void TriggerSimulatedEmergency()
        {
            if (_config.AlertSoundEnabled)
                EmergencySiren.StartSiren();

            _alertForm.ShowAlert(
                "SIMULACRO: Así suena la sirena y se bloquea internet (o puedes elegir 'Usar mi IP sin VPN').",
                "181.54.120.88 (Simulación)",
                "Colombia [CO] (Fuera de USA)",
                "ISP Local Expuesto (Bloqueado a tiempo)",
                "Simulacro activo — Tu red real sigue conectada a Proton VPN",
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
                ShowToast("Elevación cancelada por el usuario");
            }
        }

        private void UpdateTrayTooltip()
        {
            try
            {
                string prefix = KillSwitchManager.IsLocked
                    ? "[BLOQUEADO] "
                    : (_config.Mode == ProtectionMode.LocalIpBlockAntigravity ? "[MI IP - AGY BLOQ] " : "[VPN USA] ");
                string ipShown = _config.PrivacyMask ? MaskIp(_report.Ipv4.Ip) : _report.Ipv4.Ip;
                if (string.IsNullOrEmpty(ipShown)) ipShown = "Sin red";
                string cc = !string.IsNullOrEmpty(_report.Ipv4.CountryCode) ? ("[" + _report.Ipv4.CountryCode + "] ") : "";
                string text = prefix + cc + ipShown;
                if (text.Length > 63) text = text.Substring(0, 63);
                _trayIcon.Text = text;
            }
            catch { }
        }

        private void RecalculateWidgetSize()
        {
            int width = S(384);
            int height;
            if (_config.CompactMode)
            {
                height = S(130); // Includes 1-click Mode Switcher bar!
            }
            else
            {
                int visibleDnsRows = Math.Max(1, Math.Min(6, _report.DnsServers.Count));
                bool hasExtraDns = _report.DnsServers.Count > 6;
                int baseLogical = 38 + 34 + 58 + 10 + 86 + 10 + 92 + 10 + 38 + (visibleDnsRows * 38) + (hasExtraDns ? 22 : 0) + 18;
                height = S(baseLogical);
            }

            if (this.Width != width || this.Height != height)
            {
                this.Size = new Size(width, height);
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
            ShowToast(_config.TopMost ? "📌 Fijado encima de ventanas" : "Detrás de tus ventanas de trabajo");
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

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            _hitRegions.Clear();

            bool lockedOrAlert = (_isEmergencyAlertActive || KillSwitchManager.IsLocked) &&
                                 _config.Mode == ProtectionMode.FullVpnKillSwitch;
            Color bgCol = lockedOrAlert ? Color.FromArgb(32, 10, 16) : ColBg;
            Color outerBorder = lockedOrAlert
                ? ColRed
                : (_config.Mode == ProtectionMode.LocalIpBlockAntigravity ? Color.FromArgb(14, 116, 144) : ColBorder);

            using (SolidBrush bgBrush = new SolidBrush(bgCol))
            {
                g.FillRectangle(bgBrush, this.ClientRectangle);
            }
            using (Pen borderPen = new Pen(outerBorder, lockedOrAlert ? 2f : 1f))
            {
                g.DrawRectangle(borderPen, 0, 0, this.Width - 1, this.Height - 1);
            }

            int pad = S(12);
            int contentW = this.Width - pad * 2;

            DrawHeaderBar(g, pad, contentW);
            int nextY = DrawModeSwitcherBar(g, pad, S(37), contentW) + S(7);

            if (_config.CompactMode)
            {
                DrawCompactBody(g, pad, nextY, contentW);
            }
            else
            {
                int y = nextY;
                y = DrawVerdictBanner(g, pad, y, contentW) + S(9);
                y = DrawIpv4Card(g, pad, y, contentW) + S(9);
                y = DrawIpv6AndStunCard(g, pad, y, contentW) + S(9);
                DrawDnsCard(g, pad, y, contentW);
            }

            if (!string.IsNullOrEmpty(_toastText))
            {
                DrawToast(g);
            }
        }

        /// <summary>
        /// Renders the 1-click 2-segment Mode Switcher right below the header bar:
        /// [ 🛡 VPN USA (Kill Switch) ]  |  [ 🌐 Mi IP (Bloq. Antigravity) ]
        /// </summary>
        private int DrawModeSwitcherBar(Graphics g, int x, int y, int w)
        {
            int h = S(27);
            Rectangle container = new Rectangle(x, y, w, h);
            using (GraphicsPath cp = RoundedRect(container, S(6)))
            using (SolidBrush cb = new SolidBrush(Color.FromArgb(10, 15, 29)))
            using (Pen cpen = new Pen(ColBorder, 1f))
            {
                g.FillPath(cb, cp);
                g.DrawPath(cpen, cp);
            }

            int halfW = (w - S(6)) / 2;
            Rectangle leftSeg = new Rectangle(x + S(2), y + S(2), halfW, h - S(4));
            Rectangle rightSeg = new Rectangle(x + S(4) + halfW, y + S(2), w - halfW - S(6), h - S(4));

            bool isVpnMode = (_config.Mode == ProtectionMode.FullVpnKillSwitch);

            // Left segment: VPN USA Mode
            if (isVpnMode)
            {
                Color activeBg = KillSwitchManager.IsLocked ? Color.FromArgb(153, 27, 27) : Color.FromArgb(15, 82, 52);
                Color activeBorder = KillSwitchManager.IsLocked ? ColRed : ColGreen;
                using (GraphicsPath lp = RoundedRect(leftSeg, S(5)))
                using (SolidBrush lb = new SolidBrush(activeBg))
                using (Pen lpen = new Pen(activeBorder, 1f))
                {
                    g.FillPath(lb, lp);
                    g.DrawPath(lpen, lp);
                }
            }
            else if (_hoveredId == "mode_vpn")
            {
                using (GraphicsPath lp = RoundedRect(leftSeg, S(5)))
                using (SolidBrush lb = new SolidBrush(ColCardHover))
                {
                    g.FillPath(lb, lp);
                }
            }

            // Right segment: Local IP (Block Antigravity) Mode
            if (!isVpnMode)
            {
                using (GraphicsPath rp = RoundedRect(rightSeg, S(5)))
                using (SolidBrush rb = new SolidBrush(Color.FromArgb(12, 74, 110)))
                using (Pen rpen = new Pen(ColAccent, 1f))
                {
                    g.FillPath(rb, rp);
                    g.DrawPath(rpen, rp);
                }
            }
            else if (_hoveredId == "mode_local")
            {
                using (GraphicsPath rp = RoundedRect(rightSeg, S(5)))
                using (SolidBrush rb = new SolidBrush(ColCardHover))
                {
                    g.FillPath(rb, rp);
                }
            }

            StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using (Font fBold = new Font("Segoe UI", 7.6f, FontStyle.Bold))
            using (Font fReg = new Font("Segoe UI", 7.5f, FontStyle.Regular))
            using (SolidBrush bActive = new SolidBrush(Color.White))
            using (SolidBrush bMuted = new SolidBrush(ColTextMuted))
            {
                g.DrawString("🛡 VPN USA (Kill Switch)", isVpnMode ? fBold : fReg, isVpnMode ? bActive : bMuted, leftSeg, sf);
                g.DrawString("🌐 Mi IP (Bloq. Antigravity)", !isVpnMode ? fBold : fReg, !isVpnMode ? bActive : bMuted, rightSeg, sf);
            }

            _hitRegions.Add(new HitAction
            {
                Rect = leftSeg,
                Id = "mode_vpn",
                Tooltip = "Modo Blindaje Total: Exige VPN en USA · Antigravity permitido · Si cae la VPN bloquea todo y suena sirena"
            });

            _hitRegions.Add(new HitAction
            {
                Rect = rightSeg,
                Id = "mode_local",
                Tooltip = "Modo Navegar con Mi IP: Todo internet libre sin VPN · Impide abrir y bloquea Antigravity IDE"
            });

            return y + h;
        }

        private void DrawHeaderBar(Graphics g, int pad, int contentW)
        {
            int y = S(9);
            bool isLocked = KillSwitchManager.IsLocked;
            bool isAdmin = KillSwitchManager.IsAdministrator();
            Color dotCol = isLocked ? ColRed : GetLevelColor(_report.Level);

            using (SolidBrush dotBrush = new SolidBrush(dotCol))
            {
                g.FillEllipse(dotBrush, pad, y + S(4), S(9), S(9));
            }

            using (Font titleFont = new Font("Segoe UI", 8.2f, FontStyle.Bold))
            using (SolidBrush titleBrush = new SolidBrush(ColTextPrimary))
            {
                g.DrawString("IPLEAK", titleFont, titleBrush, pad + S(13), y + S(1));
            }

            Rectangle ksPill = new Rectangle(pad + S(56), y + S(1), S(92), S(17));
            Color pillCol;
            string pillText;
            string pillTip;

            if (!isAdmin)
            {
                pillCol = ColAmber;
                pillText = "⚠ DAR ADMIN";
                pillTip = "Haz clic aquí para otorgar permiso de Administrador al Firewall Kill Switch";
            }
            else if (isLocked)
            {
                pillCol = ColRed;
                pillText = "🔒 BLOQUEADO";
                pillTip = KillSwitchManager.BlockedAppsCount + " procesos bloqueados en Firewall";
            }
            else if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
            {
                pillCol = ColAccent;
                pillText = "🛑 AGY BLOQ.";
                pillTip = "Antigravity IDE bloqueado en Firewall y arranque · Resto de internet libre";
            }
            else if (_config.KillSwitchEnabled)
            {
                pillCol = ColGreen;
                pillText = "🛡 KILL-SW ON";
                pillTip = "Doble Kill Switch ARMADO (USA + ProTUN)";
            }
            else
            {
                pillCol = ColTextSubtle;
                pillText = "KILL-SW OFF";
                pillTip = "Kill Switch desactivado (Clic para activar)";
            }

            DrawSmallBadge(g, ksPill, pillText, pillCol);
            _hitRegions.Add(new HitAction
            {
                Rect = ksPill,
                Id = !isAdmin ? "btn_elevate" : "btn_ks_badge",
                Tooltip = pillTip
            });

            string timeLabel = _isScanning ? "audit..." : _report.Timestamp.ToString("HH:mm:ss");
            using (Font timeFont = new Font("Segoe UI", 7.1f, FontStyle.Regular))
            using (SolidBrush timeBrush = new SolidBrush(ColTextSubtle))
            {
                g.DrawString(timeLabel, timeFont, timeBrush, pad + S(152), y + S(2));
            }

            int btnSize = S(20);
            int gap = S(2);
            int bx = this.Width - pad - btnSize;

            DrawHeaderButton(g, new Rectangle(bx, y, btnSize, btnSize), "btn_minimize", "—", "Minimizar a 2º plano (sigue funcionando junto al reloj)", false);
            bx -= (btnSize + gap);
            DrawHeaderButton(g, new Rectangle(bx, y, btnSize, btnSize), "btn_menu", "⚙", "Configuración de modos, Kill Switch y Sirena", false);
            bx -= (btnSize + gap);
            DrawHeaderButton(g, new Rectangle(bx, y, btnSize, btnSize), "btn_compact", _config.CompactMode ? "▾" : "▴", _config.CompactMode ? "Expandir panel" : "Modo compacto", _config.CompactMode);
            bx -= (btnSize + gap);
            DrawHeaderButton(g, new Rectangle(bx, y, btnSize, btnSize), "btn_pin", "📌", _config.TopMost ? "Fijado encima: ACTIVADO (Clic para dejar detrás de tus ventanas)" : "Detrás de tus ventanas: ACTIVADO (Clic para fijar encima)", _config.TopMost);
            bx -= (btnSize + gap);
            DrawHeaderButton(g, new Rectangle(bx, y, btnSize, btnSize), "btn_panic", isLocked ? "🔓" : "🔒", isLocked ? "Desbloquear red manualmente" : "Bloquear todos los procesos AHORA (Pánico)", isLocked);
            bx -= (btnSize + gap);
            DrawHeaderButton(g, new Rectangle(bx, y, btnSize, btnSize), "btn_privacy", "👁", _config.PrivacyMask ? "Mostrar IPs" : "Ocultar IPs", _config.PrivacyMask);
            bx -= (btnSize + gap);
            DrawHeaderButton(g, new Rectangle(bx, y, btnSize, btnSize), "btn_refresh", "⟳", "Auditar conexión ahora", _isScanning);
        }

        private void DrawHeaderButton(Graphics g, Rectangle rect, string id, string glyph, string tooltip, bool active)
        {
            bool hovered = (_hoveredId == id);
            if (hovered || active)
            {
                Color bg = (id == "btn_panic" && active)
                    ? Color.FromArgb(153, 27, 27)
                    : (active ? Color.FromArgb(30, 58, 95) : ColCardHover);
                using (GraphicsPath path = RoundedRect(rect, S(5)))
                using (SolidBrush b = new SolidBrush(bg))
                {
                    g.FillPath(b, path);
                }
            }

            Color fg = active ? (id == "btn_panic" ? Color.White : ColAccent) : (hovered ? ColTextPrimary : ColTextMuted);
            using (Font f = new Font("Segoe UI Symbol", 8.2f, FontStyle.Regular))
            using (SolidBrush fb = new SolidBrush(fg))
            {
                StringFormat sf = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center
                };
                g.DrawString(glyph, f, fb, rect, sf);
            }

            _hitRegions.Add(new HitAction { Rect = rect, Id = id, Tooltip = tooltip });
        }

        private void DrawCompactBody(Graphics g, int x, int y, int w)
        {
            int h = S(46);
            Rectangle card = new Rectangle(x, y, w, h);
            Color accent = KillSwitchManager.IsLocked ? ColRed : GetLevelColor(_report.Level);
            Color bg = KillSwitchManager.IsLocked ? ColRedBg : GetLevelBgColor(_report.Level);

            using (GraphicsPath path = RoundedRect(card, S(8)))
            using (SolidBrush b = new SolidBrush(bg))
            using (Pen p = new Pen(Color.FromArgb(130, accent), 1f))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }

            string cc = !string.IsNullOrEmpty(_report.Ipv4.CountryCode) ? ("[" + _report.Ipv4.CountryCode + "] ") : "";
            string ipText = KillSwitchManager.IsLocked
                ? ("🔒 RED BLOQUEADA (" + KillSwitchManager.BlockedAppsCount + " apps)")
                : (_report.Ipv4.Reachable ? (cc + MaskIp(_report.Ipv4.Ip)) : (_isScanning ? "Auditando..." : "Sin IPv4"));

            using (Font ipFont = new Font("Consolas", 10.2f, FontStyle.Bold))
            using (SolidBrush ipBrush = new SolidBrush(ColTextPrimary))
            {
                g.DrawString(ipText, ipFont, ipBrush, x + S(10), y + S(6));
            }

            string sub = _report.StatusTitle;
            using (Font subFont = new Font("Segoe UI", 7.8f, FontStyle.Regular))
            using (SolidBrush subBrush = new SolidBrush(accent))
            {
                g.DrawString(TruncateToFit(g, sub, subFont, w - S(20)), subFont, subBrush, x + S(10), y + S(25));
            }
        }

        private int DrawVerdictBanner(Graphics g, int x, int y, int w)
        {
            int h = S(54);
            Rectangle rect = new Rectangle(x, y, w, h);
            bool locked = KillSwitchManager.IsLocked;
            Color accent = locked ? ColRed : GetLevelColor(_report.Level);
            Color bg = locked ? ColRedBg : GetLevelBgColor(_report.Level);

            using (GraphicsPath path = RoundedRect(rect, S(8)))
            using (SolidBrush b = new SolidBrush(bg))
            using (Pen p = new Pen(Color.FromArgb(locked ? 230 : 130, accent), locked ? 1.8f : 1f))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }

            Rectangle badgeRect = new Rectangle(x + S(11), y + S(13), S(28), S(28));
            using (SolidBrush circleBrush = new SolidBrush(Color.FromArgb(45, accent)))
            {
                g.FillEllipse(circleBrush, badgeRect);
            }

            string iconGlyph = locked ? "🔒"
                             : _report.Level == LeakLevel.LocalIpMode ? "🛑"
                             : _report.Level == LeakLevel.Safe ? "✔"
                             : _report.Level == LeakLevel.Checking ? "⟳"
                             : "⚠";
            using (Font iconFont = new Font("Segoe UI Symbol", 10.5f, FontStyle.Bold))
            using (SolidBrush iconBrush = new SolidBrush(accent))
            {
                StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(iconGlyph, iconFont, iconBrush, badgeRect, sf);
            }

            string title = locked
                ? ("INTERNET BLOQUEADO (" + KillSwitchManager.BlockedAppsCount + " PROCESOS)")
                : _report.StatusTitle;

            using (Font titleFont = new Font("Segoe UI", 8.6f, FontStyle.Bold))
            using (SolidBrush titleBrush = new SolidBrush(accent))
            {
                g.DrawString(TruncateToFit(g, title, titleFont, w - S(56)), titleFont, titleBrush, x + S(47), y + S(9));
            }

            string subTxt = locked
                ? (EmergencySiren.IsPlaying ? "🔊 Sirena activa (Clic aquí para panel / silenciar)" : "Solo Proton VPN permitido · Esperando IP USA segura")
                : _report.StatusSubtitle;

            using (Font subFont = new Font("Segoe UI", 7.5f, FontStyle.Regular))
            using (SolidBrush subBrush = new SolidBrush(ColTextPrimary))
            {
                g.DrawString(TruncateToFit(g, subTxt, subFont, w - S(56)), subFont, subBrush, x + S(47), y + S(29));
            }

            if (locked)
            {
                _hitRegions.Add(new HitAction
                {
                    Rect = rect,
                    Id = "btn_show_lock_panel",
                    Tooltip = "Clic para abrir el panel de control del Kill Switch / cambiar a Modo Mi IP"
                });
            }

            return y + h;
        }

        private int DrawIpv4Card(Graphics g, int x, int y, int w)
        {
            int h = S(84);
            Rectangle rect = new Rectangle(x, y, w, h);
            bool hovered = (_hoveredId == "copy_ipv4");

            DrawCardSurface(g, rect, hovered);

            using (Font hdrFont = new Font("Segoe UI", 7.3f, FontStyle.Bold))
            using (SolidBrush hdrBrush = new SolidBrush(ColTextSubtle))
            {
                g.DrawString("TU DIRECCIÓN IP PÚBLICA (IPv4)", hdrFont, hdrBrush, x + S(11), y + S(7));
            }

            bool isNonUsIpv4 = (_config.Mode == ProtectionMode.FullVpnKillSwitch) &&
                               _config.RequireUsaIp &&
                               _report.Ipv4.Reachable &&
                               !string.Equals(_report.Ipv4.CountryCode, "US", StringComparison.OrdinalIgnoreCase);

            if (_report.Ipv4.IsTor)
            {
                Rectangle torRect = new Rectangle(x + w - S(58), y + S(6), S(47), S(16));
                DrawSmallBadge(g, torRect, "TOR", ColAmber);
            }
            else if (!string.IsNullOrEmpty(_report.Ipv4.CountryCode))
            {
                Color ccCol = isNonUsIpv4 ? ColRed : (string.Equals(_report.Ipv4.CountryCode, "US", StringComparison.OrdinalIgnoreCase) ? ColGreen : ColAccent);
                Rectangle ccRect = new Rectangle(x + w - S(48), y + S(6), S(37), S(16));
                DrawSmallBadge(g, ccRect, _report.Ipv4.CountryCode, ccCol);
            }

            string ipText = _report.Ipv4.Reachable
                ? MaskIp(_report.Ipv4.Ip)
                : (_isScanning ? "Consultando..." : "No detectada");

            Color ipCol = !_report.Ipv4.Reachable ? ColTextMuted : (isNonUsIpv4 ? ColRed : ColAccent);

            using (Font ipFont = new Font("Consolas", 13.5f, FontStyle.Bold))
            using (SolidBrush ipBrush = new SolidBrush(ipCol))
            {
                g.DrawString(ipText, ipFont, ipBrush, x + S(10), y + S(23));
            }

            string loc = _report.Ipv4.Reachable ? _report.Ipv4.LocationSummary : "Esperando respuesta de red";
            string isp = _report.Ipv4.Reachable ? _report.Ipv4.ProviderSummary : "";

            using (Font metaFont = new Font("Segoe UI", 7.8f, FontStyle.Regular))
            using (SolidBrush locBrush = new SolidBrush(isNonUsIpv4 ? Color.FromArgb(254, 202, 202) : ColTextPrimary))
            using (SolidBrush ispBrush = new SolidBrush(ColTextMuted))
            {
                g.DrawString(TruncateToFit(g, loc, metaFont, w - S(22)), metaFont, locBrush, x + S(11), y + S(47));
                if (!string.IsNullOrEmpty(isp))
                    g.DrawString(TruncateToFit(g, isp, metaFont, w - S(22)), metaFont, ispBrush, x + S(11), y + S(63));
            }

            if (_report.Ipv4.Reachable)
            {
                _hitRegions.Add(new HitAction
                {
                    Rect = rect,
                    Id = "copy_ipv4",
                    CopyValue = _report.Ipv4.Ip,
                    Tooltip = "Clic para copiar IPv4 (" + _report.Ipv4.Ip + ")"
                });
            }

            return y + h;
        }

        private int DrawIpv6AndStunCard(Graphics g, int x, int y, int w)
        {
            int h = S(90);
            Rectangle rect = new Rectangle(x, y, w, h);
            DrawCardSurface(g, rect, false);

            using (Font lblFont = new Font("Segoe UI", 7.5f, FontStyle.Bold))
            using (SolidBrush lblBrush = new SolidBrush(ColTextSubtle))
            {
                g.DrawString("IPv6 EXTERNA", lblFont, lblBrush, x + S(11), y + S(8));
            }

            string ipv6Val;
            Color ipv6Col;
            if (_isScanning && !_report.Stun.Checked)
            {
                ipv6Val = "Comprobando...";
                ipv6Col = ColTextMuted;
            }
            else if (!_report.Ipv6.Reachable)
            {
                ipv6Val = "Bloqueada / No activa (Sin fuga IPv6)";
                ipv6Col = ColGreen;
            }
            else
            {
                bool okCountry = (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
                    ? true
                    : (!_config.RequireUsaIp
                        ? string.Equals(_report.Ipv4.CountryCode, _report.Ipv6.CountryCode, StringComparison.OrdinalIgnoreCase)
                        : string.Equals(_report.Ipv6.CountryCode, "US", StringComparison.OrdinalIgnoreCase));
                ipv6Val = "[" + _report.Ipv6.CountryCode + "] " + MaskIp(_report.Ipv6.Ip);
                ipv6Col = okCountry ? ColAccent : ColRed;
            }

            using (Font valFont = new Font("Segoe UI", 8.0f, FontStyle.Bold))
            using (SolidBrush valBrush = new SolidBrush(ipv6Col))
            {
                g.DrawString(TruncateToFit(g, ipv6Val, valFont, w - S(105)), valFont, valBrush, x + S(96), y + S(7));
            }

            using (Pen divPen = new Pen(Color.FromArgb(40, 54, 76), 1f))
            {
                g.DrawLine(divPen, x + S(11), y + S(30), x + w - S(11), y + S(30));
            }

            using (Font lblFont = new Font("Segoe UI", 7.5f, FontStyle.Bold))
            using (SolidBrush lblBrush = new SolidBrush(ColTextSubtle))
            {
                g.DrawString("WebRTC / STUN", lblFont, lblBrush, x + S(11), y + S(38));
            }

            string stunText;
            Color stunCol;
            if (!_report.Stun.Checked)
            {
                stunText = "Enviando paquete UDP STUN...";
                stunCol = ColTextMuted;
            }
            else if (string.IsNullOrEmpty(_report.Stun.PublicUdpIp))
            {
                stunText = "UDP STUN bloqueado (Sin exposición)";
                stunCol = ColGreen;
            }
            else if (_report.Stun.MatchesIpv4)
            {
                stunText = MaskIp(_report.Stun.PublicUdpIp) + " (Coincide con IPv4)";
                stunCol = ColGreen;
            }
            else
            {
                stunText = "¡FUGA UDP! " + MaskIp(_report.Stun.PublicUdpIp);
                stunCol = ColRed;
            }

            using (Font valFont = new Font("Segoe UI", 8.0f, FontStyle.Bold))
            using (SolidBrush valBrush = new SolidBrush(stunCol))
            {
                g.DrawString(TruncateToFit(g, stunText, valFont, w - S(108)), valFont, valBrush, x + S(98), y + S(37));
            }

            string tunName;
            bool tunActive = LeakScanner.IsLocalVpnTunnelActive(out tunName);
            string localInfo;
            Color localCol;

            if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
            {
                localInfo = "🛑 Antigravity IDE bloqueado (Firewall + Arranque) · Resto libre";
                localCol = ColAccent;
            }
            else if (tunActive)
            {
                localInfo = "✔ Túnel " + tunName + " activo · Antigravity permitido en USA";
                localCol = ColGreen;
            }
            else
            {
                localInfo = "⚠ NINGÚN TÚNEL VPN DETECTADO EN INTERFACES LOCALES";
                localCol = ColRed;
            }

            using (Font localFont = new Font("Segoe UI", 7.4f, FontStyle.Bold))
            using (SolidBrush localBrush = new SolidBrush(localCol))
            {
                g.DrawString(TruncateToFit(g, localInfo, localFont, w - S(22)), localFont, localBrush, x + S(11), y + S(63));
            }

            return y + h;
        }

        private void DrawDnsCard(Graphics g, int x, int y, int w)
        {
            int visibleRows = Math.Max(1, Math.Min(6, _report.DnsServers.Count));
            bool hasExtra = _report.DnsServers.Count > 6;
            int h = S(36 + visibleRows * 38 + (hasExtra ? 22 : 4));

            Rectangle rect = new Rectangle(x, y, w, h);
            DrawCardSurface(g, rect, false);

            string hdr = "DETECCIÓN DE SERVIDORES DNS (" + _report.DnsServers.Count + ")";
            using (Font hdrFont = new Font("Segoe UI", 7.3f, FontStyle.Bold))
            using (SolidBrush hdrBrush = new SolidBrush(ColTextSubtle))
            {
                g.DrawString(hdr, hdrFont, hdrBrush, x + S(11), y + S(9));
            }

            string rightNote = _config.Mode == ProtectionMode.LocalIpBlockAntigravity
                ? "AGY Guard: 0.5s"
                : ("Túnel: 1s · IP: " + _config.HeartbeatSeconds + "s");
            using (Font pFont = new Font("Segoe UI", 7.2f, FontStyle.Regular))
            using (SolidBrush pBrush = new SolidBrush(ColTextSubtle))
            {
                SizeF sz = g.MeasureString(rightNote, pFont);
                g.DrawString(rightNote, pFont, pBrush, x + w - sz.Width - S(10), y + S(9));
            }

            int ry = y + S(31);
            if (_report.DnsServers.Count == 0)
            {
                string emptyMsg = _isScanning
                    ? "Ejecutando sondas aleatorias DNS..."
                    : "No se detectaron respuestas DNS externas.";
                using (Font f = new Font("Segoe UI", 8.0f, FontStyle.Italic))
                using (SolidBrush b = new SolidBrush(ColTextMuted))
                {
                    g.DrawString(emptyMsg, f, b, x + S(11), ry + S(8));
                }
                return;
            }

            for (int i = 0; i < Math.Min(6, _report.DnsServers.Count); i++)
            {
                DnsServerEntry dns = _report.DnsServers[i];
                string hitId = "copy_dns_" + i;
                Rectangle rowRect = new Rectangle(x + S(6), ry, w - S(12), S(35));

                if (_hoveredId == hitId)
                {
                    using (GraphicsPath rp = RoundedRect(rowRect, S(6)))
                    using (SolidBrush hb = new SolidBrush(ColCardHover))
                    {
                        g.FillPath(hb, rp);
                    }
                }

                bool nonUsDns = (_config.Mode == ProtectionMode.FullVpnKillSwitch) &&
                                _config.RequireUsaIp &&
                                !string.IsNullOrEmpty(dns.CountryCode) &&
                                !string.Equals(dns.CountryCode, "US", StringComparison.OrdinalIgnoreCase);

                Color dotColor = (dns.IsSuspicious && nonUsDns) ? ColRed : (dns.IsSuspicious ? ColAmber : ColGreen);
                using (SolidBrush db = new SolidBrush(dotColor))
                {
                    g.FillEllipse(db, x + S(12), ry + S(7), S(7), S(7));
                }

                string ipTxt = MaskIp(dns.Ip);
                using (Font ipFont = new Font("Consolas", 8.8f, FontStyle.Bold))
                using (SolidBrush ipBrush = new SolidBrush(ColTextPrimary))
                {
                    g.DrawString(ipTxt, ipFont, ipBrush, x + S(24), ry + S(2));
                }

                if (!string.IsNullOrEmpty(dns.CountryCode))
                {
                    Rectangle ccRect = new Rectangle(x + w - S(45), ry + S(3), S(33), S(15));
                    Color badgeCol = nonUsDns ? (dns.IsSuspicious ? ColRed : ColAmber) : ColGreen;
                    DrawSmallBadge(g, ccRect, dns.CountryCode, badgeCol);
                }

                string provider = !string.IsNullOrEmpty(dns.IspName) ? dns.IspName : "Servidor DNS";
                if (!string.IsNullOrEmpty(dns.Asn)) provider += " (" + dns.Asn + ")";
                if (!string.IsNullOrEmpty(dns.CountryName) && string.IsNullOrEmpty(dns.CountryCode))
                    provider += " · " + dns.CountryName;

                using (Font provFont = new Font("Segoe UI", 7.4f, FontStyle.Regular))
                using (SolidBrush provBrush = new SolidBrush(dns.IsSuspicious ? ColAmber : ColTextMuted))
                {
                    g.DrawString(TruncateToFit(g, provider, provFont, w - S(38)), provFont, provBrush, x + S(24), ry + S(18));
                }

                _hitRegions.Add(new HitAction
                {
                    Rect = rowRect,
                    Id = hitId,
                    CopyValue = dns.Ip,
                    Tooltip = "Clic para copiar servidor DNS (" + dns.Ip + ")"
                });

                ry += S(38);
            }

            if (hasExtra)
            {
                int extra = _report.DnsServers.Count - 6;
                using (Font ef = new Font("Segoe UI", 7.4f, FontStyle.Italic))
                using (SolidBrush eb = new SolidBrush(ColTextMuted))
                {
                    g.DrawString("+" + extra + " servidor(es) DNS adicional(es) del mismo grupo", ef, eb, x + S(14), ry + S(2));
                }
            }
        }

        private void DrawToast(Graphics g)
        {
            using (Font f = new Font("Segoe UI", 8.0f, FontStyle.Bold))
            {
                SizeF sz = g.MeasureString(_toastText, f);
                int tw = Math.Min(this.Width - S(20), (int)sz.Width + S(22));
                int th = S(26);
                Rectangle tr = new Rectangle((this.Width - tw) / 2, this.Height - th - S(12), tw, th);

                using (GraphicsPath p = RoundedRect(tr, S(13)))
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(240, 14, 116, 144)))
                using (Pen border = new Pen(ColAccent, 1f))
                using (SolidBrush fg = new SolidBrush(Color.White))
                {
                    g.FillPath(bg, p);
                    g.DrawPath(border, p);
                    StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(TruncateToFit(g, _toastText, f, tw - S(12)), f, fg, tr, sf);
                }
            }
        }

        private void DrawCardSurface(Graphics g, Rectangle rect, bool hovered)
        {
            bool lockedOrAlert = (_isEmergencyAlertActive || KillSwitchManager.IsLocked) &&
                                 _config.Mode == ProtectionMode.FullVpnKillSwitch;
            Color surface = lockedOrAlert ? Color.FromArgb(42, 18, 26) : (hovered ? ColCardHover : ColCard);
            Color border = lockedOrAlert ? Color.FromArgb(127, 29, 29) : (hovered ? Color.FromArgb(90, ColAccent) : ColBorder);

            using (GraphicsPath path = RoundedRect(rect, S(8)))
            using (SolidBrush b = new SolidBrush(surface))
            using (Pen p = new Pen(border, 1f))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
        }

        private void DrawSmallBadge(Graphics g, Rectangle rect, string text, Color color)
        {
            using (GraphicsPath path = RoundedRect(rect, S(4)))
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(38, color)))
            using (Pen p = new Pen(Color.FromArgb(130, color), 1f))
            using (Font f = new Font("Consolas", 7.1f, FontStyle.Bold))
            using (SolidBrush fg = new SolidBrush(color))
            {
                g.FillPath(bg, path);
                g.DrawPath(p, path);
                StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(text, f, fg, rect, sf);
            }
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = Math.Max(2, radius * 2);
            GraphicsPath path = new GraphicsPath();
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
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
                case LeakLevel.Safe: return ColGreen;
                case LeakLevel.Warning: return ColAmber;
                case LeakLevel.Leak: return ColRed;
                case LeakLevel.LocalIpMode: return ColAccent;
                case LeakLevel.Checking: return ColAccent;
                default: return ColTextMuted;
            }
        }

        private static Color GetLevelBgColor(LeakLevel lvl)
        {
            switch (lvl)
            {
                case LeakLevel.Safe: return ColGreenBg;
                case LeakLevel.Warning: return ColAmberBg;
                case LeakLevel.Leak: return ColRedBg;
                case LeakLevel.LocalIpMode: return ColBlueBg;
                default: return ColBlueBg;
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
                    TriggerScan();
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
                            "Kill Switch activo · Reconecta Proton VPN o elige 'Usar mi IP sin VPN'",
                            false);
                    }
                    else if (_config.Mode == ProtectionMode.LocalIpBlockAntigravity)
                    {
                        ShowToast("🛑 Antigravity bloqueado (" + Math.Max(2, KillSwitchManager.BlockedAntigravityBinsCount) + " ejecutables)");
                    }
                    else
                    {
                        _config.KillSwitchEnabled = !_config.KillSwitchEnabled;
                        _config.Save();
                        ShowToast(_config.KillSwitchEnabled ? "🛡 Doble Kill Switch ARMADO" : "Kill Switch desactivado");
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
                            "Kill Switch activo · Reconecta Proton VPN o elige 'Usar mi IP sin VPN'",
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
                case "btn_menu":
                    _contextMenu.Show(this, new Point(pt.X, pt.Y + S(10)));
                    break;
                default:
                    if (!string.IsNullOrEmpty(ha.CopyValue))
                    {
                        try
                        {
                            Clipboard.SetText(ha.CopyValue);
                            ShowToast("Copiado: " + MaskIp(ha.CopyValue));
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
                scType.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { "IPLeak Desktop Guard + Kill Switch + Antigravity Guard" });
                scType.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { exePath + ",0" });
                scType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
            }
        }

        private void CreateDesktopShortcut(bool notify)
        {
            try
            {
                CreateDesktopShortcutStatic(Application.ExecutablePath);
                if (notify) ShowToast("Acceso directo actualizado en el Escritorio");
            }
            catch (Exception ex)
            {
                if (notify)
                    MessageBox.Show("No se pudo crear el acceso directo: " + ex.Message, "IPLeak Widget", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
                        ShowToast("Inicio con Windows desactivado");
                    }
                    else
                    {
                        _config.AutoStartWithWindows = true;
                        _config.Save();
                        EnsureStartupEnabled();
                        ShowToast("Se iniciará siempre con Windows");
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
                ShowToast("Protección activa (usa ⚙ → Salir para detener)");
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
