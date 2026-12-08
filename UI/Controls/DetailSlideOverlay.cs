using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KerkenezTicket.UI.Controls
{
    /// <summary>
    /// High-FPS native GDI/AlphaBlend compositor overlay for smooth right-anchored
    /// expand/collapse transitions without Win32 child-HWND reparenting or reflow jitter.
    /// </summary>
    internal sealed class DetailSlideOverlay : Control
    {
        private const int WM_PRINT = 0x0317;
        private const int PRF_CHILDREN = 0x10;
        private const int PRF_CLIENT = 0x04;
        private const int PRF_ERASEBKGND = 0x08;
        private const int PRF_NONCLIENT = 0x02;
        private const int PRF_ALL = PRF_NONCLIENT | PRF_CLIENT | PRF_ERASEBKGND | PRF_CHILDREN;
        private const uint SRCCOPY = 0x00CC0020;
        private const int ShadowWidth = 14;

        private CachedSurface? _surfUnderlay;
        private CachedSurface? _surfStartDetail;
        private CachedSurface? _surfEndDetail;
        private CachedSurface? _surfScrim;
        private CachedSurface? _surfShadow;

        private IntPtr _bgBrush = IntPtr.Zero;
        private IntPtr _borderBrush = IntPtr.Zero;

        private int _startLeft;
        private int _targetLeft;
        private bool _expanding;
        private double _progress;
        private double _eased;

        private Rectangle _toggleBtnRelRect;
        private Font? _toggleBtnFont;
        private int _toggleMinClipY;
        private bool _hasToggleBtn;

        public int FrameCount { get; private set; }
        public double TotalPaintMs { get; private set; }
        public int CurrentLeft { get; private set; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateSolidBrush(int colorRef);

        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(
            IntPtr hdcDest, int xDest, int yDest, int width, int height,
            IntPtr hdcSrc, int xSrc, int ySrc, uint rop);

        [DllImport("msimg32.dll")]
        private static extern bool AlphaBlend(
            IntPtr hdcDest, int xoriginDest, int yoriginDest, int wDest, int hDest,
            IntPtr hdcSrc, int xoriginSrc, int yoriginSrc, int wSrc, int hSrc, uint ftn);

        private sealed class CachedSurface : IDisposable
        {
            public IntPtr MemDc { get; private set; }
            private IntPtr _hBitmap;
            private IntPtr _oldBitmap;
            public int Width { get; }
            public int Height { get; }

            public CachedSurface(Bitmap bmp)
            {
                Width = bmp.Width;
                Height = bmp.Height;
                MemDc = CreateCompatibleDC(IntPtr.Zero);
                _hBitmap = bmp.GetHbitmap(Color.FromArgb(0, 0, 0, 0));
                _oldBitmap = SelectObject(MemDc, _hBitmap);
            }

            public void Dispose()
            {
                if (MemDc != IntPtr.Zero)
                {
                    if (_oldBitmap != IntPtr.Zero)
                    {
                        SelectObject(MemDc, _oldBitmap);
                        _oldBitmap = IntPtr.Zero;
                    }
                    if (_hBitmap != IntPtr.Zero)
                    {
                        DeleteObject(_hBitmap);
                        _hBitmap = IntPtr.Zero;
                    }
                    DeleteDC(MemDc);
                    MemDc = IntPtr.Zero;
                }
            }
        }

        public DetailSlideOverlay()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.Opaque,
                true);
            UpdateStyles();
            TabStop = false;
            BackColor = Color.FromArgb(248, 249, 250);
        }

        public static Bitmap? CaptureControl(Control control)
        {
            if (control == null || control.IsDisposed || !control.IsHandleCreated)
                return null;
            if (control.Width <= 0 || control.Height <= 0)
                return null;

            var bmp = new Bitmap(control.Width, control.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(248, 249, 250));
                IntPtr hdc = g.GetHdc();
                try
                {
                    SendMessage(control.Handle, WM_PRINT, hdc, (IntPtr)PRF_ALL);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }
            return bmp;
        }

        public void ShowStaticFrame(Bitmap underlay, Bitmap? startDetail, int startLeft)
        {
            EnsureEffectResources();
            ClearBitmapSurfaces();

            _surfUnderlay = new CachedSurface(underlay);
            _surfStartDetail = startDetail != null ? new CachedSurface(startDetail) : null;
            _surfEndDetail = null;

            _startLeft = startLeft;
            _targetLeft = startLeft;
            _expanding = false;
            _progress = 0.0;
            _eased = 0.0;
            CurrentLeft = startLeft;

            Invalidate();
            Update();
        }

        public void StartTransition(
            Bitmap underlay,
            Bitmap startDetail,
            Bitmap endDetail,
            int startLeft,
            int targetLeft,
            bool expanding)
        {
            EnsureEffectResources();
            ClearBitmapSurfaces();

            _surfUnderlay = new CachedSurface(underlay);
            _surfStartDetail = new CachedSurface(startDetail);
            _surfEndDetail = new CachedSurface(endDetail);

            _startLeft = startLeft;
            _targetLeft = targetLeft;
            _expanding = expanding;
            _progress = 0.0;
            _eased = 0.0;
            CurrentLeft = startLeft;

            FrameCount = 0;
            TotalPaintMs = 0.0;

            Invalidate();
            Update();
        }

        public void SetProgress(double t)
        {
            _progress = Math.Clamp(t, 0.0, 1.0);
            _eased = 1.0 - Math.Pow(1.0 - _progress, 3);
            CurrentLeft = (int)Math.Round(_startLeft + (_targetLeft - _startLeft) * _eased);

            Invalidate();
            Update();
        }

        public void SetToggleButtonOverlay(Rectangle relRect, Font font, int minClipY = 0)
        {
            _toggleBtnRelRect = relRect;
            _toggleBtnFont = font;
            _toggleMinClipY = Math.Max(0, minClipY);
            _hasToggleBtn = relRect.Width > 0 && relRect.Height > 0 && font != null;
        }

        public void ClearSurfaces()
        {
            ClearBitmapSurfaces();
            _hasToggleBtn = false;
            _toggleBtnFont = null;
            _toggleBtnRelRect = Rectangle.Empty;
            _toggleMinClipY = 0;
        }

        private void ClearBitmapSurfaces()
        {
            _surfUnderlay?.Dispose();
            _surfUnderlay = null;
            _surfStartDetail?.Dispose();
            _surfStartDetail = null;
            _surfEndDetail?.Dispose();
            _surfEndDetail = null;
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            // Fully opaque OnPaint covers all pixels; skip background erase to prevent flicker.
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            long startTs = Stopwatch.GetTimestamp();

            int totalW = ClientSize.Width;
            int totalH = ClientSize.Height;
            if (totalW <= 0 || totalH <= 0)
            {
                return;
            }

            EnsureEffectResources();

            int curLeft = Math.Clamp(CurrentLeft, 0, totalW);
            int curW = totalW - curLeft;
            double expandAmount = _surfEndDetail == null
                ? (_startLeft == 0 ? 1.0 : 0.0)
                : (_expanding ? _eased : (1.0 - _eased));

            IntPtr dstDc = e.Graphics.GetHdc();
            try
            {
                if (curLeft > 0)
                {
                    if (_surfUnderlay != null)
                    {
                        int blitW = Math.Min(curLeft, _surfUnderlay.Width);
                        int blitH = Math.Min(totalH, _surfUnderlay.Height);
                        BitBlt(dstDc, 0, 0, blitW, blitH, _surfUnderlay.MemDc, 0, 0, SRCCOPY);
                    }
                    else
                    {
                        FillSolidRect(dstDc, 0, 0, curLeft, totalH, _bgBrush);
                    }

                    if (expandAmount > 0.01 && _surfScrim != null)
                    {
                        byte scrimAlpha = (byte)Math.Clamp((int)Math.Round(24.0 * expandAmount), 0, 255);
                        if (scrimAlpha > 0)
                        {
                            AlphaBlend(dstDc, 0, 0, curLeft, totalH, _surfScrim.MemDc, 0, 0, 1, 1, PackBlend(scrimAlpha, perPixelAlpha: false));
                        }
                    }

                    if (expandAmount > 0.01 && _surfShadow != null)
                    {
                        int shadowDrawW = Math.Min(ShadowWidth, curLeft);
                        int shadowX = curLeft - shadowDrawW;
                        int shadowSrcX = ShadowWidth - shadowDrawW;
                        byte shadowAlpha = (byte)Math.Clamp((int)Math.Round(255.0 * expandAmount), 0, 255);
                        if (shadowAlpha > 0 && shadowDrawW > 0)
                        {
                            AlphaBlend(
                                dstDc, shadowX, 0, shadowDrawW, totalH,
                                _surfShadow.MemDc, shadowSrcX, 0, shadowDrawW, 1,
                                PackBlend(shadowAlpha, perPixelAlpha: true));
                        }
                    }
                }

                if (curW > 0)
                {
                    FillSolidRect(dstDc, curLeft, 0, curW, totalH, _bgBrush);

                    if (_surfEndDetail == null)
                    {
                        if (_surfStartDetail != null)
                        {
                            int blitW = Math.Min(curW, _surfStartDetail.Width);
                            int blitH = Math.Min(totalH, _surfStartDetail.Height);
                            BitBlt(dstDc, curLeft, 0, blitW, blitH, _surfStartDetail.MemDc, 0, 0, SRCCOPY);
                        }
                    }
                    else if (_expanding)
                    {
                        int endW = Math.Min(curW, _surfEndDetail.Width);
                        int endH = Math.Min(totalH, _surfEndDetail.Height);
                        BitBlt(dstDc, curLeft, 0, endW, endH, _surfEndDetail.MemDc, 0, 0, SRCCOPY);

                        if (_progress < 0.45 && _surfStartDetail != null)
                        {
                            double fade = 1.0 - SmoothStep(0.0, 0.45, _progress);
                            byte startAlpha = (byte)Math.Clamp((int)Math.Round(255.0 * fade), 0, 255);
                            if (startAlpha > 2)
                            {
                                int startW = Math.Min(curW, _surfStartDetail.Width);
                                int startH = Math.Min(totalH, _surfStartDetail.Height);
                                AlphaBlend(
                                    dstDc, curLeft, 0, startW, startH,
                                    _surfStartDetail.MemDc, 0, 0, startW, startH,
                                    PackBlend(startAlpha, perPixelAlpha: false));
                            }
                        }
                    }
                    else
                    {
                        double blend = SmoothStep(0.20, 0.85, _progress);
                        byte endAlpha = (byte)Math.Clamp((int)Math.Round(255.0 * blend), 0, 255);

                        if (endAlpha < 253 && _surfStartDetail != null)
                        {
                            int startW = Math.Min(curW, _surfStartDetail.Width);
                            int startH = Math.Min(totalH, _surfStartDetail.Height);
                            BitBlt(dstDc, curLeft, 0, startW, startH, _surfStartDetail.MemDc, 0, 0, SRCCOPY);
                        }

                        if (endAlpha > 2)
                        {
                            int endW = Math.Min(curW, _surfEndDetail.Width);
                            int endH = Math.Min(totalH, _surfEndDetail.Height);
                            if (endAlpha >= 253)
                            {
                                BitBlt(dstDc, curLeft, 0, endW, endH, _surfEndDetail.MemDc, 0, 0, SRCCOPY);
                            }
                            else
                            {
                                AlphaBlend(
                                    dstDc, curLeft, 0, endW, endH,
                                    _surfEndDetail.MemDc, 0, 0, endW, endH,
                                    PackBlend(endAlpha, perPixelAlpha: false));
                            }
                        }
                    }

                    FillSolidRect(dstDc, curLeft, 0, 1, totalH, _borderBrush);
                }
            }
            finally
            {
                e.Graphics.ReleaseHdc(dstDc);
            }

            if (_hasToggleBtn && _toggleBtnFont != null && curW > 0)
            {
                var liveBtnRect = new Rectangle(
                    curLeft + _toggleBtnRelRect.X,
                    _toggleBtnRelRect.Y,
                    _toggleBtnRelRect.Width,
                    _toggleBtnRelRect.Height);

                var savedClip = e.Graphics.Clip;
                int clipTop = Math.Clamp(_toggleMinClipY, 0, totalH);
                int clipH = Math.Max(0, totalH - clipTop);
                e.Graphics.SetClip(new Rectangle(curLeft, clipTop, curW, clipH));
                try
                {
                    float scale = (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f;
                    ExpandToggleButton.DrawVisual(
                        e.Graphics,
                        liveBtnRect,
                        expandAmount,
                        isHovered: false,
                        isPressed: false,
                        isEnabled: true,
                        _toggleBtnFont,
                        scale);
                }
                finally
                {
                    e.Graphics.Clip = savedClip;
                }
            }

            long elapsedTicks = Stopwatch.GetTimestamp() - startTs;
            TotalPaintMs += (elapsedTicks * 1000.0) / Stopwatch.Frequency;
            FrameCount++;
        }

        private void EnsureEffectResources()
        {
            if (_bgBrush == IntPtr.Zero)
            {
                // COLORREF is 0x00BBGGRR for #F8F9FA -> R=248, G=249, B=250
                _bgBrush = CreateSolidBrush(0x00FAF9F8);
            }
            if (_borderBrush == IntPtr.Zero)
            {
                // #CBD5E1 -> R=203, G=213, B=225
                _borderBrush = CreateSolidBrush(0x00E1D5CB);
            }
            if (_surfScrim == null)
            {
                using var bmpScrim = new Bitmap(1, 1, PixelFormat.Format32bppPArgb);
                bmpScrim.SetPixel(0, 0, Color.FromArgb(255, 15, 23, 42));
                _surfScrim = new CachedSurface(bmpScrim);
            }
            if (_surfShadow == null)
            {
                using var bmpShadow = new Bitmap(ShadowWidth, 1, PixelFormat.Format32bppPArgb);
                for (int x = 0; x < ShadowWidth; x++)
                {
                    double norm = (double)x / (ShadowWidth - 1);
                    double alphaRatio = norm * norm; // smooth exponential falloff toward edge
                    int a = Math.Clamp((int)Math.Round(42.0 * alphaRatio), 0, 255);
                    // Premultiplied ARGB for RGB(15, 23, 42)
                    int r = (int)Math.Round(15.0 * a / 255.0);
                    int g = (int)Math.Round(23.0 * a / 255.0);
                    int b = (int)Math.Round(42.0 * a / 255.0);
                    bmpShadow.SetPixel(x, 0, Color.FromArgb(a, r, g, b));
                }
                _surfShadow = new CachedSurface(bmpShadow);
            }
        }

        private static uint PackBlend(byte sourceConstantAlpha, bool perPixelAlpha)
        {
            byte alphaFormat = perPixelAlpha ? (byte)1 : (byte)0;
            return (uint)((alphaFormat << 24) | (sourceConstantAlpha << 16));
        }

        private static double SmoothStep(double edge0, double edge1, double x)
        {
            if (edge1 <= edge0) return x >= edge1 ? 1.0 : 0.0;
            double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
            return t * t * (3.0 - 2.0 * t);
        }

        private static void FillSolidRect(IntPtr hdc, int x, int y, int width, int height, IntPtr brush)
        {
            if (width <= 0 || height <= 0 || brush == IntPtr.Zero) return;
            var rect = new RECT { Left = x, Top = y, Right = x + width, Bottom = y + height };
            FillRect(hdc, ref rect, brush);
        }

        protected override void Dispose(bool disposing)
        {
            ClearSurfaces();
            _surfScrim?.Dispose();
            _surfScrim = null;
            _surfShadow?.Dispose();
            _surfShadow = null;
            if (_bgBrush != IntPtr.Zero)
            {
                DeleteObject(_bgBrush);
                _bgBrush = IntPtr.Zero;
            }
            if (_borderBrush != IntPtr.Zero)
            {
                DeleteObject(_borderBrush);
                _borderBrush = IntPtr.Zero;
            }
            base.Dispose(disposing);
        }
    }
}
