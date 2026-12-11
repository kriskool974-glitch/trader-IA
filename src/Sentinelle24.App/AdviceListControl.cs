using System.Drawing.Drawing2D;
using System.Globalization;
using Sentinelle24.Core;

namespace Sentinelle24.App;

/// <summary>
/// Cartes « Conseil IA » : pour chaque marché, l'avis du conseil d'agents (achat, vente ou
/// attendre), la force de l'avis, le vote des agents, leurs raisons principales, puis les deux
/// cases « Vendre » et « Acheter » comme sur la page Marchés.
/// </summary>
public sealed class AdviceListControl : Control
{
    public sealed record Row(
        string Product,
        string Name,
        string ClassLabel,
        double Price,
        double Change24h,
        double Bid,
        double Ask,
        AgentStance Stance,
        double Score,
        int Buyers,
        int Sellers,
        int Waiting,
        string Reasons,
        string Plan,
        bool Held,
        bool Tradable);

    private const int RowHeight = 104;
    private static readonly Color Back = Color.FromArgb(3, 14, 25);
    private static readonly Color RowBack = Color.FromArgb(7, 25, 40);
    private static readonly Color RowHover = Color.FromArgb(12, 34, 52);
    private static readonly Color TextColor = Color.FromArgb(238, 241, 238);
    private static readonly Color Muted = Color.FromArgb(150, 165, 170);
    private static readonly Color Up = Color.FromArgb(46, 196, 112);
    private static readonly Color Down = Color.FromArgb(236, 72, 84);
    private static readonly Color Gold = Color.FromArgb(244, 178, 42);
    private static readonly Color Neutral = Color.FromArgb(120, 135, 145);

    private readonly Font _nameFont = new("Segoe UI Semibold", 12.5f, FontStyle.Bold);
    private readonly Font _smallFont = new("Segoe UI", 9f);
    private readonly Font _reasonFont = new("Segoe UI", 9.5f);
    private readonly Font _verdictFont = new("Segoe UI Semibold", 12f, FontStyle.Bold);
    private readonly Font _priceFont = new("Segoe UI Semibold", 12.5f, FontStyle.Bold);
    private readonly Font _captionFont = new("Segoe UI", 7.5f);
    private IReadOnlyList<Row> _rows = Array.Empty<Row>();
    private int _hover = -1;

    public AdviceListControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Back;
        Cursor = Cursors.Hand;
    }

    public string EmptyText { get; set; } = "Les agents préparent leurs avis…";
    public IReadOnlyList<Row> Rows => _rows;
    public event Action<string>? BuyClicked;
    public event Action<string>? SellClicked;
    public event Action<string>? RowClicked;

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
            _reasonFont.Dispose();
            _verdictFont.Dispose();
            _priceFont.Dispose();
            _captionFont.Dispose();
        }
        base.Dispose(disposing);
    }

    private (Rectangle Verdict, Rectangle Sell, Rectangle Buy) RowLayout(int index)
    {
        var top = index * RowHeight + 4;
        var width = Math.Max(640, ClientSize.Width);
        var boxWidth = Math.Min(160, Math.Max(118, width / 8));
        var buy = new Rectangle(width - boxWidth - 14, top + 14, boxWidth, RowHeight - 36);
        var sell = new Rectangle(buy.Left - boxWidth - 10, top + 14, boxWidth, RowHeight - 36);
        var verdict = new Rectangle(sell.Left - 236, top + 12, 220, RowHeight - 32);
        return (verdict, sell, buy);
    }

    internal static Color StanceColor(AgentStance stance) => stance switch
    {
        AgentStance.Buy => Up,
        AgentStance.Sell => Down,
        _ => Neutral
    };

    internal static string StanceText(AgentStance stance) => stance switch
    {
        AgentStance.Buy => "ACHAT",
        AgentStance.Sell => "VENTE",
        _ => "ATTENDRE"
    };

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Back);
        if (_rows.Count == 0)
        {
            var empty = new Rectangle(4, 4, ClientSize.Width - 8, 60);
            using (var brush = new SolidBrush(RowBack)) g.FillRectangle(brush, empty);
            TextRenderer.DrawText(g, EmptyText, _reasonFont, empty, Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var ellipsis = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        var first = Math.Max(0, e.ClipRectangle.Top / RowHeight - 1);
        var last = Math.Min(_rows.Count - 1, e.ClipRectangle.Bottom / RowHeight + 1);
        for (var index = first; index <= last; index++)
        {
            var row = _rows[index];
            var top = index * RowHeight;
            var (verdictBox, sell, buy) = RowLayout(index);
            var rect = new Rectangle(4, top + 2, ClientSize.Width - 8, RowHeight - 6);
            var color = StanceColor(row.Stance);
            using (var brush = new SolidBrush(index == _hover ? RowHover : RowBack)) g.FillRectangle(brush, rect);
            using (var accent = new SolidBrush(color)) g.FillRectangle(accent, rect.Left, rect.Top, 4, rect.Height);

            // Colonne gauche : marché, cours, raisons des agents.
            var textWidth = Math.Max(120, verdictBox.Left - 30);
            var title = row.Product.Replace("-EUR", "", StringComparison.OrdinalIgnoreCase) +
                        (row.Held ? "  •  en position" : "");
            TextRenderer.DrawText(g, title, _nameFont, new Rectangle(20, top + 8, textWidth, 26), row.Held ? Gold : TextColor, ellipsis);
            var change = row.Change24h.ToString("+0.00 %;-0.00 %;0.00 %", CultureInfo.CurrentCulture);
            var code = row.Product.Replace("-EUR", "", StringComparison.OrdinalIgnoreCase);
            var line2 = (row.Name.Equals(code, StringComparison.OrdinalIgnoreCase) ? "" : row.Name + "  •  ") +
                        $"{row.ClassLabel}  •  {MarketListControl.FormatPrice(row.Price)} €  {change} (24 h)";
            TextRenderer.DrawText(g, line2, _smallFont, new Rectangle(21, top + 34, textWidth, 20),
                row.Change24h >= 0 ? Up : Down, ellipsis);
            TextRenderer.DrawText(g, row.Reasons, _reasonFont, new Rectangle(21, top + 54, textWidth, 20), TextColor, ellipsis);
            TextRenderer.DrawText(g, row.Plan, _smallFont, new Rectangle(21, top + 75, textWidth, 18), Muted, ellipsis);

            // Avis du conseil : verdict, force, vote des agents.
            using (var fill = new SolidBrush(Color.FromArgb(30, color)))
            using (var pen = new Pen(Color.FromArgb(110, color)))
            {
                g.FillRectangle(fill, verdictBox);
                g.DrawRectangle(pen, verdictBox);
            }
            var strength = Math.Clamp(Math.Abs(row.Score), 0, 1);
            // Quatre lignes distinctes, sans chevauchement : verdict, confiance, barre de vote, détail.
            TextRenderer.DrawText(g, $"IA : {StanceText(row.Stance)}", _verdictFont,
                new Rectangle(verdictBox.Left + 10, verdictBox.Top + 3, verdictBox.Width - 20, 24), color, ellipsis);
            TextRenderer.DrawText(g, $"Confiance {strength:P0}", _smallFont,
                new Rectangle(verdictBox.Left + 10, verdictBox.Top + 27, verdictBox.Width - 20, 17), TextColor, ellipsis);
            var total = Math.Max(1, row.Buyers + row.Sellers + row.Waiting);
            var bar = new Rectangle(verdictBox.Left + 10, verdictBox.Top + 46, verdictBox.Width - 20, 6);
            var x = bar.Left;
            foreach (var (count, segment) in new[] { (row.Buyers, Up), (row.Waiting, Neutral), (row.Sellers, Down) })
            {
                var width = (int)Math.Round(bar.Width * count / (double)total);
                if (width <= 0) continue;
                using var brush = new SolidBrush(Color.FromArgb(200, segment));
                g.FillRectangle(brush, x, bar.Top, Math.Min(width, bar.Right - x), bar.Height);
                x += width;
            }
            TextRenderer.DrawText(g, $"{row.Buyers} achat  •  {row.Waiting} attendre  •  {row.Sellers} vente", _captionFont,
                new Rectangle(verdictBox.Left + 10, verdictBox.Top + 54, verdictBox.Width - 20, 16), Muted, ellipsis);

            DrawPriceBox(g, sell, row.Bid > 0 ? row.Bid : row.Price, row.Tradable ? "Vendre" : "Marché fermé", Down, row.Bid > 0);
            DrawPriceBox(g, buy, row.Ask > 0 ? row.Ask : row.Price, row.Tradable ? "Acheter" : "Marché fermé", Up, row.Ask > 0);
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
        TextRenderer.DrawText(g, MarketListControl.FormatPrice(price), _priceFont,
            new Rectangle(box.Left, box.Top + 2, box.Width, box.Height - 18), color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, live ? caption : caption + " (indicatif)", _captionFont,
            new Rectangle(box.Left, box.Bottom - 18, box.Width, 16), Muted, TextFormatFlags.HorizontalCenter);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = e.Y / RowHeight;
        if (index >= _rows.Count) index = -1;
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
        if (index < 0 || index >= _rows.Count) return;
        var (_, sell, buy) = RowLayout(index);
        var product = _rows[index].Product;
        if (buy.Contains(e.Location)) BuyClicked?.Invoke(product);
        else if (sell.Contains(e.Location)) SellClicked?.Invoke(product);
        else RowClicked?.Invoke(product);
    }
}
