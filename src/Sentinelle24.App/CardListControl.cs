using System.Drawing.Drawing2D;

namespace Sentinelle24.App;

/// <summary>
/// Liste de cartes dans le style de la page Marchés : heure à gauche, titre,
/// sous-titre coloré, et valeur en grand à droite. Utilisée par le Moniteur IA.
/// </summary>
public sealed class CardListControl : Control
{
    public sealed record Card(
        string Time,
        string Title,
        string Subtitle,
        Color SubtitleColor,
        string Value,
        Color ValueColor,
        string Caption,
        object? Tag = null);

    private const int RowHeight = 68;
    private static readonly Color Back = Color.FromArgb(3, 14, 25);
    private static readonly Color RowBack = Color.FromArgb(7, 25, 40);
    private static readonly Color RowHover = Color.FromArgb(12, 34, 52);
    private static readonly Color TextColor = Color.FromArgb(238, 241, 238);
    private static readonly Color MutedColor = Color.FromArgb(150, 165, 170);

    private readonly Font _timeFont = new("Segoe UI", 9f);
    private readonly Font _titleFont = new("Segoe UI Semibold", 12f, FontStyle.Bold);
    private readonly Font _subtitleFont = new("Segoe UI Semibold", 9.5f, FontStyle.Bold);
    private readonly Font _valueFont = new("Segoe UI Semibold", 14f, FontStyle.Bold);
    private readonly Font _captionFont = new("Segoe UI", 8f);
    private IReadOnlyList<Card> _cards = Array.Empty<Card>();
    private int _hover = -1;

    public CardListControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Back;
        Cursor = Cursors.Hand;
    }

    public string EmptyText { get; set; } = "Rien à signaler pour le moment.";
    public IReadOnlyList<Card> Cards => _cards;
    public event Action<Card>? CardClicked;

    public void SetCards(IReadOnlyList<Card> cards)
    {
        _cards = cards;
        Height = Math.Max(RowHeight + 8, cards.Count * RowHeight + 8);
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timeFont.Dispose();
            _titleFont.Dispose();
            _subtitleFont.Dispose();
            _valueFont.Dispose();
            _captionFont.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Back);
        if (_cards.Count == 0)
        {
            var empty = new Rectangle(4, 4, ClientSize.Width - 8, RowHeight - 4);
            using (var brush = new SolidBrush(RowBack)) g.FillRectangle(brush, empty);
            TextRenderer.DrawText(g, EmptyText, _subtitleFont, empty, MutedColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var first = Math.Max(0, e.ClipRectangle.Top / RowHeight - 1);
        var last = Math.Min(_cards.Count - 1, e.ClipRectangle.Bottom / RowHeight + 1);
        for (var index = first; index <= last; index++)
        {
            var card = _cards[index];
            var top = index * RowHeight;
            var rect = new Rectangle(4, top + 2, ClientSize.Width - 8, RowHeight - 4);
            using (var brush = new SolidBrush(index == _hover ? RowHover : RowBack))
                g.FillRectangle(brush, rect);
            using (var accent = new SolidBrush(card.SubtitleColor))
                g.FillRectangle(accent, rect.Left, rect.Top, 4, rect.Height);

            TextRenderer.DrawText(g, card.Time, _timeFont, new Rectangle(16, top + 2, 80, RowHeight - 4), MutedColor,
                TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, card.Title, _titleFont, new Point(104, top + 10), TextColor);
            TextRenderer.DrawText(g, card.Subtitle, _subtitleFont, new Point(105, top + 38), card.SubtitleColor);
            var valueBox = new Rectangle(rect.Right - 260, top + 6, 244, 34);
            TextRenderer.DrawText(g, card.Value, _valueFont, valueBox, card.ValueColor,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, card.Caption, _captionFont, new Rectangle(rect.Right - 360, top + 42, 344, 18),
                MutedColor, TextFormatFlags.Right);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = e.Y / RowHeight;
        if (index >= _cards.Count) index = -1;
        if (index == _hover) return;
        _hover = index;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        var index = e.Y / RowHeight;
        if (index >= 0 && index < _cards.Count) CardClicked?.Invoke(_cards[index]);
    }
}
