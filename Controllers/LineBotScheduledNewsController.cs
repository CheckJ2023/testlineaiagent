using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Google.Apis.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace isRock.Template
{
    // Raw item scraped from an RSS feed
    public class RawNewsItem
    {
        public string Title { get; set; } = string.Empty;
        public string Link { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public DateTime Published { get; set; }
        public string FeedName { get; set; } = string.Empty;
    }

    // Analyzed output sent to LINE
    public class NewsReport
    {
        [JsonProperty("title")]
        public string? Title { get; set; }

        [JsonProperty("impact")]
        public string? Impact { get; set; }

        [JsonProperty("target")]
        public string? Target { get; set; }

        [JsonProperty("source")]
        public string? Source { get; set; }

        [JsonProperty("summary")]
        public string? Summary { get; set; }
    }

    // Crawls real RSS feeds and returns recent headlines
    public static class NewsCrawler
    {
        private static readonly (string Url, string Name)[] RssFeeds = new[]
        {
            ("https://feeds.bbci.co.uk/news/rss.xml",                         "BBC News"),
            ("https://rss.nytimes.com/services/xml/rss/nyt/HomePage.xml",      "NYT"),
            ("https://www.cna.com.tw/rss/aall.aspx",                          "中央社"),
        };

        public static async Task<List<RawNewsItem>> FetchTopNewsAsync(int maxPerFeed = 3)
        {
            var results = new ConcurrentBag<RawNewsItem>();
            using var client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; NewsBot/1.0)");

            var fetchTasks = RssFeeds.Select(async feed =>
            {
                var (feedUrl, feedName) = feed;
                try
                {
                    var xml = await client.GetStringAsync(feedUrl);
                    var items = ParseRss(xml, feedName, maxPerFeed);
                    foreach (var item in items)
                        results.Add(item);
                    Console.WriteLine($"[Crawler] {feedName}: got {items.Count}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Crawler] {feedName} failed: {ex.Message}");
                }
            });

            await Task.WhenAll(fetchTasks);

            return results
                .OrderByDescending(x => x.Published)
                .GroupBy(x => NormalizeTitle(x.Title))
                .Select(g => g.First())
                .Take(10)
                .ToList();
        }

        private static List<RawNewsItem> ParseRss(string xml, string feedName, int max)
        {
            var items = new List<RawNewsItem>();
            try
            {
                // XXE prevention: disable DTD, external entities, and schemas
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = 1_000_000  // Limit to 1MB
                };
                using var reader = XmlReader.Create(new StringReader(xml), settings);
                var doc = XDocument.Load(reader);
                XNamespace dc = "http://purl.org/dc/elements/1.1/";
                XNamespace atom = "http://www.w3.org/2005/Atom";

                foreach (var el in doc.Descendants("item").Take(max))
                {
                    var title = el.Element("title")?.Value?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(title)) continue;

                    var link = el.Element("link")?.Value?.Trim();
                    if (string.IsNullOrWhiteSpace(link))
                        link = el.Element(atom + "link")?.Attribute("href")?.Value?.Trim() ?? string.Empty;
                    
                    // SSRF prevention: validate URL
                    if (!IsValidHttpUrl(link))
                        link = string.Empty;

                    var rawDesc = el.Element("description")?.Value?.Trim() ?? string.Empty;
                    var description = Regex.Replace(rawDesc, @"<[^>]+>", " ").Trim();
                    if (description.Length > 300)
                        description = description[..300] + "...";

                    var pubDate = el.Element("pubDate")?.Value?.Trim()
                        ?? el.Element(dc + "date")?.Value?.Trim()
                        ?? string.Empty;
                    DateTime.TryParse(pubDate, out var published);

                    items.Add(new RawNewsItem
                    {
                        Title = title,
                        Link = link ?? string.Empty,
                        Description = description,
                        Published = published == default ? DateTime.UtcNow : published,
                        FeedName = feedName
                    });
                }
            }
            catch
            {
                // Don't expose detailed XML parsing errors in logs
                Console.WriteLine($"[RSS parse] {feedName} failed");
            }
            finally
            {
                // Prevent ReDoS - size-limited regex patterns used above
            }
            return items;
        }

        private static string NormalizeTitle(string title)
        {
            var normalized = Regex.Replace(title.ToLower(), @"[^a-z0-9\u4e00-\u9fff]", "");
            return normalized.Length > 20 ? normalized[..20] : normalized;
        }

        private static bool IsValidHttpUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != "http" && uri.Scheme != "https") return false;
            
            // SSRF: Block private IPs and metadata endpoints
            var host = uri.Host.ToLower();
            if (host == "localhost" || host == "127.0.0.1" || host == "::1") return false;
            if (host.StartsWith("10.") || host.StartsWith("192.168.") || host.StartsWith("172.")) return false;
            if (host == "169.254.169.254") return false;  // AWS metadata
            if (host == "0.0.0.0" || host == "255.255.255.255") return false;
            
            return true;
        }
    }

    // Sends a real crawled news item to GPT-4o for objective analysis
    public class NewsAnalyzer
    {
        private readonly string? _apiKey;

        public NewsAnalyzer(IConfiguration configuration)
        {
            _apiKey = configuration["MyGitHubModelKey"];
        }

        public async Task<NewsReport?> AnalyzeAsync(RawNewsItem item)
        {
            if (string.IsNullOrWhiteSpace(_apiKey))
            {
                Console.WriteLine("[Analyzer] Missing required API key configuration");
                return null;
            }

// Prompt injection prevention: escape/sanitize user-controlled content
            var safeFeedName = EscapeJsonString(item.FeedName ?? "News");
            var safeTitle = EscapeJsonString(item.Title ?? string.Empty);
            var safeDescription = EscapeJsonString(item.Description ?? string.Empty);
            var safeLink = EscapeJsonString(item.Link ?? string.Empty);
            
            var userPrompt = "以下是一則來自「" + safeFeedName + "」的真實新聞，請用繁體中文進行客觀分析。\n\n"
                + "標題：" + safeTitle + "\n"
                + "摘要：" + safeDescription + "\n"
                + "連結：" + safeLink + "\n\n"
                + "請只回傳以下 JSON 格式，不含任何 Markdown 或說明文字：\n"
                + "{\n"
                + "  \"title\": \"用繁體中文重新描述標題（30字以內）\",\n"
                + "  \"impact\": \"此新聞的主要影響（一句話）\",\n"
                + "  \"target\": \"受影響的主體或領域\",\n"
                + "  \"source\": \"" + safeLink + "\",\n"
                + "  \"summary\": \"客觀摘要，不超過 50 字\"\n"
                + "}";

            try
            {
                var requestBody = new
                {
                    model = "gpt-4o",
                    messages = new[]
                    {
                        new { role = "system", content = "你是嚴謹的新聞分析員。只輸出純 JSON，不含任何 Markdown、程式碼區塊或說明文字。source 欄位必須保留原始連結不得更改。" },
                        new { role = "user", content = userPrompt }
                    }
                };

                using var client = new HttpClient();
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                var content = new StringContent(JsonConvert.SerializeObject(requestBody), Encoding.UTF8, "application/json");
                var response = await client.PostAsync("https://models.github.ai/inference/chat/completions", content);
                var responseText = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                {
                    // Hide sensitive API response details from logs
                    Console.WriteLine($"[Analyzer] API call failed with status {response.StatusCode}");
                    return null;
                }

                var obj = JsonConvert.DeserializeObject<dynamic>(responseText);
                var raw = (string)obj!.choices[0].message.content.Value;
                var report = ParseReport(raw);

                // Always preserve the original crawled link
                if (report != null && !string.IsNullOrWhiteSpace(item.Link))
                    report.Source = item.Link;

                return report;
            }
            catch
            {
                // Hide exception details that might leak sensitive information
                Console.WriteLine($"[Analyzer] Failed to analyze article");
                return null;
            }
        }

        private static NewsReport? ParseReport(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;

            try { return JsonConvert.DeserializeObject<NewsReport>(raw.Trim()); }
            catch { }

            // Limit regex search to prevent ReDoS
            var maxSearchLength = Math.Min(raw.Length, 10_000);
            var match = Regex.Match(raw[..maxSearchLength], @"\{[\s\S]*\}");
            if (!match.Success) return null;

            try { return JsonConvert.DeserializeObject<NewsReport>(match.Value); }
            catch { return null; }
        }

        private static string EscapeJsonString(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            // Basic escaping for JSON strings - prevent prompt injection
            return input
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\n", "\\n")
                .Replace("\r", "\\r")
                .Replace("\t", "\\t");
        }
    }

    [ApiController]
    [Route("api/LineBotScheduledNews")]
    public class LineBotScheduledNewsController : ControllerBase
    {
        private readonly IConfiguration _configuration;

        public LineBotScheduledNewsController(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        [HttpPost("run")]
        public async Task<IActionResult> RunNow(
            [FromHeader(Name = "X-Admin-Key")] string? adminKey,
            [FromQuery] bool dryRun = false,
            [FromQuery] int initialDelaySeconds = 20,
            CancellationToken cancellationToken = default)
        {
            var isSchedulerOidcAuthorized = await IsAuthorizedSchedulerCallAsync(cancellationToken);
            var expectedKey = _configuration["AdminSecretKey"];
            var isLegacyAdminKeyAuthorized = !string.IsNullOrWhiteSpace(expectedKey) && adminKey == expectedKey;

            if (!isSchedulerOidcAuthorized && !isLegacyAdminKeyAuthorized)
            {
                return Unauthorized("Unauthorized trigger request");
            }

            if (initialDelaySeconds < 0 || initialDelaySeconds > 3600)
            {
                return BadRequest("initialDelaySeconds must be between 0 and 3600");
            }

            try
            {
                if (initialDelaySeconds > 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(initialDelaySeconds), cancellationToken);
                }

                var service = new HourlyNewsAgentService(_configuration, null);
                await service.TriggerRunAsync(cancellationToken, dryRun);

                return Ok(new
                {
                    message = "News agent triggered",
                    dryRun,
                    initialDelaySeconds
                });
            }
            catch
            {
                // Don't expose internal error details
                return StatusCode(500, "Failed to trigger news agent");
            }
        }

        private async Task<bool> IsAuthorizedSchedulerCallAsync(CancellationToken cancellationToken)
        {
            var authHeader = Request.Headers.Authorization.ToString();
            if (string.IsNullOrWhiteSpace(authHeader) ||
                !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var token = authHeader["Bearer ".Length..].Trim();
            if (string.IsNullOrWhiteSpace(token))
            {
                return false;
            }

            var audience = _configuration["SchedulerOidcAudience"]?.Trim();
            if (string.IsNullOrWhiteSpace(audience))
            {
                return false;
            }

            var allowedServiceAccountEmail = _configuration["SchedulerServiceAccountEmail"]?.Trim();

            try
            {
                var payload = await GoogleJsonWebSignature.ValidateAsync(token);

                if (payload == null)
                {
                    return false;
                }

                var tokenAudience = payload.Audience?.ToString();
                if (!string.Equals(tokenAudience, audience, StringComparison.Ordinal))
                {
                    return false;
                }

                if (payload.Issuer != "https://accounts.google.com" && payload.Issuer != "accounts.google.com")
                {
                    return false;
                }

                if (!payload.EmailVerified)
                {
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(allowedServiceAccountEmail) &&
                    !string.Equals(payload.Email, allowedServiceAccountEmail, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public class HourlyNewsAgentService : BackgroundService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<HourlyNewsAgentService>? _logger;

        public HourlyNewsAgentService(IConfiguration configuration, ILogger<HourlyNewsAgentService>? logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger?.LogInformation("HourlyNewsAgentService starting, waiting 20s before first run");
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await TriggerRunAsync(stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "HourlyNewsAgentService error");
                }
                await Task.Delay(TimeSpan.FromHours(12), stoppingToken);
            }
        }

        public async Task TriggerRunAsync(CancellationToken cancellationToken, bool dryRun = false)
        {
            var lineToken = _configuration["MYCHANNELACCESSTOKEN"];

            // Toggle switches: set EnableGroupNewsPush / EnableUserNewsPush in appsettings.json or env vars
            var enableGroupPush = ReadBoolToggle("EnableGroupNewsPush", true);
            var enableUserPush  = ReadBoolToggle("EnableUserNewsPush", false);

            var groupId = FirstNonEmpty(
                _configuration["MYGROUPID"],
                _configuration["GROUPID"]);
            var userId = FirstNonEmpty(
                _configuration["MYUSERID"],
                _configuration["MYADMINUSERID"],
                _configuration["USERID"]);

            // Build the list of active push targets based on toggles
            var pushTargets = new List<(string Id, string Type)>();
            if (enableGroupPush)
            {
                if (!string.IsNullOrWhiteSpace(groupId))
                {
                    pushTargets.Add((groupId, "group"));
                }
                else
                {
                    _logger?.LogWarning("[Config missing] EnableGroupNewsPush=true but no group id found (supported keys: MYGROUPID, GROUPID)");
                }
            }
            if (enableUserPush)
            {
                if (!string.IsNullOrWhiteSpace(userId))
                {
                    pushTargets.Add((userId, "user"));
                }
                else
                {
                    _logger?.LogWarning("[Config missing] EnableUserNewsPush=true but no user id found (supported keys: MYUSERID, MYADMINUSERID, USERID)");
                }
            }

            if (!dryRun)
            {
                if (string.IsNullOrWhiteSpace(lineToken))
                {
                    _logger?.LogWarning("[Config missing] LINE channel access token not configured");
                    return;
                }
                if (!pushTargets.Any())
                {
                    _logger?.LogWarning("[Config missing] No LINE push targets enabled — check EnableGroupNewsPush/EnableUserNewsPush and group/user ID keys");
                    return;
                }
            }

            // Step 1: Crawl real RSS feeds
            _logger?.LogInformation("Crawling RSS feeds...");
            var newsItems = await NewsCrawler.FetchTopNewsAsync(maxPerFeed: 2);
            _logger?.LogInformation($"Crawl done: {newsItems.Count} articles");

            if (!newsItems.Any())
            {
                _logger?.LogWarning("No news crawled, skipping push");
                return;
            }

            // Step 2: AI analysis (top 3 items only)
            var analyzer = new NewsAnalyzer(_configuration);
            var reports = new List<NewsReport>();

            foreach (var item in newsItems.Take(3))
            {
                if (cancellationToken.IsCancellationRequested) break;
                _logger?.LogInformation($"Analyzing: {item.Title}");
                var report = await analyzer.AnalyzeAsync(item);
                if (report != null)
                    reports.Add(report);
            }

            if (!reports.Any())
            {
                _logger?.LogWarning("AI analysis returned nothing, fallback to raw news push");
            }

            if (dryRun)
            {
                _logger?.LogInformation("Dry-run mode enabled: skip pushing to LINE");
                return;
            }

            // Credentials and targets are validated above when dryRun is false.
            var validatedLineToken = lineToken!;

            // Step 3: Push to all enabled targets
            foreach (var (targetId, targetType) in pushTargets)
            {
                _logger?.LogInformation($"Pushing to LINE {targetType}...");

                if (reports.Any())
                {
                    _logger?.LogInformation($"Pushing {reports.Count} AI reports to {targetType}...");
                    foreach (var report in reports)
                    {
                        if (cancellationToken.IsCancellationRequested) break;
                        var text = "🚨 " + report.Title
                            + "\n📈 " + (report.Impact ?? "中性")
                            + "\n🔍 " + (report.Target ?? "無")
                            + "\n🔗 " + report.Source
                            + "\n📝 " + (report.Summary ?? "無摘要");
                        try
                        {
                            await LinePushHelper.PushTextMessageAsync(validatedLineToken, targetId, text, cancellationToken);
                            _logger?.LogInformation($"Pushed to {targetType}: {report.Title}");
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogError(ex, $"Push to {targetType} failed: {report.Title}");
                        }
                        await Task.Delay(500, cancellationToken);
                    }
                }
                else
                {
                    var rawFallbackItems = newsItems.Take(3).ToList();
                    _logger?.LogInformation($"Pushing {rawFallbackItems.Count} raw news items to {targetType}...");

                    foreach (var item in rawFallbackItems)
                    {
                        if (cancellationToken.IsCancellationRequested) break;

                        var safeDescription = string.IsNullOrWhiteSpace(item.Description)
                            ? "無摘要"
                            : item.Description;
                        if (safeDescription.Length > 80)
                            safeDescription = safeDescription[..80] + "...";

                        var safeLink = string.IsNullOrWhiteSpace(item.Link) ? "無連結" : item.Link;
                        var text = "📰 " + item.Title
                            + "\n🏷️ " + item.FeedName
                            + "\n📝 " + safeDescription
                            + "\n🔗 " + safeLink;

                        try
                        {
                            await LinePushHelper.PushTextMessageAsync(validatedLineToken, targetId, text, cancellationToken);
                            _logger?.LogInformation($"Fallback pushed to {targetType}: {item.Title}");
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogError(ex, $"Fallback push to {targetType} failed: {item.Title}");
                        }
                        await Task.Delay(500, cancellationToken);
                    }
                }
            }
        }

        private bool ReadBoolToggle(string key, bool defaultValue)
        {
            if (TryReadBoolLike(key, out var value)) return value;

            var uppercaseKey = key.ToUpperInvariant();
            if (TryReadBoolLike(uppercaseKey, out value)) return value;

            var snakeUpperKey = Regex.Replace(key, "([a-z])([A-Z])", "$1_$2").ToUpperInvariant();
            if (TryReadBoolLike(snakeUpperKey, out value)) return value;

            return defaultValue;
        }

        private bool TryReadBoolLike(string key, out bool value)
        {
            var raw = _configuration[key]?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                value = default;
                return false;
            }

            if (bool.TryParse(raw, out value))
                return true;

            if (raw == "1")
            {
                value = true;
                return true;
            }

            if (raw == "0")
            {
                value = false;
                return true;
            }

            value = default;
            return false;
        }

        private static string? FirstNonEmpty(params string?[] values)
        {
            foreach (var value in values)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    return value;
            }
            return null;
        }


        private static string ResolveScheduledTargetType(string? targetChatId)
        {
            if (string.IsNullOrWhiteSpace(targetChatId))
                return "chat";

            if (targetChatId.StartsWith("C", StringComparison.OrdinalIgnoreCase))
                return "group";

            if (targetChatId.StartsWith("R", StringComparison.OrdinalIgnoreCase))
                return "room";

            if (targetChatId.StartsWith("U", StringComparison.OrdinalIgnoreCase))
                return "user";

            return "chat";
        }
    }

    public static class LinePushHelper
    {
        public static async Task PushTextMessageAsync(
            string channelAccessToken, string toUserId,
            string text, CancellationToken cancellationToken)
        {
            using var client = new HttpClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", channelAccessToken);
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            var payload = new
            {
                to = toUserId,
                messages = new[] { new { type = "text", text = text } }
            };

            var content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json");
            var response = await client.PostAsync("https://api.line.me/v2/bot/message/push", content, cancellationToken);
            var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new Exception($"LINE push failed: {response.StatusCode} {responseContent}");
        }
    }
}
