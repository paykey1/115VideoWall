namespace VideoWall115;

internal sealed class VideoDragPreview : Form
{
    private readonly string _title;
    private Image? _frame;

    internal VideoDragPreview(string title, int dpi)
    {
        _title = title;
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 9);
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        Opacity = 0.72;
        BackColor = Palette.Canvas;
        var scale = dpi / 96f;
        ClientSize = new Size((int)(216 * scale), (int)(148 * scale));
        DoubleBuffered = true;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int inputTransparent = 0x20;
            const int toolWindow = 0x80;
            const int noActivate = 0x08000000;
            var settings = base.CreateParams;
            settings.ExStyle |= inputTransparent | toolWindow | noActivate;
            return settings;
        }
    }

    internal void Follow(Point cursor)
    {
        var offset = Math.Max(12, Width / 14);
        var area = Screen.FromPoint(cursor).WorkingArea;
        var x = cursor.X + offset + Width <= area.Right ? cursor.X + offset : cursor.X - offset - Width;
        var y = cursor.Y + offset + Height <= area.Bottom ? cursor.Y + offset : cursor.Y - offset - Height;
        Location = new Point(x, y);
    }

    internal void SetFrame(Stream stream)
    {
        using var frame = Image.FromStream(stream);
        _frame?.Dispose();
        _frame = new Bitmap(frame);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var header = Height / 5;
        var titleArea = new Rectangle(0, 0, Width, header);
        using var headerBrush = new SolidBrush(Palette.Panel);
        e.Graphics.FillRectangle(headerBrush, titleArea);
        titleArea.Inflate(-Width / 22, 0);
        TextRenderer.DrawText(e.Graphics, _title, Font, titleArea, Palette.Text,
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix);
        var content = new Rectangle(1, header, Width - 2, Height - header - 1);
        if (_frame is { } frame)
        {
            var scale = Math.Min((float)content.Width / frame.Width, (float)content.Height / frame.Height);
            var width = (int)(frame.Width * scale);
            var height = (int)(frame.Height * scale);
            e.Graphics.DrawImage(frame, content.X + (content.Width - width) / 2,
                content.Y + (content.Height - height) / 2, width, height);
        }
        else
            TextRenderer.DrawText(e.Graphics, "▶", Font, content, Palette.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        using var border = new Pen(Palette.Muted);
        e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _frame?.Dispose();
        base.Dispose(disposing);
    }
}
