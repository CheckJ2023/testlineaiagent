using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace isRock.Template
{
    public class LineWebHookController : isRock.LineBot.LineWebHookControllerBase
    {
        // 成本優化：只對這些類型的訊息回應，其他忽略 (join/leave/follow/unfollow 免費不回)
        private static readonly string[] ReplyableEventTypes = { "message", "postback" };
        private static readonly string[] ReplyableMessageTypes = { "text", "sticker" };

        // DISABLED: This controller is not in use
        [Route("_disabled/api/LineBotWebHook")]
        [HttpPost]
        public IActionResult POST()
        {
            var endpointEnabled = false;
            if (!endpointEnabled)
                return NotFound();

            var AdminUserId = "___Repleace_it_with_your_Admin_User_ID___";

            try
            {
                //設定ChannelAccessToken
                this.ChannelAccessToken = "___Repleace_it_with_your_Channel_Access_Token___";
                //配合Line Verify
                if (ReceivedMessage.events == null || ReceivedMessage.events.Count() <= 0 ||
                    ReceivedMessage.events.FirstOrDefault().replyToken == "00000000000000000000000000000000") return Ok();
                //取得Line Event
                var LineEvent = this.ReceivedMessage.events.FirstOrDefault();

                // 【成本優化1】 忽略不需要回應的事件 (follow, unfollow, join, leave 等)
                // 這些事件不回應也不會計費
                if (!ReplyableEventTypes.Contains(LineEvent.type.ToLower()))
                {
                    return Ok();  // 快速返回，0 成本
                }

                var responseMsg = "";

                // 【成本優化2】 只對文字消息回應，其他類型快速返回
                if (LineEvent.type.ToLower() == "message")
                {
                    if (LineEvent.message.type == "text")
                    {
                        responseMsg = $"你說了: {LineEvent.message.text}";
                    }
                    else if (LineEvent.message.type == "sticker")
                    {
                        responseMsg = "收到貼圖！";
                    }
                    else
                    {
                        // 圖片、影片等不回應（避免無意義回覆）
                        return Ok();
                    }
                }
                else if (LineEvent.type.ToLower() == "postback")
                {
                    responseMsg = "收到互動事件";
                }
                else
                {
                    // 未預期的類型直接返回，不回應
                    return Ok();
                }

                // 【成本優化3】 回覆訊息（這裡才會計費）
                this.ReplyMessage(LineEvent.replyToken, responseMsg);
                //response OK
                return Ok();
            }
            catch (Exception ex)
            {
                //回覆訊息
                this.PushMessage(AdminUserId, "發生錯誤:\n" + ex.Message);
                //response OK
                return Ok();
            }
        }
    }
}