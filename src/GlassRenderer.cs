using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SlimeChiChiChi
{
    internal enum GlassStyle
    {
        Panel,
        Bright,
        Raised,
        Clear
    }

    // Apple-style "Liquid Glass" material.
    // A panel is a frosted sample of the wallpaper backdrop, tinted, topped with a
    // specular sheen and finished with a rim light that runs bright along the top-left
    // edge and fades toward the bottom-right (the way real glass catches light).
    // The backdrop is a blurred, downsampled copy of the wallpaper, cached per scale,
    // so translucency costs almost nothing per frame.
    internal static class Glass
    {
        private const int Downsample = 8;
        // v4.5 clear glass samples the wallpaper at 1/4 scale with a tiny blur so the liquid
        // colour pools, caustics and droplets stay visible right through every panel.
        private const int ClearDownsample = 4;

        private static Bitmap _backdrop;
        private static float _pxPerX;
        private static float _pxPerY;
        private static Bitmap _clearBackdrop;
        private static float _clearPxPerX;
        private static float _clearPxPerY;
        private static Bitmap _grain;
        private static Bitmap _grainFaint;
        private const int GrainTile = 128;

        public static void SetBackdrop(Bitmap wallpaper, float deviceScale)
        {
            if (wallpaper == null || deviceScale <= 0.05f)
            {
                ClearBackdrop();
                return;
            }
            int bw = Math.Max(48, (int)Math.Round(Theme.DesignWidth * deviceScale / Downsample));
            int bh = Math.Max(32, (int)Math.Round(Theme.DesignHeight * deviceScale / Downsample));
            int cw = Math.Max(96, (int)Math.Round(Theme.DesignWidth * deviceScale / ClearDownsample));
            int ch = Math.Max(64, (int)Math.Round(Theme.DesignHeight * deviceScale / ClearDownsample));
            if (_backdrop != null && _backdrop.Width == bw && _backdrop.Height == bh &&
                _clearBackdrop != null && _clearBackdrop.Width == cw && _clearBackdrop.Height == ch) return;

            // Frosted copy (kept for wells / fallbacks): a wide blur melts the wallpaper into
            // soft colour clouds (radius 4 x 3 passes at 1/8 scale is roughly a 36 px blur).
            Bitmap small = DownsampleWallpaper(wallpaper, bw, bh);
            BoxBlur(small, 4, 3);

            // Clear copy: lightly softened, then graded with the LiquidGlass-Vue dark-hybrid
            // curve (saturation 1.3, S-curve 0.34, gain/lift tuned for light text on dark).
            Bitmap clear = DownsampleWallpaper(wallpaper, cw, ch);
            BoxBlur(clear, 1, 1);
            GradeClearBackdrop(clear);

            Bitmap old = _backdrop;
            Bitmap oldClear = _clearBackdrop;
            _backdrop = small;
            _clearBackdrop = clear;
            _pxPerX = bw / Theme.DesignWidth;
            _pxPerY = bh / Theme.DesignHeight;
            _clearPxPerX = cw / Theme.DesignWidth;
            _clearPxPerY = ch / Theme.DesignHeight;
            if (old != null) old.Dispose();
            if (oldClear != null) oldClear.Dispose();
        }

        private static Bitmap DownsampleWallpaper(Bitmap wallpaper, int w, int h)
        {
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics sg = Graphics.FromImage(bmp))
            {
                sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                sg.CompositingMode = CompositingMode.SourceCopy;
                using (ImageAttributes attrs = new ImageAttributes())
                {
                    attrs.SetWrapMode(WrapMode.TileFlipXY);
                    sg.DrawImage(wallpaper, new Rectangle(0, 0, w, h), 0, 0,
                        wallpaper.Width, wallpaper.Height, GraphicsUnit.Pixel, attrs);
                }
            }
            return bmp;
        }

        // Clear-glass colour response. The site's clear material passes the backdrop through
        // almost untouched (frost 0, gain 1, curve 0); on our dark wallpaper a dark-hybrid grade
        // keeps the same transparency while holding light text readable: lift the shadows a
        // little, boost saturation, add a gentle S-curve, then cap the highlights.
        private static void GradeClearBackdrop(Bitmap bmp)
        {
            const float saturation = 1.34f;
            const float curve = 0.30f;
            const float gain = 0.84f;
            const float lift = 0.050f;
            Rectangle rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            try
            {
                int stride = data.Stride;
                byte[] buffer = new byte[stride * bmp.Height];
                Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
                for (int y = 0; y < bmp.Height; y++)
                {
                    int row = y * stride;
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        int i = row + x * 4;
                        float r = buffer[i + 2] / 255f;
                        float g = buffer[i + 1] / 255f;
                        float b = buffer[i] / 255f;
                        float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                        r = lum + (r - lum) * saturation;
                        g = lum + (g - lum) * saturation;
                        b = lum + (b - lum) * saturation;
                        r = CurveChannel(r, curve) * gain + lift;
                        g = CurveChannel(g, curve) * gain + lift;
                        b = CurveChannel(b, curve) * gain + lift;
                        buffer[i + 2] = (byte)ClampByte(r);
                        buffer[i + 1] = (byte)ClampByte(g);
                        buffer[i] = (byte)ClampByte(b);
                        buffer[i + 3] = 255;
                    }
                }
                Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        private static float CurveChannel(float c, float amount)
        {
            if (c < 0f) c = 0f;
            if (c > 1f) c = 1f;
            // Smooth contrast S-curve: pulls down below mid-grey, lifts above it.
            float s = (float)Math.Sin((c - 0.5f) * 2.0 * Math.PI);
            return c + amount * 0.13f * s;
        }

        private static int ClampByte(float v)
        {
            int i = (int)Math.Round(v * 255f);
            if (i < 0) return 0;
            if (i > 255) return 255;
            return i;
        }

        public static void ClearBackdrop()
        {
            if (_backdrop != null)
            {
                _backdrop.Dispose();
                _backdrop = null;
            }
            if (_clearBackdrop != null)
            {
                _clearBackdrop.Dispose();
                _clearBackdrop = null;
            }
            if (_grain != null)
            {
                _grain.Dispose();
                _grain = null;
            }
            if (_grainFaint != null)
            {
                _grainFaint.Dispose();
                _grainFaint = null;
            }
            _pxPerX = 0f;
            _pxPerY = 0f;
            _clearPxPerX = 0f;
            _clearPxPerY = 0f;
        }

        // Draws the blurred wallpaper region behind the logical rect, clipped by caller.
        public static bool DrawBackdrop(Graphics g, RectangleF rect)
        {
            return DrawBackdropSample(g, _backdrop, _pxPerX, _pxPerY, rect, rect);
        }

        // Draws a magnified / shifted clear-backdrop region: srcLogical is sampled from the
        // clear wallpaper cache and stretched into destLogical (both in design coordinates).
        private static bool DrawClearSample(Graphics g, RectangleF srcLogical, RectangleF destLogical)
        {
            return DrawBackdropSample(g, _clearBackdrop, _clearPxPerX, _clearPxPerY, srcLogical, destLogical);
        }

        private static bool DrawBackdropSample(Graphics g, Bitmap bmp, float pxX, float pxY,
            RectangleF srcLogical, RectangleF destLogical)
        {
            if (bmp == null || pxX <= 0f || srcLogical.Width <= 0.01f || srcLogical.Height <= 0.01f) return false;

            float sx = srcLogical.X * pxX;
            float sy = srcLogical.Y * pxY;
            float sw = srcLogical.Width * pxX;
            float sh = srcLogical.Height * pxY;
            float x0 = Math.Max(0f, sx);
            float y0 = Math.Max(0f, sy);
            float x1 = Math.Min(bmp.Width, sx + sw);
            float y1 = Math.Min(bmp.Height, sy + sh);
            if (x1 - x0 < 0.01f || y1 - y0 < 0.01f) return false;

            RectangleF src = new RectangleF(x0, y0, x1 - x0, y1 - y0);
            float scaleX = destLogical.Width / srcLogical.Width;
            float scaleY = destLogical.Height / srcLogical.Height;
            float dx0 = destLogical.X + (x0 - sx) / pxX * scaleX;
            float dy0 = destLogical.Y + (y0 - sy) / pxY * scaleY;
            float dx1 = destLogical.X + (x1 - sx) / pxX * scaleX;
            float dy1 = destLogical.Y + (y1 - sy) / pxY * scaleY;
            PointF[] dest = new PointF[]
            {
                new PointF(dx0, dy0),
                new PointF(dx1, dy0),
                new PointF(dx0, dy1)
            };

            InterpolationMode oldInterp = g.InterpolationMode;
            PixelOffsetMode oldPixel = g.PixelOffsetMode;
            CompositingMode oldCompositing = g.CompositingMode;
            try
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingMode = CompositingMode.SourceOver;
                using (ImageAttributes attrs = new ImageAttributes())
                {
                    attrs.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(bmp, dest, src, GraphicsUnit.Pixel, attrs);
                }
            }
            finally
            {
                g.InterpolationMode = oldInterp;
                g.PixelOffsetMode = oldPixel;
                g.CompositingMode = oldCompositing;
            }
            return true;
        }

        public static void DrawPanel(Graphics g, RectangleF rect, float radius)
        {
            DrawPanel(g, rect, radius, GlassStyle.Panel);
        }

        public static void DrawPanel(Graphics g, RectangleF rect, float radius, GlassStyle style)
        {
            if (rect.Width < 6f || rect.Height < 6f) return;
            float r = radius + 4f;
            if (r > rect.Height * 0.5f) r = rect.Height * 0.5f;

            // v4.4 hybrid glass floats higher: a wider, softer stack of shadows (the CSS card
            // shadow "0 18px 50px" analogue) lifts every panel off the wallpaper.
            using (GraphicsPath s0 = Theme.RoundedRect(new RectangleF(rect.X - 12f, rect.Y + 20f, rect.Width + 24f, rect.Height), r + 8f))
            using (SolidBrush b0 = new SolidBrush(Color.FromArgb(16, 3, 7, 22)))
            {
                g.FillPath(b0, s0);
            }
            using (GraphicsPath s1 = Theme.RoundedRect(new RectangleF(rect.X - 6f, rect.Y + 12f, rect.Width + 12f, rect.Height), r + 5f))
            using (SolidBrush b1 = new SolidBrush(Color.FromArgb(22, 3, 7, 22)))
            {
                g.FillPath(b1, s1);
            }
            using (GraphicsPath s2 = Theme.RoundedRect(new RectangleF(rect.X - 2f, rect.Y + 6f, rect.Width + 4f, rect.Height), r + 2f))
            using (SolidBrush b2 = new SolidBrush(Color.FromArgb(30, 3, 7, 22)))
            {
                g.FillPath(b2, s2);
            }
            using (GraphicsPath s3 = Theme.RoundedRect(new RectangleF(rect.X, rect.Y + 2.5f, rect.Width, rect.Height), r))
            using (SolidBrush b3 = new SolidBrush(Color.FromArgb(40, 3, 7, 22)))
            {
                g.FillPath(b3, s3);
            }

            using (GraphicsPath path = Theme.RoundedRect(rect, r))
            {
                GraphicsState state = g.Save();
                try
                {
                    g.SetClip(path, CombineMode.Intersect);

                    // v4.5 clear glass: the wallpaper passes straight through, lightly graded;
                    // the blurred frosted cache is only a fallback when no clear cache exists.
                    if (!DrawClearSample(g, rect, rect) && !DrawBackdrop(g, rect))
                    {
                        using (LinearGradientBrush fallback = new LinearGradientBrush(
                            rect, Color.FromArgb(255, 34, 52, 108), Color.FromArgb(255, 16, 25, 54), 90f))
                        {
                            fallback.WrapMode = WrapMode.TileFlipXY;
                            g.FillPath(fallback, path);
                        }
                    }

                    // 1. Crown bezel (LiquidGlass-Vue "clear": bezel ~ min(20, 0.36 d), pull ~ 1.3).
                    //    A wide band inside the rim redraws the wallpaper magnified about the panel
                    //    centre, so whatever lies behind the glass visibly bends toward the edge.
                    float minDim = Math.Min(rect.Width, rect.Height);
                    float bezel = Math.Min(20f, Math.Max(4f, minDim * 0.34f));
                    if (bezel > minDim * 0.42f) bezel = minDim * 0.42f;
                    float pull = 1f + Math.Min(0.30f, 108f / Math.Max(48f, minDim));
                    float bezelInset = 1.2f;
                    float innerInset = bezelInset + bezel;
                    RectangleF innerBandRect = new RectangleF(rect.X + innerInset, rect.Y + innerInset,
                        rect.Width - innerInset * 2f, rect.Height - innerInset * 2f);
                    if (innerBandRect.Width > 4f && innerBandRect.Height > 4f)
                    {
                        using (GraphicsPath bandOuter = Theme.RoundedRect(new RectangleF(rect.X + bezelInset, rect.Y + bezelInset,
                            rect.Width - bezelInset * 2f, rect.Height - bezelInset * 2f), Math.Max(1f, r - bezelInset)))
                        using (GraphicsPath bandInner = Theme.RoundedRect(innerBandRect, Math.Max(1f, r - innerInset)))
                        {
                            GraphicsState bandState = g.Save();
                            try
                            {
                                g.SetClip(bandOuter, CombineMode.Replace);
                                g.SetClip(bandInner, CombineMode.Exclude);
                                GraphicsState texState = g.Save();
                                try
                                {
                                    float cx = rect.X + rect.Width * 0.5f;
                                    float cy = rect.Y + rect.Height * 0.5f;
                                    g.TranslateTransform(cx, cy);
                                    g.ScaleTransform(pull, pull);
                                    g.TranslateTransform(-cx, -cy);
                                    if (!DrawClearSample(g, rect, rect)) DrawBackdrop(g, rect);
                                }
                                finally
                                {
                                    g.Restore(texState);
                                }

                                // The bent band catches light top-left and cools toward the bottom.
                                using (LinearGradientBrush crownLight = new LinearGradientBrush(rect,
                                    Color.FromArgb(style == GlassStyle.Bright ? 42 : 32, 236, 244, 255),
                                    Color.FromArgb(6, 176, 204, 255), 50f))
                                {
                                    crownLight.WrapMode = WrapMode.TileFlipXY;
                                    g.FillPath(crownLight, bandOuter);
                                }
                                using (LinearGradientBrush crownShade = new LinearGradientBrush(rect,
                                    Color.FromArgb(4, 8, 14, 40), Color.FromArgb(30, 8, 14, 40), 90f))
                                {
                                    crownShade.WrapMode = WrapMode.TileFlipXY;
                                    g.FillPath(crownShade, bandOuter);
                                }
                            }
                            finally
                            {
                                g.Restore(bandState);
                            }

                            // Inner lip of the crown: the crisp line where the bent bezel meets the
                            // perfectly clear centre pane (replaces the old narrow 7 px edge pen).
                            using (LinearGradientBrush lipBrush = new LinearGradientBrush(rect,
                                Color.FromArgb(style == GlassStyle.Bright ? 108 : 82, 240, 248, 255),
                                Color.FromArgb(14, 190, 214, 255), 55f))
                            using (Pen lipPen = new Pen(lipBrush, 1.25f))
                            {
                                lipPen.LineJoin = LineJoin.Round;
                                g.DrawPath(lipPen, bandInner);
                            }
                        }
                    }

                    // 2. Tint: a whisper of deep blue, not a coat of paint. The wallpaper's pools
                    //    stay readable through hero cards (Bright), panels and the raised rail.
                    Color tintTop;
                    Color tintBot;
                    if (style == GlassStyle.Bright)
                    {
                        tintTop = Color.FromArgb(24, 46, 78, 140);
                        tintBot = Color.FromArgb(44, 22, 36, 86);
                    }
                    else if (style == GlassStyle.Raised)
                    {
                        tintTop = Color.FromArgb(44, 26, 42, 86);
                        tintBot = Color.FromArgb(62, 14, 24, 60);
                    }
                    else if (style == GlassStyle.Clear)
                    {
                        tintTop = Color.FromArgb(18, 48, 78, 134);
                        tintBot = Color.FromArgb(34, 20, 36, 84);
                    }
                    else
                    {
                        tintTop = Color.FromArgb(30, 38, 62, 108);
                        tintBot = Color.FromArgb(50, 16, 28, 68);
                    }
                    using (LinearGradientBrush tint = new LinearGradientBrush(rect, tintTop, tintBot, 90f))
                    {
                        tint.WrapMode = WrapMode.TileFlipXY;
                        g.FillPath(tint, path);
                    }

                    // 3. Almost no frost in the pane: the clear material keeps its centre crisp
                    //    and only a breath of milk softens the whole card.
                    using (LinearGradientBrush frost = new LinearGradientBrush(rect,
                        Color.FromArgb(style == GlassStyle.Bright ? 12 : (style == GlassStyle.Clear ? 8 : 10), 220, 234, 255),
                        Color.FromArgb(style == GlassStyle.Bright ? 5 : (style == GlassStyle.Clear ? 4 : 6), 196, 212, 250), 90f))
                    {
                        frost.WrapMode = WrapMode.TileFlipXY;
                        g.FillPath(frost, path);
                    }

                    // Barely-there grain: clear glass is polished, not sand-blasted.
                    FillGrain(g, rect, true);

                    // Specular sheen rolling off the top edge.
                    float sheenH = Math.Max(18f, Math.Min(rect.Height * 0.5f, 96f));
                    RectangleF sheenRect = new RectangleF(rect.X, rect.Y, rect.Width, sheenH);
                    using (LinearGradientBrush sheen = new LinearGradientBrush(sheenRect,
                        Color.FromArgb(style == GlassStyle.Bright ? 28 : 17, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255), 90f))
                    {
                        sheen.WrapMode = WrapMode.TileFlipXY;
                        ColorBlend blend = new ColorBlend(3);
                        blend.Colors = new Color[]
                        {
                            Color.FromArgb(style == GlassStyle.Bright ? 28 : 17, 255, 255, 255),
                            Color.FromArgb(style == GlassStyle.Bright ? 8 : 5, 255, 255, 255),
                            Color.FromArgb(0, 255, 255, 255)
                        };
                        blend.Positions = new float[] { 0f, 0.55f, 1f };
                        sheen.InterpolationColors = blend;
                        g.FillRectangle(sheen, sheenRect);
                    }

                    // Liquid highlight: a soft pool of light in the upper-left corner.
                    if (style == GlassStyle.Bright || style == GlassStyle.Clear)
                    {
                        Theme.DrawSoftGlow(g, rect.X + rect.Width * 0.16f, rect.Y + 6f,
                            Math.Min(rect.Width * 0.5f, 210f), Math.Min(rect.Height * 0.55f, 130f),
                            Color.FromArgb(style == GlassStyle.Bright ? 28 : 16, 214, 232, 255));
                    }

                    // Inner glass thickness: thin second edge just inside the rim, like the
                    // double outline of a moulded glass lens.
                    float inset = 3.4f;
                    using (GraphicsPath inner = Theme.RoundedRect(
                        new RectangleF(rect.X + inset, rect.Y + inset, rect.Width - inset * 2f, rect.Height - inset * 2f), r - inset))
                    using (LinearGradientBrush innerBrush = new LinearGradientBrush(rect,
                        Color.FromArgb(58, 255, 255, 255), Color.FromArgb(10, 255, 255, 255), 60f))
                    using (Pen innerPen = new Pen(innerBrush, 1.0f))
                    {
                        g.DrawPath(innerPen, inner);
                    }

                    // Reflected light pooling along the bottom edge.
                    RectangleF bottomPool = new RectangleF(rect.X + r * 0.6f, rect.Bottom - 14f, rect.Width - r * 1.2f, 13f);
                    if (bottomPool.Width > 4f)
                    {
                        using (LinearGradientBrush bp = new LinearGradientBrush(bottomPool,
                            Color.FromArgb(0, 218, 234, 255), Color.FromArgb(18, 218, 234, 255), 90f))
                        {
                            bp.WrapMode = WrapMode.TileFlipXY;
                            g.FillRectangle(bp, bottomPool);
                        }
                    }
                }
                finally
                {
                    g.Restore(state);
                }

                // v4.4 dispersion fringe: a faint spectral bleed just outside the crisp rim, the
                // way a thick glass edge splits light (cyan -> violet -> warm gold).
                using (GraphicsPath bleedPath = Theme.RoundedRect(new RectangleF(rect.X - 0.6f, rect.Y - 0.6f,
                    rect.Width + 1.2f, rect.Height + 1.2f), r + 0.6f))
                using (LinearGradientBrush bleedBrush = new LinearGradientBrush(
                    new RectangleF(rect.X - 2f, rect.Y - 2f, Math.Max(1f, rect.Width) + 4f, Math.Max(1f, rect.Height) + 4f),
                    Color.Transparent, Color.Transparent, 52f))
                {
                    bleedBrush.WrapMode = WrapMode.TileFlipXY;
                    int ba = style == GlassStyle.Bright ? 80 : 58;
                    ColorBlend bb = new ColorBlend(4);
                    bb.Colors = new Color[]
                    {
                        Color.FromArgb(ba, 120, 214, 255),
                        Color.FromArgb(ba / 3, 170, 196, 255),
                        Color.FromArgb(ba, 190, 160, 255),
                        Color.FromArgb(Math.Min(255, ba + 20), 255, 214, 150)
                    };
                    bb.Positions = new float[] { 0f, 0.38f, 0.66f, 1f };
                    bleedBrush.InterpolationColors = bb;
                    using (Pen bleed = new Pen(bleedBrush, 2.8f))
                    {
                        g.DrawPath(bleed, bleedPath);
                    }
                }

                // Rim light with chromatic dispersion: ice-white where the light hits (top-left),
                // drifting through cool cyan and a breath of violet into warm tassel gold at the
                // far bottom-right corner. It still reads clearly on any wallpaper colour.
                RectangleF rimBounds = new RectangleF(rect.X - 0.5f, rect.Y - 0.5f, rect.Width + 1f, rect.Height + 1f);
                using (LinearGradientBrush rimBrush = new LinearGradientBrush(rimBounds, Color.Transparent, Color.Transparent, 52f))
                {
                    rimBrush.WrapMode = WrapMode.TileFlipXY;
                    ColorBlend cb = new ColorBlend(4);
                    int hi = style == GlassStyle.Bright ? 236 : 208;
                    cb.Colors = new Color[]
                    {
                        Color.FromArgb(hi, 248, 251, 255),
                        Color.FromArgb((int)(hi * 0.70f), 206, 230, 255),
                        Color.FromArgb((int)(hi * 0.54f), 224, 212, 255),
                        Color.FromArgb((int)(hi * 0.46f), 255, 226, 184)
                    };
                    cb.Positions = new float[] { 0f, 0.36f, 0.68f, 1f };
                    rimBrush.InterpolationColors = cb;
                    using (Pen rim = new Pen(rimBrush, style == GlassStyle.Bright ? 1.6f : 1.4f))
                    {
                        g.DrawPath(rim, path);
                    }
                }

                // Specular arc on the top edge.
                if (rect.Width > r * 2.6f)
                {
                    float arcInset = r * 0.95f;
                    RectangleF rimRect = new RectangleF(rect.X + arcInset, rect.Y + 1.1f, rect.Width - arcInset * 2f, 2f);
                    using (LinearGradientBrush arcBrush = new LinearGradientBrush(rimRect, Color.White, Color.White, 0f))
                    {
                        arcBrush.WrapMode = WrapMode.TileFlipXY;
                        ColorBlend cb = new ColorBlend(3);
                        int peak = style == GlassStyle.Bright ? 220 : 170;
                        cb.Colors = new Color[]
                        {
                            Color.FromArgb(0, 255, 255, 255),
                            Color.FromArgb(peak, 255, 255, 255),
                            Color.FromArgb(0, 255, 255, 255)
                        };
                        cb.Positions = new float[] { 0f, 0.5f, 1f };
                        arcBrush.InterpolationColors = cb;
                        using (Pen arcPen = new Pen(arcBrush, 1.5f))
                        {
                            g.DrawLine(arcPen, rimRect.X, rimRect.Y, rimRect.Right, rimRect.Y);
                        }
                    }
                }
            }
        }

        // Recessed glass well used for small inner chips on top of a panel.
        public static void DrawWell(Graphics g, RectangleF rect, float radius, Color tint)
        {
            if (rect.Width < 4f || rect.Height < 4f) return;
            using (GraphicsPath path = Theme.RoundedRect(rect, radius))
            {
                using (LinearGradientBrush fill = new LinearGradientBrush(rect,
                    Color.FromArgb(tint.A, tint.R, tint.G, tint.B),
                    Color.FromArgb((int)(tint.A * 0.62f), tint.R, tint.G, tint.B), 90f))
                {
                    fill.WrapMode = WrapMode.TileFlipXY;
                    g.FillPath(fill, path);
                }
                using (LinearGradientBrush edge = new LinearGradientBrush(rect,
                    Color.FromArgb(30, 255, 255, 255), Color.FromArgb(10, 255, 255, 255), 90f))
                {
                    edge.WrapMode = WrapMode.TileFlipXY;
                    using (Pen p = new Pen(edge, 1f))
                    {
                        g.DrawPath(p, path);
                    }
                }
            }
        }

        // Capsule / pill material: frosted tint plus a bright rim on the upper edge.
        public static void DrawCapsule(Graphics g, RectangleF rect, float radius, Color fillTop, Color fillBottom,
            Color rimColor, float rimAlpha, bool glossy)
        {
            using (GraphicsPath path = Theme.RoundedRect(rect, radius))
            {
                if (fillTop.A > 0 || fillBottom.A > 0)
                {
                    using (LinearGradientBrush fill = new LinearGradientBrush(rect, fillTop, fillBottom, 90f))
                    {
                        fill.WrapMode = WrapMode.TileFlipXY;
                        g.FillPath(fill, path);
                    }
                }
                if (glossy && rect.Height > 8f)
                {
                    RectangleF sheen = new RectangleF(rect.X + radius * 0.5f, rect.Y + 1f, rect.Width - radius, Math.Min(rect.Height * 0.46f, 12f));
                    if (sheen.Width > 2f)
                    {
                        using (LinearGradientBrush sb = new LinearGradientBrush(new RectangleF(sheen.X, sheen.Y, sheen.Width, sheen.Height + 0.5f),
                            Color.FromArgb(96, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                        {
                            sb.WrapMode = WrapMode.TileFlipXY;
                            g.FillRectangle(sb, sheen);
                        }
                    }
                }
                if (rimAlpha > 0f)
                {
                    float inset = 0.6f;
                    RectangleF rimRect = new RectangleF(rect.X + inset, rect.Y + inset, Math.Max(1f, rect.Width - inset * 2f), Math.Max(1f, rect.Height - inset * 2f));
                    using (LinearGradientBrush rim = new LinearGradientBrush(rimRect,
                        Color.FromArgb((int)Math.Min(255f, rimAlpha), rimColor), Color.FromArgb(0, rimColor), 90f))
                    {
                        rim.WrapMode = WrapMode.TileFlipXY;
                        ColorBlend cb = new ColorBlend(3);
                        cb.Colors = new Color[]
                        {
                            Color.FromArgb((int)Math.Min(255f, rimAlpha), rimColor),
                            Color.FromArgb((int)Math.Min(255f, rimAlpha * 0.36f), rimColor),
                            Color.FromArgb((int)Math.Min(255f, rimAlpha * 0.08f), rimColor)
                        };
                        cb.Positions = new float[] { 0f, 0.5f, 1f };
                        rim.InterpolationColors = cb;
                        using (Pen p = new Pen(rim, 1.1f))
                        {
                            using (GraphicsPath rimPath = Theme.RoundedRect(rimRect, Math.Max(1f, radius - inset)))
                            {
                                g.DrawPath(p, rimPath);
                            }
                        }
                    }
                }
            }
        }

        // Frosted-glass grain: a small seamless tile of premultiplied light and dark speckles,
        // built once with a fixed seed so every panel shares the same sand-blasted texture.
        private static Bitmap GrainTexture(bool faint)
        {
            if (faint && _grainFaint != null) return _grainFaint;
            if (!faint && _grain != null) return _grain;
            Bitmap bmp = new Bitmap(GrainTile, GrainTile, PixelFormat.Format32bppPArgb);
            Rectangle rect = new Rectangle(0, 0, GrainTile, GrainTile);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                int stride = data.Stride;
                byte[] buffer = new byte[stride * GrainTile];
                Random rng = new Random(20261227);
                for (int y = 0; y < GrainTile; y++)
                {
                    int row = y * stride;
                    for (int x = 0; x < GrainTile; x++)
                    {
                        int roll = rng.Next(100);
                        if (roll >= 80) continue; // transparent: most of the tile stays clear
                        int i = row + x * 4;
                        if (roll < 48)
                        {
                            // Light speck: the frosted sparkle. Premultiplied channels stay <= alpha.
                            int a = rng.Next(8, 22);
                            byte v = (byte)(a * rng.Next(55, 101) / 100);
                            if (faint) { a = Math.Max(2, a / 2); v = (byte)(v / 2); }
                            buffer[i] = v;
                            buffer[i + 1] = v;
                            buffer[i + 2] = v;
                            buffer[i + 3] = (byte)a;
                        }
                        else
                        {
                            // Dark speck: sand-blasted shadow grain.
                            int a = rng.Next(6, 16);
                            byte v = (byte)(a * rng.Next(0, 30) / 100);
                            if (faint) { a = Math.Max(2, a / 2); v = (byte)(v / 2); }
                            buffer[i] = v;
                            buffer[i + 1] = v;
                            buffer[i + 2] = v;
                            buffer[i + 3] = (byte)a;
                        }
                    }
                }
                Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            if (faint) _grainFaint = bmp; else _grain = bmp;
            return bmp;
        }

        // Fills the (already clipped) rectangle with the tiled grain. Cheap: one static tile brush.
        private static void FillGrain(Graphics g, RectangleF rect, bool faint)
        {
            Bitmap grain = GrainTexture(faint);
            InterpolationMode oldInterp = g.InterpolationMode;
            try
            {
                // Keep the grain crisp instead of letting the page-wide bicubic setting smear it.
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                using (TextureBrush brush = new TextureBrush(grain, WrapMode.Tile))
                {
                    g.FillRectangle(brush, rect);
                }
            }
            finally
            {
                g.InterpolationMode = oldInterp;
            }
        }

        private static void BoxBlur(Bitmap bmp, int radius, int passes)
        {
            if (radius <= 0 || passes <= 0) return;
            int w = bmp.Width;
            int h = bmp.Height;
            Rectangle rect = new Rectangle(0, 0, w, h);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            try
            {
                int stride = data.Stride;
                byte[] buffer = new byte[stride * h];
                byte[] temp = new byte[stride * h];
                Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
                for (int pass = 0; pass < passes; pass++)
                {
                    BlurHorizontal(buffer, temp, w, h, stride, radius);
                    BlurVertical(temp, buffer, w, h, stride, radius);
                }
                Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        private static void BlurHorizontal(byte[] src, byte[] dst, int w, int h, int stride, int radius)
        {
            int window = radius * 2 + 1;
            for (int y = 0; y < h; y++)
            {
                int row = y * stride;
                for (int c = 0; c < 4; c++)
                {
                    int sum = 0;
                    for (int i = -radius; i <= radius; i++)
                    {
                        int x = i < 0 ? 0 : (i >= w ? w - 1 : i);
                        sum += src[row + x * 4 + c];
                    }
                    for (int x = 0; x < w; x++)
                    {
                        dst[row + x * 4 + c] = (byte)(sum / window);
                        int outX = x - radius; if (outX < 0) outX = 0;
                        int inX = x + radius + 1; if (inX >= w) inX = w - 1;
                        sum += src[row + inX * 4 + c] - src[row + outX * 4 + c];
                    }
                }
            }
        }

        private static void BlurVertical(byte[] src, byte[] dst, int w, int h, int stride, int radius)
        {
            int window = radius * 2 + 1;
            for (int x = 0; x < w; x++)
            {
                int col = x * 4;
                for (int c = 0; c < 4; c++)
                {
                    int sum = 0;
                    for (int i = -radius; i <= radius; i++)
                    {
                        int y = i < 0 ? 0 : (i >= h ? h - 1 : i);
                        sum += src[y * stride + col + c];
                    }
                    for (int y = 0; y < h; y++)
                    {
                        dst[y * stride + col + c] = (byte)(sum / window);
                        int outY = y - radius; if (outY < 0) outY = 0;
                        int inY = y + radius + 1; if (inY >= h) inY = h - 1;
                        sum += src[inY * stride + col + c] - src[outY * stride + col + c];
                    }
                }
            }
        }
    }
}
