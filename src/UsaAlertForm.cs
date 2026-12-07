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
        private string _recoveryStatus = "Esperando reconexión segura a EE.UU. en Proton VPN...";
        private DateTime _detectedAt = DateTime.Now;
        private bool _isSimulation = false;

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

            this.Text = "EMERGENCIA — KILL SWITCH DE PROTECCIÓN IP ACTIVO";
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.TopMost = true;
            this.ShowInTaskbar = true;
            this.BackColor = Color.FromArgb(24, 9, 13);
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
            _pulseTimer.Interval = 500;
            _pulseTimer.Tick += (s, e) =>
            {
                _pulseBright = !_pulseBright;
                this.Invalidate();
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (Graphics g = this.CreateGraphics())
            {
                _scale = g.DpiX / 96f;
                if (_scale < 1f) _scale = 1f;
            }
            this.Size = new Size(S(490), S(378));
            CenterToPrimaryScreen();

            try
            {
                int pref = DWMWCP_ROUND;
                DwmSetWindowAttribute(this.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
                Color border = Color.FromArgb(239, 68, 68);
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
            _reason = reason ?? "Cambio de IP o caída de túnel detectada.";
            _ip = string.IsNullOrEmpty(ip) ? "Verificando..." : ip;
            _country = string.IsNullOrEmpty(country) ? "No verificado" : country;
            _provider = string.IsNullOrEmpty(provider) ? "En transición / Sin túnel" : provider;
            if (!string.IsNullOrEmpty(recoveryStatus))
                _recoveryStatus = recoveryStatus;
            _detectedAt = DateTime.Now;
            _isSimulation = isSimulation;

            if (!this.Visible)
            {
                this.Show();
                CenterToPrimaryScreen();
            }

            this.TopMost = true;
            this.BringToFront();
            this.Activate();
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
            this.Hide();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color redBright = Color.FromArgb(239, 68, 68);
            Color redDim = Color.FromArgb(153, 27, 27);
            Color activeBorder = _pulseBright ? redBright : redDim;

            using (SolidBrush bg = new SolidBrush(Color.FromArgb(20, 9, 14)))
            {
                g.FillRectangle(bg, this.ClientRectangle);
            }

            Rectangle hdrRect = new Rectangle(0, 0, this.Width, S(56));
            using (SolidBrush hdrBrush = new SolidBrush(_pulseBright ? Color.FromArgb(185, 28, 28) : Color.FromArgb(115, 18, 22)))
            {
                g.FillRectangle(hdrBrush, hdrRect);
            }

            using (Pen bp = new Pen(activeBorder, 2f))
            {
                g.DrawRectangle(bp, 1, 1, this.Width - 2, this.Height - 2);
            }

            string title = _isSimulation
                ? "🚨 SIMULACRO: KILL SWITCH Y ALARMA DE EMERGENCIA"
                : "🚨 ¡EMERGENCIA! INTERNET BLOQUEADO POR CAMBIO DE IP";

            using (Font tf = new Font("Segoe UI", 10.1f, FontStyle.Bold))
            using (SolidBrush tb = new SolidBrush(Color.White))
            {
                g.DrawString(title, tf, tb, S(16), S(9));
            }

            using (Font sf = new Font("Segoe UI", 8.0f, FontStyle.Regular))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(254, 226, 226)))
            {
                g.DrawString(Truncate(g, _reason, sf, this.Width - S(32)), sf, sb, S(16), S(32));
            }

            int pad = S(15);

            // Firewall Lockdown Banner
            _btnElevateRect = Rectangle.Empty;
            Rectangle fwBox = new Rectangle(pad, S(66), this.Width - pad * 2, S(48));
            bool isAdmin = KillSwitchManager.IsAdministrator();
            bool isLocked = KillSwitchManager.IsLocked;

            Color fwBg = (isAdmin && (isLocked || _isSimulation))
                ? Color.FromArgb(12, 52, 36)
                : Color.FromArgb(69, 35, 9);
            Color fwBorder = (isAdmin && (isLocked || _isSimulation))
                ? Color.FromArgb(34, 197, 94)
                : Color.FromArgb(245, 158, 11);

            using (GraphicsPath fwp = RoundedRect(fwBox, S(7)))
            using (SolidBrush fwb = new SolidBrush(fwBg))
            using (Pen fwpen = new Pen(fwBorder, 1f))
            {
                g.FillPath(fwb, fwp);
                g.DrawPath(fwpen, fwp);
            }

            if (isAdmin)
            {
                int count = _isSimulation ? 38 : Math.Max(1, KillSwitchManager.BlockedAppsCount);
                string fwLine1 = "🔒 KILL SWITCH ACTIVO: " + count + " PROCESOS Y NAVEGADORES BLOQUEADOS";
                string fwLine2 = "Solo Proton VPN tiene permiso para reconectar a EE.UU. (" + KillSwitchManager.BlockedAppsPreview + ")";

                using (Font f1 = new Font("Segoe UI", 8.1f, FontStyle.Bold))
                using (SolidBrush b1 = new SolidBrush(Color.FromArgb(74, 222, 128)))
                {
                    g.DrawString(fwLine1, f1, b1, pad + S(11), S(72));
                }
                using (Font f2 = new Font("Segoe UI", 7.3f, FontStyle.Regular))
                using (SolidBrush b2 = new SolidBrush(Color.FromArgb(203, 213, 225)))
                {
                    g.DrawString(Truncate(g, fwLine2, f2, fwBox.Width - S(22)), f2, b2, pad + S(11), S(92));
                }
            }
            else
            {
                using (Font f1 = new Font("Segoe UI", 8.0f, FontStyle.Bold))
                using (SolidBrush b1 = new SolidBrush(Color.FromArgb(253, 224, 71)))
                {
                    g.DrawString("⚠ FALTA PERMISO DE ADMIN PARA BLOQUEAR EL FIREWALL", f1, b1, pad + S(10), S(73));
                }
                using (Font f2 = new Font("Segoe UI", 7.3f, FontStyle.Regular))
                using (SolidBrush b2 = new SolidBrush(Color.FromArgb(254, 243, 199)))
                {
                    g.DrawString("Haz clic en 'Activar Admin' para bloquear todos los procesos.", f2, b2, pad + S(10), S(92));
                }
                _btnElevateRect = new Rectangle(fwBox.Right - S(112), S(74), S(102), S(30));
                DrawButton(g, _btnElevateRect, "🛡 Activar Admin", _hoveredBtn == "elevate", ButtonTone.Red);
            }

            // Connection Details Box
            Rectangle box = new Rectangle(pad, S(122), this.Width - pad * 2, S(138));
            using (GraphicsPath path = RoundedRect(box, S(8)))
            using (SolidBrush bb = new SolidBrush(Color.FromArgb(36, 16, 23)))
            using (Pen bpen = new Pen(Color.FromArgb(127, 29, 29), 1f))
            {
                g.FillPath(bb, path);
                g.DrawPath(bpen, path);
            }

            DrawDetailRow(g, pad + S(13), S(132), "IP DETECTADA:", _ip, true, Color.FromArgb(252, 165, 165));
            DrawDetailRow(g, pad + S(13), S(160), "PAÍS / REGIÓN:", _country, false, Color.FromArgb(253, 224, 71));
            DrawDetailRow(g, pad + S(13), S(186), "PROVEEDOR / RED:", _provider, false, Color.FromArgb(241, 245, 249));
            DrawDetailRow(g, pad + S(13), S(212), "ESTADO KILL-SW:", _recoveryStatus, false, Color.FromArgb(56, 189, 248));
            DrawDetailRow(g, pad + S(13), S(237), "HORA BLOQUEO:", _detectedAt.ToString("HH:mm:ss") + " — Se desbloqueará al volver a USA seguro", false, Color.FromArgb(148, 163, 184));

            // Dedicated Full-Width Button: Use Local IP & Block ONLY Antigravity!
            _btnLocalModeRect = new Rectangle(pad, S(270), this.Width - pad * 2, S(36));
            DrawButton(
                g,
                _btnLocalModeRect,
                "🌐 Usar mi IP sin VPN (Cerrar/bloquear SOLO Antigravity, resto normal)",
                _hoveredBtn == "localmode",
                ButtonTone.Blue);

            // Bottom 3 Action Buttons
            int btnY = S(316);
            int btnH = S(38);
            int gap = S(9);
            int btnW = (this.Width - pad * 2 - gap * 2) / 3;

            _btnMuteRect = new Rectangle(pad, btnY, btnW, btnH);
            _btnRecheckRect = new Rectangle(pad + btnW + gap, btnY, btnW, btnH);
            _btnUnlockRect = new Rectangle(pad + (btnW + gap) * 2, btnY, btnW, btnH);

            bool sirenOn = EmergencySiren.IsPlaying;
            DrawButton(g, _btnMuteRect, sirenOn ? "🔇 Silenciar Sirena" : "🔕 Sirena Silenciada", _hoveredBtn == "mute", sirenOn ? ButtonTone.Red : ButtonTone.Slate);
            DrawButton(g, _btnRecheckRect, "⟳ Verificar Ahora", _hoveredBtn == "recheck", ButtonTone.Slate);
            DrawButton(g, _btnUnlockRect, _isSimulation ? "✕ Cerrar Simulacro" : "🔓 Desbloquear Todo", _hoveredBtn == "unlock", ButtonTone.Slate);
        }

        private enum ButtonTone { Slate, Red, Blue }

        private void DrawDetailRow(Graphics g, int x, int y, string label, string val, bool mono, Color valColor)
        {
            using (Font lf = new Font("Segoe UI", 7.6f, FontStyle.Bold))
            using (SolidBrush lb = new SolidBrush(Color.FromArgb(248, 113, 113)))
            {
                g.DrawString(label, lf, lb, x, y + S(2));
            }

            using (Font vf = mono ? new Font("Consolas", 10.5f, FontStyle.Bold) : new Font("Segoe UI", 8.2f, FontStyle.Bold))
            using (SolidBrush vb = new SolidBrush(valColor))
            {
                int maxW = this.Width - x - S(136);
                g.DrawString(Truncate(g, val, vf, maxW), vf, vb, x + S(116), mono ? y - S(1) : y + S(1));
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

        private void DrawButton(Graphics g, Rectangle rect, string text, bool hovered, ButtonTone tone)
        {
            Color bg;
            Color border;
            if (tone == ButtonTone.Red)
            {
                bg = hovered ? Color.FromArgb(220, 38, 38) : Color.FromArgb(185, 28, 28);
                border = Color.FromArgb(252, 165, 165);
            }
            else if (tone == ButtonTone.Blue)
            {
                bg = hovered ? Color.FromArgb(3, 105, 161) : Color.FromArgb(7, 89, 133);
                border = Color.FromArgb(56, 189, 248);
            }
            else
            {
                bg = hovered ? Color.FromArgb(51, 65, 85) : Color.FromArgb(30, 41, 59);
                border = Color.FromArgb(71, 85, 105);
            }

            using (GraphicsPath p = RoundedRect(rect, S(7)))
            using (SolidBrush b = new SolidBrush(bg))
            using (Pen pen = new Pen(border, 1f))
            using (Font f = new Font("Segoe UI", 8.0f, FontStyle.Bold))
            using (SolidBrush fb = new SolidBrush(Color.White))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
                StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(text, f, fb, rect, sf);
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
                this.Invalidate();
                return;
            }
            _pulseTimer.Stop();
            base.OnFormClosing(e);
        }
    }
}
