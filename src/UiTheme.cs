using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace IPLeakWidget
{
    public enum VectorIcon
    {
        ShieldCheck,
        ShieldAlert,
        ShieldLock,
        Globe,
        Refresh,
        Eye,
        EyeOff,
        Lock,
        Unlock,
        Pin,
        ChevronUp,
        ChevronDown,
        Sliders,
        Minimize,
        SpeakerOn,
        SpeakerOff,
        Copy,
        TerminalLock
    }

    /// <summary>
    /// Precision Systems-Engineering Visual Language & Vector Iconography Engine.
    /// Zero OS emojis: all glyphs are rendered procedurally via anti-aliased GDI+ vector geometry.
    /// </summary>
    public static class UiTheme
    {
        // Anodized Obsidian-Carbon Hardware Palette (Non-Tailwind, neutral low-glare graphite)
        public static readonly Color ChassisBg = Color.FromArgb(10, 12, 15);        // #0A0C0F
        public static readonly Color ChassisAlertBg = Color.FromArgb(18, 8, 11);    // #12080B
        public static readonly Color HeaderWellBg = Color.FromArgb(7, 9, 12);       // #07090C
        public static readonly Color PanelTop = Color.FromArgb(19, 23, 30);         // #13171E
        public static readonly Color PanelBottom = Color.FromArgb(14, 17, 23);      // #0E1117
        public static readonly Color PanelHoverTop = Color.FromArgb(25, 30, 40);    // #191E28
        public static readonly Color PanelHoverBottom = Color.FromArgb(19, 23, 31); // #13171F
        public static readonly Color RecessedWell = Color.FromArgb(6, 7, 10);       // #06070A

        public static readonly Color BorderSubtle = Color.FromArgb(29, 35, 46);     // #1D232E
        public static readonly Color BorderStrong = Color.FromArgb(43, 52, 68);     // #2B3444
        public static readonly Color SpecularEdge = Color.FromArgb(38, 46, 60);     // #262E3C
        public static readonly Color DividerLine = Color.FromArgb(23, 28, 37);      // #171C25

        // Typography Hierarchy
        public static readonly Color TextHero = Color.FromArgb(248, 250, 252);      // #F8FAFC
        public static readonly Color TextPrimary = Color.FromArgb(226, 232, 240);   // #E2E8F0
        public static readonly Color TextSecondary = Color.FromArgb(148, 158, 173); // #949EAD
        public static readonly Color TextMuted = Color.FromArgb(98, 108, 124);      // #626C7C

        // Precision Instrumentation Signal LEDs
        public static readonly Color SignalEmerald = Color.FromArgb(16, 185, 129);  // #10B981 (Nominal / Verified Tunnel)
        public static readonly Color SignalCyan = Color.FromArgb(6, 182, 212);      // #06B6D4 (Direct IP / Selective IDE Seal)
        public static readonly Color SignalAmber = Color.FromArgb(245, 158, 11);    // #F59E0B (Advisory / Verification)
        public static readonly Color SignalCrimson = Color.FromArgb(244, 63, 94);   // #F43F5E (Fail-Closed WFP Lock)

        private static string _monoFamily;
        private static string _uiFamily;
        private static string _uiSemiboldFamily;

        private static void EnsureFontFamilies()
        {
            if (_monoFamily != null) return;

            _monoFamily = "Consolas";
            _uiFamily = "Segoe UI";
            _uiSemiboldFamily = "Segoe UI";

            try
            {
                using (InstalledFontCollection col = new InstalledFontCollection())
                {
                    foreach (FontFamily ff in col.Families)
                    {
                        string n = ff.Name;
                        if (string.Equals(n, "Cascadia Mono", StringComparison.OrdinalIgnoreCase))
                            _monoFamily = "Cascadia Mono";
                        else if (string.Equals(n, "Segoe UI Variable Text", StringComparison.OrdinalIgnoreCase))
                            _uiFamily = "Segoe UI Variable Text";
                        else if (string.Equals(n, "Segoe UI Semibold", StringComparison.OrdinalIgnoreCase))
                            _uiSemiboldFamily = "Segoe UI Semibold";
                    }
                }
            }
            catch { }
        }

        public static Font MonoFont(float sizePt, FontStyle style = FontStyle.Regular)
        {
            EnsureFontFamilies();
            return new Font(_monoFamily, sizePt, style);
        }

        public static Font UiFont(float sizePt, FontStyle style = FontStyle.Regular)
        {
            EnsureFontFamilies();
            if (style == FontStyle.Bold && _uiSemiboldFamily == "Segoe UI Semibold" && sizePt < 10.0f)
            {
                return new Font(_uiSemiboldFamily, sizePt, FontStyle.Regular);
            }
            return new Font(_uiFamily, sizePt, style);
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            if (bytes < 1024) return bytes + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024.0) return kb.ToString("0.0") + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024.0) return mb.ToString("0.0") + " MB";
            double gb = mb / 1024.0;
            return gb.ToString("0.00") + " GB";
        }

        public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            if (radius <= 1 || bounds.Width <= 2 || bounds.Height <= 2)
            {
                path.AddRectangle(bounds);
                return path;
            }
            int d = Math.Min(Math.Min(bounds.Width, bounds.Height), radius * 2);
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>
        /// Draws an anodized hardware module card with subtle vertical gradient, 1px top specular bevel,
        /// and optional 3px vertical left telemetry accent rail with ambient phosphor glow.
        /// </summary>
        public static void DrawModuleCard(Graphics g, Rectangle rect, int radius, bool hovered, Color? accentRail, bool alertTint = false)
        {
            if (rect.Width <= 4 || rect.Height <= 4) return;

            Color cTop = alertTint
                ? Color.FromArgb(34, 13, 19)
                : (hovered ? PanelHoverTop : PanelTop);
            Color cBot = alertTint
                ? Color.FromArgb(24, 9, 14)
                : (hovered ? PanelHoverBottom : PanelBottom);
            Color borderCol = alertTint
                ? Color.FromArgb(95, 24, 38)
                : (hovered ? BorderStrong : BorderSubtle);

            using (GraphicsPath path = RoundedRect(rect, radius))
            {
                using (LinearGradientBrush fill = new LinearGradientBrush(rect, cTop, cBot, LinearGradientMode.Vertical))
                {
                    g.FillPath(fill, path);
                }

                // Ambient phosphor wash from left status rail
                if (accentRail.HasValue)
                {
                    Color ac = accentRail.Value;
                    int glowW = Math.Min(rect.Width, Math.Max(28, rect.Width / 3));
                    Rectangle glowRect = new Rectangle(rect.X, rect.Y, glowW, rect.Height);
                    Region oldClip = g.Clip;
                    g.SetClip(path, CombineMode.Intersect);
                    using (LinearGradientBrush glow = new LinearGradientBrush(
                        glowRect,
                        Color.FromArgb(28, ac),
                        Color.FromArgb(0, ac),
                        LinearGradientMode.Horizontal))
                    {
                        g.FillRectangle(glow, glowRect);
                    }

                    // 3px solid precision LED vertical rail on left edge
                    int railW = Math.Max(3, radius / 2);
                    using (SolidBrush railBrush = new SolidBrush(ac))
                    {
                        g.FillRectangle(railBrush, rect.X, rect.Y, railW, rect.Height);
                    }
                    g.Clip = oldClip;
                }

                // Top 1px inner specular bevel (signature precision engineering feel)
                if (!alertTint)
                {
                    using (Pen specPen = new Pen(Color.FromArgb(hovered ? 180 : 110, SpecularEdge), 1f))
                    {
                        g.DrawLine(specPen, rect.Left + radius, rect.Top + 1, rect.Right - radius, rect.Top + 1);
                    }
                }

                using (Pen borderPen = new Pen(borderCol, 1f))
                {
                    g.DrawPath(borderPen, path);
                }
            }
        }

        /// <summary>
        /// Draws a realistic multi-layer phosphor status LED indicator.
        /// </summary>
        public static void DrawStatusLed(Graphics g, float cx, float cy, float coreRadius, Color color, bool drawHalo = true)
        {
            if (drawHalo)
            {
                float haloR = coreRadius * 2.35f;
                using (SolidBrush halo = new SolidBrush(Color.FromArgb(40, color)))
                {
                    g.FillEllipse(halo, cx - haloR, cy - haloR, haloR * 2f, haloR * 2f);
                }
            }

            using (SolidBrush core = new SolidBrush(color))
            {
                g.FillEllipse(core, cx - coreRadius, cy - coreRadius, coreRadius * 2f, coreRadius * 2f);
            }

            // Tiny specular highlight dot on upper-left quadrant of LED
            float specR = Math.Max(0.8f, coreRadius * 0.36f);
            using (SolidBrush spec = new SolidBrush(Color.FromArgb(150, Color.White)))
            {
                g.FillEllipse(spec, cx - coreRadius * 0.45f, cy - coreRadius * 0.45f, specR * 2f, specR * 2f);
            }
        }

        /// <summary>
        /// Draws a crisp monospaced micro-tag pill (e.g. [US], [WFP:ADM], [MATCH], [SEALED]).
        /// </summary>
        public static void DrawTechTag(Graphics g, Rectangle rect, string text, Color accent, bool solidFill = false)
        {
            using (GraphicsPath path = RoundedRect(rect, 3))
            using (SolidBrush bg = new SolidBrush(solidFill ? Color.FromArgb(52, accent) : Color.FromArgb(24, accent)))
            using (Pen border = new Pen(Color.FromArgb(solidFill ? 175 : 105, accent), 1f))
            using (Font f = MonoFont(6.9f, FontStyle.Bold))
            using (SolidBrush fg = new SolidBrush(solidFill ? TextHero : accent))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
                g.DrawString(text, f, fg, rect, sf);
            }
        }

        /// <summary>
        /// Procedurally renders razor-sharp geometric vector icons at any DPI scale (zero font/emoji dependency).
        /// </summary>
        public static void DrawVectorIcon(Graphics g, VectorIcon icon, RectangleF box, Color color, float strokeWidth = 1.5f)
        {
            SmoothingMode prev = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float cx = box.X + box.Width / 2f;
            float cy = box.Y + box.Height / 2f;
            float s = Math.Min(box.Width, box.Height);
            float r = s * 0.36f;

            using (Pen pen = new Pen(color, strokeWidth))
            using (SolidBrush brush = new SolidBrush(color))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                switch (icon)
                {
                    case VectorIcon.ShieldCheck:
                    case VectorIcon.ShieldAlert:
                    case VectorIcon.ShieldLock:
                        {
                            PointF[] shield = new PointF[]
                            {
                                new PointF(cx, cy - r * 1.12f),
                                new PointF(cx + r * 0.95f, cy - r * 0.72f),
                                new PointF(cx + r * 0.85f, cy + r * 0.22f),
                                new PointF(cx, cy + r * 1.12f),
                                new PointF(cx - r * 0.85f, cy + r * 0.22f),
                                new PointF(cx - r * 0.95f, cy - r * 0.72f)
                            };
                            g.DrawPolygon(pen, shield);

                            if (icon == VectorIcon.ShieldCheck)
                            {
                                g.DrawLines(pen, new PointF[]
                                {
                                    new PointF(cx - r * 0.38f, cy + r * 0.02f),
                                    new PointF(cx - r * 0.08f, cy + r * 0.34f),
                                    new PointF(cx + r * 0.44f, cy - r * 0.26f)
                                });
                            }
                            else if (icon == VectorIcon.ShieldAlert)
                            {
                                g.DrawLine(pen, cx, cy - r * 0.42f, cx, cy + r * 0.14f);
                                g.FillEllipse(brush, cx - strokeWidth * 0.65f, cy + r * 0.38f, strokeWidth * 1.3f, strokeWidth * 1.3f);
                            }
                            else
                            {
                                RectangleF body = new RectangleF(cx - r * 0.34f, cy - r * 0.05f, r * 0.68f, r * 0.54f);
                                g.DrawRectangle(pen, body.X, body.Y, body.Width, body.Height);
                                g.DrawArc(pen, cx - r * 0.22f, cy - r * 0.42f, r * 0.44f, r * 0.44f, 180, 180);
                            }
                            break;
                        }

                    case VectorIcon.Globe:
                        {
                            g.DrawEllipse(pen, cx - r, cy - r, r * 2f, r * 2f);
                            g.DrawEllipse(pen, cx - r * 0.48f, cy - r, r * 0.96f, r * 2f);
                            g.DrawLine(pen, cx - r * 0.95f, cy, cx + r * 0.95f, cy);
                            break;
                        }

                    case VectorIcon.Refresh:
                        {
                            float ar = r * 0.88f;
                            g.DrawArc(pen, cx - ar, cy - ar, ar * 2f, ar * 2f, 35f, 285f);
                            // Arrowhead at top-right (~320 deg)
                            float ax = cx + ar * 0.76f;
                            float ay = cy - ar * 0.64f;
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(ax - r * 0.42f, ay - r * 0.06f),
                                new PointF(ax + r * 0.05f, ay + r * 0.04f),
                                new PointF(ax - r * 0.04f, ay - r * 0.44f)
                            });
                            break;
                        }

                    case VectorIcon.Eye:
                    case VectorIcon.EyeOff:
                        {
                            using (GraphicsPath eye = new GraphicsPath())
                            {
                                PointF left = new PointF(cx - r * 1.05f, cy);
                                PointF right = new PointF(cx + r * 1.05f, cy);
                                eye.AddBezier(
                                    left,
                                    new PointF(cx - r * 0.45f, cy - r * 0.82f),
                                    new PointF(cx + r * 0.45f, cy - r * 0.82f),
                                    right);
                                eye.AddBezier(
                                    right,
                                    new PointF(cx + r * 0.45f, cy + r * 0.82f),
                                    new PointF(cx - r * 0.45f, cy + r * 0.82f),
                                    left);
                                g.DrawPath(pen, eye);
                            }
                            float pr = r * 0.32f;
                            g.DrawEllipse(pen, cx - pr, cy - pr, pr * 2f, pr * 2f);
                            if (icon == VectorIcon.EyeOff)
                            {
                                g.DrawLine(pen, cx - r * 0.95f, cy + r * 0.85f, cx + r * 0.95f, cy - r * 0.85f);
                            }
                            break;
                        }

                    case VectorIcon.Lock:
                    case VectorIcon.Unlock:
                        {
                            float bw = r * 1.44f;
                            float bh = r * 1.05f;
                            float bx = cx - bw / 2f;
                            float by = cy - r * 0.08f;
                            using (GraphicsPath bp = RoundedRect(new Rectangle((int)bx, (int)by, Math.Max(4, (int)bw), Math.Max(4, (int)bh)), 2))
                            {
                                g.DrawPath(pen, bp);
                            }
                            float sw = r * 0.84f;
                            if (icon == VectorIcon.Lock)
                            {
                                g.DrawArc(pen, cx - sw / 2f, by - sw * 0.88f, sw, sw * 1.1f, 180, 180);
                                g.DrawLine(pen, cx - sw / 2f, by - sw * 0.35f, cx - sw / 2f, by);
                                g.DrawLine(pen, cx + sw / 2f, by - sw * 0.35f, cx + sw / 2f, by);
                            }
                            else
                            {
                                g.DrawArc(pen, cx - sw / 2f, by - sw * 1.05f, sw, sw * 1.1f, 180, 145);
                                g.DrawLine(pen, cx - sw / 2f, by - sw * 0.52f, cx - sw / 2f, by);
                            }
                            break;
                        }

                    case VectorIcon.Pin:
                        {
                            // Clean layered window / pin indicator
                            g.DrawLine(pen, cx - r * 0.65f, cy - r * 0.85f, cx + r * 0.65f, cy - r * 0.85f);
                            g.DrawLine(pen, cx, cy + r * 0.88f, cx, cy - r * 0.42f);
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(cx - r * 0.52f, cy + r * 0.05f),
                                new PointF(cx, cy - r * 0.48f),
                                new PointF(cx + r * 0.52f, cy + r * 0.05f)
                            });
                            break;
                        }

                    case VectorIcon.ChevronUp:
                        {
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(cx - r * 0.68f, cy + r * 0.28f),
                                new PointF(cx, cy - r * 0.38f),
                                new PointF(cx + r * 0.68f, cy + r * 0.28f)
                            });
                            break;
                        }

                    case VectorIcon.ChevronDown:
                        {
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(cx - r * 0.68f, cy - r * 0.28f),
                                new PointF(cx, cy + r * 0.38f),
                                new PointF(cx + r * 0.68f, cy - r * 0.28f)
                            });
                            break;
                        }

                    case VectorIcon.Sliders:
                        {
                            float x1 = cx - r * 0.88f;
                            float x2 = cx + r * 0.88f;
                            float yTop = cy - r * 0.58f;
                            float yMid = cy;
                            float yBot = cy + r * 0.58f;
                            float kr = Math.Max(1.6f, strokeWidth * 1.15f);

                            g.DrawLine(pen, x1, yTop, x2, yTop);
                            g.FillEllipse(brush, cx + r * 0.22f - kr, yTop - kr, kr * 2f, kr * 2f);

                            g.DrawLine(pen, x1, yMid, x2, yMid);
                            g.FillEllipse(brush, cx - r * 0.32f - kr, yMid - kr, kr * 2f, kr * 2f);

                            g.DrawLine(pen, x1, yBot, x2, yBot);
                            g.FillEllipse(brush, cx + r * 0.36f - kr, yBot - kr, kr * 2f, kr * 2f);
                            break;
                        }

                    case VectorIcon.Minimize:
                        {
                            g.DrawLine(pen, cx - r * 0.72f, cy + r * 0.12f, cx + r * 0.72f, cy + r * 0.12f);
                            break;
                        }

                    case VectorIcon.SpeakerOn:
                    case VectorIcon.SpeakerOff:
                        {
                            PointF[] cone = new PointF[]
                            {
                                new PointF(cx - r * 0.88f, cy - r * 0.32f),
                                new PointF(cx - r * 0.42f, cy - r * 0.32f),
                                new PointF(cx + r * 0.08f, cy - r * 0.78f),
                                new PointF(cx + r * 0.08f, cy + r * 0.78f),
                                new PointF(cx - r * 0.42f, cy + r * 0.32f),
                                new PointF(cx - r * 0.88f, cy + r * 0.32f)
                            };
                            g.DrawPolygon(pen, cone);

                            if (icon == VectorIcon.SpeakerOn)
                            {
                                g.DrawArc(pen, cx - r * 0.1f, cy - r * 0.55f, r * 0.85f, r * 1.1f, -45, 90);
                            }
                            else
                            {
                                g.DrawLine(pen, cx + r * 0.36f, cy - r * 0.34f, cx + r * 0.92f, cy + r * 0.34f);
                                g.DrawLine(pen, cx + r * 0.92f, cy - r * 0.34f, cx + r * 0.36f, cy + r * 0.34f);
                            }
                            break;
                        }

                    case VectorIcon.Copy:
                        {
                            float w = r * 1.1f;
                            float h = r * 1.25f;
                            g.DrawRectangle(pen, cx - r * 0.25f, cy - r * 0.35f, w, h);
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(cx - r * 0.25f, cy + r * 0.45f),
                                new PointF(cx - r * 0.72f, cy + r * 0.45f),
                                new PointF(cx - r * 0.72f, cy - r * 0.82f),
                                new PointF(cx + r * 0.38f, cy - r * 0.82f),
                                new PointF(cx + r * 0.38f, cy - r * 0.35f)
                            });
                            break;
                        }

                    case VectorIcon.TerminalLock:
                        {
                            g.DrawRectangle(pen, cx - r * 0.98f, cy - r * 0.78f, r * 1.96f, r * 1.56f);
                            g.DrawLines(pen, new PointF[]
                            {
                                new PointF(cx - r * 0.56f, cy - r * 0.28f),
                                new PointF(cx - r * 0.18f, cy + r * 0.06f),
                                new PointF(cx - r * 0.56f, cy + r * 0.40f)
                            });
                            g.DrawLine(pen, cx + r * 0.05f, cy + r * 0.40f, cx + r * 0.52f, cy + r * 0.40f);
                            break;
                        }
                }
            }

            g.SmoothingMode = prev;
        }
    }
}
