using System.Drawing;
using System.Drawing.Drawing2D;
using DayouDock.Config;
using DayouDock.Dock;
using DayouDock.Native;
using DayouDock.Rendering;

namespace DayouDock.Widgets;

/// <summary>
/// The to-do list: a card on our own desktop (under the world clock unless it was carried elsewhere). A line to
/// type in; below it the open items, newest first, then the ones done. A click on a circle marks the item done or
/// undoes that; the cross that appears at the end of a line takes the item out; the right-click menu has the same
/// and more. What was done yesterday is cleared today. The list is kept in a file (see <see cref="TodoStore"/>).
/// </summary>
internal sealed class TodoWidget : WidgetWindow
{
    private const float Width = 292, PadX = 18, FieldTop = 40, InputH = 38, AfterInput = 12, RowH = 34, PadBottom = 16;
    private const float CircleR = 9, PlusD = 22, BadgeH = 17, LineH = 18;
    private const int MaxRows = 12;
    private const int InputRow = -2;   // what HitTest gives for the line to type in

    private readonly TodoStore _store;
    private readonly List<TodoItem> _rows = new();   // what is drawn, in the order it is drawn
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

    /// <summary>The strip at the top of the card (its title) is what can be carried from: all the rest answers to clicks.</summary>
    protected override float HeaderHeight => FieldTop;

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

    /// <summary>Where the list begins under the line to type in, in DIPs from the top of the card.</summary>
    private const float ListTop = FieldTop + InputH + AfterInput;

    /// <summary>The card is as high as its list; with nothing to do it is the title and the line to type in.</summary>
    private float CardHeight => _rows.Count == 0 ? FieldTop + InputH + PadBottom : ListTop + RowH * _rows.Count + PadBottom;

    protected override SizeF? Measure() => new SizeF(Width, CardHeight);

    protected override string Describe() => _described;

    // ---------------------------------------------------------------- drawing

    private float Scale => Dock.Dpi;

    private RectangleF FieldRect(RectangleF card) => new(card.Left + PadX * Scale, card.Top + FieldTop * Scale, card.Width - 2 * PadX * Scale, InputH * Scale);

    private RectangleF RowRect(int index)
    {
        float s = Scale;
        var card = new RectangleF(Card.X, Card.Y, Card.Width, Card.Height);
        float top = card.Top + (ListTop + index * RowH) * s;
        return new RectangleF(card.Left, top, card.Width, RowH * s);
    }

    private RectangleF CrossRect(int index)
    {
        RectangleF row = RowRect(index);
        float s = Scale;
        return new RectangleF(row.Right - (PadX + 16) * s, row.Top + 4 * s, 16 * s, row.Height - 8 * s);
    }

    protected override void Draw(Graphics g)
    {
        EnsureFonts();
        float s = Scale;
        bool dark = Dock.DarkTheme;
        Color Ink(int alpha) => dark ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha, 0, 0, 0);

        var card = new RectangleF(Card.X, Card.Y, Card.Width, Card.Height);
        float left = card.Left + PadX * s, right = card.Right - PadX * s, titleTop = card.Top + (FieldTop - LineH) / 2 * s;

        // The title, and how much is left in a badge at the end of the line.
        using (var title = new SolidBrush(Ink(dark ? 242 : 232)))
            g.Line("待办", _title!, title, left, titleTop, LineH * s);
        int open = _store.Items.Count(i => !i.Done), done = _store.Items.Count(i => i.Done);
        string count = open > 0 ? $"{open} 项未完成" : done > 0 ? "全部完成" : "";
        if (_hidden > 0) count += $"，还有 {_hidden} 项";
        if (count.Length > 0) DrawBadge(g, count, right - g.BadgeWidth(count, _count!, s), titleTop, dark, Ink);

        // The line to type in: a pill, lighter where the pointer is on it; a plus at its end in the accent colour.
        RectangleF field = FieldRect(card);
        bool boxOpen = _edit?.Visible ?? false;
        bool active = _hover == InputRow || boxOpen;
        float radius = field.Height / 2;
        using (var edge = new SolidBrush(dark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0)))
        using (var outer = Imaging.RoundedRect(new RectangleF(field.X - 1, field.Y - 1, field.Width + 2, field.Height + 2), radius + 1))
            g.FillPath(edge, outer);
        using (var fill = new SolidBrush(dark ? Color.FromArgb(active ? 46 : 26, 255, 255, 255) : Color.FromArgb(active ? 176 : 124, 255, 255, 255)))
        using (var shape = Imaging.RoundedRect(field, radius))
            g.FillPath(fill, shape);

        var plus = new RectangleF(field.Right - 8 * s - PlusD * s, field.Top + (field.Height - PlusD * s) / 2, PlusD * s, PlusD * s);
        using (var disc = new SolidBrush(Dock.Accent)) g.FillEllipse(disc, plus);
        float cx = plus.Left + plus.Width / 2, cy = plus.Top + plus.Height / 2, d = 4.5f * s;
        using (var pen = new Pen(Color.White, 1.6f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawLine(pen, cx - d, cy, cx + d, cy);
            g.DrawLine(pen, cx, cy - d, cx, cy + d);
        }
        if (!boxOpen)
        {
            using var hint = new SolidBrush(Ink(dark ? 178 : 140));
            g.Clipped("添加待办…", _textCjk!, hint, new RectangleF(field.Left + 12 * s, field.Top, plus.Left - field.Left - 18 * s, field.Height));
        }

        for (int i = 0; i < _rows.Count; i++) DrawRow(g, _rows[i], i, dark, Ink);
    }

    /// <summary>A badge at the end of a line: a pill with a word in it, where the line's right end is <paramref name="right"/>.</summary>
    private void DrawBadge(Graphics g, string text, float right, float top, bool dark, Func<int, Color> ink)
    {
        float s = Scale, height = BadgeH * s;
        var box = new RectangleF(right, top + (LineH * s - height) / 2, g.BadgeWidth(text, _count!, s), height);
        using var fill = new SolidBrush(dark ? Color.FromArgb(44, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0));
        using var words = new SolidBrush(ink(dark ? 208 : 150));
        g.Badge(text, _count!, words, fill, box);
    }

    private void DrawRow(Graphics g, TodoItem item, int index, bool dark, Func<int, Color> ink)
    {
        float s = Scale;
        RectangleF row = RowRect(index);
        bool hovered = _hover == index && !(_edit?.Visible ?? false);
        float cy = row.Top + row.Height / 2, cx = row.Left + (PadX + CircleR) * s, r = CircleR * s;

        if (hovered)
        {
            // The line stands out a little where the pointer is on it.
            var back = new RectangleF(row.Left + 8 * s, row.Top + s, row.Width - 16 * s, row.Height - 2 * s);
            using var light = new SolidBrush(dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(96, 255, 255, 255));
            using var shape = Imaging.RoundedRect(back, 9 * s);
            g.FillPath(light, shape);
        }

        if (item.Done)
        {
            using var disc = new SolidBrush(Dock.Accent);
            g.FillEllipse(disc, cx - r, cy - r, 2 * r, 2 * r);
            using var tick = new Pen(Color.White, 1.7f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(tick, new[] { new PointF(cx - 3.6f * s, cy + 0.2f * s), new PointF(cx - 1.1f * s, cy + 2.8f * s), new PointF(cx + 4.0f * s, cy - 2.9f * s) });
        }
        else
        {
            using var ring = new Pen(ink(hovered ? 210 : dark ? 175 : 150), (hovered ? 1.9f : 1.4f) * s);
            g.DrawEllipse(ring, cx - r, cy - r, 2 * r, 2 * r);
        }

        bool cjk = item.Text.Any(c => c >= 0x2E80);
        Font font = item.Done ? (cjk ? _doneCjk! : _doneLatin!) : (cjk ? _textCjk! : _textLatin!);
        using var words = new SolidBrush(ink(item.Done ? (dark ? 150 : 128) : (dark ? 242 : 228)));
        float textLeft = row.Left + (PadX + 2 * CircleR + 12) * s;
        g.Clipped(item.Text, font, words, new RectangleF(textLeft, row.Top, (hovered ? CrossRect(index).Left - 4 * s : row.Right - PadX * s) - textLeft, row.Height));

        if (hovered)
        {
            // The cross: a click there takes the item out.
            RectangleF cross = CrossRect(index);
            float x = cross.Left + cross.Width / 2, d = 3.8f * s;
            using var pen = new Pen(ink(dark ? 190 : 145), 1.3f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, x - d, cy - d, x + d, cy + d);
            g.DrawLine(pen, x - d, cy + d, x + d, cy - d);
        }
    }

    private void EnsureFonts()
    {
        if (_title is not null && _fontDpi == Dock.Dpi) return;
        DropFonts();
        _fontDpi = Dock.Dpi;
        _title = Dock.CreateFont("待办", 13f);
        _count = Dock.CreateFont("周六", 11f);
        _textCjk = Dock.CreateFont("待办", 13.5f);
        _textLatin = Dock.CreateFont("To do", 13.5f);
        _doneCjk = Dock.CreateFont("待办", 13.5f, FontStyle.Strikeout);
        _doneLatin = Dock.CreateFont("To do", 13.5f, FontStyle.Strikeout);
        _editFont = Dock.CreateFont("待办", 13.5f);
    }

    private void DropFonts()
    {
        _title?.Dispose(); _count?.Dispose(); _textCjk?.Dispose(); _textLatin?.Dispose(); _doneCjk?.Dispose(); _doneLatin?.Dispose(); _editFont?.Dispose();
        _title = _count = _textCjk = _textLatin = _doneCjk = _doneLatin = _editFont = null;
    }

    // ---------------------------------------------------------------- the pointer

    /// <summary>What is under the pointer (window pixels): a row, <see cref="InputRow"/>, or -1.</summary>
    private int HitTest(Point p)
    {
        float s = Scale;
        float x = (p.X - Card.X) / s, y = (p.Y - Card.Y) / s;
        if (x < 0 || x > Width || y < FieldTop || y > CardHeight) return -1;
        if (y < FieldTop + InputH) return InputRow;
        int row = (int)((y - ListTop) / RowH);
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

    /// <summary>The card is carried: the box to type in does not stay behind in the air where the card was.</summary>
    protected override void OnDragStarted() => _edit?.Hide(false);

    /// <summary>For development pictures: the pointer as if resting on line <paramref name="line"/> (counting the line to type in as −2).</summary>
    public string HoverForPicture(int line)
    {
        _hover = line == InputRow || line >= 0 && line < _rows.Count ? line : -1;
        Repaint();
        return $"todo: the pointer as if on {(_hover == InputRow ? "the line to type in" : _hover >= 0 ? $"line {_hover}" : "nothing")}";
    }

    // ---------------------------------------------------------------- what the menus ask for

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
        float s = Scale;
        bool dark = Dock.DarkTheme;
        RectangleF field = FieldRect(new RectangleF(Card.X, Card.Y, Card.Width, Card.Height));
        // The box is a plain window: it gets the colour the field has there, mixed as the glass and the fill are.
        Color glass = GlassColour(field);
        int alpha = dark ? 26 : 124;
        var back = Color.FromArgb((glass.R * (255 - alpha) + 255 * alpha) / 255, (glass.G * (255 - alpha) + 255 * alpha) / 255, (glass.B * (255 - alpha) + 255 * alpha) / 255);
        Color ink = dark ? Color.FromArgb(245, 255, 255, 255) : Color.FromArgb(232, 0, 0, 0);
        Color border = dark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0);
        var onScreen = new Rectangle(Window.Bounds.X + (int)MathF.Round(field.Left), Window.Bounds.Y + (int)MathF.Round(field.Top), (int)MathF.Round(field.Width), (int)MathF.Round(field.Height));
        _hover = -1;
        _edit.Show(onScreen, Window.Handle, _editFont!, ink, back, border, field.Height / 2, Px(s, 12));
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
        base.Dispose();
    }
}
