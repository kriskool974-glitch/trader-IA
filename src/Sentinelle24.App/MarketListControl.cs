using System.Drawing.Drawing2D;
using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Liste des marchés façon appli de trading mobile : nom, variation 24 h,
/// puis deux cases cliquables « Vendre » (prix acheteur) et « Acheter » (prix vendeur).
/// Dessinée à la main pour rester fluide avec plusieurs centaines de lignes.
/// </summary>
public sealed class MarketListControl : Control
{
    public sealed record Row(
        string Product,
        double Price,
        double Change24h,
        double Volume24h,
        double Bid,
        double Ask,
        bool Held,
        bool Favorite,
        string AgentHint = "",
        Color AgentColor = default,
        string Detail = "");

    public const int RowHeight = 64;

    /// <summary>Texte affiché quand la liste est vide.</summary>
    public string EmptyText { get; set; } = "Chargement des marchés Coinbase en euros…";
    private static readonly Color Back = Color.FromArgb(3, 14, 25);
    private static readonly Color RowBack = Color.FromArgb(7, 25, 40);
    private static readonly Color RowHover = Color.FromArgb(12, 34, 52);
    private static readonly Color TextColor = Color.FromArgb(238, 241, 238);
    private static readonly Color Muted = Color.FromArgb(150, 165, 170);
    private static readonly Color Up = Color.FromArgb(46, 196, 112);
    private static readonly Color Down = Color.FromArgb(236, 72, 84);
    private static readonly Color Gold = Color.FromArgb(244, 178, 42);

    private IReadOnlyList<Row> _rows = Array.Empty<Row>();
    private int _hover = -1;
    private readonly Font _nameFont = new("Segoe UI Semibold", 11.5f, FontStyle.Bold);
    private readonly Font _smallFont = new("Segoe UI", 8.5f);
    private readonly Font _priceFont = new("Segoe UI Semibold", 12.5f, FontStyle.Bold);
    private readonly Font _captionFont = new("Segoe UI", 7.5f);

    public MarketListControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Back;
        Cursor = Cursors.Hand;
    }

    public event Action<string>? BuyClicked;
    public event Action<string>? SellClicked;
    public event Action<string>? RowClicked;
    public event Action<string>? FavoriteToggled;

    public IReadOnlyList<Row> Rows => _rows;

    public void SetRows(IReadOnlyList<Row> rows)
    {
        _rows = rows;
        Height = Math.Max(RowHeight, rows.Count * RowHeight + 8);
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _nameFont.Dispose();
            _smallFont.Dispose();
            _priceFont.Dispose();
            _captionFont.Dispose();
        }
        base.Dispose(disposing);
    }

    private (Rectangle Star, Rectangle Sell, Rectangle Buy) RowLayout(int index)
    {
        var top = index * RowHeight + 4;
        var width = Math.Max(420, ClientSize.Width);
        var boxWidth = Math.Min(170, Math.Max(120, width / 6));
        var buy = new Rectangle(width - boxWidth - 12, top + 6, boxWidth, RowHeight - 16);
        var sell = new Rectangle(buy.Left - boxWidth - 10, top + 6, boxWidth, RowHeight - 16);
        var star = new Rectangle(10, top + 18, 22, 22);
        return (star, sell, buy);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(Back);
        if (_rows.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, _smallFont,
                new Point(16, 20), Muted);
            return;
        }

        var first = Math.Max(0, e.ClipRectangle.Top / RowHeight - 1);
        var last = Math.Min(_rows.Count - 1, e.ClipRectangle.Bottom / RowHeight + 1);
        for (var index = first; index <= last; index++)
        {
            var row = _rows[index];
            var (star, sell, buy) = RowLayout(index);
            var rowRect = new Rectangle(4, index * RowHeight + 2, ClientSize.Width - 8, RowHeight - 4);
            using (var brush = new SolidBrush(index == _hover ? RowHover : RowBack))
                g.FillRectangle(brush, rowRect);

            TextRenderer.DrawText(g, row.Favorite ? "★" : "☆", _nameFont, star.Location,
                row.Favorite ? Gold : Muted);
            var name = row.Product.Replace("-EUR", "", StringComparison.OrdinalIgnoreCase);
            TextRenderer.DrawText(g, name + (row.Held ? "  •  en position" : ""), _nameFont,
                new Point(40, index * RowHeight + 10), row.Held ? Gold : TextColor);
            var changeColor = row.Change24h >= 0 ? Up : Down;
            var change = row.Change24h.ToString("+0.00 %;-0.00 %;0.00 %", CultureInfo.CurrentCulture);
            TextRenderer.DrawText(g,
                string.IsNullOrEmpty(row.Detail)
                    ? $"{change}   •   vol. 24 h {FormatVolume(row.Volume24h)}"
                    : $"{change}   •   {row.Detail}",
                _smallFont, new Point(41, index * RowHeight + 36), changeColor);

            if (!string.IsNullOrEmpty(row.AgentHint))
            {
                var pill = new Rectangle(sell.Left - 150, index * RowHeight + 20, 136, 26);
                var pillColor = row.AgentColor == default ? Muted : row.AgentColor;
                using (var fill = new SolidBrush(Color.FromArgb(36, pillColor)))
                using (var pen = new Pen(Color.FromArgb(120, pillColor)))
                {
                    g.FillRectangle(fill, pill);
                    g.DrawRectangle(pen, pill);
                }
                TextRenderer.DrawText(g, "🤖 " + row.AgentHint, _captionFont, pill, pillColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            DrawPriceBox(g, sell, row.Bid > 0 ? row.Bid : row.Price, "Vendre", Down, row.Bid > 0);
            DrawPriceBox(g, buy, row.Ask > 0 ? row.Ask : row.Price, "Acheter", Up, row.Ask > 0);
        }
    }

    private void DrawPriceBox(Graphics g, Rectangle box, double price, string caption, Color color, bool live)
    {
        using (var pen = new Pen(Color.FromArgb(70, color)))
        using (var fill = new SolidBrush(Color.FromArgb(28, color)))
        {
            g.FillRectangle(fill, box);
            g.DrawRectangle(pen, box);
        }
        TextRenderer.DrawText(g, FormatPrice(price), _priceFont,
            new Rectangle(box.Left, box.Top + 2, box.Width, box.Height - 18), color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, live ? caption : caption + " (indicatif)", _captionFont,
            new Rectangle(box.Left, box.Bottom - 18, box.Width, 16), Muted,
            TextFormatFlags.HorizontalCenter);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = e.Y / RowHeight;
        if (index >= _rows.Count) index = -1;
        if (index == _hover) return;
        var previous = _hover;
        _hover = index;
        if (previous >= 0) Invalidate(new Rectangle(0, previous * RowHeight, Width, RowHeight + 4));
        if (index >= 0) Invalidate(new Rectangle(0, index * RowHeight, Width, RowHeight + 4));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover < 0) return;
        var previous = _hover;
        _hover = -1;
        Invalidate(new Rectangle(0, previous * RowHeight, Width, RowHeight + 4));
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        var index = e.Y / RowHeight;
        if (index < 0 || index >= _rows.Count) return;
        var (star, sell, buy) = RowLayout(index);
        var product = _rows[index].Product;
        if (buy.Contains(e.Location)) BuyClicked?.Invoke(product);
        else if (sell.Contains(e.Location)) SellClicked?.Invoke(product);
        else if (Rectangle.Inflate(star, 8, 8).Contains(e.Location)) FavoriteToggled?.Invoke(product);
        else RowClicked?.Invoke(product);
    }

    internal static string FormatPrice(double price)
    {
        if (!double.IsFinite(price) || price <= 0) return "—";
#if NEWUI
        // Tout petit prix (SHIB 0,000003) : 4 chiffres significatifs, jamais d'écriture « E-06 ».
        if (price < 0.01)
        {
            var decimals = Math.Clamp(3 - (int)Math.Floor(Math.Log10(price)), 2, 14);
            return price.ToString("N" + decimals, CultureInfo.CurrentCulture);
        }
#endif
        var format = price >= 100 ? "N2" : price >= 1 ? "N4" : price >= 0.01 ? "N5" : "N8";
        return price.ToString(format, CultureInfo.CurrentCulture);
    }

    private static string FormatVolume(double volume) => volume switch
    {
        >= 1_000_000_000 => (volume / 1_000_000_000).ToString("0.0", CultureInfo.CurrentCulture) + " Md€",
        >= 1_000_000 => (volume / 1_000_000).ToString("0.0", CultureInfo.CurrentCulture) + " M€",
        >= 1_000 => (volume / 1_000).ToString("0", CultureInfo.CurrentCulture) + " k€",
        _ => volume.ToString("0", CultureInfo.CurrentCulture) + " €"
    };
}
