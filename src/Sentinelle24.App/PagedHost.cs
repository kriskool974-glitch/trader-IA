namespace Sentinelle24.App;

/// <summary>
/// Remplace les barres de défilement : la liste est montrée page par page, avec juste assez de lignes
/// pour tenir dans la fenêtre. Boutons ◀ ▶ en bas (et la molette de la souris) pour changer de page.
/// La liste garde sa hauteur complète ; seule la partie de la page courante est visible.
/// </summary>
public sealed class PagedHost : Panel
{
    private static readonly Color Back = Color.FromArgb(3, 14, 25);
    private static readonly Color BarBack = Color.FromArgb(7, 25, 40);
    private static readonly Color TextColor = Color.FromArgb(238, 241, 238);
    private static readonly Color MutedColor = Color.FromArgb(180, 190, 187);
    private static readonly Color Gold = Color.FromArgb(238, 171, 34);

    private readonly Control _content;
    private readonly int _rowHeight;
    private readonly int _padding;
    private readonly Panel _window;
    private readonly Panel _bar;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Label _info;
    private int _page;
    private bool _applying;

    /// <param name="content">Liste qui se dimensionne elle-même (hauteur = lignes × hauteur de ligne + marge).</param>
    /// <param name="rowHeight">Hauteur d'une ligne de la liste.</param>
    /// <param name="padding">Marge ajoutée par la liste à sa hauteur (8 px pour les listes de l'appli).</param>
    public PagedHost(Control content, int rowHeight, int padding = 8)
    {
        _content = content;
        _rowHeight = Math.Max(1, rowHeight);
        _padding = padding;
        Dock = DockStyle.Fill;
        BackColor = Back;
        AutoScroll = false;

        _bar = new Panel { Dock = DockStyle.Bottom, Height = 38, BackColor = BarBack, Padding = new Padding(8, 4, 8, 4), Visible = false };
        _previous = PagerButton("◀  Page précédente");
        _next = PagerButton("Page suivante  ▶");
        _previous.Dock = DockStyle.Left;
        _next.Dock = DockStyle.Right;
        _info = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = MutedColor,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe UI Semibold", 9.5f)
        };
        _bar.Controls.Add(_info);
        _bar.Controls.Add(_previous);
        _bar.Controls.Add(_next);
        _previous.Click += (_, _) => GoTo(_page - 1);
        _next.Click += (_, _) => GoTo(_page + 1);

        _window = new Panel { Dock = DockStyle.Top, BackColor = Back, AutoScroll = false };
        _content.Dock = DockStyle.None;
        _content.Location = Point.Empty;
        _window.Controls.Add(_content);

        Controls.Add(_window);
        Controls.Add(_bar);

        _content.SizeChanged += (_, _) => Apply();
        Resize += (_, _) => Apply();
        _content.MouseWheel += OnWheel;
        _content.MouseEnter += (_, _) =>
        {
            if (_content.CanFocus && FindForm()?.ActiveControl is not TextBoxBase) _content.Focus();
        };
        MouseWheel += OnWheel;
    }

    public int Page => _page;
    public int PageCount => Math.Max(1, (int)Math.Ceiling(Rows / (double)RowsPerPage));

    private int Rows => Math.Max(0, (int)Math.Ceiling((_content.Height - _padding) / (double)_rowHeight));

    private int RowsPerPage
    {
        get
        {
            var available = ClientSize.Height - (Rows * _rowHeight + _padding > ClientSize.Height ? _bar.Height : 0);
            return Math.Max(1, available / _rowHeight);
        }
    }

    public void GoTo(int page)
    {
        _page = Math.Clamp(page, 0, PageCount - 1);
        Apply();
    }

    private void OnWheel(object? sender, MouseEventArgs e)
    {
        if (PageCount <= 1) return;
        GoTo(_page + (e.Delta < 0 ? 1 : -1));
    }

    private void Apply()
    {
        if (_applying) return;
        _applying = true;
        try
        {
            var pages = PageCount;
            _page = Math.Clamp(_page, 0, pages - 1);
            var perPage = RowsPerPage;
            var paged = pages > 1;
            _bar.Visible = paged;
            // Jamais par-dessus la barre de pages, même quand la place manque.
            _window.Height = paged
                // Exactement les lignes de la page : pas de bout de la ligne suivante en bas.
                ? Math.Min(perPage * _rowHeight, Math.Max(0, ClientSize.Height - _bar.Height))
                : Math.Max(0, ClientSize.Height);
            if (_content.Width != _window.ClientSize.Width) _content.Width = _window.ClientSize.Width;
            _content.Top = -_page * perPage * _rowHeight;
            if (paged)
            {
                var first = _page * perPage + 1;
                var last = Math.Min(Rows, (_page + 1) * perPage);
                _info.Text = $"Page {_page + 1} / {pages}   •   {first} à {last} sur {Rows}";
                _previous.Enabled = _page > 0;
                _next.Enabled = _page < pages - 1;
                _previous.ForeColor = _previous.Enabled ? TextColor : MutedColor;
                _next.ForeColor = _next.Enabled ? Gold : MutedColor;
            }
        }
        finally
        {
            _applying = false;
        }
    }

    private static Button PagerButton(string text)
    {
        var button = new Button
        {
            Text = text,
            Width = 190,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(12, 34, 52),
            ForeColor = TextColor,
            UseVisualStyleBackColor = false,
            Cursor = Cursors.Hand,
            Font = new Font("Segoe UI Semibold", 9f)
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(40, 70, 90);
        return button;
    }
}
