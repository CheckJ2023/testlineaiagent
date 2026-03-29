using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.Net.Http;
using System.Web;
using Microsoft.Extensions.Configuration;

namespace isRock.Template
{
    public class LineComputerVisionWebHookController : isRock.LineBot.LineWebHookControllerBase
    {
        private readonly IConfiguration _configuration;

        public LineComputerVisionWebHookController(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        // DISABLED: This controller is not in use
        [Route("_disabled/api/ComputerVision")]
        [HttpPost]
        public IActionResult POST()
        {
            var endpointEnabled = false;
            if (!endpointEnabled)
                return NotFound();

            var AdminUserId = _configuration["AdminUserId"];
            var ChannelAccessToken = _configuration["ChannelAccessToken"];

            try
            {
                //驗證必要的配置
                if (string.IsNullOrEmpty(ChannelAccessToken))
                {
                    throw new Exception("ChannelAccessToken 未設定");
                }
                
                //設定ChannelAccessToken
                this.ChannelAccessToken = ChannelAccessToken;
                //配合Line Verify
                if (ReceivedMessage?.events == null || ReceivedMessage.events.Count() <= 0 ||
                    ReceivedMessage.events.FirstOrDefault()?.replyToken == "00000000000000000000000000000000") return Ok();
                //取得Line Event
                var LineEvent = this.ReceivedMessage?.events.FirstOrDefault();
                var responseMsg = "";
                //準備回覆訊息
                if (LineEvent?.type?.ToLower() == "message" && LineEvent.message?.type == "image")
                {
                    var Bytes = this.GetUserUploadedContent(LineEvent.message.id);
                    var ret = MakeRequest(Bytes);
                    responseMsg = $"captions : {ret?.description?.captions?[0]?.text ?? "無法取得描述"} \n JSON: {ret}";
                }
                else if (LineEvent?.type?.ToLower() == "message")
                    responseMsg = $"收到 event : {LineEvent.type} type: {LineEvent.message?.type ?? "unknown"} ";
                else
                    responseMsg = $"收到 event : {LineEvent?.type ?? "unknown"} ";
                //回覆訊息
                if (!string.IsNullOrEmpty(LineEvent?.replyToken))
                {
                    this.ReplyMessage(LineEvent.replyToken, responseMsg);
                }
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

        dynamic MakeRequest(byte[] byteData)
        {
            var key = _configuration["ComputerVisionKey"];
            var endpoint = _configuration["ComputerVisionEndpoint"];

            if (string.IsNullOrEmpty(key))
                throw new Exception("ComputerVisionKey 未設定");
            if (string.IsNullOrEmpty(endpoint))
                throw new Exception("ComputerVisionEndpoint 未設定");
            if (byteData == null || byteData.Length == 0)
                throw new ArgumentException("byteData 不能為空", nameof(byteData));

            HttpClient client = new HttpClient();
            string uriBase = endpoint + "vision/v2.1/analyze";

            // Request headers.
            client.DefaultRequestHeaders.Add(
                "Ocp-Apim-Subscription-Key", key);

            string requestParameters =
                "visualFeatures=Description";

            // Assemble the URI for the REST API method.
            string uri = uriBase + "?" + requestParameters;

            HttpResponseMessage response;

            // Add the byte array as an octet stream to the request body.
            using (ByteArrayContent content = new ByteArrayContent(byteData))
            {
                // This example uses the "application/octet-stream" content type.
                // The other content types you can use are "application/json"
                // and "multipart/form-data".
                content.Headers.ContentType =
                    new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");

                // Asynchronously call the REST API method.
                response = client.PostAsync(uri, content).Result;
            }

            // Asynchronously get the JSON response.
            string JSON = response.Content.ReadAsStringAsync().Result;

            var result = Newtonsoft.Json.JsonConvert.DeserializeObject<dynamic>(JSON);
            return result ?? throw new Exception("無法解析API回應");
        }
    }
}