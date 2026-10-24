// Controller test page: live buttons, sticks, triggers, touchpad, gyro, report rate, rumble test.
// Data comes from Glowstick's own read thread, so it works while the controller is hidden from other programs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Glowstick
{
    internal static class TestLayout
    {
        static readonly KeyValuePair<Btn, string>[] Names =
        {
            new KeyValuePair<Btn, string>(Btn.Up, "▲"), new KeyValuePair<Btn, string>(Btn.Down, "▼"),
            new KeyValuePair<Btn, string>(Btn.Left, "◀"), new KeyValuePair<Btn, string>(Btn.Right, "▶"),
            new KeyValuePair<Btn, string>(Btn.Square, "□"), new KeyValuePair<Btn, string>(Btn.Cross, "✕"),
            new KeyValuePair<Btn, string>(Btn.Circle, "○"), new KeyValuePair<Btn, string>(Btn.Triangle, "△"),
            new KeyValuePair<Btn, string>(Btn.L1, "L1"), new KeyValuePair<Btn, string>(Btn.R1, "R1"),
            new KeyValuePair<Btn, string>(Btn.L2, "L2"), new KeyValuePair<Btn, string>(Btn.R2, "R2"),
            new KeyValuePair<Btn, string>(Btn.Share, "Share"), new KeyValuePair<Btn, string>(Btn.Options, "Options"),
            new KeyValuePair<Btn, string>(Btn.L3, "L3"), new KeyValuePair<Btn, string>(Btn.R3, "R3"),
            new KeyValuePair<Btn, string>(Btn.PS, "PS"), new KeyValuePair<Btn, string>(Btn.Touch, "Touch"),
        };

        // Labels of the pressed buttons in a DS4-layout report, in a fixed order
        public static string[] PressedButtons(byte[] raw)
        {
            Btn b = Pad.ReadButtons(raw);
            List<string> r = new List<string>();
            foreach (KeyValuePair<Btn, string> kv in Names) if ((b & kv.Key) != 0) r.Add(kv.Value);
            return r.ToArray();
        }
    }

    internal class TestPage : UserControl
    {
        readonly ComboBox picker = new ComboBox { Width = 360, HorizontalAlignment = HorizontalAlignment.Left };
        readonly PadView view = new PadView();
        readonly DispatcherTimer rumbleOff = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly TextBlock rate = new TextBlock(), battery = new TextBlock(), mode = new TextBlock(), motion = new TextBlock();
        readonly StackPanel bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        readonly StackPanel trigRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        readonly Grid stats = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        Border card;
        Controller[] list = new Controller[0];
        Controller rumbling;
        long lastListMs = -10000;

        public TestPage()
        {
            DockPanel root = new DockPanel { Margin = new Thickness(28, 20, 28, 20) };
            StackPanel top = new StackPanel();
            top.Children.Add(new TextBlock { Text = Lang.T("Controller test"), Style = Theme.Style("PageTitle") });
            top.Children.Add(picker);
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            bottom.Children.Add(new TextBlock { Text = Lang.T("Rumble (1 s):"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            bottom.Children.Add(Rumble(Lang.T("Weak motor"), 0, 255));
            bottom.Children.Add(Rumble(Lang.T("Strong motor"), 255, 0));
            bottom.Children.Add(Rumble(Lang.T("Both"), 255, 255));
            Button bat = new Button { Content = Lang.T("Battery on light bar"), Margin = new Thickness(16, 0, 0, 0) };
            bat.Click += (s, e) => { Controller c = Selected(); if (c != null) c.BatteryShowUntil = Engine.Ms + 3000; };
            bottom.Children.Add(bat);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);

            // DualSense adaptive triggers (shown enabled only for a DualSense)
            trigRow.Children.Add(new TextBlock { Text = Lang.T("DualSense triggers:"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            trigRow.Children.Add(Trig(Lang.T("Off"), DsTrigger.Off));
            trigRow.Children.Add(Trig(Lang.T("Resistance"), DsTrigger.Resistance(0x20, 0xB0)));
            trigRow.Children.Add(Trig(Lang.T("Weapon"), DsTrigger.Weapon(0x30, 0x70, 0xD0)));
            trigRow.Children.Add(Trig(Lang.T("Vibration"), DsTrigger.Vibration(0x10, 0xC0, 0x28)));
            DockPanel.SetDock(trigRow, Dock.Bottom);
            root.Children.Add(trigRow);

            // Numbers under the drawing: three small cards and a wide one with the motion sensors and raw axes
            for (int k = 0; k < 4; k++) stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(k < 3 ? 1 : 2.4, GridUnitType.Star) });
            stats.Children.Add(Stat(Lang.T("Reports/s"), rate, 0));
            stats.Children.Add(Stat(Lang.T("Battery"), battery, 1));
            stats.Children.Add(Stat(Lang.T("Mode"), mode, 2));
            motion.FontFamily = new FontFamily("Consolas");
            stats.Children.Add(Stat(null, motion, 3));
            DockPanel.SetDock(stats, Dock.Bottom);
            root.Children.Add(stats);

            card = new Border { Style = Theme.Style("CardBox"), Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(10),
                Child = new Viewbox { Child = view, Stretch = Stretch.Uniform } };
            root.Children.Add(card);
            Content = root;

            rumbleOff.Tick += (s, e) => StopRumble();
            IsVisibleChanged += (s, e) => { if (!IsVisible) StopRumble(); };   // leaving the page — like closing the old test window
        }

        // label null — the value is a multi-line monospaced block
        static FrameworkElement Stat(string label, TextBlock value, int col)
        {
            StackPanel p = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            if (label != null)
            {
                p.Children.Add(new TextBlock { Text = label, Style = Theme.Style("MutedText") });
                value.FontSize = 16; value.FontWeight = FontWeights.SemiBold;
            }
            else value.FontSize = 12;
            value.TextTrimming = TextTrimming.CharacterEllipsis;
            p.Children.Add(value);
            Border b = new Border { Style = Theme.Style("CardBox"), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(col == 0 ? 0 : 8, 0, 0, 0), Child = p };
            Grid.SetColumn(b, col);
            return b;
        }

        Button Trig(string text, byte[] effect)
        {
            Button b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (s, e) => { Controller c = Selected(); if (c != null) c.SetTriggers(effect, effect); };
            return b;
        }

        Button Rumble(string text, byte large, byte small)
        {
            Button b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (s, e) =>
            {
                Controller c = Selected();
                if (c == null) return;
                if (rumbling != null && rumbling != c) rumbling.TestRumble(0, 0);
                rumbling = c; c.TestRumble(large, small);
                rumbleOff.Stop(); rumbleOff.Start();
            };
            return b;
        }

        void StopRumble()
        {
            rumbleOff.Stop();
            if (rumbling != null) rumbling.TestRumble(0, 0);
            rumbling = null;
        }

        Controller Selected()
        {
            int i = picker.SelectedIndex;
            return i >= 0 && i < list.Length ? list[i] : null;
        }

        void RefreshList()
        {
            if (Engine.Ms - lastListMs < 1000) return;
            lastListMs = Engine.Ms;
            Controller[] now = Engine.Controllers();
            bool same = now.Length == list.Length;
            for (int k = 0; same && k < now.Length; k++) same = now[k] == list[k];
            if (same) return;
            Controller sel = Selected();
            list = now;
            picker.Items.Clear();
            for (int k = 0; k < list.Length; k++) picker.Items.Add(Lang.F("Controller {0}", k + 1) + " · " + list[k].Model + " · " + (list[k].Bluetooth ? "Bluetooth" : "USB"));
            int idx = Array.IndexOf(list, sel);
            if (list.Length > 0) picker.SelectedIndex = idx >= 0 ? idx : 0;
        }

        public void OnTick()
        {
            RefreshList();
            Controller c = Selected();
            view.Show(c);
            ShowNumbers(c);
            // No controller — the whole page is shown clearly disabled (the drawing keeps its own "connect a controller" note)
            bool any = c != null;
            if (picker.IsEnabled != any)
            {
                picker.IsEnabled = bottom.IsEnabled = stats.IsEnabled = any;
                picker.Opacity = bottom.Opacity = stats.Opacity = any ? 1 : 0.4;
                card.Opacity = any ? 1 : 0.6;
            }
            // Triggers only make sense on a DualSense
            bool ds = c != null && c.DualSense;
            if (trigRow.IsEnabled != ds) { trigRow.IsEnabled = ds; trigRow.Opacity = ds ? 1 : 0.4; }
        }

        void ShowNumbers(Controller c)
        {
            if (c == null) { rate.Text = battery.Text = mode.Text = "—"; motion.Text = ""; return; }
            rate.Text = c.ReportRate.ToString();
            string bat = c.Battery < 0 ? "—" : c.Battery + "%" + (c.Charging ? " ⚡" : "");
            string left = UiFormat.TimeLeft(c.Charging, c.HoursLeft, c.HoursToFull);
            if (left != "") bat += "  " + left;
            battery.Text = bat;
            mode.Text = c.Virtual ? Lang.T("game (virtual pad)") : Lang.T("light bar only");
            if (!view.HasData) { motion.Text = ""; return; }
            Pad p = view.LastPad;
            // Monospaced: labels (in any language) are padded to the same width
            string[] names = { Lang.T("Gyro"), Lang.T("Accel."), Lang.T("Sticks"), Lang.T("Triggers") };
            int w = 0; foreach (string s in names) w = Math.Max(w, s.Length);
            Func<int, string> N = i => names[i].PadRight(w + 2);
            motion.Text =
                string.Format(N(0) + "X {0,6}  Y {1,6}  Z {2,6}\n", p.GyroX, p.GyroY, p.GyroZ) +
                string.Format(N(1) + "X {0,6}  Y {1,6}  Z {2,6}\n", p.AccelX, p.AccelY, p.AccelZ) +
                string.Format(N(2) + "L {0,3},{1,3}   R {2,3},{3,3}\n", p.LX, p.LY, p.RX, p.RY) +
                string.Format(N(3) + "L2 {0,3}   R2 {1,3}", p.L2, p.R2);
        }
    }

    // The controller drawn as a DualShock 4: every path of Dualshock_4_Layout.svg (PadSkin) in the file's own order, in the
    // app's dark colors, with the pressed state painted over the parts that react — each in its own color with a glow: the
    // light bar in its current color, buttons, sticks, triggers as gauges (L2/R2 are not in the file), touchpad fingers.
    // Fixed 600×376 space — the Viewbox scales it.
    internal class PadView : FrameworkElement
    {
        readonly byte[] raw = new byte[63];
        Controller c;
        public bool HasData { get; private set; }
        public Pad LastPad { get; private set; }
        public Rgb LightBar;   // the color drawn on the light bar (from the controller; settable for previews)

        static readonly Brush BodyB = Frozen(Color.FromRgb(0x30, 0x30, 0x38)), InsetB = Frozen(Color.FromRgb(0x22, 0x22, 0x29)),
            KeyB = Frozen(Color.FromRgb(0x3C, 0x3C, 0x46)), RingB = Frozen(Color.FromRgb(0x2C, 0x2C, 0x34)), EdgeB = Frozen(Color.FromRgb(0x58, 0x58, 0x66)),
            ArrowB = Frozen(Color.FromRgb(0x6A, 0x6A, 0x78)), TextB = Frozen(Color.FromRgb(0xA0, 0xA0, 0xB0)), LogoB = Frozen(Color.FromRgb(0xC8, 0xC8, 0xD4)),
            DotsB = Frozen(Color.FromRgb(0x8A, 0x8A, 0x98)), Muted = Frozen(Color.FromRgb(0x77, 0x77, 0x88));
        // The color of a pressed part
        static readonly Color Tri = Color.FromRgb(0x4A, 0xDE, 0x9B), Cir = Color.FromRgb(0xFF, 0x6B, 0x81), Crs = Color.FromRgb(0x7A, 0xB2, 0xFF), Sqr = Color.FromRgb(0xF4, 0x9A, 0xD6),
            DPadC = Color.FromRgb(0x5B, 0xC0, 0xEB), BumperC = Color.FromRgb(0xA8, 0x99, 0xF5), MenuC = Color.FromRgb(0xF6, 0xC7, 0x60), PsC = Color.FromRgb(0x6E, 0xA8, 0xFF),
            PadC = Color.FromRgb(0x4F, 0xD1, 0xC5), StickC = Color.FromRgb(0xF2, 0xA6, 0x5A);
        static readonly Typeface Ui = new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        static readonly Dictionary<double, Pen> Pens = new Dictionary<double, Pen>();

        public PadView() { Width = 600; Height = 376; }

        static Brush Frozen(Color c) { SolidColorBrush b = new SolidColorBrush(c); b.Freeze(); return b; }

        // The outline pen of the drawing (width in drawing units): miter joins, flat caps, as in the file
        static Pen Edge(double w)
        {
            Pen p;
            if (!Pens.TryGetValue(w, out p)) { p = new Pen(EdgeB, w) { MiterLimit = 4 }; p.Freeze(); Pens[w] = p; }
            return p;
        }

        static Pen Coloured(Color col, double w) { return new Pen(new SolidColorBrush(col), w) { MiterLimit = 4 }; }

        public void Show(Controller ctl)
        {
            c = ctl;
            bool had = HasData;
            HasData = c != null && c.CopyLast(raw);
            if (HasData)
            {
                Pad old = LastPad; Rgb oldLight = LightBar;
                LastPad = Pad.Parse(raw); LightBar = c.Out;
                // The drawing shows buttons, sticks, triggers, fingers and the light bar — not the motion sensors, whose noise
                // changes every report: redraw only when something drawn has changed
                if (had && SameDrawing(old, LastPad) && oldLight.R == LightBar.R && oldLight.G == LightBar.G && oldLight.B == LightBar.B) return;
            }
            InvalidateVisual();
        }

        static bool SameDrawing(Pad a, Pad b)
        {
            return a.Buttons == b.Buttons && a.LX == b.LX && a.LY == b.LY && a.RX == b.RX && a.RY == b.RY && a.L2 == b.L2 && a.R2 == b.R2
                && a.Touch1 == b.Touch1 && a.Touch2 == b.Touch2 && a.T1X == b.T1X && a.T1Y == b.T1Y && a.T2X == b.T2X && a.T2Y == b.T2Y;
        }

        // For previews: draw this report without a controller
        public void ShowReport(byte[] report, Rgb light)
        {
            c = null; HasData = true; LastPad = Pad.Parse(report); LightBar = light;
            InvalidateVisual();
        }

        FormattedText Txt(string s, double size, Brush b)
        {
            return new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Ui, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        void Label(DrawingContext g, string s, Point center, double size, Brush b)
        {
            FormattedText t = Txt(s, size, b);
            g.DrawText(t, new Point(center.X - t.Width / 2, center.Y - t.Height / 2));
        }

        static void Glow(DrawingContext g, Point at, double r, Color col)
        {
            RadialGradientBrush br = new RadialGradientBrush(Color.FromArgb(0x90, col.R, col.G, col.B), Color.FromArgb(0, col.R, col.G, col.B));
            g.DrawEllipse(br, null, at, r, r);
        }

        protected override void OnRender(DrawingContext g)
        {
            g.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, Width, Height));
            if (!HasData)
            {
                if (c == null)
                {
                    Label(g, Lang.T("No controller connected."), new Point(Width / 2, Height / 2 - 14), 16, Theme.Brush("Text"));
                    Label(g, Lang.T("Plug in a DualShock 4 or DualSense via USB or Bluetooth to test it."), new Point(Width / 2, Height / 2 + 12), 12.5, Theme.Brush("Muted"));
                }
                else Label(g, Lang.T("Waiting for data from the controller…"), new Point(Width / 2, Height / 2), 16, Theme.Brush("Muted"));
                return;
            }
            Pad p = LastPad;
            Btn b = p.Buttons;
            bool ds = c != null && c.DualSense;

            // The triggers (gauges) sit behind the bumpers
            Trigger(g, "L2", p.L2, new Rect(99, 3, 67.5, 22));
            Trigger(g, "R2", p.R2, new Rect(433.5, 3, 67.5, 22));

            foreach (SkinPart s in PadSkin.Parts)
            {
                // Left out: the two gray rings inside each stick cap, the d-pad's hub circle, the second outline of each stick well
                if (s.Id == "path4031-3" || s.Id == "path4031" || s.Id == "path4031-3-2" || s.Id == "path4031-7") continue;
                if (s.Id == "path3190" || s.Id == "path4166-3-4-1-0-22" || s.Id == "path4166-3-4-1-0-22-4") continue;
                if (ds && IsShareText(s.Id)) continue;   // a DualSense has Create instead of Share

                Brush fill; Pen pen;
                BaseStyle(s, out fill, out pen);
                Color? lit = null;
                bool stick = false;
                Point cap = new Point(), capCenter = new Point();
                double capScale = 1;

                switch (s.Id)
                {
                    case "rect4250": if ((b & Btn.L1) != 0) lit = BumperC; break;
                    case "rect4250-9": if ((b & Btn.R1) != 0) lit = BumperC; break;
                    case "rect3842-7":
                        if ((b & Btn.Touch) != 0)
                        {
                            // A soft glow: the outline again, wider and fainter
                            foreach (double w in new[] { 12.0, 8.0, 5.0 })
                                g.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0x26, PadC.R, PadC.G, PadC.B)), w) { LineJoin = PenLineJoin.Round }, s.Shape);
                            pen = Coloured(PadC, 2.5);
                        }
                        break;
                    case "rect4086-6": if ((b & Btn.Up) != 0) lit = DPadC; break;
                    case "rect4086": if ((b & Btn.Down) != 0) lit = DPadC; break;
                    case "rect4086-1": if ((b & Btn.Right) != 0) lit = DPadC; break;
                    case "rect4086-17": if ((b & Btn.Left) != 0) lit = DPadC; break;
                    case "path2995": if ((b & Btn.Share) != 0) lit = MenuC; break;
                    case "path2995-7": if ((b & Btn.Options) != 0) lit = MenuC; break;
                    case "path3840": if ((b & Btn.PS) != 0) lit = PsC; break;
                    case "path7-0-5": case "path9": case "path9-8": if ((b & Btn.PS) != 0) fill = Brushes.White; break;
                    // Face buttons: pressed — filled with the PlayStation color and glowing; the symbol turns white
                    case "path3038": if ((b & Btn.Triangle) != 0) lit = Tri; break;
                    case "path3038-1": if ((b & Btn.Cross) != 0) lit = Crs; break;
                    case "path3038-4": if ((b & Btn.Square) != 0) lit = Sqr; break;
                    case "path3038-6": if ((b & Btn.Circle) != 0) lit = Cir; break;
                    case "rect4554-1": if ((b & Btn.Triangle) != 0) pen = Coloured(Colors.White, s.Width); break;
                    case "path4552": if ((b & Btn.Circle) != 0) pen = Coloured(Colors.White, s.Width); break;
                    case "path4532": case "path4532-0": if ((b & Btn.Cross) != 0) pen = Coloured(Colors.White, s.Width); break;
                    case "rect4554": if ((b & Btn.Square) != 0) pen = Coloured(Colors.White, s.Width); break;
                    // Each stick: one round well (its edge lights up on L3 / R3), a ring that stays, a smaller cap that moves
                    case "path4295-0-7": Well(g, new Point(212.4, 199)); continue;
                    case "path4295-0-7-4": Well(g, new Point(388.5, 199)); continue;
                    case "path4166-3-4-13-7": stick = true; capCenter = new Point(212.4, 199); capScale = RingScale; break;
                    case "path4031-4": stick = true; capCenter = new Point(212.4, 199); cap = StickOffset(p.LX, p.LY); capScale = CapScale; if ((b & Btn.L3) != 0) lit = StickC; break;
                    case "path4166-3-4-13-7-1": stick = true; capCenter = new Point(388.5, 199); capScale = RingScale; break;
                    case "path4031-4-7": stick = true; capCenter = new Point(388.5, 199); cap = StickOffset(p.RX, p.RY); capScale = CapScale; if ((b & Btn.R3) != 0) lit = StickC; break;
                }
                if (lit.HasValue)
                {
                    Rect r = s.Shape.Bounds;
                    Point at = stick ? new Point(capCenter.X + cap.X, capCenter.Y + cap.Y) : new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
                    Glow(g, at, stick ? 36 : (r.Width + r.Height) / 2 * 0.9, lit.Value);
                    fill = new SolidColorBrush(lit.Value);
                }

                if (stick)
                {
                    Matrix m = Matrix.Identity;
                    m.Translate(-capCenter.X, -capCenter.Y); m.Scale(capScale, capScale); m.Translate(capCenter.X + cap.X, capCenter.Y + cap.Y);
                    g.PushTransform(new MatrixTransform(m));
                }
                if (s.Opacity < 1) g.PushOpacity(s.Opacity);
                if (s.Clip != null) g.PushClip(s.Clip);
                g.DrawGeometry(fill, pen, s.Shape);
                if (s.Clip != null) g.Pop();
                if (s.Opacity < 1) g.Pop();
                if (stick) g.Pop();

                if (s.Id == "rect3842-4-9") { DrawLightBar(g); Touchpad(g, p); }
            }
            if (ds) Label(g, "CREATE", new Point(188.9, 52), 5.6, TextB);
        }

        const double RingScale = 0.9, CapScale = 0.69, Travel = 9;   // the ring is 10% smaller than in the file, the cap smaller still

        static bool IsShareText(string id) { return id == "path3204" || id == "path3206" || id == "path3208" || id == "path3210" || id == "path3212"; }

        // The colors of a part at rest: the app's dark ones in place of the file's gray
        static void BaseStyle(SkinPart s, out Brush fill, out Pen pen)
        {
            string id = s.Id;
            pen = s.Width > 0 ? Edge(s.Width) : null;
            if (id.StartsWith("rect4272", StringComparison.Ordinal)) fill = BodyB;
            else if (id == "rect3842-7" || id == "path4166-3" || id == "path4166") fill = InsetB;
            else if (id.StartsWith("rect3996", StringComparison.Ordinal)) fill = ArrowB;
            else if (id.StartsWith("path3864", StringComparison.Ordinal)) { fill = InsetB; pen = new Pen(DotsB, s.Width) { MiterLimit = 4 }; }
            else if (id == "rect3842-4-9") fill = DotsB;
            else if (id == "path7-0-5" || id == "path9" || id == "path9-8") fill = LogoB;
            else if (s.Fill == 2) fill = TextB;   // SHARE / OPTIONS
            else if (id == "rect4554-1" || id == "path4552" || id == "path4532" || id == "path4532-0" || id == "rect4554")
            {
                fill = null;
                pen = Coloured(id == "rect4554-1" ? Tri : id == "path4552" ? Cir : id == "rect4554" ? Sqr : Crs, s.Width);
            }
            else if (id == "path4166-3-4-13-7" || id == "path4166-3-4-13-7-1") fill = RingB;
            else fill = KeyB;
        }

        static Point StickOffset(byte x, byte y)
        {
            return new Point((x - 127.5) / 127.5 * Travel, (y - 127.5) / 127.5 * Travel);
        }

        // The stick well: a full circle centered on the stick (it does not light up — the cap does)
        static void Well(DrawingContext g, Point at)
        {
            g.DrawEllipse(InsetB, Edge(1.2), at, 50, 50);
        }

        // Light bar: the controller's current color, with a soft glow, along the top of the touchpad
        void DrawLightBar(DrawingContext g)
        {
            Color lb = ColorMath.ToMedia(LightBar);
            Rect bar = new Rect(226, 49.5, 150, 6);
            g.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x55, lb.R, lb.G, lb.B)), null, new Rect(bar.X - 4, bar.Y - 3, bar.Width + 8, bar.Height + 6), 6, 6);
            g.DrawRoundedRectangle(new SolidColorBrush(lb), null, bar, 3, 3);
        }

        void Touchpad(DrawingContext g, Pad p)
        {
            Rect tp = new Rect(213.5, 45.2, 174.9, 95.9);
            Finger(g, tp, p.Touch1, p.T1X, p.T1Y, Colors.Gold);
            Finger(g, tp, p.Touch2, p.T2X, p.T2Y, Colors.LimeGreen);
            if (!p.Touch1 && !p.Touch2) Label(g, Lang.T("touchpad"), new Point(tp.X + tp.Width / 2, tp.Y + tp.Height / 2), 11, Muted);
        }

        void Trigger(DrawingContext g, string name, byte v, Rect r)
        {
            g.DrawRoundedRectangle(InsetB, Edge(1.2), r, 6, 6);
            if (v > 0)
            {
                LinearGradientBrush fill = new LinearGradientBrush(Color.FromRgb(0x3B, 0x7B, 0xD8), Color.FromRgb(0x7A, 0xC0, 0xFF), 0);
                g.DrawRoundedRectangle(fill, null, new Rect(r.X + 1.5, r.Y + 1.5, Math.Max(9, (r.Width - 3) * v / 255), r.Height - 3), 4.5, 4.5);
            }
            Label(g, name + "  " + v, new Point(r.X + r.Width / 2, r.Y + r.Height / 2), 9, Theme.Brush("Text"));
        }

        static void Finger(DrawingContext g, Rect tp, bool on, int x, int y, Color col)
        {
            if (!on) return;
            Point at = new Point(tp.X + x * tp.Width / Pad.TouchW, tp.Y + y * tp.Height / Pad.TouchH);
            Glow(g, at, 14, col);
            g.DrawEllipse(new SolidColorBrush(col), null, at, 5, 5);
        }
    }
}
