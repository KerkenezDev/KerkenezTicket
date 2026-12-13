using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KerkenezTicket.UI.Controls
{
    public class MarkdownViewer : RichTextBox
    {
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int SB_VERT = 1;
        private const int SIF_ALL = 0x17;
        private const int GWL_STYLE = -16;
        private const int WS_VSCROLL = 0x00200000;

        private bool _isUpdatingHeight = false;
        private int _minHeight = 80;
        private int _maxHeight = 320;
        private bool _autoSizeEnabled = false;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public ScrollableControl? TargetScrollControl { get; set; }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int PreferredContentHeight { get; private set; } = 60;

        [StructLayout(LayoutKind.Sequential)]
        private struct SCROLLINFO
        {
            public int cbSize;
            public int fMask;
            public int nMin;
            public int nMax;
            public int nPage;
            public int nPos;
            public int nTrackPos;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetScrollInfo(IntPtr hWnd, int fnBar, ref SCROLLINFO lpsi);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern bool HideCaret(IntPtr hWnd);

        public MarkdownViewer()
        {
            this.ReadOnly = true;
            this.BorderStyle = BorderStyle.None;
            this.DetectUrls = true;
            this.BackColor = Color.FromArgb(250, 251, 252);
            this.ScrollBars = RichTextBoxScrollBars.Vertical;
            this.WordWrap = true;
            this.TabStop = false;
            this.ShortcutsEnabled = true;
            this.Margin = new Padding(0);

            this.ContentsResized += OnContentsResizedHandler;
            this.LinkClicked += OnLinkClickedHandler;
            this.GotFocus += (s, e) => TryHideCaret();
            this.MouseUp += (s, e) => TryHideCaret();
        }

        public void SetMarkdown(string? markdown, string? emptyPlaceholder = null)
        {
            try
            {
                string rtf = MarkdownRtfConverter.ConvertToRtf(markdown, emptyPlaceholder);
                this.Rtf = rtf;
            }
            catch
            {
                this.Text = string.IsNullOrWhiteSpace(markdown) ? (emptyPlaceholder ?? "") : markdown;
            }

            if (this.TextLength > 0)
            {
                this.SelectionStart = 0;
                this.SelectionLength = 0;
            }

            TryHideCaret();
            if (_autoSizeEnabled)
            {
                ApplyAutoHeight(_minHeight, _maxHeight);
            }
        }

        public void ApplyAutoHeight(int minHeight, int maxHeight)
        {
            _autoSizeEnabled = true;
            _minHeight = minHeight;
            _maxHeight = Math.Max(minHeight, maxHeight);

            if (_isUpdatingHeight) return;

            int desired = Math.Clamp(PreferredContentHeight + 12, _minHeight, _maxHeight);
            if (this.Height != desired)
            {
                _isUpdatingHeight = true;
                try
                {
                    this.Height = desired;
                }
                finally
                {
                    _isUpdatingHeight = false;
                }
            }
        }

        private void OnContentsResizedHandler(object? sender, ContentsResizedEventArgs e)
        {
            PreferredContentHeight = Math.Max(24, e.NewRectangle.Height);
            if (_autoSizeEnabled && !_isUpdatingHeight)
            {
                int desired = Math.Clamp(PreferredContentHeight + 12, _minHeight, _maxHeight);
                if (Math.Abs(this.Height - desired) > 2)
                {
                    _isUpdatingHeight = true;
                    try
                    {
                        this.Height = desired;
                    }
                    finally
                    {
                        _isUpdatingHeight = false;
                    }
                }
            }
        }

        private void OnLinkClickedHandler(object? sender, LinkClickedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.LinkText)) return;

            if (Uri.TryCreate(e.LinkText, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == "mailto"))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                }
                catch { }
            }
        }

        private void TryHideCaret()
        {
            if (this.IsHandleCreated)
            {
                try { HideCaret(this.Handle); } catch { }
            }
        }

        private bool CanScroll(int delta)
        {
            if (!this.IsHandleCreated || delta == 0) return false;

            int style = GetWindowLong(this.Handle, GWL_STYLE);
            if ((style & WS_VSCROLL) == 0)
            {
                return false;
            }

            var si = new SCROLLINFO
            {
                cbSize = Marshal.SizeOf<SCROLLINFO>(),
                fMask = SIF_ALL
            };

            if (!GetScrollInfo(this.Handle, SB_VERT, ref si))
            {
                return false;
            }

            if (si.nPage <= 0 || si.nMax <= si.nMin || si.nMax <= si.nPage)
            {
                return false;
            }

            // RichEdit vertical SCROLLINFO uses exclusive pixel extent, so the bottom-most nPos is nMax - nPage.
            int maxPos = Math.Max(si.nMin, si.nMax - si.nPage);
            if (delta > 0) return si.nPos > si.nMin;
            if (delta < 0) return si.nPos < maxPos;
            return false;
        }

        private void ForwardMouseWheelToTarget(ref Message m, short delta)
        {
            if (TargetScrollControl == null || !TargetScrollControl.IsHandleCreated)
            {
                return;
            }

            int beforeY = -TargetScrollControl.AutoScrollPosition.Y;
            SendMessage(TargetScrollControl.Handle, WM_MOUSEWHEEL, m.WParam, m.LParam);
            int afterY = -TargetScrollControl.AutoScrollPosition.Y;

            if (beforeY == afterY && TargetScrollControl.VerticalScroll.Visible)
            {
                int scrollLines = SystemInformation.MouseWheelScrollLines;
                if (scrollLines <= 0) scrollLines = 3;
                int step = (int)Math.Round((delta / 120.0) * scrollLines * 24.0);
                if (step == 0 && delta != 0)
                {
                    step = Math.Sign(delta) * 12;
                }
                int maxY = Math.Max(0, TargetScrollControl.VerticalScroll.Maximum - TargetScrollControl.VerticalScroll.LargeChange + 1);
                int newY = Math.Clamp(beforeY - step, 0, maxY);
                if (newY != beforeY)
                {
                    TargetScrollControl.AutoScrollPosition = new Point(-TargetScrollControl.AutoScrollPosition.X, newY);
                }
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEWHEEL)
            {
                short delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                if (CanScroll(delta))
                {
                    base.WndProc(ref m);
                    return;
                }

                ForwardMouseWheelToTarget(ref m, delta);
                return;
            }

            base.WndProc(ref m);
        }
    }
}
