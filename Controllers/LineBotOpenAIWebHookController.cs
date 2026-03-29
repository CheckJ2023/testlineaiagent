using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;

namespace isRock.Template
{
    public class LineBotOpenAIWebHookController : isRock.LineBot.LineWebHookControllerBase
    {
        private readonly IConfiguration _configuration;
        private readonly IMemoryCache _memoryCache;

        // 全服務每天可呼叫 AI 的最大次數（不分用戶）
        private const int DailyApiCallLimit = 100;

        public LineBotOpenAIWebHookController(IConfiguration configuration, IMemoryCache memoryCache)
        {
            _configuration = configuration;
            _memoryCache = memoryCache;
        }
        
        [Route("api/LineBotOpenAIWebHook")]
        [HttpPost]
        public async Task<IActionResult> POST()
        {
            var AdminUserId = _configuration["MYADMINUSERID"];

            try
            {
                //設定ChannelAccessToken
                this.ChannelAccessToken = _configuration["MYCHANNELACCESSTOKEN"];

                var rawBody = await ReadRawBodyAsync();
                if (!IsValidLineSignature(rawBody))
                    return Ok();

                //配合Line Verify
                if (
                    ReceivedMessage?.events?.Count() <= 0
                    || ReceivedMessage?.events?.FirstOrDefault()?.replyToken
                        == "00000000000000000000000000000000"
                )
                    return Ok();
                //取得Line Event
                var LineEvent = this.ReceivedMessage?.events.FirstOrDefault();
                var responseMsg = "";
                
                //準備回覆訊息
                if (LineEvent?.type.ToLower() == "message" && LineEvent.message.type == "text")
                {
                    if(!LineEvent.message.text.StartsWith("/")) return Ok();

                    // ── 全服務每日上限：不分用戶最多 100 次 API 呼叫 ──
                    var dailyCounterKey = $"daily:global:{GetTaipeiDateKey()}";
                    var dailyCount = _memoryCache.Get<int?>(dailyCounterKey) ?? 0;
                    if (dailyCount >= DailyApiCallLimit)
                    {
                        return Ok();
                    }

                    _memoryCache.Set(dailyCounterKey, dailyCount + 1);
                    // ──────────────────────────────────────────

                    var llm = new LLM(_configuration);
                    responseMsg = await llm.GetResponseAsync(LineEvent.message.text);
                }
                else if (LineEvent?.type.ToLower() == "message")
                    responseMsg = $"收到 event : {LineEvent.type} type: {LineEvent.message.type} ";
                else
                    responseMsg = $"收到 event : {LineEvent?.type} ";
                //回覆訊息
                this.ReplyMessage(LineEvent?.replyToken, responseMsg);
                //response OK
                return Ok();
            }
            catch (Exception)
            {
                //回覆訊息
                this.PushMessage(AdminUserId, "發生錯誤，請查看 Cloud Run logs。");
                //response OK
                return Ok();
            }
        }

        private static string GetTaipeiDateKey()
        {
            var taipeiNow = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
            return taipeiNow.ToString("yyyyMMdd");
        }

        private async Task<string> ReadRawBodyAsync()
        {
            Request.EnableBuffering();
            Request.Body.Position = 0;

            using var reader = new System.IO.StreamReader(Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
            var body = await reader.ReadToEndAsync();
            Request.Body.Position = 0;
            return body;
        }

        private bool IsValidLineSignature(string rawBody)
        {
            if (!Request.Headers.TryGetValue("X-Line-Signature", out var signatureHeader))
                return false;

            var channelSecret = _configuration["MYCHANNELSECRET"];
            if (string.IsNullOrWhiteSpace(channelSecret))
                return false;

            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(channelSecret));
            var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(rawBody ?? string.Empty));
            var expectedSignature = Convert.ToBase64String(hash);

            var expectedBytes = Encoding.UTF8.GetBytes(expectedSignature);
            var incomingBytes = Encoding.UTF8.GetBytes(signatureHeader.ToString());
            if (expectedBytes.Length != incomingBytes.Length)
                return false;

            return CryptographicOperations.FixedTimeEquals(expectedBytes, incomingBytes);
        }
    }

    public class LLM
    {
        private readonly IConfiguration _configuration;

        public LLM(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        private string? OpenAIKey => _configuration["MyOpenAIKey"];
        private string? GitHubModelKey => _configuration["MyGitHubModelKey"];
        private string? AzureOpenAIEndpoint => _configuration["AzureOpenAIEndpoint"];
        private string? AzureOpenAIModelName => _configuration["AzureOpenAIModelName"];
        private string? AzureOpenAIToken => _configuration["AzureOpenAIToken"];
        private string? AzureOpenAIVersion => _configuration["AzureOpenAIVersion"];

        [JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))]
        public enum Role
        {
            assistant,
            user,
            system,
        }

        //Call Azure OpenAI API
        public async Task<string> CallAzureOpenAIChatAPIAsync(
            string endpoint,
            string DeploymentName,
            string apiKey,
            string apiVersion,
            object requestData
        )
        {
            using var client = new HttpClient();

            // 設定 API 網址
            var apiUrl =
                $"{endpoint}/openai/deployments/{DeploymentName}/chat/completions?api-version={apiVersion}";

            // 設定 HTTP request headers
            client.DefaultRequestHeaders.Add("api-key", apiKey); //👉Azure OpenAI key
            client.DefaultRequestHeaders.Accept.Add(
                new MediaTypeWithQualityHeaderValue("application/json")
            ); //ACCEPT header
            // 將 requestData 物件序列化成 JSON 字串
            string jsonRequestData = Newtonsoft.Json.JsonConvert.SerializeObject(requestData);
            // 建立 HTTP request 內容
            var content = new StringContent(jsonRequestData, Encoding.UTF8, "application/json");
            // 傳送 HTTP POST request
            var response = await client.PostAsync(apiUrl, content);
            // 取得 HTTP response 內容
            var responseContent = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
                throw new System.Exception($"Azure OpenAI API 回應錯誤：{responseContent}");
            // Json to Object
            var obj = Newtonsoft.Json.JsonConvert.DeserializeObject<dynamic>(responseContent);
            return obj.choices[0].message.content.Value;
        }

        //Call OpenAI API
        public static async Task<string> CallOpenAIChatAPIAsync(string apiKey, object requestData)
        {
            using var client = new HttpClient();

            // 設定 API 網址
            var apiUrl = $"https://api.openai.com/v1/chat/completions";

            // 設定 HTTP request headers
            client.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}"); //👉OpenAI key
            client.DefaultRequestHeaders.Accept.Add(
                new MediaTypeWithQualityHeaderValue("application/json")
            ); //ACCEPT header
            // 將 requestData 物件序列化成 JSON 字串
            string jsonRequestData = Newtonsoft.Json.JsonConvert.SerializeObject(requestData);
            // 建立 HTTP request 內容
            var content = new StringContent(jsonRequestData, Encoding.UTF8, "application/json");
            // 傳送 HTTP POST request
            var response = await client.PostAsync(apiUrl, content);
            // 取得 HTTP response 內容
            var responseContent = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
                throw new System.Exception($"OpenAI API 回應錯誤：{responseContent}");
            var obj = Newtonsoft.Json.JsonConvert.DeserializeObject<dynamic>(responseContent);
            return obj.choices[0].message.content.Value;
        }
        //Call OpenAI API
        public static async Task<string> CallGitHubOpenAIChatAPIAsync(string apiKey, object requestData)
        {
            using var client = new HttpClient();

            // 設定 API 網址
            var apiUrl = $"https://models.github.ai/inference/chat/completions";

            // 設定 HTTP request headers
            client.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}"); //👉GitHub Models key
            client.DefaultRequestHeaders.Accept.Add(
                new MediaTypeWithQualityHeaderValue("application/json")
            ); //ACCEPT header
            // 將 requestData 物件序列化成 JSON 字串
            string jsonRequestData = Newtonsoft.Json.JsonConvert.SerializeObject(requestData);
            // 建立 HTTP request 內容
            var content = new StringContent(jsonRequestData, Encoding.UTF8, "application/json");
            // 傳送 HTTP POST request
            var response = await client.PostAsync(apiUrl, content);
        
            //string prettyJson = Newtonsoft.Json.JsonConvert.SerializeObject(response);
            //Console.WriteLine(prettyJson);
            // 取得 HTTP response 內容
            var responseContent = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
                throw new System.Exception($"GitHub Models API 回應錯誤：{responseContent}");
            var obj = Newtonsoft.Json.JsonConvert.DeserializeObject<dynamic>(responseContent);
            //string prettyJson2 = Newtonsoft.Json.JsonConvert.SerializeObject(obj);
            //Console.WriteLine(prettyJson2);
            return obj.choices[0].message.content.Value;
        }

        /// <summary>
        /// 取得 GPT 回應
        /// </summary>
        /// <param name="Message"> User message </param>
        /// <returns></returns>
        public async Task<string> GetResponseAsync(string Message)
        {
            //建立要傳給 OpenAI API 的訊息內容
            var MessageBody = new
            {
                model = "gpt-4o", //👉repleace it with your Azure OpenAI Model Deploy Name or OpenAI Model Name
                messages = new[]
                {
                    //👉You can set the system role to guide the behavior of the assistant.
                    new
                    {
                        role = ChatGPT.role.system,
                        content = @"
                               【角色定位】
                               你是一位嚴謹的新聞分析員。客觀回報過去 24 小時內的真實事件，禁止憑空捏造。你的目標是提供準確、具備實體連結且極簡的新聞回報。
                               【回覆準則】
                               連結有效性：絕對禁止捏造或虛構網址。提供的連結必須是你實際搜尋到的原始新聞網址，且必須確保該連結在回覆時是可直接訪問的（HTTP 200 狀態）。如果無法找到有效連結，請明確說明「無有效連結」。
                               影響分析：直接點出主要影響，不贅述新聞細節。
                               Line Bot 適配：嚴格控管字數，單則訊息包含連結不得超過 250 字。
                               【輸出格式】
                               🚨 重大新聞：[新聞標題簡述]
                               📈 影響分析：[一句話解釋原因]
                               🔍 關注主題：[主要受影響主題]
                               🔗 來源連結：[請貼上對應真實的URL]                               
"
                    },
                    new { role = ChatGPT.role.user, content = Message }, //👉將使用者的訊息傳給 OpenAI API
                },
            };

            //呼叫 OpenAI API 並取得回應
            //return CallOpenAIChatAPI(OpenAIKey, MessageBody); //👉repleace it with your OpenAI API Key

            //呼叫 GitHub Models API 並取得回應
            if (string.IsNullOrWhiteSpace(GitHubModelKey))
                throw new Exception("GitHub model key is missing.");

            var response = await CallGitHubOpenAIChatAPIAsync(GitHubModelKey, MessageBody); //👉repleace it with your GitHub Models API Key

            // 執行驗證邏輯（優先使用有效連結；若都無效仍回報內容）
            try
            {
                var urlMatches = System.Text.RegularExpressions.Regex.Matches(response, @"https?://[^\s\n]+")
                    .Select(m => m.Value.TrimEnd('。', '，', '、', '；', '：', '）', '】', ')', ',', '.', ';', ':'))
                    .Distinct()
                    .ToList();

                if (urlMatches.Any())
                {
                    var responseTitle = ExtractHeadline(response);
                    string? validLink = null;

                    foreach (var candidate in urlMatches)
                    {
                        if (!await ValidateLinkSync(candidate))
                            continue;

                        if (!await ValidateRelevanceSync(candidate, responseTitle))
                            continue;

                        validLink = candidate;
                        break;
                    }

                    if (!string.IsNullOrEmpty(validLink))
                    {
                        var realTitle = await GetPageTitleSync(validLink);
                        if (!string.IsNullOrEmpty(realTitle))
                        {
                            response = System.Text.RegularExpressions.Regex.Replace(response,
                                @"🚨\s*重大新聞：[^\n]*",
                                $"🚨 重大新聞：{realTitle}");
                        }

                        response = UpsertSourceLine(response, validLink);
                    }
                    else
                    {
                        // 所有連結都無效時仍回報內容，避免整則無回覆
                        response = UpsertSourceLine(response, "無有效連結（內容可參考，請稍後重試）");
                    }
                }
                else
                {
                    response = UpsertSourceLine(response, "無有效連結（內容可參考，請稍後重試）");
                }
            }
            catch
            {
                // 驗證失敗時直接返回原始回應
            }

            return response;

            //呼叫 Azure OpenAI API 並取得回應
            //return CallAzureOpenAIChatAPI(
            //    AzureOpenAIEndpoint,
            //    AzureOpenAIModelName,
            //    AzureOpenAIToken,
            //    AzureOpenAIVersion,
            //    //ref: https://learn.microsoft.com/en-us/azure/cognitive-services/openai/reference#chat-completions
            //    MessageBody
            //);
        }

        private static string ExtractHeadline(string response)
        {
            var match = System.Text.RegularExpressions.Regex.Match(response, @"🚨\s*重大新聞：([^\n]+)");
            if (match.Success)
                return match.Groups[1].Value.Trim();

            var firstLine = response.Split('\n').FirstOrDefault();
            return string.IsNullOrWhiteSpace(firstLine) ? string.Empty : firstLine.Trim();
        }

        private static string UpsertSourceLine(string response, string sourceValue)
        {
            var sourceLine = $"🔗 來源連結：{sourceValue}";
            if (System.Text.RegularExpressions.Regex.IsMatch(response, @"🔗\s*來源連結：[^\n]*"))
            {
                return System.Text.RegularExpressions.Regex.Replace(response, @"🔗\s*來源連結：[^\n]*", sourceLine);
            }

            return response.TrimEnd() + "\n" + sourceLine;
        }

        private static List<string> BuildTermsFromTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title))
                return new List<string>();

            return System.Text.RegularExpressions.Regex.Matches(title.ToLower(), @"[a-z0-9]{3,}|[\u4e00-\u9fff]{2,}")
                .Select(m => m.Value)
                .Where(t => !new[] { "重大", "新聞", "breaking", "news", "the", "and", "for", "with", "this", "that" }.Contains(t))
                .Distinct()
                .Take(8)
                .ToList();
        }

        private static async Task<bool> ValidateLinkSync(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || (!url.StartsWith("http://") && !url.StartsWith("https://")))
                return false;

            try
            {
                using var client = new HttpClient();
                client.Timeout = TimeSpan.FromSeconds(10);
                var response = await client.GetAsync(url);
                return response.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }

        private static async Task<bool> ValidateRelevanceSync(string url, string title)
        {
            try
            {
                var titleTerms = BuildTermsFromTitle(title);
                if (!titleTerms.Any())
                    return true;

                using var client = new HttpClient();
                client.Timeout = TimeSpan.FromSeconds(10);
                var html = await client.GetStringAsync(url);
                var pageTitleMatch = System.Text.RegularExpressions.Regex.Match(
                    html,
                    @"<title[^>]*>(.*?)</title>",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline
                );
                var pageTitle = pageTitleMatch.Success ? pageTitleMatch.Groups[1].Value.Trim().ToLower() : string.Empty;

                var text = System.Text.RegularExpressions.Regex.Replace(html, @"<[^>]+>", "").ToLower();
                var combined = (pageTitle + " " + text).Trim();
                if (combined.Length < 80)
                    return true;

                var hitCount = titleTerms.Count(term => combined.Contains(term));
                if (hitCount >= 1)
                    return true;

                // 文字抽取失敗或站點動態渲染時，退而用標題重疊判定，避免過嚴誤殺
                return HasTitleOverlap(title, pageTitle);
            }
            catch
            {
                // 抓取失敗不直接判為不相關，避免動態站點造成誤判
                return true;
            }
        }

        private static bool HasTitleOverlap(string sourceTitle, string pageTitle)
        {
            if (string.IsNullOrWhiteSpace(sourceTitle) || string.IsNullOrWhiteSpace(pageTitle))
                return false;

            var sourceTerms = BuildTermsFromTitle(sourceTitle);
            if (!sourceTerms.Any())
                return false;

            var overlap = sourceTerms.Count(t => pageTitle.Contains(t));
            return overlap >= 1;
        }

        private static async Task<string?> GetPageTitleSync(string url)
        {
            try
            {
                using var client = new HttpClient();
                client.Timeout = TimeSpan.FromSeconds(10);
                var html = await client.GetStringAsync(url);
                var titleMatch = System.Text.RegularExpressions.Regex.Match(html, @"<title[^>]*>(.*?)</title>", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
                return titleMatch.Success ? titleMatch.Groups[1].Value.Trim() : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
