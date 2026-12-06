using System;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SLoP.Core;

/// <summary>v6.4: one AI verdict - the structured answer the local model is asked for.</summary>
public sealed class AiVerdict
{
    /// <summary>True when the model reads the listing as the actual working part
    /// this series tracks (not an accessory, a parts machine, a bundle or a scam).</summary>
    public bool IsThePart { get; set; }
    /// <summary>0..1 - how sure the model says it is.</summary>
    public double Confidence { get; set; }
    /// <summary>True when the model sees a placeholder/stock image instead of the
    /// item (big sellers leave brand art up for days - NEVER a rejection signal).</summary>
    public bool PlaceholderImage { get; set; }
    /// <summary>One short human-readable explanation.</summary>
    public string Reason { get; set; } = "";

    public string ToJson() => JsonSerializer.Serialize(this);

    /// <summary>Tolerant reader: accepts the requested snake_case keys, the
    /// PascalCase a bigger model sometimes answers with, and missing fields.</summary>
    public static AiVerdict? FromJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            bool Bool(params string[] keys)
            {
                foreach (var k in keys)
                    if (root.TryGetProperty(k, out var v))
                        return v.ValueKind switch
                        {
                            JsonValueKind.True => true,
                            JsonValueKind.False => false,
                            JsonValueKind.String => string.Equals(v.GetString(), "true", StringComparison.OrdinalIgnoreCase),
                            _ => false,
                        };
                return false;
            }
            double Num(params string[] keys)
            {
                foreach (var k in keys)
                    if (root.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d))
                        return d;
                return 0;
            }
            string Str(params string[] keys)
            {
                foreach (var k in keys)
                    if (root.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String)
                        return v.GetString() ?? "";
                return "";
            }
            return new AiVerdict
            {
                IsThePart = Bool("is_the_part", "isThePart", "IsThePart"),
                Confidence = Num("confidence", "Confidence"),
                PlaceholderImage = Bool("placeholder_image", "placeholderImage", "PlaceholderImage"),
                Reason = Str("reason", "Reason"),
            };
        }
        catch { return null; }
    }
}

/// <summary>
/// v6.4: the optional local-AI listing reviewer - the "small model on a CPU" the
/// owner asked for. It talks to ANY OpenAI-compatible chat endpoint on the LAN or
/// localhost (Ollama at http://127.0.0.1:11434/v1, LM Studio, llama.cpp's server),
/// so the app itself ships zero AI weight, zero native dependencies and nothing
/// that needs testing on Windows specifically.
///
/// Design constraints (owner spec):
///  - runs fine on an old CPU server: only the ambiguous listings are sent (the
///    review queue, capped by a per-scan budget), one short prompt each, cached
///    forever by item id + title hash;
///  - the app works identically without it: disabled by default, every failure is
///    silent (timeout / bad JSON / endpoint down -> the rule engine's verdict stands);
///  - it is a TIE-BREAKER, never the primary filter: it can promote a flagged
///    listing to clean when confident, and flag a clean listing it is confident is
///    junk - both are logged and reversible;
///  - the image side only ANNOTATES (a placeholder or missing image is never a
///    rejection - the rhino-seller lesson), and only when the configured model is
///    a vision model.
/// </summary>
public sealed class AiReviewer : IDisposable
{
    private readonly HttpClient _http;
    private readonly Func<AppSettings> _settings;
    private readonly Db _db;
    private static readonly SemaphoreSlim _gate = new(1, 1);

    public int CallsThisSession { get; private set; }

    public AiReviewer(Func<AppSettings> settings, Db db, int timeoutSeconds = 45)
    {
        _settings = settings;
        _db = db;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
    }

    public static string TitleHash(string title)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(title ?? ""));
        return Convert.ToHexString(bytes)[..16];
    }

    /// <summary>True when the reviewer is configured and enabled at all.</summary>
    public bool IsEnabled => _settings().AiReviewEnabled;

    /// <summary>Asks the local endpoint to classify one listing title (and, when a
    /// thumbnail is available and a vision model is configured, the thumbnail).
    /// Returns null on ANY problem - the rule engine's verdict always stands then.</summary>
    public async Task<AiVerdict?> ReviewAsync(string itemId, string title, string seriesName,
        string thumbUrl, byte[]? thumbBytes, CancellationToken ct = default)
    {
        if (!IsEnabled || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(itemId))
            return null;

        // Cache first - one review per (item, title) for the life of the database.
        var hash = TitleHash(title);
        var cached = _db.GetAiVerdict(itemId, hash);
        if (cached is { Length: > 0 })
        {
            var v = AiVerdict.FromJson(cached);
            if (v != null) return v;
        }

        var s = _settings();
        var useImage = s.AiImageCheckEnabled && thumbBytes is { Length: > 0 };
        var model = useImage && !string.IsNullOrWhiteSpace(s.AiVisionModel) ? s.AiVisionModel : s.AiModel;

        var system =
            "You are a strict eBay listing classifier for a used-PC-parts price tracker. " +
            "Answer ONLY with a single JSON object, no markdown, no prose: " +
            "{\"is_the_part\": true|false, \"confidence\": 0.0-1.0, \"placeholder_image\": true|false, \"reason\": \"<short reason>\"}. " +
            "is_the_part=true ONLY when the listing is one working, complete-enough item of the requested series " +
            "(accessories, brackets, cables, boxes, parts-only machines, bundles, wrong models and scams are false). " +
            "placeholder_image=true when the image is a stock/brand/placeholder graphic instead of a photo of the item - " +
            "that is NOT a rejection, just note it.";
        var user = $"Series: {seriesName}\nTitle: {title}" +
                   (useImage ? "\n(The second content part is the listing thumbnail.)" : "");

        object[] content;
        if (useImage)
        {
            content = new object[]
            {
                new { type = "text", text = user },
                new { type = "image_url", image_url = new { url = "data:image/jpeg;base64," + Convert.ToBase64String(thumbBytes!) } },
            };
        }
        else
        {
            content = new object[] { new { type = "text", text = user } };
        }

        var payload = JsonSerializer.Serialize(new
        {
            model,
            temperature = 0,
            max_tokens = 140,
            stream = false,
            messages = new object[]
            {
                new { role = "system", content = system },
                new { role = "user", content },
            },
        });

        await _gate.WaitAsync(ct);
        try
        {
            CallsThisSession++;
            var url = TrimEndpoint(s.AiEndpoint) + "/chat/completions";
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct);
            var verdict = ParseContent(json);
            if (verdict != null)
                _db.SaveAiVerdict(itemId, hash, verdict.ToJson(), model);
            return verdict;
        }
        catch { return null; }
        finally { _gate.Release(); }
    }

    /// <summary>Pings the endpoint (a 1-token completion) - the Settings "test
    /// connection" button. Returns (ok, message).</summary>
    public async Task<(bool ok, string message)> TestConnectionAsync()
    {
        var s = _settings();
        if (!s.AiReviewEnabled) return (false, "AI review is switched off.");
        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                model = s.AiModel,
                temperature = 0,
                max_tokens = 1,
                stream = false,
                messages = new object[] { new { role = "user", content = "Reply with: ok" } },
            });
            var url = TrimEndpoint(s.AiEndpoint) + "/chat/completions";
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            using var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
                return (false, $"Endpoint answered HTTP {(int)resp.StatusCode} - check the URL and that the model is pulled.");
            var body = await resp.Content.ReadAsStringAsync();
            var v = ParseContent(body);
            return v == null
                ? (false, "Endpoint reached, but the response was not a chat completion - is it an OpenAI-compatible server?")
                : (true, $"Connected - model \"{s.AiModel}\" answered. Start small: 0.5B-1B instruct models run fine on old CPUs.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not reach {TrimEndpoint(s.AiEndpoint)} - {ex.Message}");
        }
    }

    /// <summary>Tolerant completion parser: OpenAI-shaped response, with or without
    /// markdown fences around the JSON object we asked for.</summary>
    private static AiVerdict? ParseContent(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                return null;
            var msg = choices[0];
            if (!msg.TryGetProperty("message", out var message)) return null;
            if (!message.TryGetProperty("content", out var content) ||
                content.ValueKind != JsonValueKind.String) return null;
            var text = content.GetString() ?? "";
            var start = text.IndexOf('{');
            var end = text.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            var v = AiVerdict.FromJson(text[start..(end + 1)]);
            if (v == null) return null;
            if (v.Confidence > 1) v.Confidence = 1;
            if (v.Confidence < 0) v.Confidence = 0;
            return v;
        }
        catch { return null; }
    }

    private static string TrimEndpoint(string endpoint)
    {
        var e = (endpoint ?? "http://127.0.0.1:11434/v1").Trim().TrimEnd('/');
        return e.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? e : e + "/v1";
    }

    public void Dispose() => _http.Dispose();
}
