using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace IPLeakWidget
{
    public class UsaAlertForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HT_CAPTION = 0x2;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;
        private const int DWMWA_BORDER_COLOR = 34;

        private string _reason = "";
        private string _ip = "";
        private string _country = "";
        private string _provider = "";
        private string _recoveryStatus = "Esperando handshake estable de Proton VPN en EE.UU...";
        private DateTime _detectedAt = DateTime.Now;
        private bool _isSimulation = false;

        // Optional override fields for deterministic screenshot export
        private bool _previewOverride = false;
        private bool _previewIsAdmin = true;
        private int _previewBlockedCount = 42;
        private string _previewBlockedSample = "chrome.exe, msedge.exe, Antigravity.exe, Discord.exe";
        private bool _previewSirenOn = true;

        private readonly Action _onRecheck;
        private readonly Action _onMuteSiren;
        private readonly Action<bool> _onManualUnlock;
        private readonly Action _onSwitchToLocalIpMode;
        private readonly Action _onRequestAdmin;

        private Rectangle _btnLocalModeRect;
        private Rectangle _btnMuteRect;
        private Rectangle _btnRecheckRect;
        private Rectangle _btnUnlockRect;
        private Rectangle _btnElevateRect;
        private string _hoveredBtn = "";
        private float _scale = 1.0f;
        private System.Windows.Forms.Timer _pulseTimer;
        private bool _pulseBright = true;

        public UsaAlertForm(
            Action onRecheck,
            Action onMuteSiren,
            Action<bool> onManualUnlock,
            Action onSwitchToLocalIpMode,
            Action onRequestAdmin)
        {
            _onRecheck = onRecheck;
            _onMuteSiren = onMuteSiren;
            _onManualUnlock = onManualUnlock;
            _onSwitchToLocalIpMode = onSwitchToLocalIpMode;
            _onRequestAdmin = onRequestAdmin;

            this.Text = "NETGUARD // FAIL-CLOSED WFP CONSOLE";
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.TopMost = false;
            this.ShowInTaskbar = true;
            this.BackColor = UiTheme.ChassisAlertBg;
            this.DoubleBuffered = true;
            this.SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            try
            {
                Icon exeIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (exeIcon != null) this.Icon = exeIcon;
            }
            catch { }

            _pulseTimer = new System.Windows.Forms.Timer();
            _pulseTimer.Interval = 600;
            _pulseTimer.Tick += (s, e) =>
            {
                _pulseBright = !_pulseBright;
                this.Invalidate();
            };
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (Graphics g = this.CreateGraphics())
            {
                _scale = g.DpiX / 96f;
                if (_scale < 1f) _scale = 1f;
            }
            this.Size = new Size(S(500), S(382));
            CenterToPrimaryScreen();

            try
            {
                int pref = DWMWCP_ROUND;
                DwmSetWindowAttribute(this.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
                Color border = UiTheme.SignalCrimson;
                int colorRef = (border.B << 16) | (border.G << 8) | border.R;
                DwmSetWindowAttribute(this.Handle, DWMWA_BORDER_COLOR, ref colorRef, sizeof(int));
            }
            catch { }
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _scale);
        }

        private void CenterToPrimaryScreen()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            this.Location = new Point(
                wa.Left + (wa.Width - this.Width) / 2,
                wa.Top + (wa.Height - this.Height) / 3);
        }

        public void ShowAlert(string reason, string ip, string country, string provider, string recoveryStatus, bool isSimulation)
        {
            _reason = reason ?? "Caída del túnel VPN o cambio de IP fuera de EE.UU. detectado.";
            _ip = string.IsNullOrEmpty(ip) ? "SIN TÚNEL ACTIVO" : ip;
            _country = string.IsNullOrEmpty(country) ? "NO VERIFICADO" : country;
            _provider = string.IsNullOrEmpty(provider) ? "Transición de interfaz" : provider;
            if (!string.IsNullOrEmpty(recoveryStatus))
                _recoveryStatus = recoveryStatus;
            _detectedAt = DateTime.Now;
            _isSimulation = isSimulation;

            if (!this.Visible)
            {
                this.Show();
                CenterToPrimaryScreen();
            }

            this.TopMost = false;
            _pulseTimer.Start();
            this.Invalidate();
        }

        public void UpdateLiveStatus(string ip, string country, string provider, string recoveryStatus)
        {
            if (!string.IsNullOrEmpty(ip)) _ip = ip;
            if (!string.IsNullOrEmpty(country)) _country = country;
            if (!string.IsNullOrEmpty(provider)) _provider = provider;
            if (!string.IsNullOrEmpty(recoveryStatus)) _recoveryStatus = recoveryStatus;
            if (this.Visible) this.Invalidate();
        }

        public void DismissAlert()
        {
            _pulseTimer.Stop();
            _auditBusy = false;
            this.Hide();
        }

        private bool _auditBusy = false;

        public void SetAuditBusy(bool busy)
        {
            _auditBusy = busy;
            if (this.Visible) this.Invalidate();
        }

        public Bitmap RenderShowcaseBitmap(float renderScale)
        {
            _scale = renderScale;
            _previewOverride = true;
            _previewIsAdmin = true;
            _previewBlockedCount = 46;
            _previewBlockedSample = "chrome.exe, msedge.exe";
            _previewSirenOn = true;
            _pulseBright = true;
            _isSimulation = false;
            _reason = "Interrupción de ProTUN · política fail-closed aplicada en < 50 ms";
            _ip = "TÚNEL CAÍDO (EGRESO SELLADO)";
            _country = "ESPERANDO RUTA US [ISO-3166]";
            _provider = "Proton VPN WireGuardNT · Reintentando handshake...";
            _recoveryStatus = "Verificando estabilidad del túnel y bytes RX antes de liberar red";
            _detectedAt = new DateTime(2026, 12, 8, 19, 24, 15);

            int w = S(500);
            int h = S(382);
            Bitmap bmp = new Bitmap(w, h);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                PaintAlertSurface(g, w, h);
            }
            _previewOverride = false;
            return bmp;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintAlertSurface(e.Graphics, this.Width, this.Height);
        }

        private void PaintAlertSurface(Graphics g, int width, int height)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color crimson = UiTheme.SignalCrimson;
            Color activeBorder = _pulseBright ? crimson : Color.FromArgb(159, 18, 57);

            using (SolidBrush bg = new SolidBrush(UiTheme.ChassisAlertBg))
            {
                g.FillRectangle(bg, 0, 0, width, height);
            }

            // Top Tactical Crimson Header Bar
            Rectangle hdrRect = new Rectangle(0, 0, width, S(56));
            using (LinearGradientBrush hdrBrush = new LinearGradientBrush(
                hdrRect,
                _pulseBright ? Color.FromArgb(56, 12, 22) : Color.FromArgb(38, 10, 17),
                Color.FromArgb(22, 8, 13),
                LinearGradientMode.Vertical))
            {
                g.FillRectangle(hdrBrush, hdrRect);
            }

            // 3px top LED alarm bar
            using (SolidBrush topRail = new SolidBrush(activeBorder))
            {
                g.FillRectangle(topRail, 0, 0, width, S(3));
            }
            using (Pen hdrDiv = new Pen(Color.FromArgb(88, 22, 35), 1f))
            {
                g.DrawLine(hdrDiv, 0, hdrRect.Bottom, width, hdrRect.Bottom);
            }

            // Vector Shield-Alert Icon
            RectangleF iconBox = new RectangleF(S(15), S(14), S(26), S(26));
            UiTheme.DrawVectorIcon(g, VectorIcon.ShieldAlert, iconBox, crimson, 1.8f * _scale);

            string title = _isSimulation
                ? "SIMULACRO // BLOQUEO FAIL-CLOSED Y SIRENA PCM"
                : "BLOQUEO FAIL-CLOSED // PROTECCIÓN DE IP ACTIVA";

            using (Font tf = UiTheme.UiFont(9.6f, FontStyle.Bold))
            using (SolidBrush tb = new SolidBrush(UiTheme.TextHero))
            {
                g.DrawString(title, tf, tb, S(48), S(11));
            }

            Rectangle tagRect = new Rectangle(width - S(94), S(12), S(78), S(17));
            UiTheme.DrawTechTag(g, tagRect, _isSimulation ? "TEST MODE" : "WFP:LOCKED", crimson, true);

            using (Font sf = UiTheme.UiFont(7.8f, FontStyle.Regular))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(253, 164, 175)))
            {
                g.DrawString(Truncate(g, _reason, sf, width - S(64)), sf, sb, S(48), S(32));
            }

            int pad = S(15);
            int contentW = width - pad * 2;

            // WFP Firewall Engine Status Module
            _btnElevateRect = Rectangle.Empty;
            Rectangle fwBox = new Rectangle(pad, S(67), contentW, S(48));
            bool isAdmin = _previewOverride ? _previewIsAdmin : KillSwitchManager.IsAdministrator();
            bool isLocked = _previewOverride ? true : KillSwitchManager.IsLocked;

            Color fwRail = (isAdmin && (isLocked || _isSimulation)) ? UiTheme.SignalEmerald : UiTheme.SignalAmber;
            UiTheme.DrawModuleCard(g, fwBox, S(6), false, fwRail, false);

            if (isAdmin)
            {
                int count = _previewOverride
                    ? _previewBlockedCount
                    : (_isSimulation ? 42 : Math.Max(1, KillSwitchManager.BlockedAppsCount));
                string sample = _previewOverride ? _previewBlockedSample : KillSwitchManager.BlockedAppsPreview;

                string fwLine1 = "WFP OUTBOUND FILTER: " + count + " PROCESOS SELLADOS (DEFAULT = BLOCK)";
                string fwLine2 = "Whitelist: Proton VPN · DNS/53 · DHCP  |  Sellados: " + sample;

                UiTheme.DrawStatusLed(g, pad + S(14), S(81), S(3), UiTheme.SignalEmerald, true);
                using (Font f1 = UiTheme.MonoFont(7.8f, FontStyle.Bold))
                using (SolidBrush b1 = new SolidBrush(UiTheme.SignalEmerald))
                {
                    g.DrawString(fwLine1, f1, b1, pad + S(24), S(73));
                }
                using (Font f2 = UiTheme.UiFont(7.3f, FontStyle.Regular))
                using (SolidBrush b2 = new SolidBrush(UiTheme.TextSecondary))
                {
                    g.DrawString(Truncate(g, fwLine2, f2, fwBox.Width - S(32)), f2, b2, pad + S(24), S(93));
                }
            }
            else
            {
                UiTheme.DrawStatusLed(g, pad + S(14), S(81), S(3), UiTheme.SignalAmber, true);
                using (Font f1 = UiTheme.UiFont(8.0f, FontStyle.Bold))
                using (SolidBrush b1 = new SolidBrush(UiTheme.SignalAmber))
                {
                    g.DrawString("PRIVILEGIOS INSUFICIENTES PARA FILTRO WFP", f1, b1, pad + S(24), S(73));
                }
                using (Font f2 = UiTheme.UiFont(7.3f, FontStyle.Regular))
                using (SolidBrush b2 = new SolidBrush(UiTheme.TextSecondary))
                {
                    g.DrawString("Eleva a Administrador para sellar el tráfico saliente.", f2, b2, pad + S(24), S(93));
                }
                _btnElevateRect = new Rectangle(fwBox.Right - S(116), S(76), S(106), S(30));
                DrawVectorActionButton(g, _btnElevateRect, VectorIcon.ShieldLock, "ELEVAR UAC", _hoveredBtn == "elevate", ButtonTone.Crimson);
            }

            // Telemetry Matrix Box
            Rectangle box = new Rectangle(pad, S(124), contentW, S(140));
            UiTheme.DrawModuleCard(g, box, S(6), false, crimson, true);

            DrawTelemetryRow(g, pad + S(14), S(131), "ENDPOINT", _ip, 1, Color.FromArgb(253, 164, 175), contentW);
            DrawDivider(g, pad + S(12), S(154), contentW - S(24));
            DrawTelemetryRow(g, pad + S(14), S(158), "GEO / ISO", _country, 0, UiTheme.SignalAmber, contentW);
            DrawDivider(g, pad + S(12), S(180), contentW - S(24));
            DrawTelemetryRow(g, pad + S(14), S(184), "ADAPTER", _provider, 0, UiTheme.TextPrimary, contentW);
            DrawDivider(g, pad + S(12), S(206), contentW - S(24));
            DrawTelemetryRow(g, pad + S(14), S(210), "RECOVERY", _recoveryStatus, 0, UiTheme.SignalCyan, contentW);
            DrawDivider(g, pad + S(12), S(232), contentW - S(24));
            DrawTelemetryRow(g, pad + S(14), S(237), "TIMESTAMP", _detectedAt.ToString("HH:mm:ss") + " LOCAL · AUTO-UNLOCK: US VERIFIED", 2, UiTheme.TextMuted, contentW);

            // Mode Switch Button: Direct IP Mode (Seal Antigravity only)
            _btnLocalModeRect = new Rectangle(pad, S(274), contentW, S(36));
            DrawVectorActionButton(
                g,
                _btnLocalModeRect,
                VectorIcon.TerminalLock,
                "PASAR A MODO MI IP LOCAL (LIBERAR RED · SELLAR APPS PROTEGIDAS)",
                _hoveredBtn == "localmode",
                ButtonTone.Cyan);

            // Bottom 3 Tactical Controls
            int btnY = S(320);
            int btnH = S(36);
            int gap = S(8);
            int btnW = (contentW - gap * 2) / 3;

            _btnMuteRect = new Rectangle(pad, btnY, btnW, btnH);
            _btnRecheckRect = new Rectangle(pad + btnW + gap, btnY, btnW, btnH);
            _btnUnlockRect = new Rectangle(pad + (btnW + gap) * 2, btnY, contentW - (btnW + gap) * 2, btnH);

            bool sirenOn = _previewOverride ? _previewSirenOn : EmergencySiren.IsPlaying;
            DrawVectorActionButton(
                g,
                _btnMuteRect,
                sirenOn ? VectorIcon.SpeakerOff : VectorIcon.SpeakerOn,
                sirenOn ? "SILENCIAR" : "SILENCIADA",
                _hoveredBtn == "mute",
                sirenOn ? ButtonTone.Crimson : ButtonTone.Neutral);

            DrawVectorActionButton(
                g,
                _btnRecheckRect,
                VectorIcon.Refresh,
                _auditBusy ? "AUDITANDO..." : "AUDITAR AHORA",
                _hoveredBtn == "recheck" && !_auditBusy,
                _auditBusy ? ButtonTone.Cyan : ButtonTone.Neutral);

            DrawVectorActionButton(
                g,
                _btnUnlockRect,
                VectorIcon.Unlock,
                _isSimulation ? "CERRAR TEST" : "FORZAR SALIDA",
                _hoveredBtn == "unlock",
                ButtonTone.Neutral);

            // Outer Precision Chassis Frame
            using (Pen framePen = new Pen(activeBorder, 1.5f))
            {
                g.DrawRectangle(framePen, 0, 0, width - 1, height - 1);
            }
        }

        private enum ButtonTone { Neutral, Crimson, Cyan }

        private void DrawDivider(Graphics g, int x, int y, int w)
        {
            using (Pen p = new Pen(Color.FromArgb(48, 18, 27), 1f))
            {
                g.DrawLine(p, x, y, x + w, y);
            }
        }

        private void DrawTelemetryRow(Graphics g, int x, int y, string key, string val, int fontMode, Color valColor, int totalW)
        {
            using (Font kf = UiTheme.MonoFont(7.1f, FontStyle.Bold))
            using (SolidBrush kb = new SolidBrush(UiTheme.TextMuted))
            {
                g.DrawString(key, kf, kb, x, y + S(2));
            }

            using (Font vf = fontMode == 1
                ? UiTheme.MonoFont(8.4f, FontStyle.Bold)
                : (fontMode == 2 ? UiTheme.MonoFont(7.1f, FontStyle.Regular) : UiTheme.UiFont(8.0f, FontStyle.Bold)))
            using (SolidBrush vb = new SolidBrush(valColor))
            {
                int maxW = totalW - S(104);
                g.DrawString(Truncate(g, val, vf, maxW), vf, vb, x + S(86), y + S(fontMode == 2 ? 2 : 1));
            }
        }

        private static string Truncate(Graphics g, string text, Font f, float maxW)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (g.MeasureString(text, f).Width <= maxW) return text;
            int len = text.Length;
            while (len > 5)
            {
                len -= 3;
                string c = text.Substring(0, len).TrimEnd() + "...";
                if (g.MeasureString(c, f).Width <= maxW) return c;
            }
            return text;
        }

        private void DrawVectorActionButton(Graphics g, Rectangle rect, VectorIcon icon, string text, bool hovered, ButtonTone tone)
        {
            Color bgTop;
            Color bgBot;
            Color border;
            Color fg = UiTheme.TextHero;

            if (tone == ButtonTone.Crimson)
            {
                bgTop = hovered ? Color.FromArgb(190, 24, 52) : Color.FromArgb(150, 18, 42);
                bgBot = hovered ? Color.FromArgb(150, 18, 42) : Color.FromArgb(115, 14, 33);
                border = UiTheme.SignalCrimson;
            }
            else if (tone == ButtonTone.Cyan)
            {
                bgTop = hovered ? Color.FromArgb(14, 92, 118) : Color.FromArgb(10, 68, 90);
                bgBot = hovered ? Color.FromArgb(10, 68, 90) : Color.FromArgb(8, 48, 66);
                border = UiTheme.SignalCyan;
            }
            else
            {
                bgTop = hovered ? UiTheme.PanelHoverTop : UiTheme.PanelTop;
                bgBot = hovered ? UiTheme.PanelHoverBottom : UiTheme.PanelBottom;
                border = hovered ? UiTheme.BorderStrong : UiTheme.BorderSubtle;
                fg = hovered ? UiTheme.TextHero : UiTheme.TextPrimary;
            }

            using (GraphicsPath p = UiTheme.RoundedRect(rect, S(5)))
            using (LinearGradientBrush b = new LinearGradientBrush(rect, bgTop, bgBot, LinearGradientMode.Vertical))
            using (Pen pen = new Pen(border, 1f))
            using (Font f = UiTheme.MonoFont(7.3f, FontStyle.Bold))
            using (SolidBrush fb = new SolidBrush(fg))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);

                SizeF tsz = g.MeasureString(text, f);
                float iconS = S(13);
                float totalW = iconS + S(6) + tsz.Width;
                float startX = rect.X + (rect.Width - totalW) / 2f;
                float iconY = rect.Y + (rect.Height - iconS) / 2f;

                UiTheme.DrawVectorIcon(g, icon, new RectangleF(startX, iconY, iconS, iconS), fg, 1.45f * _scale);
                g.DrawString(text, f, fb, startX + iconS + S(5), rect.Y + (rect.Height - tsz.Height) / 2f + 0.5f);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string h = "";
            if (!_btnElevateRect.IsEmpty && _btnElevateRect.Contains(e.Location)) h = "elevate";
            else if (_btnLocalModeRect.Contains(e.Location)) h = "localmode";
            else if (_btnMuteRect.Contains(e.Location)) h = "mute";
            else if (_btnRecheckRect.Contains(e.Location)) h = "recheck";
            else if (_btnUnlockRect.Contains(e.Location)) h = "unlock";

            if (h != _hoveredBtn)
            {
                _hoveredBtn = h;
                this.Cursor = string.IsNullOrEmpty(h) ? Cursors.Default : Cursors.Hand;
                this.Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                if (!_btnElevateRect.IsEmpty && _btnElevateRect.Contains(e.Location))
                {
                    if (_onRequestAdmin != null) _onRequestAdmin();
                    return;
                }
                if (_btnLocalModeRect.Contains(e.Location))
                {
                    if (_isSimulation)
                    {
                        EmergencySiren.StopSiren();
                        DismissAlert();
                        return;
                    }
                    if (_onSwitchToLocalIpMode != null) _onSwitchToLocalIpMode();
                    return;
                }
                if (_btnMuteRect.Contains(e.Location))
                {
                    EmergencySiren.StopSiren();
                    if (_onMuteSiren != null) _onMuteSiren();
                    this.Invalidate();
                    return;
                }
                if (_btnRecheckRect.Contains(e.Location))
                {
                    if (_auditBusy) return;
                    _auditBusy = true;
                    this.Invalidate();
                    if (_onRecheck != null) _onRecheck();
                    return;
                }
                if (_btnUnlockRect.Contains(e.Location))
                {
                    if (_onManualUnlock != null) _onManualUnlock(_isSimulation);
                    return;
                }

                ReleaseCapture();
                SendMessage(this.Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                EmergencySiren.StopSiren();
                DismissAlert();
                return;
            }
            _pulseTimer.Stop();
            base.OnFormClosing(e);
        }
    }
}
