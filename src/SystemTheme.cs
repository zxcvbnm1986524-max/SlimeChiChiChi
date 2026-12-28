using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using Microsoft.Win32;

namespace SlimeChiChiChi
{
    internal sealed class WallpaperColorInfo
    {
        public bool FromWallpaper;
        public string Base = "";
        public string Bg = "";
        public List<string> Colors = new List<string>();
    }

    internal sealed class SystemThemeInfo
    {
        public bool Light;
        public string Accent = "#4A7AFF";
        public bool AccentFromSystem;
        public WallpaperColorInfo Wall = new WallpaperColorInfo();
    }

    // Reads the Windows personalisation colours so the app wallpaper can follow the user's
    // desktop wallpaper: the current desktop image is downsampled, clustered into a few
    // dominant colours, and turned into a deep base colour, an app backdrop and a handful of
    // accent / glow colours. Light / dark mode picks how deep the base sits. When no desktop
    // wallpaper can be read (solid colour, policy, unreadable file) the old twilight defaults
    // are kept. Only HKCU values and the wallpaper file are read; nothing is written.
    internal static class SystemThemeService
    {
        private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        private const string DwmKey = @"Software\Microsoft\Windows\DWM";
        private const string DesktopKey = @"Control Panel\Desktop";
        private const string ColorsKey = @"Control Panel\Colors";
        private const string FallbackAccent = "#4A7AFF";
        private const int SampleW = 48;
        private const int SampleH = 27;

        private static readonly object WallLock = new object();
        private static string _wallCacheKey = "";
        private static WallpaperColorInfo _wallCache;

        public static SystemThemeInfo Read()
        {
            SystemThemeInfo info = new SystemThemeInfo();
            info.Light = ReadDword(PersonalizeKey, "AppsUseLightTheme", 0) != 0;

            int accent = ReadDword(DwmKey, "AccentColor", 0);
            if (accent != 0)
            {
                // AccentColor is stored as 0xAABBGGRR.
                int r = accent & 0xFF;
                int g = (accent >> 8) & 0xFF;
                int b = (accent >> 16) & 0xFF;
                info.Accent = ToHex(r, g, b);
                info.AccentFromSystem = true;
            }
            else
            {
                int colorization = ReadDword(DwmKey, "ColorizationColor", 0);
                if (colorization != 0)
                {
                    // ColorizationColor is 0xAARRGGBB.
                    int r = (colorization >> 16) & 0xFF;
                    int g = (colorization >> 8) & 0xFF;
                    int b = colorization & 0xFF;
                    info.Accent = ToHex(r, g, b);
                    info.AccentFromSystem = true;
                }
            }
            if (string.IsNullOrEmpty(info.Accent)) info.Accent = FallbackAccent;
            info.Wall = ReadWallpaper(info.Light);
            return info;
        }

        public static Color BackdropColor(SystemThemeInfo theme)
        {
            // Matches the milky .app fallback background (wallpaper colours mixed 90% toward white)
            // so no dark flash shows before the page paints.
            if (theme != null && theme.Wall != null && theme.Wall.FromWallpaper)
            {
                Color c;
                if (TryParseHex(theme.Wall.Bg, out c)) return MixWhite(c, 0.9);
                if (TryParseHex(theme.Wall.Base, out c)) return MixWhite(c, 0.9);
            }
            return Color.FromArgb(255, 238, 241, 248);
        }

        private static Color MixWhite(Color c, double amount)
        {
            int r = (int)Math.Round(c.R + (255 - c.R) * amount);
            int g = (int)Math.Round(c.G + (255 - c.G) * amount);
            int b = (int)Math.Round(c.B + (255 - c.B) * amount);
            return Color.FromArgb(255, r, g, b);
        }

        public static string Key(SystemThemeInfo theme)
        {
            if (theme == null) return "";
            string wall = "-";
            if (theme.Wall != null && theme.Wall.FromWallpaper)
            {
                wall = theme.Wall.Base + theme.Wall.Bg;
                if (theme.Wall.Colors != null)
                {
                    for (int i = 0; i < theme.Wall.Colors.Count; i++) wall += "|" + theme.Wall.Colors[i];
                }
            }
            return (theme.Light ? "1" : "0") + "|" + theme.Accent + "|" + wall;
        }

        // ------------------------------------------------------------------ wallpaper palette

        private static WallpaperColorInfo ReadWallpaper(bool light)
        {
            WallpaperColorInfo empty = new WallpaperColorInfo();
            string path = ResolveWallpaperPath();
            if (string.IsNullOrEmpty(path)) return empty;
            string key = "";
            try
            {
                FileInfo fi = new FileInfo(path);
                if (!fi.Exists) return empty;
                key = path + "|" + fi.Length.ToString(CultureInfo.InvariantCulture) + "|" + fi.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + (light ? "1" : "0");
            }
            catch
            {
                return empty;
            }
            lock (WallLock)
            {
                if (_wallCache != null && _wallCacheKey == key) return _wallCache;
            }
            WallpaperColorInfo info = AnalyzeWallpaper(path, light);
            if (info == null || !info.FromWallpaper) return empty;
            lock (WallLock)
            {
                _wallCacheKey = key;
                _wallCache = info;
            }
            return info;
        }

        private static string ResolveWallpaperPath()
        {
            try
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (!string.IsNullOrEmpty(dir))
                {
                    string transcoded = Path.Combine(dir, @"Microsoft\Windows\Themes\TranscodedWallpaper");
                    if (File.Exists(transcoded)) return transcoded;
                }
            }
            catch
            {
            }
            try
            {
                using (RegistryKey reg = Registry.CurrentUser.OpenSubKey(DesktopKey, false))
                {
                    if (reg != null)
                    {
                        string p = reg.GetValue("WallPaper", null) as string;
                        if (!string.IsNullOrEmpty(p))
                        {
                            p = Environment.ExpandEnvironmentVariables(p);
                            if (File.Exists(p)) return p;
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private sealed class ColorCluster
        {
            public double Weight;
            public double SumR;
            public double SumG;
            public double SumB;
            public double R;
            public double G;
            public double B;

            public void Add(double r, double g, double b, double weight)
            {
                Weight += weight;
                SumR += r * weight;
                SumG += g * weight;
                SumB += b * weight;
                R = SumR / Weight;
                G = SumG / Weight;
                B = SumB / Weight;
            }
        }

        private static WallpaperColorInfo AnalyzeWallpaper(string path, bool light)
        {
            WallpaperColorInfo info = new WallpaperColorInfo();
            List<ColorCluster> clusters = new List<ColorCluster>();
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (Image img = Image.FromStream(fs))
                using (Bitmap bmp = new Bitmap(SampleW, SampleH, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(img, 0, 0, SampleW, SampleH);
                    }
                    int total = 0;
                    for (int y = 0; y < SampleH; y++)
                    {
                        for (int x = 0; x < SampleW; x++)
                        {
                            Color c = bmp.GetPixel(x, y);
                            if (c.A < 128) continue;
                            total++;
                            ColorCluster best = null;
                            double bestD = 46.0;
                            for (int i = 0; i < clusters.Count; i++)
                            {
                                ColorCluster cc = clusters[i];
                                double d = ColorDist(c.R, c.G, c.B, cc.R, cc.G, cc.B);
                                if (d < bestD)
                                {
                                    bestD = d;
                                    best = cc;
                                }
                            }
                            if (best != null) best.Add(c.R, c.G, c.B, 1.0);
                            else
                            {
                                ColorCluster nc = new ColorCluster();
                                nc.Add(c.R, c.G, c.B, 1.0);
                                clusters.Add(nc);
                            }
                        }
                    }
                    if (total < 16) return info;

                    // Merge clusters that ended up close to each other, then keep the heaviest.
                    clusters.Sort(CompareByWeightDesc);
                    List<ColorCluster> merged = new List<ColorCluster>();
                    for (int i = 0; i < clusters.Count; i++)
                    {
                        ColorCluster c = clusters[i];
                        ColorCluster hit = null;
                        for (int j = 0; j < merged.Count; j++)
                        {
                            if (ColorDist(c.R, c.G, c.B, merged[j].R, merged[j].G, merged[j].B) < 40.0)
                            {
                                hit = merged[j];
                                break;
                            }
                        }
                        if (hit != null) hit.Add(c.R, c.G, c.B, c.Weight);
                        else
                        {
                            ColorCluster copy = new ColorCluster();
                            copy.Add(c.R, c.G, c.B, c.Weight);
                            merged.Add(copy);
                        }
                    }
                    merged.Sort(CompareByWeightDesc);
                    if (merged.Count > 12) merged.RemoveRange(12, merged.Count - 12);
                    for (int i = 0; i < merged.Count; i++) merged[i].Weight /= total;

                    BuildPalette(merged, light, info);
                }
            }
            catch
            {
                return new WallpaperColorInfo();
            }
            return info;
        }

        private static int CompareByWeightDesc(ColorCluster a, ColorCluster b)
        {
            return b.Weight.CompareTo(a.Weight);
        }

        private static void BuildPalette(List<ColorCluster> cs, bool light, WallpaperColorInfo info)
        {
            // 1. Deep base: the heaviest cluster that is already fairly dark, darkened or lifted
            //    to a fixed luminance so the white text on the glass keeps its contrast.
            ColorCluster dominant = cs[0];
            double bestDom = -1;
            for (int i = 0; i < cs.Count; i++)
            {
                ColorCluster c = cs[i];
                double l = Lum(c.R, c.G, c.B);
                if (l < 0.04 || l > 0.62) continue;
                double score = c.Weight * (1.2 - l);
                if (score > bestDom)
                {
                    bestDom = score;
                    dominant = c;
                }
            }
            double baseLum = light ? 0.155 : 0.115;
            double bgLum = light ? 0.082 : 0.062;
            double br, bgc, bb;
            double bgr, bgg, bgb;
            ScaleToLum(dominant.R, dominant.G, dominant.B, baseLum, out br, out bgc, out bb);
            ScaleToLum(br, bgc, bb, bgLum, out bgr, out bgg, out bgb);

            // 2. Primary accent: the most "usable" saturated colour (weighted by presence).
            ColorCluster accentSrc = null;
            double bestAcc = -1;
            for (int i = 0; i < cs.Count; i++)
            {
                ColorCluster c = cs[i];
                double h, s, v;
                RgbToHsv(c.R, c.G, c.B, out h, out s, out v);
                double l = Lum(c.R, c.G, c.B);
                if (s < 0.3 || l < 0.10 || c.Weight < 0.002) continue;
                double score = Math.Pow(c.Weight, 0.35) * Math.Pow(0.15 + s, 1.5) * (0.35 + l);
                if (score > bestAcc)
                {
                    bestAcc = score;
                    accentSrc = c;
                }
            }
            double ar, ag, ab;
            double accentHue = 0;
            if (accentSrc != null)
            {
                Vivid(accentSrc.R, accentSrc.G, accentSrc.B, 0.58, 0.80, 0.86, out ar, out ag, out ab);
                double s0, v0;
                RgbToHsv(ar, ag, ab, out accentHue, out s0, out v0);
            }
            else
            {
                ar = br + 90; ag = bgc + 70; ab = bb + 120;
                Clamp255(ref ar, ref ag, ref ab);
                accentHue = 220;
            }

            // 3. Secondary: a saturated cluster at least 24 degrees away in hue from the accent.
            ColorCluster secSrc = null;
            double bestSec = -1;
            for (int i = 0; i < cs.Count; i++)
            {
                ColorCluster c = cs[i];
                if (c == accentSrc) continue;
                double h, s, v;
                RgbToHsv(c.R, c.G, c.B, out h, out s, out v);
                if (s < 0.22 || c.Weight < 0.004) continue;
                double hd = HueDiff(h, accentHue);
                if (accentSrc != null && hd < 24.0) continue;
                double l = Lum(c.R, c.G, c.B);
                double score = Math.Pow(c.Weight, 0.35) * Math.Pow(0.15 + s, 1.5) * (0.35 + l) * (0.55 + Math.Min(1.0, hd / 60.0) * 0.45);
                if (score > bestSec)
                {
                    bestSec = score;
                    secSrc = c;
                }
            }
            double sr, sg, sb;
            if (secSrc != null)
            {
                Vivid(secSrc.R, secSrc.G, secSrc.B, 0.42, 0.70, 0.84, out sr, out sg, out sb);
            }
            else
            {
                Mix(ar, ag, ab, 255, 205, 140, 0.55, out sr, out sg, out sb);
            }

            // 4. Soft light: the brightest reasonably present cluster, eased towards the base.
            ColorCluster softSrc = null;
            double bestSoft = -1;
            for (int i = 0; i < cs.Count; i++)
            {
                ColorCluster c = cs[i];
                double l = Lum(c.R, c.G, c.B);
                if (c.Weight >= 0.01 && l >= 0.55 && l > bestSoft)
                {
                    bestSoft = l;
                    softSrc = c;
                }
            }
            double fr, fg, fb;
            if (softSrc != null) Mix(softSrc.R, softSrc.G, softSrc.B, br, bgc, bb, 0.18, out fr, out fg, out fb);
            else Mix(br, bgc, bb, 255, 255, 255, 0.55, out fr, out fg, out fb);

            // 5. Extra: the heaviest remaining chromatic cluster, kept muted so it never shouts.
            ColorCluster extraSrc = null;
            double bestExtra = -1;
            for (int i = 0; i < cs.Count; i++)
            {
                ColorCluster c = cs[i];
                if (c == accentSrc || c == secSrc || c == softSrc) continue;
                double h, s, v;
                RgbToHsv(c.R, c.G, c.B, out h, out s, out v);
                if (s < 0.25 || c.Weight < 0.008) continue;
                if (c.Weight > bestExtra)
                {
                    bestExtra = c.Weight;
                    extraSrc = c;
                }
            }
            double er, eg, eb;
            if (extraSrc != null) Vivid(extraSrc.R, extraSrc.G, extraSrc.B, 0.38, 0.62, 0.80, out er, out eg, out eb);
            else Mix(sr, sg, sb, br, bgc, bb, 0.40, out er, out eg, out eb);

            info.FromWallpaper = true;
            info.Base = ToHex((int)Math.Round(br), (int)Math.Round(bgc), (int)Math.Round(bb));
            info.Bg = ToHex((int)Math.Round(bgr), (int)Math.Round(bgg), (int)Math.Round(bgb));
            info.Colors.Add(ToHex((int)Math.Round(ar), (int)Math.Round(ag), (int)Math.Round(ab)));
            info.Colors.Add(ToHex((int)Math.Round(sr), (int)Math.Round(sg), (int)Math.Round(sb)));
            info.Colors.Add(ToHex((int)Math.Round(fr), (int)Math.Round(fg), (int)Math.Round(fb)));
            info.Colors.Add(ToHex((int)Math.Round(er), (int)Math.Round(eg), (int)Math.Round(eb)));
        }

        // ------------------------------------------------------------------ colour math

        private static double ColorDist(double r1, double g1, double b1, double r2, double g2, double b2)
        {
            double dr = r1 - r2, dg = g1 - g2, db = b1 - b2;
            return Math.Sqrt(dr * dr + dg * dg + db * db);
        }

        private static double Lum(double r, double g, double b)
        {
            return (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;
        }

        private static void Clamp255(ref double r, ref double g, ref double b)
        {
            if (r > 255) r = 255; if (r < 0) r = 0;
            if (g > 255) g = 255; if (g < 0) g = 0;
            if (b > 255) b = 255; if (b < 0) b = 0;
        }

        private static void ScaleToLum(double r, double g, double b, double target, out double or, out double og, out double ob)
        {
            double l = Lum(r, g, b);
            if (l < 0.02) l = 0.02;
            double k = target / l;
            if (k < 0.2) k = 0.2;
            if (k > 2.2) k = 2.2;
            or = r * k; og = g * k; ob = b * k;
            Clamp255(ref or, ref og, ref ob);
        }

        private static void Mix(double r1, double g1, double b1, double r2, double g2, double b2, double t, out double r, out double g, out double b)
        {
            r = r1 + (r2 - r1) * t;
            g = g1 + (g2 - g1) * t;
            b = b1 + (b2 - b1) * t;
        }

        private static void RgbToHsv(double r, double g, double b, out double h, out double s, out double v)
        {
            double rn = r / 255.0, gn = g / 255.0, bn = b / 255.0;
            double mx = Math.Max(rn, Math.Max(gn, bn));
            double mn = Math.Min(rn, Math.Min(gn, bn));
            double d = mx - mn;
            h = 0;
            if (d > 1e-6)
            {
                if (mx == rn) h = ((gn - bn) / d) % 6.0;
                else if (mx == gn) h = (bn - rn) / d + 2.0;
                else h = (rn - gn) / d + 4.0;
                h *= 60.0;
                if (h < 0) h += 360.0;
            }
            s = mx <= 0 ? 0 : d / mx;
            v = mx;
        }

        private static void HsvToRgb(double h, double s, double v, out double r, out double g, out double b)
        {
            double c = v * s;
            double hp = (((h % 360.0) + 360.0) % 360.0) / 60.0;
            double x = c * (1.0 - Math.Abs((hp % 2.0) - 1.0));
            double r1 = 0, g1 = 0, b1 = 0;
            if (hp < 1) { r1 = c; g1 = x; }
            else if (hp < 2) { r1 = x; g1 = c; }
            else if (hp < 3) { g1 = c; b1 = x; }
            else if (hp < 4) { g1 = x; b1 = c; }
            else if (hp < 5) { r1 = x; b1 = c; }
            else { r1 = c; b1 = x; }
            double m = v - c;
            r = (r1 + m) * 255.0;
            g = (g1 + m) * 255.0;
            b = (b1 + m) * 255.0;
        }

        private static void Vivid(double r, double g, double b, double minSat, double targetVal, double maxVal, out double or, out double og, out double ob)
        {
            double h, s, v;
            RgbToHsv(r, g, b, out h, out s, out v);
            if (s < minSat) s = minSat;
            if (s > 0.9) s = 0.9;
            if (v < targetVal) v = targetVal;
            else if (v > maxVal) v = maxVal;
            HsvToRgb(h, s, v, out or, out og, out ob);
            Clamp255(ref or, ref og, ref ob);
        }

        private static double HueDiff(double a, double b)
        {
            double d = Math.Abs(a - b) % 360.0;
            return d > 180.0 ? 360.0 - d : d;
        }

        private static bool TryParseHex(string hex, out Color color)
        {
            color = Color.Black;
            if (string.IsNullOrEmpty(hex) || hex.Length != 7 || hex[0] != '#') return false;
            int r, g, b;
            if (!int.TryParse(hex.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)) return false;
            if (!int.TryParse(hex.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)) return false;
            if (!int.TryParse(hex.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b)) return false;
            color = Color.FromArgb(255, r, g, b);
            return true;
        }

        // ------------------------------------------------------------------ registry

        private static int ReadDword(string subKey, string name, int fallback)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(subKey, false))
                {
                    if (key == null) return fallback;
                    object value = key.GetValue(name, null);
                    if (value == null) return fallback;
                    return Convert.ToInt32(value, CultureInfo.InvariantCulture);
                }
            }
            catch
            {
                return fallback;
            }
        }

        private static string ToHex(int r, int g, int b)
        {
            if (r < 0) r = 0; if (r > 255) r = 255;
            if (g < 0) g = 0; if (g > 255) g = 255;
            if (b < 0) b = 0; if (b > 255) b = 255;
            return "#" + r.ToString("X2", CultureInfo.InvariantCulture)
                + g.ToString("X2", CultureInfo.InvariantCulture)
                + b.ToString("X2", CultureInfo.InvariantCulture);
        }
    }
}
