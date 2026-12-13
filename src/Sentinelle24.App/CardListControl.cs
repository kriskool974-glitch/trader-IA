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

    public const int RowHeight = 68;

    /// <summary>Hauteur d'une carte (plus haute quand le sous-titre tient sur deux lignes).</summary>
    public int ItemHeight { get; init; } = RowHeight;

    /// <summary>Sous-titre sur deux lignes, en entier (avis des agents du Mode rapide).</summary>
    public bool WrapSubtitle { get; init; }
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
        Height = Math.Max(ItemHeight + 8, cards.Count * ItemHeight + 8);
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
            var empty = new Rectangle(4, 4, ClientSize.Width - 8, ItemHeight - 4);
            using (var brush = new SolidBrush(RowBack)) g.FillRectangle(brush, empty);
            TextRenderer.DrawText(g, EmptyText, _subtitleFont, empty, MutedColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var first = Math.Max(0, e.ClipRectangle.Top / ItemHeight - 1);
        var last = Math.Min(_cards.Count - 1, e.ClipRectangle.Bottom / ItemHeight + 1);
        for (var index = first; index <= last; index++)
        {
            var card = _cards[index];
            var top = index * ItemHeight;
            var rect = new Rectangle(4, top + 2, ClientSize.Width - 8, ItemHeight - 4);
            using (var brush = new SolidBrush(index == _hover ? RowHover : RowBack))
                g.FillRectangle(brush, rect);
            using (var accent = new SolidBrush(card.SubtitleColor))
                g.FillRectangle(accent, rect.Left, rect.Top, 4, rect.Height);

            // Mise en page adaptative : sur une colonne étroite (Mode rapide), rien ne se chevauche.
            var narrow = rect.Width < 700;
            var timeWidth = narrow ? 30 : 80;
            var textLeft = narrow ? 52 : 104;
            TextRenderer.DrawText(g, card.Time, _timeFont, new Rectangle(16, top + 2, timeWidth, ItemHeight - 4), MutedColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            var valueWidth = Math.Min(244, TextRenderer.MeasureText(g, card.Value, _valueFont).Width + 8);
            var valueBox = new Rectangle(rect.Right - valueWidth - 12, top + 6, valueWidth, 34);
            TextRenderer.DrawText(g, card.Value, _valueFont, valueBox, card.ValueColor,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            var ellipsis = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            TextFit.DrawLine(g, card.Title, _titleFont,
                new Rectangle(textLeft, top + 8, Math.Max(20, valueBox.Left - textLeft - 8), 28), TextColor, ellipsis);
            var captionWidth = narrow || string.IsNullOrEmpty(card.Caption)
                ? 0
                : Math.Min(344, TextRenderer.MeasureText(g, card.Caption, _captionFont).Width + 8);
            if (WrapSubtitle)
                TextRenderer.DrawText(g, card.Subtitle, _subtitleFont,
                    new Rectangle(textLeft + 1, top + 36, Math.Max(20, rect.Right - 16 - captionWidth - textLeft), ItemHeight - 42),
                    card.SubtitleColor, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            else
                TextFit.DrawLine(g, card.Subtitle, _subtitleFont,
                    new Rectangle(textLeft + 1, top + 38, Math.Max(20, rect.Right - 16 - captionWidth - textLeft), 22),
                    card.SubtitleColor, ellipsis);
            if (captionWidth > 0)
                // Texte trop long : coupé proprement à droite avec « … » (avant, le début du texte disparaissait à gauche).
                TextRenderer.DrawText(g, card.Caption, _captionFont, new Rectangle(rect.Right - captionWidth - 16, top + 42, captionWidth, 18),
                    MutedColor, TextFormatFlags.Right | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = e.Y / ItemHeight;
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
        var index = e.Y / ItemHeight;
        if (index >= 0 && index < _cards.Count) CardClicked?.Invoke(_cards[index]);
    }
}
