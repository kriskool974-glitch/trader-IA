using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sentinelle24.Core;

/// <summary>
/// Clé API Coinbase (CDP, ECDSA P-256). Le secret reste en mémoire dans un objet ECDsa
/// et n'est jamais réécrit sur disque ni affiché. Les clés Ed25519 ne sont pas acceptées
/// par Advanced Trade.
/// </summary>
public sealed class CoinbaseCredentials : IDisposable
{
    private readonly ECDsa _key;

    private CoinbaseCredentials(string keyName, ECDsa key)
    {
        KeyName = keyName;
        _key = key;
    }

    public string KeyName { get; }

    /// <summary>Nom de clé abrégé, pour l'affichage (jamais le secret).</summary>
    public string DisplayName => KeyName.Length <= 14 ? KeyName : "…" + KeyName[^12..];

    public static bool TryCreate(string keyName, string privateKeyPem, out CoinbaseCredentials? credentials, out string error)
    {
        credentials = null;
        error = string.Empty;
        keyName = (keyName ?? string.Empty).Trim();
        var pem = (privateKeyPem ?? string.Empty).Replace("\\n", "\n").Trim();
        if (keyName.Length == 0) { error = "Nom de clé manquant."; return false; }
        if (!pem.Contains("PRIVATE KEY", StringComparison.Ordinal))
        {
            error = "Clé privée absente ou illisible (format PEM attendu).";
            return false;
        }
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(pem);
            if (key.KeySize != 256)
            {
                key.Dispose();
                error = "Coinbase Advanced Trade exige une clé ECDSA P-256 (pas Ed25519).";
                return false;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or CryptographicException)
        {
            key.Dispose();
            error = "Coinbase Advanced Trade exige une clé ECDSA P-256 ; celle-ci n'a pas pu être lue.";
            return false;
        }
        credentials = new CoinbaseCredentials(keyName, key);
        return true;
    }

    /// <summary>Lit le fichier JSON téléchargé depuis Coinbase (champs name/id et privateKey).</summary>
    public static bool TryParseKeyFile(string json, out CoinbaseCredentials? credentials, out string error)
    {
        credentials = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var name = ReadString(root, "name");
            if (name.Length == 0) name = ReadString(root, "id");
            if (name.Length == 0) name = ReadString(root, "keyName");
            var secret = ReadString(root, "privateKey");
            if (secret.Length == 0) secret = ReadString(root, "private_key");
            return TryCreate(name, secret, out credentials, out error);
        }
        catch (JsonException)
        {
            error = "Fichier de clé Coinbase illisible (JSON attendu).";
            return false;
        }
    }

    internal string Sign(string headerAndPayload)
    {
        var signature = _key.SignData(Encoding.UTF8.GetBytes(headerAndPayload), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return CoinbaseJwt.Base64Url(signature);
    }

    internal bool Verify(string headerAndPayload, byte[] signature) =>
        _key.VerifyData(Encoding.UTF8.GetBytes(headerAndPayload), signature, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    public override string ToString() => $"Clé Coinbase {DisplayName}";

    public void Dispose() => _key.Dispose();

    private static string ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
}

/// <summary>Jeton JWT ES256 d'une requête Coinbase (valable 2 minutes, un par requête).</summary>
public static class CoinbaseJwt
{
    public const string Host = "api.coinbase.com";

    public static string Create(CoinbaseCredentials credentials, string method, string path, DateTimeOffset now, string? nonce = null)
    {
        nonce ??= Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var question = path.IndexOf('?');
        var cleanPath = question >= 0 ? path[..question] : path;
        var header = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["alg"] = "ES256",
            ["typ"] = "JWT",
            ["kid"] = credentials.KeyName,
            ["nonce"] = nonce
        });
        var seconds = now.ToUnixTimeSeconds();
        var payload = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["sub"] = credentials.KeyName,
            ["iss"] = "cdp",
            ["nbf"] = seconds,
            ["exp"] = seconds + 120,
            ["uri"] = $"{method.ToUpperInvariant()} {Host}{cleanPath}"
        });
        var unsigned = Base64Url(Encoding.UTF8.GetBytes(header)) + "." + Base64Url(Encoding.UTF8.GetBytes(payload));
        return unsigned + "." + credentials.Sign(unsigned);
    }

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch { 2 => "==", 3 => "=", _ => string.Empty };
        return Convert.FromBase64String(padded);
    }
}

public enum LiveOrderSide { Buy, Sell }

public sealed record CoinbaseKeyPermissions(
    bool CanView, bool CanTrade, bool CanTransfer, string PortfolioUuid, string PortfolioType)
{
    /// <summary>Clé sûre pour les agents : lecture + trading, retraits interdits.</summary>
    public bool SafeForAgents => CanView && CanTrade && !CanTransfer;
}

public sealed record CoinbaseBalance(string Currency, double Available, double Hold);

public sealed record CoinbaseProductRules(string Product, double BaseIncrement, double QuoteIncrement,
    double MinimumQuote, bool TradingDisabled, bool CancelOnly, bool ViewOnly)
{
    public bool Tradable => !TradingDisabled && !CancelOnly && !ViewOnly;
}

public sealed record CoinbaseOrderPreview(
    double OrderTotal, double Commission, double QuoteSize, double BaseSize,
    double BestBid, double BestAsk, double Slippage, string PreviewId,
    IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    public bool Ok => Errors.Count == 0;
}

public sealed record CoinbaseOrderResult(bool Success, string OrderId, string ClientOrderId, string Error);

public sealed record CoinbaseOrderStatus(
    string OrderId, string Status, double FilledSize, double AveragePrice, double TotalFees, double FilledValue);

/// <summary>
/// Client Coinbase Advanced Trade authentifié. Il ne contient AUCUNE méthode de retrait,
/// de transfert ou de conversion. Un ordre ne peut partir qu'avec un <see cref="LiveOrderTicket"/>
/// délivré par <see cref="LiveExecutionGate"/>.
/// </summary>
public sealed class CoinbaseTradingClient : IDisposable
{
    private const string Prefix = "/api/v3/brokerage/";
    private readonly HttpClient _http;
    private readonly CoinbaseCredentials _credentials;
    private readonly Func<DateTimeOffset> _clock;
    private bool _disposed;

    public CoinbaseTradingClient(CoinbaseCredentials credentials, HttpMessageHandler? handler = null,
        Func<DateTimeOffset>? clock = null)
    {
        _credentials = credentials;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _http = handler is null ? new HttpClient() : new HttpClient(handler, true);
        _http.BaseAddress = new Uri("https://" + CoinbaseJwt.Host);
        _http.Timeout = TimeSpan.FromSeconds(15);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GoldenEye24", "1.0"));
    }

    public string KeyDisplayName => _credentials.DisplayName;

    public async Task<CoinbaseKeyPermissions> GetPermissionsAsync(CancellationToken token)
    {
        using var document = await SendAsync(HttpMethod.Get, "key_permissions", null, token).ConfigureAwait(false);
        return ParsePermissions(document.RootElement);
    }

    public async Task<IReadOnlyList<CoinbaseBalance>> GetBalancesAsync(CancellationToken token)
    {
        var balances = new List<CoinbaseBalance>();
        var cursor = string.Empty;
        for (var page = 0; page < 10; page++)
        {
            var path = "accounts?limit=250" + (cursor.Length > 0 ? "&cursor=" + Uri.EscapeDataString(cursor) : string.Empty);
            using var document = await SendAsync(HttpMethod.Get, path, null, token).ConfigureAwait(false);
            balances.AddRange(ParseBalances(document.RootElement));
            var root = document.RootElement;
            if (!root.TryGetProperty("has_next", out var next) || next.ValueKind != JsonValueKind.True) break;
            cursor = Str(root, "cursor");
            if (cursor.Length == 0) break;
        }
        return balances;
    }

    public async Task<CoinbaseProductRules> GetProductRulesAsync(string product, CancellationToken token)
    {
        using var document = await SendAsync(HttpMethod.Get, "products/" + Uri.EscapeDataString(product), null, token)
            .ConfigureAwait(false);
        return ParseProductRules(document.RootElement, product);
    }

    /// <summary>Aperçu Coinbase (frais, prix, erreurs) sans rien exécuter.</summary>
    public async Task<CoinbaseOrderPreview> PreviewMarketOrderAsync(
        string product, LiveOrderSide side, double size, CoinbaseProductRules rules, CancellationToken token)
    {
        var body = BuildMarketOrderBody(null, product, side, size, rules);
        using var document = await SendAsync(HttpMethod.Post, "orders/preview", body, token).ConfigureAwait(false);
        return ParsePreview(document.RootElement);
    }

    /// <summary>Ordre réel au marché. Exige un ticket autorisé par la barrière de sécurité.</summary>
    public async Task<CoinbaseOrderResult> PlaceMarketOrderAsync(
        LiveOrderTicket ticket, CoinbaseProductRules rules, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        if (!ticket.TryConsume())
            return new CoinbaseOrderResult(false, string.Empty, ticket.ClientOrderId, "Ticket déjà utilisé.");
        var size = ticket.Intent.Side == LiveOrderSide.Buy ? ticket.Intent.QuoteEuros : ticket.Intent.BaseSize;
        var body = BuildMarketOrderBody(ticket.ClientOrderId, ticket.Intent.Product, ticket.Intent.Side, size, rules);
        using var document = await SendAsync(HttpMethod.Post, "orders", body, token).ConfigureAwait(false);
        return ParseOrderResult(document.RootElement, ticket.ClientOrderId);
    }

    public async Task<CoinbaseOrderStatus> GetOrderAsync(string orderId, CancellationToken token)
    {
        using var document = await SendAsync(HttpMethod.Get, "orders/historical/" + Uri.EscapeDataString(orderId), null, token)
            .ConfigureAwait(false);
        return ParseOrderStatus(document.RootElement);
    }

    internal static string BuildMarketOrderBody(
        string? clientOrderId, string product, LiveOrderSide side, double size, CoinbaseProductRules rules)
    {
        var configuration = side == LiveOrderSide.Buy
            ? new Dictionary<string, string> { ["quote_size"] = FormatIncrement(size, rules.QuoteIncrement) }
            : new Dictionary<string, string> { ["base_size"] = FormatIncrement(size, rules.BaseIncrement) };
        var body = new Dictionary<string, object>();
        if (clientOrderId is not null) body["client_order_id"] = clientOrderId;
        body["product_id"] = product;
        body["side"] = side == LiveOrderSide.Buy ? "BUY" : "SELL";
        body["order_configuration"] = new Dictionary<string, object> { ["market_market_ioc"] = configuration };
        return JsonSerializer.Serialize(body);
    }

    /// <summary>Arrondit vers le bas au pas autorisé par Coinbase (jamais plus que demandé).</summary>
    internal static string FormatIncrement(double value, double increment)
    {
        var amount = (decimal)value;
        var step = increment > 0 ? (decimal)increment : 0.00000001m;
        var units = decimal.Floor(amount / step);
        var result = units * step;
        return result.ToString("0.############", CultureInfo.InvariantCulture);
    }

    internal static CoinbaseKeyPermissions ParsePermissions(JsonElement root) => new(
        Bool(root, "can_view"), Bool(root, "can_trade"), Bool(root, "can_transfer"),
        Str(root, "portfolio_uuid"), Str(root, "portfolio_type"));

    internal static IReadOnlyList<CoinbaseBalance> ParseBalances(JsonElement root)
    {
        var list = new List<CoinbaseBalance>();
        if (!root.TryGetProperty("accounts", out var accounts) || accounts.ValueKind != JsonValueKind.Array) return list;
        foreach (var account in accounts.EnumerateArray())
        {
            var currency = Str(account, "currency");
            if (currency.Length == 0) continue;
            var available = account.TryGetProperty("available_balance", out var a) ? Num(a, "value") : 0;
            var hold = account.TryGetProperty("hold", out var h) ? Num(h, "value") : 0;
            list.Add(new CoinbaseBalance(currency, available, hold));
        }
        return list;
    }

    internal static CoinbaseProductRules ParseProductRules(JsonElement root, string product) => new(
        Str(root, "product_id") is { Length: > 0 } id ? id : product,
        Num(root, "base_increment"), Num(root, "quote_increment"), Num(root, "quote_min_size"),
        Bool(root, "trading_disabled"), Bool(root, "cancel_only"), Bool(root, "view_only"));

    internal static CoinbaseOrderPreview ParsePreview(JsonElement root)
    {
        static List<string> Messages(JsonElement root, string name)
        {
            var list = new List<string>();
            if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) return list;
            foreach (var item in array.EnumerateArray())
            {
                var text = item.ValueKind == JsonValueKind.String ? item.GetString() ?? string.Empty : item.ToString();
                if (text.Length > 0 && !text.Equals("UNKNOWN_PREVIEW_FAILURE_REASON", StringComparison.Ordinal)
                    && !text.Equals("UNKNOWN", StringComparison.Ordinal))
                    list.Add(text);
            }
            return list;
        }
        return new CoinbaseOrderPreview(
            Num(root, "order_total"), Num(root, "commission_total"), Num(root, "quote_size"), Num(root, "base_size"),
            Num(root, "best_bid"), Num(root, "best_ask"), Num(root, "slippage"), Str(root, "preview_id"),
            Messages(root, "errs"), Messages(root, "warning"));
    }

    internal static CoinbaseOrderResult ParseOrderResult(JsonElement root, string clientOrderId)
    {
        if (Bool(root, "success") && root.TryGetProperty("success_response", out var ok))
            return new CoinbaseOrderResult(true, Str(ok, "order_id"),
                Str(ok, "client_order_id") is { Length: > 0 } c ? c : clientOrderId, string.Empty);
        var error = "Ordre refusé par Coinbase.";
        if (root.TryGetProperty("error_response", out var failure))
        {
            var message = Str(failure, "message");
            var code = Str(failure, "error");
            var details = Str(failure, "error_details");
            error = string.Join(" — ", new[] { code, message, details }.Where(part => part.Length > 0).Distinct());
            if (error.Length == 0) error = "Ordre refusé par Coinbase.";
        }
        else if (Str(root, "failure_reason") is { Length: > 0 } reason) error = reason;
        return new CoinbaseOrderResult(false, string.Empty, clientOrderId, error);
    }

    internal static CoinbaseOrderStatus ParseOrderStatus(JsonElement root)
    {
        var order = root.TryGetProperty("order", out var inner) ? inner : root;
        return new CoinbaseOrderStatus(Str(order, "order_id"), Str(order, "status"), Num(order, "filled_size"),
            Num(order, "average_filled_price"), Num(order, "total_fees"), Num(order, "filled_value"));
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string relative, string? body, CancellationToken token)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(CoinbaseTradingClient));
        var path = Prefix + relative;
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
            CoinbaseJwt.Create(_credentials, method.Method, path, _clock()));
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            // Une réponse d'ordre refusé reste lisible (error_response) : on la renvoie telle quelle.
            if (text.TrimStart().StartsWith('{') && text.Contains("error_response", StringComparison.Ordinal))
                return JsonDocument.Parse(text);
            var hint = (int)response.StatusCode switch
            {
                401 => "clé refusée (vérifie le nom de clé et la clé privée ECDSA)",
                403 => "permission manquante sur la clé",
                429 => "trop de requêtes, réessaie dans un instant",
                _ => "erreur Coinbase"
            };
            throw new HttpRequestException($"Coinbase {(int)response.StatusCode} : {hint}.");
        }
        return JsonDocument.Parse(text.Length == 0 ? "{}" : text);
    }

    private static string Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static bool Bool(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        (value.ValueKind == JsonValueKind.True ||
         value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsed) && parsed);

    private static double Num(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        return value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), NumberStyles.Float,
            CultureInfo.InvariantCulture, out number) ? number : 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
    }
}
