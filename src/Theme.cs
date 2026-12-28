using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace SlimeChiChiChi
{
    internal static class Theme
    {
        public const float DesignWidth = 1200f;
        public const float DesignHeight = 780f;
        public const float SidebarWidth = 208f;
        public const float TitleBarHeight = 48f;
        public const float ContentX = SidebarWidth + 24f;
        public const float ContentRight = DesignWidth - 24f;
        public const float ContentWidth = ContentRight - ContentX;

        // Slime-inspired Liquid Glass palette (v4 "liquid glass"):
        // body #B0CAFD, highlight #E1EFFF, cap #383861, tassel #F0D694.
        public static readonly Color BgTop = Color.FromArgb(255, 8, 12, 30);
        public static readonly Color BgMid = Color.FromArgb(255, 14, 22, 54);
        public static readonly Color BgBottom = Color.FromArgb(255, 7, 11, 28);
        public static readonly Color SidebarBg = Color.FromArgb(210, 12, 18, 38);
        public static readonly Color SidebarBorder = Color.FromArgb(46, 176, 202, 253);

        public static readonly Color SurfaceTop = Color.FromArgb(255, 26, 40, 78);
        public static readonly Color SurfaceBottom = Color.FromArgb(255, 16, 25, 52);
        public static readonly Color SurfaceHover = Color.FromArgb(255, 28, 42, 78);
        public static readonly Color SurfaceDeep = Color.FromArgb(255, 12, 19, 38);
        public static readonly Color Border = Color.FromArgb(65, 110, 138, 210);
        public static readonly Color BorderHighlight = Color.FromArgb(95, 190, 214, 255);
        public static readonly Color Divider = Color.FromArgb(42, 145, 172, 235);

        public static readonly Color TextMain = Color.FromArgb(255, 244, 248, 255);
        public static readonly Color TextSecondary = Color.FromArgb(255, 182, 197, 232);
        public static readonly Color TextMuted = Color.FromArgb(255, 124, 142, 184);

        public static readonly Color Accent = Color.FromArgb(255, 176, 202, 253);       // Slime body blue-violet
        public static readonly Color AccentHi = Color.FromArgb(255, 225, 239, 255);     // Slime highlight
        public static readonly Color AccentDark = Color.FromArgb(255, 16, 26, 52);      // Deep ink on accent button
        public static readonly Color AccentBlue = Color.FromArgb(255, 126, 170, 255);   // Vivid sky blue
        public static readonly Color AccentViolet = Color.FromArgb(255, 168, 152, 255); // Soft lavender
        public static readonly Color AccentMint = Color.FromArgb(255, 122, 226, 206);   // Soft seafoam mint
        public static readonly Color Warn = Color.FromArgb(255, 240, 214, 148);         // Tassel warm gold
        public static readonly Color Danger = Color.FromArgb(255, 255, 146, 164);       // Soft coral rose
        public static readonly Color White = Color.FromArgb(255, 255, 255, 255);

        public static GraphicsPath RoundedRect(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            if (radius <= 0.1f || rect.Width <= 0f || rect.Height <= 0f)
            {
                path.AddRectangle(rect);
                path.CloseFigure();
                return path;
            }
            float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
            RectangleF arc = new RectangleF(rect.X, rect.Y, d, d);
            path.AddArc(arc, 180f, 90f);
            arc.X = rect.Right - d;
            path.AddArc(arc, 270f, 90f);
            arc.Y = rect.Bottom - d;
            path.AddArc(arc, 0f, 90f);
            arc.X = rect.X;
            path.AddArc(arc, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        // v4 Liquid Glass material: the panel samples the blurred wallpaper behind it,
        // is tinted, then gets a specular top sheen and a rim light. See GlassRenderer.cs.
        public static void DrawGlassCard(Graphics g, RectangleF rect, float radius)
        {
            Glass.DrawPanel(g, rect, radius, GlassStyle.Panel);
        }

        public static void DrawGlassCard(Graphics g, RectangleF rect, float radius, GlassStyle style)
        {
            Glass.DrawPanel(g, rect, radius, style);
        }

        public static void DrawGlassCard(Graphics g, RectangleF rect, float radius,
            Color top, Color bottom, Color borderColor, bool specularTop)
        {
            // Legacy signature kept for older call sites: tint colours are now handled by Glass.
            Glass.DrawPanel(g, rect, radius, GlassStyle.Panel);
        }

        public static void DrawPill(Graphics g, RectangleF rect, float radius, Color fill, Color border,
            string text, Font font, Color textColor)
        {
            float r = Math.Min(radius, rect.Height * 0.5f);
            Color top = fill.A > 0
                ? Color.FromArgb(fill.A, Math.Min(255, fill.R + 16), Math.Min(255, fill.G + 16), Math.Min(255, fill.B + 18))
                : fill;
            Color bottom = fill.A > 0
                ? Color.FromArgb((int)(fill.A * 0.74f), Math.Max(0, fill.R - 4), Math.Max(0, fill.G - 4), Math.Max(0, fill.B - 2))
                : fill;
            Color rimColor = border.A > 0
                ? Color.FromArgb(255, Math.Min(255, border.R + 60), Math.Min(255, border.G + 60), Math.Min(255, border.B + 60))
                : Color.White;
            float rimAlpha = border.A > 0 ? Math.Min(235f, border.A * 1.35f + 26f) : 0f;
            Glass.DrawCapsule(g, rect, r, top, bottom, rimColor, rimAlpha, fill.A > 0);
            if (border.A > 0)
            {
                // Keep a faint full outline so the pill still reads on very dark wells.
                using (GraphicsPath path = RoundedRect(rect, r))
                using (Pen p = new Pen(Color.FromArgb((int)(border.A * 0.55f), border), 0.9f))
                {
                    g.DrawPath(p, path);
                }
            }
            if (!string.IsNullOrEmpty(text))
            {
                DrawText(g, text, font, textColor, rect.X, rect.Y, rect.Width, rect.Height,
                    StringAlignment.Center, StringAlignment.Center, false, false);
            }
        }

        public static void DrawProgressBar(Graphics g, RectangleF rect, double ratio, Color startColor, Color endColor, Color trackColor)
        {
            float r = rect.Height / 2f;
            using (GraphicsPath track = RoundedRect(rect, r))
            {
                // Recessed capsule track: deep glass fill plus a soft lower rim light.
                using (SolidBrush tb = new SolidBrush(Color.FromArgb(Math.Min(255, (int)(trackColor.A * 1.15f)), 6, 10, 26)))
                {
                    g.FillPath(tb, track);
                }
                using (Pen inner = new Pen(Color.FromArgb(24, 255, 255, 255), 0.8f))
                {
                    g.DrawPath(inner, track);
                }
            }
            double clamped = Math.Max(0.0, Math.Min(1.0, ratio));
            float fillW = (float)(rect.Width * clamped);
            if (fillW < 1.5f) return;
            if (fillW < rect.Height) fillW = rect.Height;
            RectangleF fillRect = new RectangleF(rect.X, rect.Y, Math.Min(rect.Width, fillW), rect.Height);
            using (GraphicsPath fp = RoundedRect(fillRect, r))
            {
                using (LinearGradientBrush fb = new LinearGradientBrush(
                    new RectangleF(fillRect.X, fillRect.Y, Math.Max(1f, fillRect.Width), fillRect.Height), startColor, endColor, 0f))
                {
                    g.FillPath(fb, fp);
                }
                // Glossy "liquid" highlight hugging the top of the fill.
                if (rect.Height >= 3.5f && fillRect.Width > 8f)
                {
                    RectangleF glossRect = new RectangleF(fillRect.X + r * 0.7f, fillRect.Y + 0.7f, fillRect.Width - r * 1.4f, rect.Height * 0.42f);
                    if (glossRect.Width > 2f)
                    {
                        using (SolidBrush gloss = new SolidBrush(Color.FromArgb(rect.Height >= 6f ? 112 : 70, 255, 255, 255)))
                        {
                            g.FillRectangle(gloss, glossRect.X, glossRect.Y, glossRect.Width, Math.Max(0.7f, glossRect.Height * 0.5f));
                        }
                    }
                    // v4.4 GlassSlider-style thumb: a tiny clear-glass lens riding the liquid front,
                    // with a milky-to-ice body, a soft shadow underneath, a white rim and a specular dot.
                    if (clamped < 0.995 && rect.Height >= 4f)
                    {
                        float bd = Math.Min(rect.Height * 1.8f, rect.Height + 5f);
                        float bx = Math.Min(fillRect.Right - rect.Height * 0.5f, rect.Right - 1f);
                        bx = Math.Max(bx, rect.X + bd * 0.5f);
                        float by = rect.Y + rect.Height * 0.5f;
                        RectangleF thumb = new RectangleF(bx - bd * 0.5f, by - bd * 0.5f, bd, bd);
                        using (GraphicsPath th = new GraphicsPath())
                        {
                            th.AddEllipse(thumb);
                            using (GraphicsPath tsh = new GraphicsPath())
                            {
                                tsh.AddEllipse(new RectangleF(thumb.X - 1f, thumb.Y + 1.8f, bd + 2f, bd + 0.6f));
                                using (SolidBrush tsb = new SolidBrush(Color.FromArgb(86, 4, 8, 26)))
                                {
                                    g.FillPath(tsb, tsh);
                                }
                            }
                            using (LinearGradientBrush tb = new LinearGradientBrush(
                                new RectangleF(thumb.X, thumb.Y, bd, bd + 0.5f),
                                Color.FromArgb(244, 252, 253, 255), Color.FromArgb(236, 176, 210, 255), 90f))
                            {
                                tb.WrapMode = WrapMode.TileFlipXY;
                                g.FillPath(tb, th);
                            }
                            DrawSoftGlow(g, thumb.X + bd * 0.36f, thumb.Y + bd * 0.3f, bd * 0.36f, bd * 0.3f, Color.FromArgb(200, 255, 255, 255));
                            using (Pen tr = new Pen(Color.FromArgb(242, 255, 255, 255), Math.Max(1f, bd * 0.09f)))
                            {
                                g.DrawPath(tr, th);
                            }
                        }
                    }
                }
            }
        }

        public static void DrawSoftGlow(Graphics g, float cx, float cy, float radiusX, float radiusY, Color centerColor)
        {
            if (radiusX <= 1f || radiusY <= 1f || centerColor.A == 0) return;
            RectangleF bounds = new RectangleF(cx - radiusX, cy - radiusY, radiusX * 2f, radiusY * 2f);
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddEllipse(bounds);
                using (PathGradientBrush pgb = new PathGradientBrush(path))
                {
                    pgb.CenterPoint = new PointF(cx, cy);
                    pgb.CenterColor = centerColor;
                    pgb.SurroundColors = new Color[] { Color.FromArgb(0, centerColor.R, centerColor.G, centerColor.B) };
                    g.FillPath(pgb, path);
                }
            }
        }

        public static void DrawSparkline(Graphics g, RectangleF rect, float[] samples, float minVal, float maxVal,
            Color lineColor, Color fillTop, Color fillBottom, float strokeWidth, bool drawGrid, bool drawEndDot)
        {
            if (rect.Width <= 4f || rect.Height <= 4f) return;

            if (drawGrid)
            {
                using (Pen grid = new Pen(Color.FromArgb(20, 176, 202, 253), 1f))
                {
                    grid.DashStyle = DashStyle.Dot;
                    float y1 = rect.Y + rect.Height * 0.25f;
                    float y2 = rect.Y + rect.Height * 0.50f;
                    float y3 = rect.Y + rect.Height * 0.75f;
                    g.DrawLine(grid, rect.X, y1, rect.Right, y1);
                    g.DrawLine(grid, rect.X, y2, rect.Right, y2);
                    g.DrawLine(grid, rect.X, y3, rect.Right, y3);
                }
            }

            if (samples == null || samples.Length < 2) return;
            float range = Math.Max(0.0001f, maxVal - minVal);
            int n = samples.Length;
            PointF[] pts = new PointF[n];
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)(n - 1);
                float v = Math.Max(minVal, Math.Min(maxVal, samples[i]));
                float norm = (v - minVal) / range;
                pts[i] = new PointF(
                    rect.X + t * rect.Width,
                    rect.Bottom - 2f - norm * (rect.Height - 4f));
            }

            const float tension = 0.28f;
            GraphicsState state = g.Save();
            g.SetClip(new RectangleF(rect.X - 1f, rect.Y - 2f, rect.Width + 2f, rect.Height + 4f));

            if (fillTop.A > 0 || fillBottom.A > 0)
            {
                using (GraphicsPath area = new GraphicsPath())
                {
                    area.AddLine(pts[0].X, rect.Bottom, pts[0].X, pts[0].Y);
                    if (n >= 3) area.AddCurve(pts, tension);
                    else area.AddLines(pts);
                    area.AddLine(pts[n - 1].X, pts[n - 1].Y, pts[n - 1].X, rect.Bottom);
                    area.CloseFigure();
                    using (LinearGradientBrush fb = new LinearGradientBrush(rect, fillTop, fillBottom, 90f))
                    {
                        g.FillPath(fb, area);
                    }
                }
            }

            using (Pen glow = new Pen(Color.FromArgb(44, lineColor), strokeWidth + 3.6f))
            {
                glow.LineJoin = LineJoin.Round;
                glow.StartCap = LineCap.Round;
                glow.EndCap = LineCap.Round;
                if (n >= 3) g.DrawCurve(glow, pts, tension);
                else g.DrawLines(glow, pts);
            }
            using (Pen pen = new Pen(lineColor, strokeWidth))
            {
                pen.LineJoin = LineJoin.Round;
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                if (n >= 3) g.DrawCurve(pen, pts, tension);
                else g.DrawLines(pen, pts);
            }
            g.Restore(state);

            if (drawEndDot)
            {
                PointF last = pts[n - 1];
                DrawSoftGlow(g, last.X, last.Y, 9f, 9f, Color.FromArgb(120, lineColor));
                using (SolidBrush dot = new SolidBrush(AccentHi))
                {
                    g.FillEllipse(dot, last.X - 2.6f, last.Y - 2.6f, 5.2f, 5.2f);
                }
            }
        }

        public static void DrawGaugeRing(Graphics g, float cx, float cy, float radius, float thickness,
            double ratio, Color startColor, Color endColor, bool drawTicks)
        {
            RectangleF ring = new RectangleF(cx - radius, cy - radius, radius * 2f, radius * 2f);
            if (drawTicks)
            {
                float outer = radius + thickness * 0.85f;
                float inner = radius + thickness * 0.56f;
                for (int i = 0; i <= 24; i++)
                {
                    double deg = 135.0 + (270.0 / 24.0) * i;
                    double rad = deg * Math.PI / 180.0;
                    bool major = (i % 6 == 0);
                    float iR = major ? inner - 3f : inner;
                    Color tc = (i / 24.0) <= ratio
                        ? Color.FromArgb(major ? 160 : 95, endColor)
                        : Color.FromArgb(major ? 65 : 35, 176, 202, 253);
                    using (Pen tp = new Pen(tc, major ? 1.5f : 1f))
                    {
                        g.DrawLine(tp,
                            cx + (float)Math.Cos(rad) * iR, cy + (float)Math.Sin(rad) * iR,
                            cx + (float)Math.Cos(rad) * outer, cy + (float)Math.Sin(rad) * outer);
                    }
                }
            }

            // Recessed glass track: a dark well with a hairline of light on the outside.
            using (Pen trackEdge = new Pen(Color.FromArgb(20, 255, 255, 255), thickness + 2.4f))
            {
                trackEdge.StartCap = LineCap.Round;
                trackEdge.EndCap = LineCap.Round;
                g.DrawArc(trackEdge, ring, 135f, 270f);
            }
            using (Pen track = new Pen(Color.FromArgb(112, 6, 10, 26), thickness))
            {
                track.StartCap = LineCap.Round;
                track.EndCap = LineCap.Round;
                g.DrawArc(track, ring, 135f, 270f);
            }

            double clamped = Math.Max(0.0, Math.Min(1.0, ratio));
            float sweep = (float)(clamped * 270.0);
            if (sweep > 0.3f)
            {
                using (Pen glowOuter = new Pen(Color.FromArgb(22, endColor), thickness + 16f))
                {
                    glowOuter.StartCap = LineCap.Round;
                    glowOuter.EndCap = LineCap.Round;
                    g.DrawArc(glowOuter, ring, 135f, sweep);
                }
                using (Pen glow = new Pen(Color.FromArgb(46, endColor), thickness + 7f))
                {
                    glow.StartCap = LineCap.Round;
                    glow.EndCap = LineCap.Round;
                    g.DrawArc(glow, ring, 135f, sweep);
                }
                using (LinearGradientBrush grad = new LinearGradientBrush(ring, startColor, endColor, 45f))
                using (Pen arc = new Pen(grad, thickness))
                {
                    arc.StartCap = LineCap.Round;
                    arc.EndCap = LineCap.Round;
                    g.DrawArc(arc, ring, 135f, sweep);
                }
                // Glossy top highlight along the lit arc, then a bright bead at the liquid front.
                RectangleF innerRing = new RectangleF(cx - radius + thickness * 0.16f, cy - radius + thickness * 0.16f,
                    (radius - thickness * 0.16f) * 2f, (radius - thickness * 0.16f) * 2f);
                using (Pen gloss = new Pen(Color.FromArgb(84, 255, 255, 255), Math.Max(1f, thickness * 0.28f)))
                {
                    gloss.StartCap = LineCap.Round;
                    gloss.EndCap = LineCap.Round;
                    g.DrawArc(gloss, innerRing, 135f, sweep);
                }
                if (sweep > 8f && thickness >= 3f)
                {
                    double deg = (135.0 + sweep) * Math.PI / 180.0;
                    float bx = cx + (float)Math.Cos(deg) * radius;
                    float by = cy + (float)Math.Sin(deg) * radius;
                    DrawSoftGlow(g, bx, by, thickness * 1.9f, thickness * 1.9f, Color.FromArgb(120, AccentHi));
                    using (SolidBrush bead = new SolidBrush(Color.FromArgb(240, 255, 255, 255)))
                    {
                        g.FillEllipse(bead, bx - thickness * 0.27f, by - thickness * 0.27f, thickness * 0.54f, thickness * 0.54f);
                    }
                }
            }
        }

        public static void DrawCheckbox(Graphics g, float x, float y, float size, int state, bool enabled)
        {
            // state: 0 = unchecked, 1 = checked, 2 = indeterminate
            RectangleF box = new RectangleF(x, y, size, size);
            float radius = Math.Max(5f, size * 0.34f);
            using (GraphicsPath path = RoundedRect(box, radius))
            {
                if (state == 1 || state == 2)
                {
                    // Filled "liquid" tick: saturated blue gradient with a glossy top and a bright rim.
                    if (enabled)
                    {
                        using (GraphicsPath halo = RoundedRect(new RectangleF(x - 1.5f, y - 0.5f, size + 3f, size + 3f), radius + 1.5f))
                        using (SolidBrush hb = new SolidBrush(Color.FromArgb(46, AccentBlue)))
                        {
                            g.FillPath(hb, halo);
                        }
                    }
                    int baseAlpha = enabled ? 255 : 150;
                    using (LinearGradientBrush fill = new LinearGradientBrush(box,
                        Color.FromArgb(baseAlpha, 104, 166, 255),
                        Color.FromArgb(baseAlpha, 64, 112, 246), 90f))
                    {
                        g.FillPath(fill, path);
                    }
                    GraphicsState st = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    using (LinearGradientBrush gloss = new LinearGradientBrush(
                        new RectangleF(x, y, Math.Max(1f, size), size * 0.5f),
                        Color.FromArgb(enabled ? 120 : 60, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                    {
                        g.FillRectangle(gloss, x, y, size, size * 0.5f);
                    }
                    g.Restore(st);
                    using (Pen rim = new Pen(Color.FromArgb(enabled ? 170 : 80, 255, 255, 255), 1f))
                    {
                        g.DrawPath(rim, path);
                    }
                    if (state == 1)
                    {
                        DrawCheck(g, x + size * 0.16f, y + size * 0.19f, size * 0.68f, White, Math.Max(1.7f, size * 0.105f));
                    }
                    else
                    {
                        using (Pen dash = new Pen(White, 2.0f))
                        {
                            dash.StartCap = LineCap.Round;
                            dash.EndCap = LineCap.Round;
                            g.DrawLine(dash, x + size * 0.24f, y + size * 0.5f, x + size * 0.76f, y + size * 0.5f);
                        }
                    }
                }
                else
                {
                    // Empty glass well.
                    using (SolidBrush fill = new SolidBrush(enabled ? Color.FromArgb(120, 8, 14, 34) : Color.FromArgb(84, 8, 14, 34)))
                    {
                        g.FillPath(fill, path);
                    }
                    using (LinearGradientBrush rim = new LinearGradientBrush(box,
                        Color.FromArgb(enabled ? 150 : 70, 226, 238, 255), Color.FromArgb(enabled ? 56 : 30, 190, 208, 250), 90f))
                    using (Pen border = new Pen(rim, 1.25f))
                    {
                        g.DrawPath(border, path);
                    }
                }
            }
        }

        public static void DrawPrimaryButton(Graphics g, RectangleF rect, float radius, string label, Font font,
            bool hover, bool enabled, bool busy)
        {
            // v4.4 GlassButton swell: under the pointer the capsule quietly puffs up before
            // the press even starts, the way the component library's glass buttons breathe.
            if (hover && enabled && !busy)
            {
                float growX = Math.Min(3.2f, rect.Width * 0.018f);
                float growY = Math.Min(1.7f, rect.Height * 0.045f);
                rect = new RectangleF(rect.X - growX, rect.Y - growY, rect.Width + growX * 2f, rect.Height + growY * 2f);
            }
            float r = Math.Min(radius, rect.Height * 0.5f);
            if (!enabled && !busy)
            {
                Glass.DrawCapsule(g, rect, r,
                    Color.FromArgb(40, 170, 196, 250), Color.FromArgb(22, 170, 196, 250),
                    Color.FromArgb(230, 236, 245, 255), 46f, false);
            }
            else
            {
                // Soft diffused glow under the capsule (two stacked, slightly offset layers).
                using (GraphicsPath g1 = RoundedRect(new RectangleF(rect.X - 4f, rect.Y + 2f, rect.Width + 8f, rect.Height + 4f), r + 4f))
                using (SolidBrush b1 = new SolidBrush(Color.FromArgb(hover ? 30 : 18, 110, 160, 255)))
                {
                    g.FillPath(b1, g1);
                }
                using (GraphicsPath g2 = RoundedRect(new RectangleF(rect.X, rect.Y + 3.5f, rect.Width, rect.Height), r))
                using (SolidBrush b2 = new SolidBrush(Color.FromArgb(hover ? 92 : 62, 112, 162, 255)))
                {
                    g.FillPath(b2, g2);
                }
                if (hover)
                {
                    using (GraphicsPath g3 = RoundedRect(new RectangleF(rect.X + 2f, rect.Y - 1f, rect.Width - 4f, rect.Height + 2f), r + 1f))
                    using (Pen glow = new Pen(Color.FromArgb(70, 214, 232, 255), 1.4f))
                    {
                        g.DrawPath(glow, g3);
                    }
                }

                Color from = busy ? Color.FromArgb(255, 158, 190, 255)
                    : (hover ? Color.FromArgb(255, 252, 253, 255) : Color.FromArgb(255, 236, 244, 255));
                Color to = busy ? Color.FromArgb(255, 108, 144, 236)
                    : (hover ? Color.FromArgb(255, 200, 222, 255) : Color.FromArgb(255, 170, 202, 255));
                using (GraphicsPath path = RoundedRect(rect, r))
                {
                    using (LinearGradientBrush fill = new LinearGradientBrush(rect, from, to, 90f))
                    {
                        fill.WrapMode = WrapMode.TileFlipXY;
                        g.FillPath(fill, path);
                    }
                    // Liquid depth: a cool blue tint rising from the bottom edge.
                    GraphicsState st = g.Save();
                    try
                    {
                        g.SetClip(path, CombineMode.Intersect);
                        RectangleF pool = new RectangleF(rect.X, rect.Y + rect.Height * 0.52f, rect.Width, rect.Height * 0.48f);
                        using (LinearGradientBrush pb = new LinearGradientBrush(pool,
                            Color.FromArgb(0, 96, 150, 255), Color.FromArgb(84, 96, 150, 255), 90f))
                        {
                            pb.WrapMode = WrapMode.TileFlipXY;
                            g.FillRectangle(pb, pool);
                        }
                        // Glossy crest along the top.
                        RectangleF crest = new RectangleF(rect.X + r * 0.7f, rect.Y + 1f, rect.Width - r * 1.4f, Math.Min(rect.Height * 0.42f, 14f));
                        if (crest.Width > 4f)
                        {
                            using (LinearGradientBrush cb = new LinearGradientBrush(
                                new RectangleF(crest.X, crest.Y, crest.Width, crest.Height + 0.5f),
                                Color.FromArgb(170, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                            {
                                cb.WrapMode = WrapMode.TileFlipXY;
                                g.FillRectangle(cb, crest);
                            }
                        }
                    }
                    finally
                    {
                        g.Restore(st);
                    }
                    using (LinearGradientBrush rimBrush = new LinearGradientBrush(rect,
                        Color.FromArgb(235, 255, 255, 255), Color.FromArgb(90, 220, 234, 255), 70f))
                    using (Pen rim = new Pen(rimBrush, 1.2f))
                    {
                        g.DrawPath(rim, path);
                    }
                }
            }
            if (!string.IsNullOrEmpty(label))
            {
                DrawText(g, label, font, (enabled || busy) ? AccentDark : TextMuted,
                    rect.X, rect.Y, rect.Width, rect.Height, StringAlignment.Center, StringAlignment.Center, false, false);
            }
        }

        public static void DrawSecondaryButton(Graphics g, RectangleF rect, float radius, string label, Font font,
            bool hover, bool enabled)
        {
            float r = Math.Min(radius, rect.Height * 0.5f);
            // Clear glass capsule: light frosted fill, bright rim on top, tinted text.
            Color top = enabled
                ? (hover ? Color.FromArgb(64, 178, 202, 255) : Color.FromArgb(36, 178, 202, 255))
                : Color.FromArgb(16, 178, 202, 255);
            Color bottom = enabled
                ? (hover ? Color.FromArgb(30, 120, 150, 250) : Color.FromArgb(16, 120, 150, 250))
                : Color.FromArgb(8, 120, 150, 250);
            Color rim = enabled ? Color.FromArgb(255, 232, 241, 255) : Color.FromArgb(255, 150, 168, 205);
            Glass.DrawCapsule(g, rect, r, top, bottom, rim, enabled ? (hover ? 170f : 120f) : 46f, enabled);
            if (!string.IsNullOrEmpty(label))
            {
                DrawText(g, label, font, enabled ? (hover ? White : AccentHi) : TextMuted,
                    rect.X, rect.Y, rect.Width, rect.Height, StringAlignment.Center, StringAlignment.Center, false, false);
            }
        }

        // v4.4 GlassSwitch: a spring-loaded glass thumb on a pill track. Off is a recessed dark
        // glass well; on is tinted liquid blue with a bottom depth shade and a crisp white rim.
        public static void DrawSwitch(Graphics g, RectangleF rect, bool on, bool enabled, bool hover)
        {
            if (rect.Width < 8f || rect.Height < 6f) return;
            float r = rect.Height * 0.5f;
            using (GraphicsPath sp = RoundedRect(new RectangleF(rect.X - 1f, rect.Y + 2.4f, rect.Width + 2f, rect.Height), r + 1f))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(enabled ? 56 : 26, 2, 5, 16)))
            {
                g.FillPath(sb, sp);
            }
            using (GraphicsPath path = RoundedRect(rect, r))
            {
                if (on)
                {
                    Color c1 = enabled ? Color.FromArgb(255, 122, 170, 255) : Color.FromArgb(160, 122, 152, 224);
                    Color c2 = enabled ? Color.FromArgb(255, 74, 102, 234) : Color.FromArgb(150, 84, 104, 202);
                    using (LinearGradientBrush fb = new LinearGradientBrush(rect, c1, c2, 90f))
                    {
                        fb.WrapMode = WrapMode.TileFlipXY;
                        g.FillPath(fb, path);
                    }
                    GraphicsState st = g.Save();
                    try
                    {
                        g.SetClip(path, CombineMode.Intersect);
                        RectangleF pool = new RectangleF(rect.X, rect.Y + rect.Height * 0.5f, rect.Width, rect.Height * 0.5f);
                        using (LinearGradientBrush pb = new LinearGradientBrush(pool,
                            Color.FromArgb(0, 40, 66, 190), Color.FromArgb(92, 40, 66, 190), 90f))
                        {
                            pb.WrapMode = WrapMode.TileFlipXY;
                            g.FillRectangle(pb, pool);
                        }
                        RectangleF crest = new RectangleF(rect.X + r * 0.6f, rect.Y + 0.8f, rect.Width - r * 1.2f, Math.Min(rect.Height * 0.42f, 8f));
                        if (crest.Width > 2f)
                        {
                            using (LinearGradientBrush cb = new LinearGradientBrush(new RectangleF(crest.X, crest.Y, crest.Width, crest.Height + 0.5f),
                                Color.FromArgb(120, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                            {
                                cb.WrapMode = WrapMode.TileFlipXY;
                                g.FillRectangle(cb, crest);
                            }
                        }
                    }
                    finally
                    {
                        g.Restore(st);
                    }
                }
                else
                {
                    using (LinearGradientBrush fb = new LinearGradientBrush(rect,
                        Color.FromArgb(enabled ? 150 : 90, 8, 14, 36), Color.FromArgb(enabled ? 116 : 64, 12, 20, 48), 90f))
                    {
                        fb.WrapMode = WrapMode.TileFlipXY;
                        g.FillPath(fb, path);
                    }
                    GraphicsState st = g.Save();
                    try
                    {
                        g.SetClip(path, CombineMode.Intersect);
                        RectangleF inner = new RectangleF(rect.X, rect.Y, rect.Width, Math.Min(rect.Height * 0.55f, 9f));
                        using (LinearGradientBrush innerShade = new LinearGradientBrush(new RectangleF(inner.X, inner.Y, inner.Width, inner.Height + 0.5f),
                            Color.FromArgb(enabled ? 96 : 50, 2, 5, 14), Color.FromArgb(0, 2, 5, 14), 90f))
                        {
                            innerShade.WrapMode = WrapMode.TileFlipXY;
                            g.FillRectangle(innerShade, inner);
                        }
                    }
                    finally
                    {
                        g.Restore(st);
                    }
                }
                int rimA = on ? (hover ? 250 : 232) : (enabled ? (hover ? 176 : 140) : 78);
                using (LinearGradientBrush rb = new LinearGradientBrush(rect,
                    Color.FromArgb(rimA, 244, 249, 255), Color.FromArgb(rimA / 2, 204, 220, 255), 90f))
                using (Pen pen = new Pen(rb, 1.15f))
                {
                    g.DrawPath(pen, path);
                }
            }
            // Thumb: a round glass bead with its own shadow and specular.
            float d = rect.Height - 4f;
            float tx = on ? rect.Right - 2f - d : rect.X + 2f;
            RectangleF thumb = new RectangleF(tx, rect.Y + 2f, d, d);
            using (GraphicsPath tsh = new GraphicsPath())
            {
                tsh.AddEllipse(new RectangleF(thumb.X - 1f, thumb.Y + 1.6f, d + 2f, d + 0.8f));
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(enabled ? 78 : 40, 3, 8, 26)))
                {
                    g.FillPath(sb, tsh);
                }
            }
            using (GraphicsPath tp = new GraphicsPath())
            {
                tp.AddEllipse(thumb);
                Color hi = enabled ? Color.FromArgb(255, 252, 253, 255) : Color.FromArgb(200, 222, 228, 246);
                Color lo = enabled ? Color.FromArgb(255, 194, 214, 255) : Color.FromArgb(176, 150, 168, 212);
                using (LinearGradientBrush tb = new LinearGradientBrush(new RectangleF(thumb.X, thumb.Y, d, d + 0.5f), hi, lo, 90f))
                {
                    tb.WrapMode = WrapMode.TileFlipXY;
                    g.FillPath(tb, tp);
                }
                DrawSoftGlow(g, thumb.X + d * 0.36f, thumb.Y + d * 0.3f, d * 0.36f, d * 0.3f, Color.FromArgb(enabled ? 205 : 110, 255, 255, 255));
                using (Pen rim = new Pen(Color.FromArgb(enabled ? 242 : 150, 255, 255, 255), 1f))
                {
                    g.DrawPath(rim, tp);
                }
            }
        }

        public static void DrawBolt(Graphics g, float x, float y, float size, Color color)
        {
            PointF[] points = new PointF[]
            {
                new PointF(x + size * 0.60f, y),
                new PointF(x + size * 0.12f, y + size * 0.56f),
                new PointF(x + size * 0.46f, y + size * 0.56f),
                new PointF(x + size * 0.38f, y + size),
                new PointF(x + size * 0.91f, y + size * 0.40f),
                new PointF(x + size * 0.56f, y + size * 0.40f)
            };
            using (SolidBrush brush = new SolidBrush(color))
            {
                g.FillPolygon(brush, points);
            }
        }

        public static void DrawCheck(Graphics g, float x, float y, float size, Color color, float width)
        {
            using (Pen p = new Pen(color, width))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                g.DrawLines(p, new PointF[]
                {
                    new PointF(x + size * 0.12f, y + size * 0.52f),
                    new PointF(x + size * 0.39f, y + size * 0.76f),
                    new PointF(x + size * 0.88f, y + size * 0.22f)
                });
            }
        }

        public static void DrawShield(Graphics g, float x, float y, float size, Color color, float penWidth, bool filled)
        {
            GraphicsPath path = new GraphicsPath();
            float cx = x + size / 2f;
            float right = x + size * 0.88f;
            float left = x + size * 0.12f;
            float top = y + size * 0.08f;
            float shoulder = y + size * 0.24f;
            path.StartFigure();
            path.AddLine(cx, top, right, shoulder);
            path.AddLine(right, shoulder, right, y + size * 0.50f);
            path.AddBezier(right, y + size * 0.50f, right, y + size * 0.76f, cx + size * 0.16f, y + size * 0.88f, cx, y + size * 0.95f);
            path.AddBezier(cx, y + size * 0.95f, cx - size * 0.16f, y + size * 0.88f, left, y + size * 0.76f, left, y + size * 0.50f);
            path.AddLine(left, y + size * 0.50f, left, shoulder);
            path.CloseFigure();
            using (path)
            {
                if (filled)
                {
                    using (SolidBrush fill = new SolidBrush(Color.FromArgb(24, color)))
                    {
                        g.FillPath(fill, path);
                    }
                }
                using (Pen p = new Pen(color, penWidth))
                {
                    p.LineJoin = LineJoin.Round;
                    g.DrawPath(p, path);
                }
                DrawCheck(g, x + size * 0.30f, y + size * 0.38f, size * 0.42f, color, penWidth);
            }
        }

        public static void DrawLock(Graphics g, float x, float y, float size, Color color)
        {
            using (Pen p = new Pen(color, 1.5f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawArc(p, x + size * 0.25f, y, size * 0.5f, size * 0.70f, 180f, 180f);
                g.DrawLine(p, x + size * 0.25f, y + size * 0.35f, x + size * 0.25f, y + size * 0.57f);
                g.DrawLine(p, x + size * 0.75f, y + size * 0.35f, x + size * 0.75f, y + size * 0.57f);
            }
            using (GraphicsPath path = RoundedRect(new RectangleF(x + size * 0.10f, y + size * 0.50f, size * 0.80f, size * 0.50f), 2.5f))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(255, 22, 33, 62)))
            using (Pen p = new Pen(color, 1.4f))
            {
                g.FillPath(fill, path);
                g.DrawPath(p, path);
            }
        }

        public static void DrawBroom(Graphics g, float x, float y, float size, Color color)
        {
            using (Pen p = new Pen(color, 1.6f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                // Handle
                g.DrawLine(p, x + size * 0.78f, y + size * 0.10f, x + size * 0.42f, y + size * 0.52f);
                // Collar
                g.DrawLine(p, x + size * 0.26f, y + size * 0.44f, x + size * 0.58f, y + size * 0.62f);
                // Bristles
                g.DrawLine(p, x + size * 0.26f, y + size * 0.44f, x + size * 0.08f, y + size * 0.82f);
                g.DrawLine(p, x + size * 0.58f, y + size * 0.62f, x + size * 0.46f, y + size * 0.92f);
                g.DrawLine(p, x + size * 0.08f, y + size * 0.82f, x + size * 0.46f, y + size * 0.92f);
                g.DrawLine(p, x + size * 0.34f, y + size * 0.64f, x + size * 0.26f, y + size * 0.86f);
            }
        }

        public static void DrawCpuIcon(Graphics g, float x, float y, float size, Color color)
        {
            float pad = size * 0.20f;
            RectangleF body = new RectangleF(x + pad, y + pad, size - pad * 2f, size - pad * 2f);
            using (Pen p = new Pen(color, 1.5f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                using (GraphicsPath bp = RoundedRect(body, 2.5f))
                {
                    g.DrawPath(p, bp);
                }
                RectangleF core = new RectangleF(x + size * 0.36f, y + size * 0.36f, size * 0.28f, size * 0.28f);
                using (SolidBrush cb = new SolidBrush(Color.FromArgb(140, color)))
                {
                    g.FillRectangle(cb, core);
                }
                // Pins
                float[] pos = new float[] { 0.35f, 0.50f, 0.65f };
                foreach (float f in pos)
                {
                    g.DrawLine(p, x + size * f, y + size * 0.06f, x + size * f, body.Top);
                    g.DrawLine(p, x + size * f, body.Bottom, x + size * f, y + size * 0.94f);
                    g.DrawLine(p, x + size * 0.06f, y + size * f, body.Left, y + size * f);
                    g.DrawLine(p, body.Right, y + size * f, x + size * 0.94f, y + size * f);
                }
            }
        }

        public static void DrawTrash(Graphics g, float x, float y, float size, Color color)
        {
            using (Pen p = new Pen(color, 1.55f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                g.DrawLine(p, x + size * 0.14f, y + size * 0.24f, x + size * 0.86f, y + size * 0.24f);
                g.DrawLine(p, x + size * 0.36f, y + size * 0.12f, x + size * 0.64f, y + size * 0.12f);
                g.DrawLine(p, x + size * 0.36f, y + size * 0.12f, x + size * 0.34f, y + size * 0.24f);
                g.DrawLine(p, x + size * 0.64f, y + size * 0.12f, x + size * 0.66f, y + size * 0.24f);
                g.DrawLines(p, new PointF[]
                {
                    new PointF(x + size * 0.22f, y + size * 0.24f),
                    new PointF(x + size * 0.27f, y + size * 0.90f),
                    new PointF(x + size * 0.73f, y + size * 0.90f),
                    new PointF(x + size * 0.78f, y + size * 0.24f)
                });
                g.DrawLine(p, x + size * 0.42f, y + size * 0.42f, x + size * 0.42f, y + size * 0.74f);
                g.DrawLine(p, x + size * 0.58f, y + size * 0.42f, x + size * 0.58f, y + size * 0.74f);
            }
        }

        public static void DrawFolder(Graphics g, float x, float y, float size, Color color)
        {
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddLine(x + size * 0.08f, y + size * 0.26f, x + size * 0.38f, y + size * 0.26f);
                path.AddLine(x + size * 0.38f, y + size * 0.26f, x + size * 0.48f, y + size * 0.36f);
                path.AddLine(x + size * 0.48f, y + size * 0.36f, x + size * 0.92f, y + size * 0.36f);
                path.AddLine(x + size * 0.92f, y + size * 0.36f, x + size * 0.92f, y + size * 0.84f);
                path.AddLine(x + size * 0.92f, y + size * 0.84f, x + size * 0.08f, y + size * 0.84f);
                path.CloseFigure();
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(42, color)))
                {
                    g.FillPath(fill, path);
                }
                using (Pen p = new Pen(color, 1.45f))
                {
                    p.LineJoin = LineJoin.Round;
                    g.DrawPath(p, path);
                }
            }
        }

        public static void DrawClock(Graphics g, float cx, float cy, float radius, Color color, float width)
        {
            using (Pen p = new Pen(color, width))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawEllipse(p, cx - radius, cy - radius, radius * 2f, radius * 2f);
                g.DrawLine(p, cx, cy - radius * 0.52f, cx, cy);
                g.DrawLine(p, cx, cy, cx + radius * 0.38f, cy + radius * 0.24f);
            }
        }

        public static void DrawSparkle(Graphics g, float cx, float cy, float radius, Color color)
        {
            using (GraphicsPath path = new GraphicsPath())
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(44, color)))
            {
                path.StartFigure();
                path.AddBezier(cx, cy - radius, cx, cy, cx + radius, cy - radius, cx + radius, cy);
                path.AddBezier(cx + radius, cy, cx, cy, cx + radius, cy + radius, cx, cy + radius);
                path.AddBezier(cx, cy + radius, cx, cy, cx - radius, cy + radius, cx - radius, cy);
                path.AddBezier(cx - radius, cy, cx, cy, cx - radius, cy - radius, cx, cy - radius);
                path.CloseFigure();
                g.FillPath(fill, path);
            }
            using (Pen p = new Pen(color, 1.25f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawLine(p, cx - radius, cy, cx + radius, cy);
                g.DrawLine(p, cx, cy - radius, cx, cy + radius);
            }
        }

        public static float EaseOutCubic(float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            float inv = 1f - t;
            return 1f - inv * inv * inv;
        }

        public static float EaseOutQuart(float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            float inv = 1f - t;
            return 1f - inv * inv * inv * inv;
        }

        public static float EaseOutQuint(float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            float inv = 1f - t;
            return 1f - inv * inv * inv * inv * inv;
        }

        public static float EaseInCubic(float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            return t * t * t;
        }

        public static float EaseInOutCubic(float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            if (t < 0.5f) return 4f * t * t * t;
            float inv = -2f * t + 2f;
            return 1f - (inv * inv * inv) / 2f;
        }

        // Ease-out with an overshoot ("back"): rises past 1 before settling, which gives the
        // springy pop used by the press / page-switch bounce.
        public static float EaseOutBack(float t, float overshoot)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            float inv = t - 1f;
            return 1f + (overshoot + 1f) * inv * inv * inv + overshoot * inv * inv;
        }

        public static float Clamp01(float t)
        {
            if (t < 0f) return 0f;
            if (t > 1f) return 1f;
            return t;
        }

        public static void DrawFanIcon(Graphics g, float x, float y, float size, Color color)
        {
            float cx = x + size / 2f;
            float cy = y + size / 2f;
            float r = size * 0.44f;
            using (Pen p = new Pen(color, 1.45f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                g.DrawEllipse(p, cx - r, cy - r, r * 2f, r * 2f);
                for (int i = 0; i < 4; i++)
                {
                    double a = (20 + i * 90.0) * Math.PI / 180.0;
                    g.DrawLine(p, cx + (float)Math.Cos(a) * r * 0.16f, cy + (float)Math.Sin(a) * r * 0.16f,
                        cx + (float)Math.Cos(a) * r * 0.78f, cy + (float)Math.Sin(a) * r * 0.78f);
                    double b = a + 0.55;
                    g.DrawLine(p, cx + (float)Math.Cos(a) * r * 0.70f, cy + (float)Math.Sin(a) * r * 0.70f,
                        cx + (float)Math.Cos(b) * r * 0.55f, cy + (float)Math.Sin(b) * r * 0.55f);
                }
                using (SolidBrush hub = new SolidBrush(color))
                {
                    g.FillEllipse(hub, cx - size * 0.11f, cy - size * 0.11f, size * 0.22f, size * 0.22f);
                }
            }
        }

        public static void DrawFanRotor(Graphics g, float cx, float cy, float radius, double angleDegrees,
            Color color, bool active)
        {
            DrawSoftGlow(g, cx, cy, radius * 1.48f, radius * 1.48f, Color.FromArgb(active ? 54 : 26, color));
            using (Pen orbit = new Pen(Color.FromArgb(active ? 86 : 46, color), 1f))
            {
                g.DrawEllipse(orbit, cx - radius * 1.08f, cy - radius * 1.08f, radius * 2.16f, radius * 2.16f);
            }
            if (active)
            {
                using (Pen sweep = new Pen(Color.FromArgb(190, AccentHi), 1.9f))
                {
                    sweep.StartCap = LineCap.Round;
                    sweep.EndCap = LineCap.Round;
                    float start = (float)(angleDegrees - 90.0);
                    g.DrawArc(sweep, cx - radius * 1.08f, cy - radius * 1.08f,
                        radius * 2.16f, radius * 2.16f, start, 64f);
                }
            }

            float r = radius;
            for (int i = 0; i < 5; i++)
            {
                GraphicsState state = g.Save();
                try
                {
                    g.TranslateTransform(cx, cy);
                    g.RotateTransform((float)angleDegrees + i * 72f);
                    using (GraphicsPath blade = new GraphicsPath())
                    {
                        blade.StartFigure();
                        blade.AddBezier(r * 0.16f, r * 0.03f, r * 0.30f, -r * 0.44f, r * 0.78f, -r * 0.48f, r * 0.88f, -r * 0.10f);
                        blade.AddBezier(r * 0.88f, -r * 0.10f, r * 0.66f, r * 0.12f, r * 0.38f, r * 0.16f, r * 0.16f, r * 0.03f);
                        blade.CloseFigure();
                        using (SolidBrush fill = new SolidBrush(Color.FromArgb(active ? 170 : 96, color)))
                        {
                            g.FillPath(fill, blade);
                        }
                        using (Pen outline = new Pen(Color.FromArgb(active ? 125 : 62, AccentHi), 1.05f))
                        {
                            g.DrawPath(outline, blade);
                        }
                    }
                }
                finally
                {
                    g.Restore(state);
                }
            }
            using (SolidBrush hub = new SolidBrush(Color.FromArgb(240, 18, 29, 58)))
            using (Pen hubEdge = new Pen(Color.FromArgb(active ? 185 : 110, color), 1.4f))
            {
                g.FillEllipse(hub, cx - r * 0.24f, cy - r * 0.24f, r * 0.48f, r * 0.48f);
                g.DrawEllipse(hubEdge, cx - r * 0.24f, cy - r * 0.24f, r * 0.48f, r * 0.48f);
            }
            using (SolidBrush pin = new SolidBrush(active ? AccentHi : TextSecondary))
            {
                g.FillEllipse(pin, cx - r * 0.075f, cy - r * 0.075f, r * 0.15f, r * 0.15f);
            }
        }

        public static void DrawBatteryGlyph(Graphics g, float x, float y, float width, float height, Color color, double ratio)
        {
            float capW = Math.Max(1.8f, width * 0.085f);
            RectangleF body = new RectangleF(x, y, width - capW - 2f, height);
            using (GraphicsPath outline = RoundedRect(body, Math.Max(2f, height * 0.24f)))
            using (Pen p = new Pen(color, Math.Max(1.1f, height * 0.075f)))
            {
                g.DrawPath(p, outline);
            }
            using (GraphicsPath cap = RoundedRect(new RectangleF(body.Right + 2f, y + height * 0.28f, capW, height * 0.44f), capW * 0.4f))
            using (SolidBrush cb = new SolidBrush(color))
            {
                g.FillPath(cb, cap);
            }
            float inset = Math.Max(2f, height * 0.18f);
            RectangleF inner = new RectangleF(body.X + inset, body.Y + inset, body.Width - inset * 2f, body.Height - inset * 2f);
            double clamped = Math.Max(0, Math.Min(1.0, ratio));
            float fillW = (float)(inner.Width * clamped);
            if (fillW >= 1f)
            {
                RectangleF fill = new RectangleF(inner.X, inner.Y, Math.Max(1f, fillW), inner.Height);
                using (GraphicsPath fp = RoundedRect(fill, Math.Min(inner.Height * 0.28f, fill.Width * 0.3f)))
                using (SolidBrush fb = new SolidBrush(Color.FromArgb(190, color)))
                {
                    g.FillPath(fb, fp);
                }
            }
        }

        public static void DrawDownloadIcon(Graphics g, float x, float y, float size, Color color)
        {
            using (Pen p = new Pen(color, 1.55f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                float cx = x + size * 0.5f;
                g.DrawLine(p, cx, y + size * 0.08f, cx, y + size * 0.62f);
                g.DrawLines(p, new PointF[]
                {
                    new PointF(cx - size * 0.20f, y + size * 0.43f),
                    new PointF(cx, y + size * 0.63f),
                    new PointF(cx + size * 0.20f, y + size * 0.43f)
                });
                g.DrawLines(p, new PointF[]
                {
                    new PointF(x + size * 0.14f, y + size * 0.69f),
                    new PointF(x + size * 0.14f, y + size * 0.88f),
                    new PointF(x + size * 0.86f, y + size * 0.88f),
                    new PointF(x + size * 0.86f, y + size * 0.69f)
                });
            }
        }

        public static void DrawPowerIcon(Graphics g, float x, float y, float size, Color color)
        {
            using (Pen p = new Pen(color, 1.55f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                RectangleF arc = new RectangleF(x + size * 0.13f, y + size * 0.14f, size * 0.74f, size * 0.74f);
                g.DrawArc(p, arc, -52f, 284f);
                g.DrawLine(p, x + size * 0.5f, y + size * 0.06f, x + size * 0.5f, y + size * 0.47f);
            }
        }

        public static void DrawSpinner(Graphics g, float x, float y, float size, Color color)
        {
            float angle = (Environment.TickCount % 900) / 900f * 360f;
            RectangleF rect = new RectangleF(x, y, size, size);
            using (Pen track = new Pen(Color.FromArgb(55, color), 2.1f))
            {
                g.DrawArc(track, rect, 0f, 360f);
            }
            using (Pen arc = new Pen(color, 2.3f))
            {
                arc.StartCap = LineCap.Round;
                arc.EndCap = LineCap.Round;
                g.DrawArc(arc, rect, angle, 110f);
            }
        }

        public static void DrawMemoryChip(Graphics g, float x, float y, float size, Color color)
        {
            using (Pen p = new Pen(color, 1.55f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                RectangleF body = new RectangleF(x + size * 0.10f, y + size * 0.24f, size * 0.80f, size * 0.44f);
                using (GraphicsPath bp = RoundedRect(body, 2.4f))
                {
                    g.DrawPath(p, bp);
                }
                g.DrawLine(p, x + size * 0.26f, y + size * 0.36f, x + size * 0.26f, y + size * 0.56f);
                g.DrawLine(p, x + size * 0.50f, y + size * 0.36f, x + size * 0.50f, y + size * 0.56f);
                g.DrawLine(p, x + size * 0.74f, y + size * 0.36f, x + size * 0.74f, y + size * 0.56f);
                // Bottom contact pins
                g.DrawLine(p, x + size * 0.24f, body.Bottom, x + size * 0.24f, y + size * 0.82f);
                g.DrawLine(p, x + size * 0.42f, body.Bottom, x + size * 0.42f, y + size * 0.82f);
                g.DrawLine(p, x + size * 0.58f, body.Bottom, x + size * 0.58f, y + size * 0.82f);
                g.DrawLine(p, x + size * 0.76f, body.Bottom, x + size * 0.76f, y + size * 0.82f);
            }
        }

        public static void DrawSlimeAvatar(Graphics g, Image slimeImage, RectangleF rect, Color ringColor, float glowAlpha)
        {
            if (glowAlpha > 0f)
            {
                int a = (int)Math.Min(255, Math.Max(0, glowAlpha * 255f));
                DrawSoftGlow(g, rect.X + rect.Width / 2f, rect.Y + rect.Height / 2f,
                    rect.Width * 0.78f, rect.Height * 0.78f, Color.FromArgb(a, ringColor));
            }
            using (GraphicsPath clip = new GraphicsPath())
            {
                clip.AddEllipse(rect);
                GraphicsState state = g.Save();
                try
                {
                    g.SetClip(clip, CombineMode.Intersect);
                    if (slimeImage != null)
                    {
                        InterpolationMode prev = g.InterpolationMode;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(slimeImage, rect);
                        g.InterpolationMode = prev;
                    }
                    else
                    {
                        using (LinearGradientBrush fb = new LinearGradientBrush(rect, AccentHi, Accent, 45f))
                        {
                            g.FillEllipse(fb, rect);
                        }
                    }
                }
                finally
                {
                    g.Restore(state);
                }
                using (Pen border = new Pen(Color.FromArgb(165, ringColor), 1.6f))
                {
                    g.DrawEllipse(border, rect);
                }
            }
        }

        public static SizeF MeasureText(Graphics g, string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return SizeF.Empty;
            using (StringFormat format = new StringFormat(StringFormat.GenericTypographic))
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                return g.MeasureString(text, font, 10000, format);
            }
        }

        public static void DrawText(Graphics g, string text, Font font, Color color, float x, float y)
        {
            DrawText(g, text, font, color, x, y, 0f, 0f, StringAlignment.Near, StringAlignment.Near, false, false);
        }

        public static void DrawText(Graphics g, string text, Font font, Color color, float x, float y, float width,
            float height, StringAlignment align)
        {
            DrawText(g, text, font, color, x, y, width, height, align, StringAlignment.Near, false, false);
        }

        public static void DrawText(Graphics g, string text, Font font, Color color, float x, float y, float width,
            float height, StringAlignment align, bool wrap, bool ellipsis)
        {
            DrawText(g, text, font, color, x, y, width, height, align, StringAlignment.Near, wrap, ellipsis);
        }

        public static void DrawText(Graphics g, string text, Font font, Color color, float x, float y, float width,
            float height, StringAlignment hAlign, StringAlignment vAlign, bool wrap, bool ellipsis)
        {
            if (string.IsNullOrEmpty(text)) return;
            using (SolidBrush brush = new SolidBrush(color))
            using (StringFormat format = new StringFormat(StringFormat.GenericTypographic))
            {
                format.Alignment = hAlign;
                format.LineAlignment = vAlign;
                if (wrap)
                {
                    format.FormatFlags &= ~StringFormatFlags.NoWrap;
                    format.FormatFlags &= ~StringFormatFlags.NoClip;
                    format.Trimming = StringTrimming.None;
                }
                else
                {
                    format.FormatFlags |= StringFormatFlags.NoWrap;
                    if (ellipsis)
                    {
                        format.FormatFlags &= ~StringFormatFlags.NoClip;
                        format.Trimming = StringTrimming.EllipsisCharacter;
                    }
                    else
                    {
                        format.FormatFlags |= StringFormatFlags.NoClip;
                    }
                }
                if (width > 0f)
                {
                    RectangleF layout = new RectangleF(x, y, width, height > 0f ? height : 1000f);
                    g.DrawString(text, font, brush, layout, format);
                }
                else
                {
                    g.DrawString(text, font, brush, x, y, format);
                }
            }
        }
    }

    internal sealed class FontBook : IDisposable
    {
        public readonly Font Brand;
        public readonly Font Version;
        public readonly Font Nav;
        public readonly Font NavSub;
        public readonly Font PageTitle;
        public readonly Font PageSub;
        public readonly Font Caption;
        public readonly Font Headline;
        public readonly Font HeroDesc;
        public readonly Font Button;
        public readonly Font ButtonSmall;
        public readonly Font Note;
        public readonly Font StatTitle;
        public readonly Font StatValue;
        public readonly Font StatValueSmall;
        public readonly Font StatSub;
        public readonly Font CardTitle;
        public readonly Font CardSub;
        public readonly Font Body;
        public readonly Font BodySmall;
        public readonly Font Tiny;
        public readonly Font Percent;
        public readonly Font PercentSmall;
        public readonly Font PercentLabel;
        public readonly Font BigMetric;
        public readonly Font MetricUnit;
        public readonly Font Time;
        public readonly Font Rows;
        public readonly Font Tag;
        public readonly Font MonoSmall;

        public FontBook()
        {
            Brand = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
            Version = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Pixel);
            Nav = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            NavSub = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            PageTitle = new Font("Microsoft YaHei UI", 24f, FontStyle.Bold, GraphicsUnit.Pixel);
            PageSub = new Font("Microsoft YaHei UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
            Caption = new Font("Microsoft YaHei UI", 11.8f, FontStyle.Bold, GraphicsUnit.Pixel);
            Headline = new Font("Microsoft YaHei UI", 31f, FontStyle.Bold, GraphicsUnit.Pixel);
            HeroDesc = new Font("Microsoft YaHei UI", 13.2f, FontStyle.Regular, GraphicsUnit.Pixel);
            Button = new Font("Microsoft YaHei UI", 14.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            ButtonSmall = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
            Note = new Font("Microsoft YaHei UI", 11.2f, FontStyle.Regular, GraphicsUnit.Pixel);
            StatTitle = new Font("Microsoft YaHei UI", 11.8f, FontStyle.Regular, GraphicsUnit.Pixel);
            StatValue = new Font("Segoe UI", 21.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            StatValueSmall = new Font("Segoe UI", 17f, FontStyle.Bold, GraphicsUnit.Pixel);
            StatSub = new Font("Microsoft YaHei UI", 10.8f, FontStyle.Regular, GraphicsUnit.Pixel);
            CardTitle = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
            CardSub = new Font("Microsoft YaHei UI", 11.2f, FontStyle.Regular, GraphicsUnit.Pixel);
            Body = new Font("Microsoft YaHei UI", 12.6f, FontStyle.Regular, GraphicsUnit.Pixel);
            BodySmall = new Font("Microsoft YaHei UI", 11.2f, FontStyle.Regular, GraphicsUnit.Pixel);
            Tiny = new Font("Microsoft YaHei UI", 10.2f, FontStyle.Regular, GraphicsUnit.Pixel);
            Percent = new Font("Segoe UI", 42f, FontStyle.Bold, GraphicsUnit.Pixel);
            PercentSmall = new Font("Segoe UI", 26f, FontStyle.Bold, GraphicsUnit.Pixel);
            PercentLabel = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            BigMetric = new Font("Segoe UI", 28f, FontStyle.Bold, GraphicsUnit.Pixel);
            MetricUnit = new Font("Segoe UI", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            Time = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            Rows = new Font("Microsoft YaHei UI", 12.2f, FontStyle.Regular, GraphicsUnit.Pixel);
            Tag = new Font("Microsoft YaHei UI", 9.8f, FontStyle.Bold, GraphicsUnit.Pixel);
            MonoSmall = new Font("Consolas", 10.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        public void Dispose()
        {
            Brand.Dispose();
            Version.Dispose();
            Nav.Dispose();
            NavSub.Dispose();
            PageTitle.Dispose();
            PageSub.Dispose();
            Caption.Dispose();
            Headline.Dispose();
            HeroDesc.Dispose();
            Button.Dispose();
            ButtonSmall.Dispose();
            Note.Dispose();
            StatTitle.Dispose();
            StatValue.Dispose();
            StatValueSmall.Dispose();
            StatSub.Dispose();
            CardTitle.Dispose();
            CardSub.Dispose();
            Body.Dispose();
            BodySmall.Dispose();
            Tiny.Dispose();
            Percent.Dispose();
            PercentSmall.Dispose();
            PercentLabel.Dispose();
            BigMetric.Dispose();
            MetricUnit.Dispose();
            Time.Dispose();
            Rows.Dispose();
            Tag.Dispose();
            MonoSmall.Dispose();
        }
    }
}
