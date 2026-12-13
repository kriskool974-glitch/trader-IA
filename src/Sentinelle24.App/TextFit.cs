namespace Sentinelle24.App;

/// <summary>
/// Textes entiers, sans « … » ni barre de défilement : quand un texte ne tient pas dans son
/// étiquette, la police est réduite pas à pas (jusqu'à 62 % de sa taille, 7,5 pt minimum).
/// Le texte complet reste aussi visible en info-bulle.
/// </summary>
internal static class TextFit
{
    private sealed class State
    {
        public required Font Original { get; init; }
        public bool Busy { get; set; }
    }

    private static readonly ToolTip Tip = new() { AutoPopDelay = 20_000, InitialDelay = 400, ReshowDelay = 200 };

    /// <summary>Applique l'ajustement à toutes les étiquettes « … » sous un contrôle (une seule fois chacune).</summary>
    public static void AttachAll(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (child is Label { AutoEllipsis: true } label) Attach(label);
            if (child.HasChildren) AttachAll(child);
        }
    }

    /// <summary>Réajuste toutes les étiquettes suivies sous un contrôle (après une remise en page complète).</summary>
    public static void RefitAll(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (child is Label label && States.TryGetValue(label, out var state)) Fit(label, state);
            if (child.HasChildren) RefitAll(child);
        }
    }

    private static readonly Dictionary<Label, State> States = new();

    public static void Attach(Label label)
    {
        if (label.IsDisposed || Attached.Contains(label)) return;
        Attached.Add(label);
        Hook(label, new State { Original = label.Font });
    }

    private static readonly HashSet<Label> Attached = new();

    private static void Hook(Label label, State state)
    {
        void Refit(object? sender, EventArgs e) => Fit(label, state);
        label.TextChanged += Refit;
        label.SizeChanged += Refit;
        States[label] = state;
        label.Disposed += (_, _) =>
        {
            Attached.Remove(label);
            States.Remove(label);
        };
        Fit(label, state);
    }

    /// <summary>Hauteur nécessaire pour un texte (en retour à la ligne) à une largeur donnée.</summary>
    internal static Size Measure(string text, Font font, int width, bool singleLine)
    {
        var flags = TextFormatFlags.NoPrefix | (singleLine ? TextFormatFlags.SingleLine : TextFormatFlags.WordBreak);
        return TextRenderer.MeasureText(text, font, new Size(Math.Max(1, width), int.MaxValue), flags);
    }

    private static void Fit(Label label, State state)
    {
        if (state.Busy || label.IsDisposed || label.Width < 8 || label.Height < 8) return;
        state.Busy = true;
        try
        {
            var text = label.Text ?? "";
            var width = label.ClientSize.Width - label.Padding.Horizontal;
            var height = label.ClientSize.Height - label.Padding.Vertical;
            // Une ligne seule si l'étiquette n'a la place que pour une ligne.
            var oneLine = height < state.Original.Height * 1.9;
            var minimum = Math.Max(7f, state.Original.Size * 0.62f);
            var size = state.Original.Size;
            Font candidate = state.Original;
            while (true)
            {
                var needed = Measure(text, candidate, width, oneLine);
                if (needed.Width <= width + 1 && needed.Height <= height + 1 || size <= minimum) break;
                size = Math.Max(minimum, size - 0.5f);
                if (!ReferenceEquals(candidate, state.Original)) candidate.Dispose();
                candidate = new Font(state.Original.FontFamily, size, state.Original.Style);
            }
            var old = label.Font;
            if (!ReferenceEquals(old, candidate))
            {
                label.Font = candidate;
                if (!ReferenceEquals(old, state.Original)) old.Dispose();
            }
            var cut = !ReferenceEquals(candidate, state.Original);
            Tip.SetToolTip(label, cut || text.Length > 60 ? text : null);
        }
        catch
        {
            // L'ajustement est un confort : il ne doit jamais casser l'affichage.
        }
        finally
        {
            state.Busy = false;
        }
    }

    private static readonly Dictionary<(string, float, FontStyle), Font> SmallerFonts = new();

    /// <summary>
    /// Dessine une ligne de texte entière : si elle dépasse, la police est réduite (jusqu'à 70 %),
    /// et seulement en dernier recours le texte finit par « … ».
    /// </summary>
    public static void DrawLine(Graphics g, string? text, Font font, Rectangle box, Color color, TextFormatFlags flags)
    {
        text ??= "";
        flags |= TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        var needed = TextRenderer.MeasureText(g, text, font, new Size(int.MaxValue, box.Height), flags & ~TextFormatFlags.EndEllipsis).Width;
        var drawFont = font;
        if (needed > box.Width && needed > 0)
        {
            var size = (float)Math.Floor(Math.Max(Math.Max(7f, font.Size * 0.7f), font.Size * box.Width / (float)needed) * 2) / 2f;
            var key = (font.FontFamily.Name, size, font.Style);
            if (!SmallerFonts.TryGetValue(key, out drawFont!))
            {
                drawFont = new Font(font.FontFamily, size, font.Style);
                SmallerFonts[key] = drawFont;
            }
        }
        TextRenderer.DrawText(g, text, drawFont, box, color, flags);
    }
}
