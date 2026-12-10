using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Sentinelle24.App;

internal sealed class ReadOnlyCompanionServer : IDisposable
{
    public const int Port = 24824;
    private readonly string _token;
    private readonly Func<string> _snapshotProvider;
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;
    private Task? _loop;

    public ReadOnlyCompanionServer(string token, Func<string> snapshotProvider)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("Jeton requis.", nameof(token));
        _token = token;
        _snapshotProvider = snapshotProvider ?? throw new ArgumentNullException(nameof(snapshotProvider));
    }

    public string Address
    {
        get
        {
            var address = Dns.GetHostAddresses(Dns.GetHostName())
                .FirstOrDefault(candidate => candidate.AddressFamily == AddressFamily.InterNetwork &&
                                             !IPAddress.IsLoopback(candidate));
            // Le fragment n'est jamais envoyé dans la requête HTTP ni inscrit
            // dans les journaux réseau. Le navigateur le transforme en en-tête.
            return $"http://{address ?? IPAddress.Loopback}:{Port}/#{_token}";
        }
    }

    public void Start()
    {
        if (_listener is not null) return;
        _listener = new TcpListener(IPAddress.Any, Port);
        _listener.Start(8);
        _loop = AcceptLoopAsync(_cts.Token);
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _listener is not null)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            _ = HandleAsync(client, token);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        using (var stream = client.GetStream())
        using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true))
        {
            string? firstLine;
            try { firstLine = await reader.ReadLineAsync(token).ConfigureAwait(false); }
            catch { return; }
            if (string.IsNullOrWhiteSpace(firstLine)) return;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var count = 0; count < 64; count++)
            {
                var header = await reader.ReadLineAsync(token).ConfigureAwait(false);
                if (string.IsNullOrEmpty(header)) break;
                var separator = header.IndexOf(':');
                if (separator > 0)
                    headers[header[..separator].Trim()] = header[(separator + 1)..].Trim();
            }
            var parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[0] != "GET")
            {
                await RespondAsync(stream, "405 Method Not Allowed", "text/plain; charset=utf-8", "Lecture seule : GET uniquement.", token);
                return;
            }
            if (!Uri.TryCreate("http://goldeneye.local" + parts[1], UriKind.Absolute, out var uri))
            {
                await RespondAsync(stream, "400 Bad Request", "text/plain; charset=utf-8", "Requête invalide.", token);
                return;
            }
            if (uri.AbsolutePath.Equals("/status", StringComparison.OrdinalIgnoreCase))
            {
                if (!headers.TryGetValue("X-GoldenEye-Token", out var providedToken) ||
                    !TokenMatches(providedToken))
                {
                    await RespondAsync(stream, "403 Forbidden", "text/plain; charset=utf-8", "Jeton invalide.", token);
                    return;
                }
                await RespondAsync(stream, "200 OK", "application/json; charset=utf-8", _snapshotProvider(), token);
                return;
            }
            await RespondAsync(stream, "200 OK", "text/html; charset=utf-8", CompanionHtml(), token);
        }
    }

    private bool TokenMatches(string provided)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(_token);
        var providedBytes = Encoding.UTF8.GetBytes(provided ?? string.Empty);
        return expectedBytes.Length == providedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private static async Task RespondAsync(
        NetworkStream stream,
        string status,
        string contentType,
        string body,
        CancellationToken token)
    {
        var payload = Encoding.UTF8.GetBytes(body);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {payload.Length}\r\n" +
            "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n" +
            "Content-Security-Policy: default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'\r\n" +
            "Connection: close\r\n\r\n");
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(payload, token).ConfigureAwait(false);
    }

    private static string CompanionHtml() => """
        <!doctype html><html lang="fr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <title>GoldenEye24 — lecture seule</title><style>
        body{font-family:system-ui;background:#03101d;color:#eef4f8;margin:0;padding:18px}h1{color:#f4b22a}small{color:#a6c1d2}.card{background:#071e2d;padding:15px;margin:10px 0;border:1px solid #18374c}pre{white-space:pre-wrap;font:14px system-ui}</style></head>
        <body><h1>GoldenEye24</h1><small>Protection assurée par le Bouclier Sentinelle — lecture seule, aucune commande de trading</small><div class="card"><pre id="state">Connexion…</pre></div>
        <script>const token=decodeURIComponent(location.hash.slice(1));history.replaceState(null,'',location.pathname);async function refresh(){try{if(!token)throw new Error('Jeton absent');const r=await fetch('/status',{cache:'no-store',headers:{'X-GoldenEye-Token':token}});if(!r.ok)throw new Error('Accès refusé');const d=await r.json();document.getElementById('state').textContent=JSON.stringify(d,null,2)}catch(e){document.getElementById('state').textContent='Windows indisponible ou accès refusé'}}refresh();setInterval(refresh,5000)</script></body></html>
        """;

    public void Dispose()
    {
        _cts.Cancel();
        _listener?.Stop();
        _listener = null;
        _cts.Dispose();
    }
}
