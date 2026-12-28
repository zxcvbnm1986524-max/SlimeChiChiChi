using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace SlimeChiChiChi
{
    /// <summary>
    /// 32-bit top-down DIB surface. GDI+ draws into it through the wrapped Bitmap while GDI
    /// (BitBlt / AlphaBlend) composites it at full speed, which keeps the page transition
    /// compositor smooth even at 150% DPI where GDI+ scaled blits are far too slow.
    /// </summary>
    internal sealed class DibSurface : IDisposable
    {
        private IntPtr _dib;
        private IntPtr _dc;
        private IntPtr _oldObject;
        private Bitmap _bitmap;
        private readonly int _width;
        private readonly int _height;

        public int Width { get { return _width; } }
        public int Height { get { return _height; } }
        public Bitmap Bitmap { get { return _bitmap; } }
        public IntPtr Dc { get { return _dc; } }

        public DibSurface(int width, int height)
        {
            _width = Math.Max(1, width);
            _height = Math.Max(1, height);
            NativeMethods.BITMAPINFO info = new NativeMethods.BITMAPINFO();
            info.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(NativeMethods.BITMAPINFOHEADER));
            info.bmiHeader.biWidth = _width;
            info.bmiHeader.biHeight = -_height;
            info.bmiHeader.biPlanes = 1;
            info.bmiHeader.biBitCount = 32;
            info.bmiHeader.biCompression = 0;
            IntPtr bits;
            _dib = NativeMethods.CreateDIBSection(IntPtr.Zero, ref info, NativeMethods.DIB_RGB_COLORS, out bits, IntPtr.Zero, 0);
            if (_dib == IntPtr.Zero || bits == IntPtr.Zero)
            {
                CleanupHandles();
                throw new InvalidOperationException("无法创建绘图表面。");
            }
            _dc = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
            if (_dc != IntPtr.Zero) _oldObject = NativeMethods.SelectObject(_dc, _dib);
            _bitmap = new Bitmap(_width, _height, _width * 4, PixelFormat.Format32bppPArgb, bits);
        }

        /// <summary>Creates a GDI+ Graphics with the standard UI quality settings for this surface.</summary>
        public Graphics CreateGraphics()
        {
            Graphics g = Graphics.FromImage(_bitmap);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.Default;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            return g;
        }

        public void Clear(Color color)
        {
            using (Graphics g = Graphics.FromImage(_bitmap))
            {
                g.Clear(color);
            }
        }

        /// <summary>Copies a rectangle from another surface onto this one (1:1 pixels).</summary>
        public void CopyFrom(DibSurface source, Rectangle srcRect, int dstX, int dstY)
        {
            if (source == null || _dc == IntPtr.Zero || source._dc == IntPtr.Zero) return;
            NativeMethods.BitBlt(_dc, dstX, dstY, srcRect.Width, srcRect.Height, source._dc, srcRect.X, srcRect.Y, NativeMethods.SRCCOPY);
        }

        /// <summary>Copies a rectangle of this surface to an external device context (1:1 pixels).</summary>
        public void BlitTo(IntPtr destDc, int dstX, int dstY, int srcX, int srcY, int width, int height)
        {
            if (_dc == IntPtr.Zero || width <= 0 || height <= 0) return;
            NativeMethods.BitBlt(destDc, dstX, dstY, width, height, _dc, srcX, srcY, NativeMethods.SRCCOPY);
        }

        /// <summary>Stretches the whole surface onto an external device context with constant alpha blending.</summary>
        public void AlphaBlendTo(IntPtr destDc, int dx, int dy, int dw, int dh, byte alpha)
        {
            if (_dc == IntPtr.Zero || dw <= 0 || dh <= 0) return;
            if (alpha >= 250)
            {
                // Fully opaque: a stretched AlphaBlend with SourceConstantAlpha=255 is a plain stretch copy.
                alpha = 255;
            }
            NativeMethods.BLENDFUNCTION blend = new NativeMethods.BLENDFUNCTION();
            blend.BlendOp = NativeMethods.AC_SRC_OVER;
            blend.BlendFlags = 0;
            blend.SourceConstantAlpha = alpha;
            blend.AlphaFormat = 0;
            NativeMethods.AlphaBlend(destDc, dx, dy, dw, dh, _dc, 0, 0, _width, _height, blend);
        }

        /// <summary>Stretches a source rectangle onto an external device context with constant alpha blending.</summary>
        public void AlphaBlendRectTo(IntPtr destDc, int dx, int dy, int dw, int dh, int srcX, int srcY, int srcW, int srcH, byte alpha)
        {
            if (_dc == IntPtr.Zero || dw <= 0 || dh <= 0 || srcW <= 0 || srcH <= 0) return;
            NativeMethods.BLENDFUNCTION blend = new NativeMethods.BLENDFUNCTION();
            blend.BlendOp = NativeMethods.AC_SRC_OVER;
            blend.BlendFlags = 0;
            blend.SourceConstantAlpha = alpha;
            blend.AlphaFormat = 0;
            NativeMethods.AlphaBlend(destDc, dx, dy, dw, dh, _dc, srcX, srcY, srcW, srcH, blend);
        }

        private void CleanupHandles()
        {
            if (_dc != IntPtr.Zero)
            {
                if (_oldObject != IntPtr.Zero)
                {
                    NativeMethods.SelectObject(_dc, _oldObject);
                    _oldObject = IntPtr.Zero;
                }
                NativeMethods.DeleteDC(_dc);
                _dc = IntPtr.Zero;
            }
            if (_dib != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(_dib);
                _dib = IntPtr.Zero;
            }
        }

        public void Dispose()
        {
            if (_bitmap != null)
            {
                _bitmap.Dispose();
                _bitmap = null;
            }
            CleanupHandles();
        }
    }
}
