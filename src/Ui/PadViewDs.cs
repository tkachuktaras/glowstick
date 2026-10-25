// The controller drawn as a DualSense — the test page's picture when the selected controller is one. It is Sony's DualSense
// line art, the front view of its coloured drawing (PadArtDs.cs: every path with its color, in the units of the file), white
// as Sony draws it. The state is painted over the fills and under the lines: the light bar, the pressed
// parts in color with a glow, the sticks' dimples moved, touchpad fingers. The lines are drawn a little thicker, as in the
// DualShock 4 picture. Scaled into PadView's 600×376 space.
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Glowstick
{
    internal partial class PadView
    {
        const double DsScale = 1.05, DsX = 61.7, DsY = 46, DsStickTravel = 5, DsLine = 0.8, DsBodyR = 20.9, DsMidR = 14.2, DsPitR = 24.1, DsThick = 2.3, DsPitDy = 0;
        static readonly Color MuteC = Color.FromRgb(0xFF, 0x8A, 0x3D);

        // Indexes of the parts in PadArtDs.Paths (the order of the PDF): fills first, then the lines and symbols
        const int DsBody = 0, DsBumperR = 1, DsBumperL = 2, DsPanel = 3, DsCross = 4, DsCircle = 5, DsTriangle = 6, DsSquare = 7,
            DsDpadDown = 8, DsDpadRight = 9, DsDpadUp = 10, DsDpadLeft = 11, DsFills = 12,
            DsCreate = 57, DsOptions = 47, DsMute = 50, DsMuteLed = 49;
        static readonly int[] DsLogo = { 12, 13, 14 };
        // Each stick: the dimple moves with the stick; the heavy ring around it is not drawn
        const int DsDimpleL = 56, DsDimpleR = 53, DsRingL = 54, DsRingR = 51;

        // The colors: Sony's own (white)
        sealed class DsTheme
        {
            public readonly Brush Body, Panel, Bumper, Key, Line, Pad, PadOn, StickBody, StickMid;
            public readonly Pen LinePen, StrokePen, LogoPen;
            public DsTheme(int body, int panel, int bumper, int key, int line, int pad, int padOn)
            {
                Body = Frozen(Rgb(body)); Panel = Frozen(Rgb(panel)); Bumper = Frozen(Rgb(bumper)); Key = Frozen(Rgb(key));
                Line = Frozen(Rgb(line)); Pad = Frozen(Rgb(pad)); PadOn = Frozen(Rgb(padOn));
                StickBody = Frozen(Lighter(Rgb(panel), 0x0C)); StickMid = Frozen(Lighter(Rgb(panel), 0x1A));   // the stick: the panel, a little lighter
                LinePen = new Pen(Line, DsLine) { LineJoin = PenLineJoin.Round }; LinePen.Freeze();
                StrokePen = new Pen(Line, 0.25 + DsLine) { LineJoin = PenLineJoin.Round }; StrokePen.Freeze();
                LogoPen = new Pen(Frozen(Rgb(panel)), 0.3) { LineJoin = PenLineJoin.Round }; LogoPen.Freeze();   // the logo: the panel's color along its edge makes it a hair thinner
            }
            static Color Rgb(int h) { return Color.FromRgb((byte)(h >> 16), (byte)(h >> 8), (byte)h); }
            static Color Lighter(Color c, int d) { return Color.FromRgb((byte)Math.Min(255, c.R + d), (byte)Math.Min(255, c.G + d), (byte)Math.Min(255, c.B + d)); }
        }
        static readonly DsTheme DsWhite = new DsTheme(0xE8ECEF, 0x111B25, 0x111B25, 0xDEE2E5, 0x787878, 0xE8ECEF, 0xB2EBE4);

        // Parsed lazily, once — the strings are long
        static class DsGeo
        {
            public static readonly Geometry[] Art, Hit;
            public static readonly bool[] Tiny;
            public static readonly Geometry Pad, Bar;
            public static readonly Rect PadBox;
            static DsGeo()
            {
                Art = new Geometry[PadArtDs.Paths.Length]; Hit = new Geometry[Art.Length];
                Tiny = new bool[Art.Length];
                for (int i = 0; i < Art.Length; i++)
                {
                    Art[i] = G(PadArtDs.Paths[i]); Hit[i] = G(PadArtDs.Hit[i]);
                    Tiny[i] = Math.Max(Art[i].Bounds.Width, Art[i].Bounds.Height) < 7.5;
                }
                Pad = G(PadArtDs.Pad); Bar = G(PadArtDs.Bar);
                PadBox = Pad.Bounds;
            }
            static Geometry G(string d) { Geometry g = Geometry.Parse(d); g.Freeze(); return g; }
        }

        // The PlayStation logo in its original colors: the P red, each swoosh of the S in two colors
        static readonly Brush PsRed = Frozen(Color.FromRgb(0xE8, 0x35, 0x3F)),
            PsLeft = Split(Color.FromRgb(0xF5, 0x9A, 0x1F), Color.FromRgb(0x3C, 0x9E, 0x3F)),
            PsRight = Split(Color.FromRgb(0x3C, 0x9E, 0x3F), Color.FromRgb(0x2E, 0x6B, 0xD6));

        static Brush Split(Color a, Color b)
        {
            LinearGradientBrush br = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            br.GradientStops.Add(new GradientStop(a, 0)); br.GradientStops.Add(new GradientStop(a, 0.5));
            br.GradientStops.Add(new GradientStop(b, 0.5)); br.GradientStops.Add(new GradientStop(b, 1));
            br.Freeze();
            return br;
        }

        static readonly Color PsRedC = Color.FromRgb(0xE8, 0x35, 0x3F), PsOrangeC = Color.FromRgb(0xF5, 0x9A, 0x1F),
            PsGreenC = Color.FromRgb(0x3C, 0x9E, 0x3F), PsBlueC = Color.FromRgb(0x2E, 0x6B, 0xD6);

        // The glow of the pressed logo: the P in red, each swoosh in its two colors (left half, right half)
        static void PsGlow(DrawingContext g)
        {
            Rect p = DsGeo.Art[DsLogo[0]].Bounds, r = DsGeo.Art[DsLogo[1]].Bounds, l = DsGeo.Art[DsLogo[2]].Bounds;
            Glow(g, new Point(p.X + p.Width / 2, p.Y + p.Height / 2), 15, PsRedC);
            Glow(g, new Point(l.X + l.Width * 0.25, l.Y + l.Height / 2), 8, PsOrangeC);
            Glow(g, new Point(l.X + l.Width * 0.75, l.Y + l.Height / 2), 8, PsGreenC);
            Glow(g, new Point(r.X + r.Width * 0.25, r.Y + r.Height / 2), 8, PsGreenC);
            Glow(g, new Point(r.X + r.Width * 0.75, r.Y + r.Height / 2), 8, PsBlueC);
        }

        static Brush PsLogoBrush(int i) { return i == DsLogo[0] ? PsRed : i == DsLogo[1] ? PsRight : PsLeft; }

        // A part's pressed state: a glow and a filled shape in color, over its fill and under the lines
        readonly List<KeyValuePair<Geometry, Color>> dsEdges = new List<KeyValuePair<Geometry, Color>>();   // the pressed parts, to outline over the lines

        void DsLit(DrawingContext g, Geometry shape, Color col)
        {
            dsEdges.Add(new KeyValuePair<Geometry, Color>(shape, col));
            Rect r = shape.Bounds;
            Glow(g, new Point(r.X + r.Width / 2, r.Y + r.Height / 2), (r.Width + r.Height) / 2 * 0.9, col);
            g.DrawGeometry(new SolidColorBrush(col), null, shape);
        }

        void DrawDualSense(DrawingContext g, Pad p, Btn b)
        {
            DsTheme t = DsWhite;
            Geometry[] hit = DsGeo.Hit, art = DsGeo.Art;
            dsEdges.Clear();
            g.PushTransform(new MatrixTransform(DsScale, 0, 0, DsScale, DsX, DsY));

            // Fills: the body, the bumpers, the dark panel, the keys
            for (int i = 0; i < DsFills; i++)
                g.DrawGeometry(i == DsBody ? t.Body : i == DsPanel ? t.Panel : i <= DsBumperL ? t.Bumper : t.Key, null, art[i]);

            // The light bar: the strip between the touchpad and its frame, in the controller's color
            Color lb = ColorMath.ToMedia(LightBar);
            Pen halo = new Pen(new SolidColorBrush(Color.FromArgb(0x55, lb.R, lb.G, lb.B)), 7) { LineJoin = PenLineJoin.Round };
            g.DrawGeometry(null, halo, DsGeo.Bar);
            g.DrawGeometry(new SolidColorBrush(lb), null, DsGeo.Bar);
            g.DrawGeometry((b & Btn.Touch) != 0 ? t.PadOn : t.Pad, null, DsGeo.Pad);

            if ((b & Btn.L1) != 0) DsLit(g, hit[DsBumperL], BumperC);
            if ((b & Btn.R1) != 0) DsLit(g, hit[DsBumperR], BumperC);
            if ((b & Btn.Triangle) != 0) DsLit(g, hit[DsTriangle], Tri);
            if ((b & Btn.Square) != 0) DsLit(g, hit[DsSquare], Sqr);
            if ((b & Btn.Circle) != 0) DsLit(g, hit[DsCircle], Cir);
            if ((b & Btn.Cross) != 0) DsLit(g, hit[DsCross], Crs);
            if ((b & Btn.Up) != 0) DsLit(g, hit[DsDpadUp], DPadC);
            if ((b & Btn.Down) != 0) DsLit(g, hit[DsDpadDown], DPadC);
            if ((b & Btn.Left) != 0) DsLit(g, hit[DsDpadLeft], DPadC);
            if ((b & Btn.Right) != 0) DsLit(g, hit[DsDpadRight], DPadC);
            if ((b & Btn.Share) != 0) DsLit(g, hit[DsCreate], MenuC);     // Create is Share in the DS4-layout report
            if ((b & Btn.Options) != 0) DsLit(g, hit[DsOptions], MenuC);
            if (c != null && c.MuteHeld) DsLit(g, hit[DsMute], MuteC);
            if (c != null && c.MuteLed == 1) DsLit(g, hit[DsMuteLed], MuteC);
            bool ps = (b & Btn.PS) != 0;
            if (ps) PsGlow(g);   // no disk behind the logo: each of its colors glows

            // The lines and symbols, a little thicker than in the file
            for (int i = DsFills; i < art.Length; i++)
            {
                if (i == DsDimpleL || i == DsDimpleR || i == DsRingL || i == DsRingR) continue;
                if (PadArtDs.Kinds[i] == 'S') g.DrawGeometry(null, t.StrokePen, art[i]);
                else if (ps && Array.IndexOf(DsLogo, i) >= 0) g.DrawGeometry(PsLogoBrush(i), null, art[i]);   // pressed: the logo in its original colors
                else g.DrawGeometry(t.Line, Array.IndexOf(DsLogo, i) >= 0 ? t.LogoPen : DsGeo.Tiny[i] ? null : t.LinePen, art[i]);   // the smallest marks stay as thin as in the file
            }

            // Everything drawn inside a pressed part — its outline, its symbol, the edges it shares with the body — turns white:
            // the lines are drawn again in white, only within the part (and the width of its outline around it)
            if (dsEdges.Count > 0)
            {
                Pen whiteLine = new Pen(Brushes.White, DsLine) { LineJoin = PenLineJoin.Round }, whiteStroke = new Pen(Brushes.White, 0.25 + DsLine) { LineJoin = PenLineJoin.Round };
                foreach (KeyValuePair<Geometry, Color> e in dsEdges)
                {
                    g.PushClip(new CombinedGeometry(GeometryCombineMode.Union, e.Key, e.Key.GetWidenedPathGeometry(new Pen(Brushes.Black, 3))));
                    for (int i = DsFills; i < art.Length; i++)
                    {
                        if (i == DsDimpleL || i == DsDimpleR || i == DsRingL || i == DsRingR || Array.IndexOf(DsLogo, i) >= 0) continue;
                        if (PadArtDs.Kinds[i] == 'S') g.DrawGeometry(null, whiteStroke, art[i]);
                        else g.DrawGeometry(Brushes.White, DsGeo.Tiny[i] ? null : whiteLine, art[i]);
                    }
                    g.Pop();
                }
            }

            // The sticks: the dimple (it hides what is behind it) moves with the stick, lights up on L3 / R3
            DsStick(g, t, DsDimpleL, p.LX, p.LY, (b & Btn.L3) != 0);
            DsStick(g, t, DsDimpleR, p.RX, p.RY, (b & Btn.R3) != 0);

            // The touchpad: fingers
            Finger(g, DsGeo.PadBox, p.Touch1, p.T1X, p.T1Y, Colors.Gold, 0.8);
            Finger(g, DsGeo.PadBox, p.Touch2, p.T2X, p.T2Y, Colors.LimeGreen, 0.8);
            g.Pop();
        }

        // A stick, laid out as the DualShock 4's relative to the outer ring of the drawing: the dark pit stays, the stick (a body and a lighter middle) slides over it
        void DsStick(DrawingContext g, DsTheme t, int dimple, byte x, byte y, bool pressed)
        {
            Rect d = DsGeo.Art[dimple].Bounds;
            Point c0 = new Point(d.X + d.Width / 2, d.Y + d.Height / 2);
            g.DrawEllipse(PitB, null, new Point(c0.X, c0.Y + DsPitDy), DsPitR, DsPitR);
            g.PushTransform(new TranslateTransform((x - 127.5) / 127.5 * DsStickTravel, (y - 127.5) / 127.5 * DsStickTravel));
            Brush body = t.StickBody, mid = t.StickMid;
            if (pressed)
            {
                Glow(g, c0, 30, StickC);
                body = new SolidColorBrush(StickC);
                mid = new SolidColorBrush(Color.FromRgb((byte)((StickC.R * 3 + 255) / 4), (byte)((StickC.G * 3 + 255) / 4), (byte)((StickC.B * 3 + 255) / 4)));
            }
            g.DrawEllipse(PitB, null, new Point(c0.X, c0.Y + DsThick), DsBodyR, DsBodyR);   // volume: the edge under the stick
            Pen edge = pressed ? new Pen(new SolidColorBrush(LitEdge(StickC)), 0.9) : t.LinePen;
            g.DrawEllipse(body, edge, c0, DsBodyR, DsBodyR);
            g.DrawEllipse(mid, edge, c0, DsMidR, DsMidR);
            g.Pop();
        }
    }
}
