# testlineaiagent

LINE Bot AI Agent — ASP.NET Core (.NET 10) 應用程式，整合多種 AI 服務，並支援定時推播新聞至 LINE 群組或個人。

---

## 功能概覽

| Controller | 功能 |
|---|---|
| `LineWebHookController` | LINE Webhook 基本處理 |
| `LineBotOpenAIWebHookController` | OpenAI 對話機器人 |
| `LineBotChatGPTWebHookController` | ChatGPT 對話機器人 |
| `LineTranslatorWebHookController` | 翻譯功能 |
| `LineComputerVisionWebHookController` | 電腦視覺（圖片分析）|
| `LineLUISWebHookController` | LUIS 意圖辨識 |
| `LineQnAWebHookController` | QnA 問答服務 |
| `LineBotScheduledNewsController` | **定時 AI 新聞推播**（見下方說明）|
| `Dify2LineBotWebHookController` | Dify AI 整合 |
| `LineSourceInfoController` | LINE 用戶/群組 ID 查詢 |

---

## 定時 AI 新聞推播

`LineBotScheduledNewsController` 會自動爬取新聞來源、透過 GPT-4o 進行繁體中文分析，並定時推播至 LINE。

### 流程

```
RSS 爬取 (BBC / NYT / 中央社)
    ↓
GPT-4o AI 分析 (標題 / 影響 / 對象 / 摘要)
    ↓
LINE Push API → 群組 / 個人（依開關設定）
```

### 推播目標開關

透過 `appsettings.json` 或環境變數控制推播目標：

| 設定鍵 | 預設值 | 說明 |
|---|---|---|
| `EnableGroupNewsPush` | `true` | 推送至 `MYGROUPID` 設定的群組 |
| `EnableUserNewsPush` | `false` | 推送至 `MYUSERID` 設定的個人 |

兩個開關可同時啟用，新聞會分別推送給群組和個人。

### 手動觸發 API

```
POST /api/LineBotScheduledNews/run
```

**Header：**
```
X-Admin-Key: <AdminSecretKey>
```
或使用 Google Cloud Scheduler OIDC Bearer Token。

**Query 參數：**

| 參數 | 預設 | 說明 |
|---|---|---|
| `dryRun` | `false` | `true` 時只跑爬蟲與分析，不實際推送 |
| `initialDelaySeconds` | `20` | 執行前等待秒數（0–3600）|

---

## 設定說明

### 必要設定（Secret Manager 或環境變數）

| 設定鍵 | 說明 |
|---|---|
| `MYCHANNELACCESSTOKEN` | LINE Channel Access Token |
| `MYCHANNELSECRET` | LINE Channel Secret |
| `MyGitHubModelKey` | GitHub Models / Azure OpenAI API Key |
| `MYGROUPID` | 推播目標 LINE 群組 ID（`C` 開頭）|
| `MYUSERID` | 推播目標 LINE 用戶 ID（`U` 開頭）|
| `AdminSecretKey` | 手動觸發 API 的驗證金鑰 |

### 選用設定

| 設定鍵 | 說明 |
|---|---|
| `SchedulerOidcAudience` | Cloud Scheduler OIDC 驗證 Audience（服務網址）|
| `SchedulerServiceAccountEmail` | 允許的 Scheduler Service Account Email |
| `EnableNewsBackgroundService` | `false`（建議）時關閉背景排程，改由外部排程觸發 API |
| `EnableGroupNewsPush` | 群組推播開關 |
| `EnableUserNewsPush` | 個人推播開關 |

---

## 本地開發

```bash
dotnet restore
dotnet run
```

設定放在 `appsettings.Development.json`（不進版本控制）：

```json
{
  "MYCHANNELACCESSTOKEN": "your-token",
  "MYCHANNELSECRET": "your-secret",
  "MyGitHubModelKey": "your-api-key",
  "MYGROUPID": "C...",
  "MYUSERID": "U...",
  "AdminSecretKey": "your-admin-key",
  "EnableGroupNewsPush": true,
  "EnableUserNewsPush": false
}
```

---

## 部署至 Google Cloud Run

```bash
chmod +x deploy.sh
./deploy.sh
```

`deploy.sh` 會自動執行：
1. 啟用必要 GCP API
2. 建立 Cloud Run Service Account 並授權讀取 Secret Manager
3. 建立 Artifact Registry
4. Cloud Build 建置並推送映像
5. 部署 Cloud Run（`EnableNewsBackgroundService=false`，改用外部排程觸發）
6. 設定 OIDC Audience
7. 建立 Cloud Scheduler（每 12 小時呼叫 `/api/LineBotScheduledNews/run`）

### 調整推播目標（Cloud Run 部署後）

```bash
# 只推送到群組
gcloud run services update testlineaiagent --region us-west1 \
  --update-env-vars EnableGroupNewsPush=true,EnableUserNewsPush=false

# 只推送到個人
gcloud run services update testlineaiagent --region us-west1 \
  --update-env-vars EnableGroupNewsPush=false,EnableUserNewsPush=true

# 同時推送到群組和個人
gcloud run services update testlineaiagent --region us-west1 \
  --update-env-vars EnableGroupNewsPush=true,EnableUserNewsPush=true
```

---

## 技術棧

- **Runtime**: .NET 10 / ASP.NET Core
- **AI**: GitHub Models / Azure OpenAI (GPT-4o)
- **推播**: LINE Messaging API (Push Message)
- **部署**: Google Cloud Run + Cloud Scheduler + Secret Manager
- **認證**: Google OIDC (Cloud Scheduler) + Admin Key
