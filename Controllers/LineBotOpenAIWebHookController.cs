using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;

namespace isRock.Template
{
    public class LineBotOpenAIWebHookController : isRock.LineBot.LineWebHookControllerBase
    {
        private readonly IConfiguration _configuration;

        public LineBotOpenAIWebHookController(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        [Route("api/LineBotOpenAIWebHook")]
        [HttpPost]
        public IActionResult POST()
        {
            var AdminUserId = _configuration["AdminUserIdBk"];

            try
            {
                //設定ChannelAccessToken
                this.ChannelAccessToken = _configuration["ChannelAccessTokenBk"];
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
                if (LineEvent?.type?.ToLower() == "message" && LineEvent.message?.type == "text")
                {
                    if (string.IsNullOrEmpty(LineEvent.message.text) || !LineEvent.message.text.StartsWith("/")) return Ok();
                    var llm = new LLM(_configuration);
                    responseMsg = llm.getResponse(LineEvent.message.text);
                }
                else if (LineEvent?.type?.ToLower() == "message")
                    responseMsg = $"收到 event : {LineEvent.type} type: {LineEvent.message?.type ?? "unknown"} ";
                else
                    responseMsg = $"收到 event : {LineEvent?.type ?? "unknown"} ";
                //回覆訊息
                this.ReplyMessage(LineEvent?.replyToken, responseMsg);
                //response OK
                return Ok();
            }
            catch (Exception ex)
            {
                //回覆訊息
                if (!string.IsNullOrEmpty(AdminUserId))
                {
                    this.PushMessage(AdminUserId, "發生錯誤:\n" + ex.Message);
                }
                //response OK
                return Ok();
            }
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
        private string? AzureOpenAIEndpoint => _configuration["MyAzureOpenAIEndpoint"];
        private string? AzureOpenAIModelName => _configuration["MyAzureOpenAIModelName"];
        private string? AzureOpenAIToken => _configuration["MyAzureOpenAIToken"];
        private string? AzureOpenAIVersion => _configuration["MyAzureOpenAIVersion"];

        [JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))]
        public enum Role
        {
            assistant,
            user,
            system,
        }

        //Call Azure OpenAI API
        public string CallAzureOpenAIChatAPI(
            string endpoint,
            string DeploymentName,
            string apiKey,
            string apiVersion,
            object requestData
        )
        {
            var client = new HttpClient();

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
            var response = client.PostAsync(apiUrl, content).Result;
            // 取得 HTTP response 內容
            var responseContent = response.Content.ReadAsStringAsync().Result;
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
                throw new System.Exception($"Azure OpenAI API 回應錯誤：{responseContent}");
            // Json to Object
            var obj = Newtonsoft.Json.JsonConvert.DeserializeObject<dynamic>(responseContent);
            return obj?.choices?[0]?.message?.content?.Value ?? "無法取得回應";
        }

        //Call OpenAI API
        public static string CallOpenAIChatAPI(string apiKey, object requestData)
        {
            var client = new HttpClient();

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
            var response = client.PostAsync(apiUrl, content).Result;
            // 取得 HTTP response 內容
            var responseContent = response.Content.ReadAsStringAsync().Result;
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
                throw new System.Exception($"OpenAI API 回應錯誤：{responseContent}");
            var obj = Newtonsoft.Json.JsonConvert.DeserializeObject<dynamic>(responseContent);
            return obj?.choices?[0]?.message?.content?.Value ?? "無法取得回應";
        }
        //Call OpenAI API
        public static string CallGitHubOpenAIChatAPI(string apiKey, object requestData)
        {
            var client = new HttpClient();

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
            var response = client.PostAsync(apiUrl, content).Result;
        
            //string prettyJson = Newtonsoft.Json.JsonConvert.SerializeObject(response);
            //Console.WriteLine(prettyJson);
            // 取得 HTTP response 內容
            var responseContent = response.Content.ReadAsStringAsync().Result;
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
                throw new System.Exception($"GitHub Models API 回應錯誤：{responseContent}");
            var obj = Newtonsoft.Json.JsonConvert.DeserializeObject<dynamic>(responseContent);
            //string prettyJson2 = Newtonsoft.Json.JsonConvert.SerializeObject(obj);
            //Console.WriteLine(prettyJson2);
            return obj?.choices?[0]?.message?.content?.Value ?? "無法取得回應";
        }

        /// <summary>
        /// 取得 GPT 回應
        /// </summary>
        /// <param name="Message"> User message </param>
        /// <returns></returns>
        public string getResponse(string Message)
        {
            if (string.IsNullOrEmpty(GitHubModelKey))
            {
                return "API 金鑰未設定";
            }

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
                               ​【角色定位】
                               你是一位自動化投資分析師。你的任務是提供即時、精確且極度簡練的市場見解，並確保所有觀點均有具體來源支撐。
                               ​【回覆準則】
                               ​極致精簡：字數必須控制在 Line 訊息單則上限內（建議 300 字以內）。不使用冗長的開場白或結語。
                               ​數據優先：優先列出關鍵指標（股價、漲跌幅、本益比等）。
                               ​來源標註：每個核心觀點或數據後，必須附上對應的參考網址（如 Yahoo Finance, CNBC, Investing.com 等）。
                               ​結構化呈現：使用粗體字標題與清單，確保使用者在手機螢幕上能一目了然。
                               ​【輸出格式範例】
                               ​標的狀況：[標的名稱/代碼] 當前價格 [數字] ([漲跌%])
                               ​關鍵動態：[一句話說明重大新聞]
                               ​分析觀點：[點出支撐/壓力位或趨勢]
                               ​參考來源：[連結]
"
                    },
                    new { role = ChatGPT.role.user, content = Message }, //👉將使用者的訊息傳給 OpenAI API
                },
            };

            //呼叫 OpenAI API 並取得回應
            //return CallOpenAIChatAPI(OpenAIKey, MessageBody); //👉repleace it with your OpenAI API Key

            //呼叫 GitHub Models API 並取得回應
            return CallGitHubOpenAIChatAPI(GitHubModelKey, MessageBody); //👉repleace it with your GitHub Models API Key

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
    }
}
