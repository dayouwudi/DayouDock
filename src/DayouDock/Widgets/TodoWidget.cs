using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using DayouDock.Config;
using DayouDock.Dock;
using DayouDock.Native;
using DayouDock.Rendering;

namespace DayouDock.Widgets;

/// <summary>
/// The to-do list: a card at the top right of our own desktop, under the world clock. A line to type in; below it
/// the open items, newest first, then the ones done. A click on a circle marks the item done or undoes that; the
/// cross that appears at the end of a line takes the item out; the right-click menu has the same and more. What was
/// done yesterday is cleared today. The list is kept in a file (see <see cref="TodoStore"/>).
/// </summary>
internal sealed class TodoWidget : WidgetWindow
{
    private const float Width = 232, PadX = 16, HeaderH = 36, InputH = 34, AfterInput = 8, RowH = 30, FooterH = 12, InputRadius = 9;
    private const int MaxRows = 12;
    private const int InputRow = -2;   // what HitTest gives for the line to type in

    private readonly TodoStore _store;
    private readonly List<TodoItem> _rows = new();   // what is drawn, in the order it is drawn
    private readonly StringFormat _typo = new(StringFormat.GenericTypographic);
    private readonly StringFormat _clipped = new(StringFormat.GenericTypographic)
    {
        Trimming = StringTrimming.EllipsisCharacter,
        FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
    };
    private TodoEdit? _edit;
    private int _hover = -1, _hidden;
    private Font? _title, _count, _textCjk, _textLatin, _doneCjk, _doneLatin, _editFont;
    private float _fontDpi;
    private string _described = "";

    public TodoWidget(DockApp dock, TodoStore store) : base(dock)
    {
        _store = store;
        _store.Changed += ListChanged;
        _store.ClearDoneBefore(DateTime.Today);
        RefreshRows();
    }

    protected override string Name => "todo";
    protected override float Radius => 16f;

    private void ListChanged()
    {
        RefreshRows();
        _stale = true;
        Relayout();   // the card is as high as its list
    }

    /// <summary>What is drawn: the open items, newest first, then the done ones, last done first; at most <see cref="MaxRows"/>.</summary>
    private void RefreshRows()
    {
        _rows.Clear();
        foreach (TodoItem item in _store.Items.Where(i => !i.Done).OrderByDescending(i => i.Created).Take(MaxRows)) _rows.Add(item);
        foreach (TodoItem item in _store.Items.Where(i => i.Done).OrderByDescending(i => i.DoneAt ?? DateTimeOffset.MinValue).Take(MaxRows - _rows.Count)) _rows.Add(item);
        _hidden = _store.Items.Count - _rows.Count;
        if (_hover >= _rows.Count) _hover = -1;
        _described = $"{_store.Items.Count(i => !i.Done)} open, {_store.Items.Count(i => i.Done)} done" + (_hidden > 0 ? $", {_hidden} more not shown" : "");
    }

    protected override void OnMinute() => _store.ClearDoneBefore(DateTime.Today);

    protected override SizeF? Measure() =>
        new(Width, HeaderH + InputH + AfterInput + RowH * Math.Max(1, _rows.Count) + FooterH);

    protected override string Describe() => _described;

    // ---------------------------------------------------------------- drawing

    private RectangleF FieldRect(RectangleF card) => new(card.Left + PadX * Dock.Dpi, card.Top + HeaderH * Dock.Dpi, card.Width - 2 * PadX * Dock.Dpi, InputH * Dock.Dpi);

    private RectangleF RowRect(int index)
    {
        float s = Dock.Dpi;
        var card = new RectangleF(Card.X, Card.Y, Card.Width, Card.Height);
        float top = FieldRect(card).Bottom + AfterInput * s + index * RowH * s;
        return new RectangleF(card.Left, top, card.Width, RowH * s);
    }

    private RectangleF CrossRect(int index)
    {
        RectangleF row = RowRect(index);
        float s = Dock.Dpi;
        return new RectangleF(row.Right - 16 * s, row.Top + 4 * s, 16 * s, row.Height - 8 * s);
    }

    protected override void Draw(Graphics g)
    {
        EnsureFonts();
        float s = Dock.Dpi;
        bool dark = Dock.DarkTheme;
        Color Ink(int alpha) => dark ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha, 0, 0, 0);

        var card = new RectangleF(Card.X, Card.Y, Card.Width, Card.Height);
        float left = card.Left + PadX * s, right = card.Right - PadX * s;

        // The title, and on the right how much is left.
        float titleTop = card.Top + 10 * s;
        using (var title = new SolidBrush(Ink(dark ? 175 : 135)))
            g.DrawString("待办", _title!, title, left, titleTop, _typo);
        int open = _store.Items.Count(i => !i.Done), done = _store.Items.Count(i => i.Done);
        string count = open > 0 ? $"{open} 项未完成" : done > 0 ? "全部完成" : "";
        if (_hidden > 0) count += $"，还有 {_hidden} 项";
        if (count.Length > 0)
        {
            SizeF countSize = g.MeasureString(count, _count!, new SizeF(float.MaxValue, float.MaxValue), _typo);
            using var countBrush = new SolidBrush(Ink(dark ? 160 : 120));
            g.DrawString(count, _count!, countBrush, right - countSize.Width, titleTop + (_title!.GetHeight(g) - countSize.Height) / 2, _typo);
        }

        // The line to type in: a field of its own, lighter when the pointer is on it or the box is open.
        RectangleF field = FieldRect(card);
        bool active = _hover == InputRow || (_edit?.Visible ?? false);
        using (var fill = new SolidBrush(dark ? Color.FromArgb(active ? 64 : 44, 255, 255, 255) : Color.FromArgb(active ? 116 : 88, 255, 255, 255)))
        using (var shape = Imaging.RoundedRect(field, InputRadius * s))
            g.FillPath(fill, shape);
        if (!active)
        {
            using var hint = new SolidBrush(Ink(dark ? 165 : 115));
            DrawMiddle(g, "添加待办…", _textCjk!, hint, field.Left + 10 * s, field.Top + field.Height / 2);
            // A plus at the end of the line.
            float cx = field.Right - 14 * s, cy = field.Top + field.Height / 2, d = 5 * s;
            using var plus = new Pen(Ink(dark ? 165 : 115), 1.5f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(plus, cx - d, cy, cx + d, cy);
            g.DrawLine(plus, cx, cy - d, cx, cy + d);
        }

        // The items.
        if (_rows.Count == 0)
        {
            RectangleF row = RowRect(0);
            using var hint = new SolidBrush(Ink(dark ? 160 : 110));
            DrawClipped(g, "还没有待办。点上面那一行，写下第一件事。", _textCjk!, hint, row.Left + 2 * s, row, row.Right - PadX * s);
            return;
        }
        for (int i = 0; i < _rows.Count; i++) DrawRow(g, _rows[i], i, dark);
    }

    private void DrawRow(Graphics g, TodoItem item, int index, bool dark)
    {
        float s = Dock.Dpi;
        Color Ink(int alpha) => dark ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha, 0, 0, 0);
        RectangleF row = RowRect(index);
        bool hovered = _hover == index && !(_edit?.Visible ?? false);
        float cy = row.Top + row.Height / 2, cx = row.Left + PadX * s + 7.5f * s, r = 7.5f * s;

        if (item.Done)
        {
            using var disc = new SolidBrush(Ink(dark ? 220 : 170));
            g.FillEllipse(disc, cx - r, cy - r, 2 * r, 2 * r);
            // The tick, in the colour of the card around (the blurred wallpaper barely changes over so few pixels).
            using var tick = new Pen(GlassColour(new RectangleF(cx - r, cy - r, 2 * r, 2 * r)), 1.6f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(tick, new[] { new PointF(cx - 3.4f * s, cy + 0.3f * s), new PointF(cx - 1f * s, cy + 2.7f * s), new PointF(cx + 3.8f * s, cy - 2.8f * s) });
        }
        else
        {
            using var ring = new Pen(Ink(hovered ? 205 : 135), (hovered ? 1.9f : 1.4f) * s);
            g.DrawEllipse(ring, cx - r, cy - r, 2 * r, 2 * r);
        }

        bool cjk = item.Text.Any(c => c >= 0x2E80);
        Font font = item.Done ? (cjk ? _doneCjk! : _doneLatin!) : (cjk ? _textCjk! : _textLatin!);
        using var brush = new SolidBrush(Ink(item.Done ? (dark ? 135 : 115) : (dark ? 240 : 215)));
        DrawClipped(g, item.Text, font, brush, row.Left + (PadX + 24) * s, row, hovered ? CrossRect(index).Left - 4 * s : row.Right - PadX * s);

        if (hovered)
        {
            // The cross: a click there takes the item out.
            RectangleF cross = CrossRect(index);
            float x = cross.Left + cross.Width / 2, d = 3.8f * s;
            using var pen = new Pen(Ink(dark ? 190 : 140), 1.3f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, x - d, cy - d, x + d, cy + d);
            g.DrawLine(pen, x - d, cy + d, x + d, cy - d);
        }
    }

    private void DrawMiddle(Graphics g, string text, Font font, Brush brush, float x, float middle)
    {
        SizeF size = g.MeasureString(text, font, new SizeF(float.MaxValue, float.MaxValue), _typo);
        g.DrawString(text, font, brush, x, middle - size.Height / 2, _typo);
    }

    /// <summary>One line, standing in the middle of <paramref name="row"/>, cut short with "…" where <paramref name="right"/> comes.</summary>
    private void DrawClipped(Graphics g, string text, Font font, Brush brush, float x, RectangleF row, float right)
    {
        using var format = new StringFormat(_clipped) { LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, brush, new RectangleF(x, row.Top, Math.Max(1, right - x), row.Height), format);
    }

    private void EnsureFonts()
    {
        if (_title is not null && _fontDpi == Dock.Dpi) return;
        DropFonts();
        _fontDpi = Dock.Dpi;
        _title = Dock.CreateFont("待办", 12f);
        _count = Dock.CreateFont("周六", 11f);
        _textCjk = Dock.CreateFont("待办", 13f);
        _textLatin = Dock.CreateFont("To do", 13f);
        _doneCjk = Dock.CreateFont("待办", 13f, FontStyle.Strikeout);
        _doneLatin = Dock.CreateFont("To do", 13f, FontStyle.Strikeout);
        _editFont = Dock.CreateFont("待办", 13f);
    }

    private void DropFonts()
    {
        _title?.Dispose(); _count?.Dispose(); _textCjk?.Dispose(); _textLatin?.Dispose(); _doneCjk?.Dispose(); _doneLatin?.Dispose(); _editFont?.Dispose();
        _title = _count = _textCjk = _textLatin = _doneCjk = _doneLatin = _editFont = null;
    }

    // ---------------------------------------------------------------- input

    /// <summary>The line under the pointer (window pixels): a row, <see cref="InputRow"/>, or -1.</summary>
    private int HitTest(Point p)
    {
        float s = Dock.Dpi;
        float x = (p.X - Card.X) / s, y = (p.Y - Card.Y) / s;
        if (x < 0 || x > Width || y < HeaderH) return -1;
        if (y < HeaderH + InputH) return InputRow;
        int row = (int)((y - HeaderH - InputH - AfterInput) / RowH);
        return row >= 0 && row < _rows.Count ? row : -1;
    }

    protected override void OnPointerMove(Point p)
    {
        int hover = HitTest(p);
        if (hover == _hover) return;
        _hover = hover;
        Repaint();
    }

    protected override void OnPointerLeave()
    {
        if (_hover == -1) return;
        _hover = -1;
        Repaint();
    }

    protected override void OnPointerClick(Point p)
    {
        int hit = HitTest(p);
        if (hit == InputRow) OpenEdit();
        else if (hit >= 0)
        {
            TodoItem item = _rows[hit];
            if (CrossRect(hit).Contains(p.X, p.Y)) Remove(item);
            else Toggle(item);
        }
    }

    protected override bool OnPointerRightClick(Point p)
    {
        int hit = HitTest(p);
        if (hit < 0) return false;
        Dock.ShowTodoMenu(new Point(Window.Bounds.X + p.X, Window.Bounds.Y + p.Y), _rows[hit].Id);
        return true;
    }

    public void Toggle(TodoItem item)
    {
        _store.Toggle(item);
        Log.Info($"to-do list: '{item.Text}' is {(item.Done ? "done" : "to do again")}");
    }

    public void Remove(TodoItem item)
    {
        Log.Info($"to-do list: took out '{item.Text}'");
        _store.Remove(item);
    }

    /// <summary>Opens the box to type in, over the card's line for it: what a click on that line does.</summary>
    public void OpenEdit()
    {
        if (_disposed) return;
        EnsureFonts();
        if (_edit is null)
        {
            _edit = new TodoEdit();
            _edit.Committed += text =>
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                TodoItem item = _store.Add(text);
                Log.Info($"to-do list: added '{item.Text}'");
            };
            _edit.Closed += () => { _hover = -1; Repaint(); };
        }
        float s = Dock.Dpi;
        bool dark = Dock.DarkTheme;
        RectangleF field = FieldRect(new RectangleF(Card.X, Card.Y, Card.Width, Card.Height));
        // The box is a plain window: it gets the colour the field has there, mixed as the glass and the fill are.
        Color glass = GlassColour(field);
        int alpha = dark ? 44 : 88;
        var back = Color.FromArgb((glass.R * (255 - alpha) + 255 * alpha) / 255, (glass.G * (255 - alpha) + 255 * alpha) / 255, (glass.B * (255 - alpha) + 255 * alpha) / 255);
        Color ink = dark ? Color.FromArgb(240, 255, 255, 255) : Color.FromArgb(215, 0, 0, 0);
        Color border = dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(36, 0, 0, 0);
        var onScreen = new Rectangle(Window.Bounds.X + (int)MathF.Round(field.Left), Window.Bounds.Y + (int)MathF.Round(field.Top), (int)MathF.Round(field.Width), (int)MathF.Round(field.Height));
        _hover = -1;
        _edit.Show(onScreen, Window.Handle, _editFont!, ink, back, border, InputRadius * s, Px(s, 10));
        Repaint();
    }

    /// <summary>The box to type in is open: text typed into it, then Enter, as the keyboard would.</summary>
    public bool TypeIn(string text)
    {
        if (_edit is not { Visible: true }) return false;
        _edit.Text = text;
        Win32.PostMessageW(_edit.EditHandle, WM.KEYDOWN, Win32.VK_RETURN, 0);
        return true;
    }

    public void CloseEdit() => _edit?.Hide(false);

    /// <summary>When the card goes to the bottom of the order of windows, the box over it follows above it.</summary>
    public override void GoToTheBottom()
    {
        base.GoToTheBottom();
        _edit?.Follow();
    }

    public override void Dispose()
    {
        _edit?.Dispose();
        _edit = null;
        DropFonts();
        _typo.Dispose();
        _clipped.Dispose();
        base.Dispose();
    }
}
