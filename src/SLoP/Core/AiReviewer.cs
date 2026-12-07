using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SLoP.Core.Ai;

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
/// v6.4/v7.0: the optional local-AI listing reviewer. Two modes:
///  - BUILT-IN (v7.0, default): the app downloads llama.cpp plus two pinned
///    models and runs them on 127.0.0.1. The text model judges the title under a
///    JSON-schema grammar; the vision model answers a forced A/B "photo or
///    placeholder" question about the thumbnail.
///  - CUSTOM (v6.4): any OpenAI-compatible endpoint on the LAN or localhost
///    (Ollama, LM Studio, a remote llama.cpp server) - handy for a headless
///    Linux box or a future website deployment.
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
///    rejection - the rhino-seller lesson), and only when a vision model is
///    available.
/// </summary>
public sealed class AiReviewer : IDisposable
{
    private readonly HttpClient _http;
    private readonly Func<AppSettings> _settings;
    private readonly Db _db;
    private readonly AiEngine? _engine;
    private static readonly SemaphoreSlim _gate = new(1, 1);

    public int CallsThisSession { get; private set; }

    public AiReviewer(Func<AppSettings> settings, Db db, AiEngine? engine = null, int timeoutSeconds = 90)
    {
        _settings = settings;
        _db = db;
        _engine = engine;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
    }

    public static string TitleHash(string title)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(title ?? ""));
        return Convert.ToHexString(bytes)[..16];
    }

    /// <summary>True when the reviewer is configured and enabled at all.</summary>
    public bool IsEnabled => _settings().AiReviewEnabled;

    /// <summary>The effective text endpoint/model/key. Built-in mode uses the
    /// engine's localhost server; custom mode uses the settings fields.</summary>
    private (string endpoint, string model, string? apiKey) TextTarget()
    {
        var s = _settings();
        if (s.AiUseBundled)
        {
            if (_engine == null || !_engine.IsReady) return ("", "", null);
            return (_engine.TextEndpoint, "local", _engine.TextApiKey);
        }
        return (TrimEndpoint(s.AiEndpoint), s.AiModel, null);
    }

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
        var builtin = s.AiUseBundled;
        if (builtin && (_engine == null || !_engine.IsReady))
            return null;

        var useImage = s.AiImageCheckEnabled && thumbBytes is { Length: > 0 };
        if (builtin && useImage && !_engine!.IsVisionReady)
            useImage = false;
        if (!builtin && string.IsNullOrWhiteSpace(s.AiVisionModel))
            useImage = false;

        var (endpoint, model, apiKey) = TextTarget();
        if (!builtin && useImage && !string.IsNullOrWhiteSpace(s.AiVisionModel))
            model = s.AiVisionModel;
        if (endpoint.Length == 0) return null;

        var system = SystemPrompt();
        var user = $"Series: {seriesName}\nTitle: {title}" +
                   (useImage && !builtin ? "\n(The second content part is the listing thumbnail.)" : "");

        CallsThisSession++;
        var verdict = await PostVerdictAsync(endpoint, model, apiKey, system, user,
            useImage && !builtin ? thumbBytes : null, ct);
        if (verdict == null) return null;

        if (builtin && useImage && _engine!.IsVisionReady)
        {
            var choice = await PostChoiceAsync(_engine.VisionEndpoint, _engine.VisionApiKey,
                seriesName, title, thumbBytes!, ct);
            var placeholder = AiEngine.ChoiceToPlaceholder(choice);
            if (placeholder.HasValue) verdict.PlaceholderImage = placeholder.Value;
        }

        _db.SaveAiVerdict(itemId, hash, verdict.ToJson(),
            builtin ? _engine?.TextModelName ?? "builtin" : model);
        return verdict;
    }

    /// <summary>v7.2: the same verdict with a second, independent strict review.
    /// Reliability tweak: a single small model can be talked into a wrong call by
    /// a keyword-spam title, so the background re-check (and any caller that asks
    /// for it) only acts when BOTH the normal classifier and the adversarial
    /// reviewer agree. A split verdict comes back with confidence below every
    /// action threshold, which keeps the listing untouched for a human. The
    /// second call is not cached separately - the merged verdict replaces the
    /// cached one, so the next scan sees the same decision.</summary>
    public async Task<AiVerdict?> ReviewTwiceAsync(string itemId, string title, string seriesName,
        string thumbUrl, byte[]? thumbBytes, CancellationToken ct = default)
    {
        var first = await ReviewAsync(itemId, title, seriesName, thumbUrl, thumbBytes, ct);
        if (first == null) return null;

        var s = _settings();
        if (s.AiUseBundled && (_engine == null || !_engine.IsReady)) return first;
        var (endpoint, model, apiKey) = TextTarget();
        if (endpoint.Length == 0) return first;

        var user = $"Series: {seriesName}\nTitle: {title}";
        var second = await PostVerdictAsync(endpoint, model, apiKey, ChallengePrompt(), user, null, ct);
        if (second == null) return first;                      // one strong opinion stands

        if (second.IsThePart != first.IsThePart)
        {
            var split = new AiVerdict
            {
                IsThePart = false,
                Confidence = 0.49,                              // below every action threshold
                Reason = $"split verdict ({first.Reason} / {second.Reason})",
                PlaceholderImage = first.PlaceholderImage,
            };
            _db.SaveAiVerdict(itemId, TitleHash(title), split.ToJson(), model);
            return split;
        }

        var merged = new AiVerdict
        {
            IsThePart = first.IsThePart,
            Confidence = Math.Min(first.Confidence, second.Confidence),
            Reason = first.Reason.Length == 0 ? second.Reason : $"{first.Reason} / {second.Reason}",
            PlaceholderImage = first.PlaceholderImage,
        };
        _db.SaveAiVerdict(itemId, TitleHash(title), merged.ToJson(), model);
        return merged;
    }

    private static string SystemPrompt() =>
        "You are a strict eBay listing classifier for a used-PC-parts price tracker. " +
        "Answer ONLY with a single JSON object, no markdown, no prose: " +
        "{\"is_the_part\": true|false, \"confidence\": 0.0-1.0, \"placeholder_image\": true|false, \"reason\": \"<short reason>\"}. " +
        "is_the_part=true ONLY when the listing is one working, complete-enough item of the requested series. " +
        "The title must match the requested series exactly, including model number, generation and capacity/wattage; " +
        "a different capacity or model is false. Accessories, brackets, cables, boxes, parts-only machines, bundles, " +
        "wrong models and scams are false. 'For parts', 'not working', 'broken', 'as-is' or 'repair' is false. " +
        "placeholder_image=true when the image is a stock/brand/placeholder graphic instead of a photo of the item - " +
        "that is NOT a rejection, just note it.";

    /// <summary>The adversarial second opinion: same JSON contract, but the model
    /// is told to hunt for the subtle catch (an empty box, a laptop pull, a custom
    /// loop part, a wrong capacity, a bundle) rather than to classify normally.
    /// Agreement between this and <see cref="SystemPrompt"/> is what lets the
    /// background re-check act without a human.</summary>
    private static string ChallengePrompt() =>
        "You are a second, independent eBay listing auditor. Decide whether the listing is " +
        "EXACTLY ONE working, complete item of the requested series. Hunt for subtle traps: " +
        "an empty box or packaging only, a laptop/OEM part, a bracket or fan or cable, a custom-loop " +
        "component, a wrong capacity/wattage/model/generation, a multi-item lot, a bundle, a parts-only " +
        "or as-is machine, a whole PC, or a scam price. Answer ONLY with a single JSON object, " +
        "no markdown, no prose: {\"is_the_part\": true|false, \"confidence\": 0.0-1.0, " +
        "\"placeholder_image\": true|false, \"reason\": \"<short reason>\"}. " +
        "When nothing is wrong, is_the_part=true. A stock/placeholder image is NOT a defect.";

    private async Task<AiVerdict?> PostVerdictAsync(
        string endpoint, string model, string? apiKey, string system, string user,
        byte[]? imageBytes, CancellationToken ct)
    {
        object content = imageBytes is null
            ? user
            : new object[]
            {
                new { type = "text", text = user },
                new { type = "image_url", image_url = new { url = "data:image/jpeg;base64," + Convert.ToBase64String(imageBytes) } },
            };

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

        var body = await SendChatAsync(endpoint, apiKey, payload, ct);
        if (body == null) return null;
        var verdict = ParseContent(body);
        return verdict;
    }

    /// <summary>Built-in vision call: the model sees the thumbnail and is forced
    /// by the server's grammar to answer {"choice":"A"} (photo) or {"choice":"B"}
    /// (graphic/placeholder). Small VLMs are unreliable at free-form booleans but
    /// reliable at this forced two-way choice.</summary>
    private async Task<string?> PostChoiceAsync(
        string endpoint, string? apiKey, string seriesName, string title,
        byte[] imageBytes, CancellationToken ct)
    {
        var system =
            "You check the thumbnail of an eBay listing. Choose one answer:\n" +
            "A) A photograph of a physical item (a real graphics card, RAM stick, motherboard, charger, etc.), " +
            "possibly on a desk, in a PC, with cables or signs of use.\n" +
            "B) A graphic, company logo, 'image not available' card, or a digital studio render with no real-world setting.\n" +
            "Answer with the single letter A or B only.";
        var user = "Listing: " + title + "\nIs this thumbnail a photo of the actual item (A) or a stock/placeholder graphic (B)?";
        var payload = JsonSerializer.Serialize(new
        {
            model = "local",
            temperature = 0,
            max_tokens = 40,
            stream = false,
            messages = new object[]
            {
                new { role = "system", content = system },
                new { role = "user", content = new object[]
                {
                    new { type = "text", text = user },
                    new { type = "image_url", image_url = new { url = "data:image/jpeg;base64," + Convert.ToBase64String(imageBytes) } },
                } },
            },
        });

        var body = await SendChatAsync(endpoint, apiKey, payload, ct);
        if (body == null) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                return null;
            var text = choices[0].GetProperty("message").GetProperty("content").GetString() ?? "";
            var start = text.IndexOf('{');
            var end = text.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            using var choiceDoc = JsonDocument.Parse(text[start..(end + 1)]);
            return choiceDoc.RootElement.TryGetProperty("choice", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()
                : null;
        }
        catch { return null; }
    }

    private async Task<string?> SendChatAsync(
        string endpoint, string? apiKey, string payload, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint + "/chat/completions")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            if (!string.IsNullOrEmpty(apiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsStringAsync(ct);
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

        if (s.AiUseBundled)
        {
            if (_engine == null) return (false, "The built-in AI engine is not available.");
            if (!_engine.ModelsDownloaded)
                return (false, "AI models are not downloaded yet - click Download AI models first.");
            if (!_engine.IsReady)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    await _engine.StartTextAsync(cts.Token);
                }
                catch (Exception ex)
                {
                    return (false, "Could not start the local AI server: " + ex.Message);
                }
            }

            var payload = JsonSerializer.Serialize(new
            {
                model = "local",
                temperature = 0,
                max_tokens = 140,
                stream = false,
                messages = new object[] { new { role = "user", content = "Reply with: ok" } },
            });
            var body = await SendChatAsync(_engine.TextEndpoint, _engine.TextApiKey, payload, CancellationToken.None);
            return body == null
                ? (false, "The local llama.cpp server did not answer.")
                : (true, $"Connected - {_engine.TextModelName} is running locally through llama.cpp.");
        }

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
                : (true, $"Connected - model \"{s.AiModel}\" answered.");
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
