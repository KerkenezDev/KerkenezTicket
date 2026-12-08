using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KerkenezTicket.UI.Controls
{
    /// <summary>
    /// Compact badge-height chevron pill toggle ("<" collapsed / ">" expanded) for the ticket badge row.
    /// Renders a light, smooth horizontal chevron flip synchronized with the 150ms panel slide animation.
    /// </summary>
    internal sealed class ExpandToggleButton : Button
    {
        private double _expandProgress = 0.0;
        private bool _isHovered = false;
        private bool _isPressed = false;
        private int _syncedBadgeHeight = 0;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public double ExpandProgress
        {
            get => _expandProgress;
            set
            {
                double clamped = Math.Clamp(value, 0.0, 1.0);
                if (Math.Abs(_expandProgress - clamped) > 0.0001)
                {
                    _expandProgress = clamped;
                    SyncAccessibleText();
                    Invalidate();
                }
            }
        }

        public ExpandToggleButton()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer,
                true);
            UpdateStyles();

            AutoSize = false;
            TabStop = false;
            FlatStyle = FlatStyle.Flat;
            Cursor = Cursors.Hand;
            Margin = new Padding(0, 0, 6, 0);
            Font = new Font("Segoe UI", 8F, FontStyle.Bold);

            SyncAccessibleText();
            UpdateButtonSize();
        }

        private void SyncAccessibleText()
        {
            string target = _expandProgress >= 0.5 ? ">" : "<";
            if (!string.Equals(base.Text, target, StringComparison.Ordinal))
            {
                base.Text = target;
            }
        }

        public void SyncToPillHeight(int badgeHeight)
        {
            _syncedBadgeHeight = badgeHeight;
            float scale = (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f;
            int h = Math.Max((int)Math.Round(20 * scale), badgeHeight);
            int w = Math.Max(h + (int)Math.Round(4 * scale), (int)Math.Round(24 * scale));

            if (Width != w || Height != h)
            {
                Size = new Size(w, h);
            }
        }

        public void UpdateButtonSize()
        {
            int fallback = _syncedBadgeHeight > 0
                ? _syncedBadgeHeight
                : TextRenderer.MeasureText("KT-0", Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Height + 6;
            SyncToPillHeight(fallback);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UpdateButtonSize();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            UpdateButtonSize();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _isHovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _isHovered = false;
            _isPressed = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            base.OnMouseDown(mevent);
            if (mevent.Button == MouseButtons.Left)
            {
                _isPressed = true;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            base.OnMouseUp(mevent);
            if (_isPressed)
            {
                _isPressed = false;
                Invalidate();
            }
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            _isPressed = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            float scale = (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f;
            DrawVisual(
                pevent.Graphics,
                new Rectangle(0, 0, Width, Height),
                _expandProgress,
                _isHovered,
                _isPressed,
                Enabled,
                Font,
                scale);
        }

        public static void DrawVisual(
            Graphics g,
            Rectangle bounds,
            double expandProgress,
            bool isHovered,
            bool isPressed,
            bool isEnabled,
            Font font,
            float scale)
        {
            if (bounds.Width <= 2 || bounds.Height <= 2) return;

            double p = Math.Clamp(expandProgress, 0.0, 1.0);

            Color fillColor = !isEnabled
                ? Color.FromArgb(245, 247, 250)
                : (isPressed
                    ? Color.FromArgb(210, 228, 248)
                    : (isHovered ? Color.FromArgb(226, 238, 252) : Color.FromArgb(241, 245, 249)));

            Color borderColor = !isEnabled
                ? Color.FromArgb(226, 232, 240)
                : (isPressed
                    ? Color.FromArgb(96, 165, 250)
                    : (isHovered ? Color.FromArgb(147, 197, 253) : Color.FromArgb(213, 222, 233)));

            Color fgRgb = !isEnabled
                ? Color.FromArgb(148, 163, 184)
                : (isPressed
                    ? Color.FromArgb(0, 82, 168)
                    : (isHovered ? Color.FromArgb(0, 102, 204) : Color.FromArgb(51, 65, 85)));

            using (var bgBrush = new SolidBrush(fillColor))
            {
                g.FillRectangle(bgBrush, bounds);
            }
            using (var borderPen = new Pen(borderColor, 1f))
            {
                g.DrawRectangle(borderPen, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
            }

            float cx = bounds.X + bounds.Width / 2f;
            float cy = bounds.Y + bounds.Height / 2f;

            // +1 points left ("<") at p=0; smoothly foreshortens through 0 at p=0.5; -1 points right (">") at p=1
            float dir = (float)Math.Cos(p * Math.PI);
            int alpha = Math.Clamp((int)Math.Round(255.0 * (1.0 - 0.30 * Math.Sin(p * Math.PI))), 0, 255);

            float halfW = 2.6f * scale * dir;
            float halfH = 3.8f * scale;

            var prevSmoothing = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            try
            {
                using var pen = new Pen(Color.FromArgb(alpha, fgRgb), Math.Max(1.5f, 1.6f * scale))
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };

                PointF[] pts =
                {
                    new PointF(cx + halfW, cy - halfH),
                    new PointF(cx - halfW, cy),
                    new PointF(cx + halfW, cy + halfH)
                };
                g.DrawLines(pen, pts);
            }
            finally
            {
                g.SmoothingMode = prevSmoothing;
            }
        }
    }
}
