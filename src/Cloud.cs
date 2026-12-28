using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace BrowserExtBackup
{
    public class CloudException : Exception
    {
        public CloudException(string message) : base(message) { }
    }

    public class CloudConfig
    {
        public string ClientId { get; set; }
        public string ClientSecret { get; set; }
        public string RefreshToken { get; set; }
        public string AccessToken { get; set; }
        public long ExpiresAtUnix { get; set; }
        public int KeepCount { get; set; }

        public CloudConfig()
        {
            ClientId = "";
            ClientSecret = "";
            RefreshToken = "";
            AccessToken = "";
            KeepCount = 5;
        }
    }

    public class CloudFileInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Size { get; set; }
        public string ModifiedTime { get; set; }
        public string Description { get; set; }
        public long SizeBytes
        {
            get
            {
                long v;
                if (long.TryParse(Size, out v)) return v;
                return 0;
            }
        }
    }

    class TokenResponse
    {
        public string access_token { get; set; }
        public string refresh_token { get; set; }
        public int expires_in { get; set; }
        public string token_type { get; set; }
        public string scope { get; set; }
        public string error { get; set; }
        public string error_description { get; set; }
    }

    class DriveFileListResponse
    {
        public List<CloudFileInfo> files { get; set; }
        public string nextPageToken { get; set; }
    }

    /// <summary>
    /// Google Drive 云备份：OAuth 2.0（内置桌面客户端 + 本机回环 + PKCE），
    /// 备份文件存放在 Google Drive 的「浏览器扩展备份」文件夹，权限 scope 为 drive.file（只能访问本程序创建的文件）。
    /// </summary>
    public static class DriveCloud
    {
        public const string Scope = "https://www.googleapis.com/auth/drive.file";
        public const string FolderName = "浏览器扩展备份";
        private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
        private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
        private const string DriveApi = "https://www.googleapis.com/drive/v3/files";
        private const string UploadApi = "https://www.googleapis.com/upload/drive/v3/files";

        public static string ConfigDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrowserExtBackup"); } }
        public static string ConfigFile { get { return Path.Combine(ConfigDir, "cloud.json"); } }

        /// <summary>当前 exe 是否内置了 OAuth 桌面客户端（正式发布版由 build.ps1 注入）。</summary>
        public static bool HasBuiltInClient
        {
            get { return !string.IsNullOrEmpty(OAuthSecrets.ClientId) && !string.IsNullOrEmpty(OAuthSecrets.ClientSecret); }
        }

        /// <summary>优先使用本地保存的自定义客户端（高级/排障），否则使用内置客户端。</summary>
        public static string GetEffectiveClientId(CloudConfig cfg)
        {
            if (cfg != null && !string.IsNullOrEmpty(cfg.ClientId) && !string.IsNullOrEmpty(cfg.ClientSecret)) return cfg.ClientId;
            return OAuthSecrets.ClientId ?? "";
        }

        public static string GetEffectiveClientSecret(CloudConfig cfg)
        {
            if (cfg != null && !string.IsNullOrEmpty(cfg.ClientId) && !string.IsNullOrEmpty(cfg.ClientSecret)) return cfg.ClientSecret;
            return OAuthSecrets.ClientSecret ?? "";
        }

        public static bool HasClient(CloudConfig cfg)
        {
            return !string.IsNullOrEmpty(GetEffectiveClientId(cfg)) && !string.IsNullOrEmpty(GetEffectiveClientSecret(cfg));
        }

        static DriveCloud()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            try { ServicePointManager.Expect100Continue = false; } catch { }
        }

        // ------------------------------------------------------------------
        // 配置读写（ClientSecret / Token 用当前 Windows 用户 DPAPI 加密后落盘）
        // ------------------------------------------------------------------
        private static string Protect(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            try
            {
                byte[] b = ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser);
                return "dpapi:" + Convert.ToBase64String(b);
            }
            catch { return s; }
        }

        private static string Unprotect(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (!s.StartsWith("dpapi:", StringComparison.Ordinal)) return s;
            try
            {
                byte[] b = Convert.FromBase64String(s.Substring(6));
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(b, null, DataProtectionScope.CurrentUser));
            }
            catch { return ""; }
        }

        public static CloudConfig LoadConfig()
        {
            CloudConfig cfg = new CloudConfig();
            try
            {
                if (!File.Exists(ConfigFile)) return cfg;
                string text = File.ReadAllText(ConfigFile, Encoding.UTF8);
                JavaScriptSerializer js = new JavaScriptSerializer();
                CloudConfig raw = js.Deserialize<CloudConfig>(text);
                if (raw == null) return cfg;
                cfg.ClientId = raw.ClientId ?? "";
                cfg.ClientSecret = Unprotect(raw.ClientSecret);
                cfg.RefreshToken = Unprotect(raw.RefreshToken);
                cfg.AccessToken = Unprotect(raw.AccessToken);
                cfg.ExpiresAtUnix = raw.ExpiresAtUnix;
                cfg.KeepCount = raw.KeepCount;
                if (cfg.KeepCount < 0) cfg.KeepCount = 0;
                if (cfg.KeepCount > 50) cfg.KeepCount = 50;
            }
            catch { }
            return cfg;
        }

        public static void SaveConfig(CloudConfig cfg)
        {
            Directory.CreateDirectory(ConfigDir);
            CloudConfig toSave = new CloudConfig();
            toSave.ClientId = cfg.ClientId ?? "";
            toSave.ClientSecret = Protect(cfg.ClientSecret ?? "");
            toSave.RefreshToken = Protect(cfg.RefreshToken ?? "");
            toSave.AccessToken = Protect(cfg.AccessToken ?? "");
            toSave.ExpiresAtUnix = cfg.ExpiresAtUnix;
            toSave.KeepCount = cfg.KeepCount;
            JavaScriptSerializer js = new JavaScriptSerializer();
            File.WriteAllText(ConfigFile, js.Serialize(toSave), new UTF8Encoding(false));
        }

        public static bool IsAuthorized(CloudConfig cfg)
        {
            return HasClient(cfg) && !string.IsNullOrEmpty(cfg.RefreshToken);
        }

        // ------------------------------------------------------------------
        // OAuth 登录
        // ------------------------------------------------------------------
        private static long NowUnix()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private static byte[] RandomBytes(int n)
        {
            byte[] b = new byte[n];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            return b;
        }

        private static string Base64Url(byte[] b)
        {
            return Convert.ToBase64String(b).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }

        private static string ReadHttpRequestHead(NetworkStream ns)
        {
            Byte[] buf = new byte[4096];
            StringBuilder sb = new StringBuilder();
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                int n = 0;
                try { n = ns.Read(buf, 0, buf.Length); } catch { break; }
                if (n <= 0) break;
                sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                if (sb.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal) >= 0) break;
                if (sb.Length > 65536) break;
            }
            return sb.ToString();
        }

        private static void WriteHttpResponse(NetworkStream ns, string html)
        {
            try
            {
                byte[] body = Encoding.UTF8.GetBytes(html);
                string head = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: "
                    + body.Length + "\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n";
                byte[] hb = Encoding.ASCII.GetBytes(head);
                ns.Write(hb, 0, hb.Length);
                ns.Write(body, 0, body.Length);
                ns.Flush();
            }
            catch { }
        }

        private static string HtmlPage(string title, string body)
        {
            return "<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><title>" + title
                + "</title></head><body style=\"font-family:'Microsoft YaHei',sans-serif;padding:48px;line-height:1.7;color:#1f2937\">"
                + "<h2 style=\"color:#2563eb\">" + title + "</h2><p>" + body + "</p></body></html>";
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(query)) return d;
            foreach (string kv in query.Split('&'))
            {
                if (kv.Length == 0) continue;
                int eq = kv.IndexOf('=');
                string k = eq >= 0 ? kv.Substring(0, eq) : kv;
                string v = eq >= 0 ? kv.Substring(eq + 1) : "";
                try { d[Uri.UnescapeDataString(k.Replace('+', ' '))] = Uri.UnescapeDataString(v.Replace('+', ' ')); } catch { }
            }
            return d;
        }

        /// <summary>打开系统浏览器让用户登录 Google 并授权 drive.file，本机回环接收授权码后换取 refresh token。</summary>
        public static void Login(CloudConfig cfg, Action<string> log, bool logAuthUrl = false, Func<bool> cancel = null)
        {
            string clientId = GetEffectiveClientId(cfg);
            string clientSecret = GetEffectiveClientSecret(cfg);
            if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(clientSecret))
                throw new CloudException("当前程序没有内置 Google 登录凭据。请使用官方发布的 exe，或在命令行用 --drive-config 配置自定义 OAuth 客户端。");

            TcpListener listener;
            int port;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                port = ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            catch (Exception ex) { throw new CloudException("无法在本机启动登录回调端口：" + ex.Message); }

            string redirectUri = "http://127.0.0.1:" + port + "/";
            string verifier = Base64Url(RandomBytes(32));
            string challenge;
            using (SHA256 sha = SHA256.Create())
                challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            string state = Base64Url(RandomBytes(16));

            string url = AuthEndpoint
                + "?client_id=" + Uri.EscapeDataString(clientId)
                + "&redirect_uri=" + Uri.EscapeDataString(redirectUri)
                + "&response_type=code"
                + "&scope=" + Uri.EscapeDataString(Scope)
                + "&access_type=offline"
                + "&prompt=consent"
                + "&include_granted_scopes=true"
                + "&state=" + Uri.EscapeDataString(state)
                + "&code_challenge=" + Uri.EscapeDataString(challenge)
                + "&code_challenge_method=S256";

            string code = null;
            string error = null;
            bool cancelled = false;
            try
            {
                if (log != null) log("已在浏览器打开 Google 授权页面，请登录并允许访问…");
                if (logAuthUrl && log != null) log("AUTH_URL " + url);
                try { Process.Start(url); }
                catch (Exception ex) { throw new CloudException("无法打开默认浏览器：" + ex.Message); }

                DateTime deadline = DateTime.UtcNow.AddMinutes(4);
                while (DateTime.UtcNow < deadline)
                {
                    if (cancel != null && cancel()) { cancelled = true; break; }
                    if (!listener.Pending()) { Thread.Sleep(120); continue; }
                    using (TcpClient client = listener.AcceptTcpClient())
                    {
                        client.ReceiveTimeout = 5000;
                        NetworkStream ns = client.GetStream();
                        string head = ReadHttpRequestHead(ns);
                        string firstLine = head;
                        int nl = head.IndexOf("\r\n", StringComparison.Ordinal);
                        if (nl >= 0) firstLine = head.Substring(0, nl);
                        string target = "";
                        string[] sp = firstLine.Split(' ');
                        if (sp.Length >= 2) target = sp[1];
                        string path = target;
                        string query = "";
                        int qi = target.IndexOf('?');
                        if (qi >= 0) { path = target.Substring(0, qi); query = target.Substring(qi + 1); }
                        if (path != "/") { WriteHttpResponse(ns, HtmlPage("请继续操作", "请回到刚才的授权页面完成操作。")); continue; }

                        Dictionary<string, string> q = ParseQuery(query);
                        if (q.ContainsKey("state") && q["state"] != state)
                        {
                            error = "state 校验不匹配，请重试";
                            WriteHttpResponse(ns, HtmlPage("授权失败", "state 校验不匹配，请关闭本页后重试。"));
                            break;
                        }
                        if (q.ContainsKey("error"))
                        {
                            error = q.ContainsKey("error") ? q["error"] : "未知错误";
                            WriteHttpResponse(ns, HtmlPage("授权未完成", "Google 返回：" + error + "。<br>请关闭本页，回到程序重试。"));
                            break;
                        }
                        if (q.ContainsKey("code"))
                        {
                            code = q["code"];
                            WriteHttpResponse(ns, HtmlPage("授权完成", "可以关闭此页面，回到「浏览器扩展备份」程序继续操作。"));
                            break;
                        }
                        WriteHttpResponse(ns, HtmlPage("等待授权", "请在本页面完成 Google 登录授权。"));
                    }
                }
            }
            finally
            {
                try { listener.Stop(); } catch { }
            }

            if (cancelled)
                throw new CloudException("已取消 Google 登录。");
            if (string.IsNullOrEmpty(code))
            {
                if (!string.IsNullOrEmpty(error)) throw new CloudException("Google 授权失败：" + error);
                throw new CloudException("等待 Google 授权超时（4 分钟），请重试。");
            }
            if (cancel != null && cancel()) throw new CloudException("已取消 Google 登录。");

            Dictionary<string, string> fields = new Dictionary<string, string>();
            fields["code"] = code;
            fields["client_id"] = clientId;
            fields["client_secret"] = clientSecret;
            fields["redirect_uri"] = redirectUri;
            fields["grant_type"] = "authorization_code";
            fields["code_verifier"] = verifier;
            TokenResponse tr = PostToken(fields);
            if (tr == null || string.IsNullOrEmpty(tr.access_token))
                throw new CloudException("换取 Google 授权令牌失败：未返回 access_token");
            cfg.AccessToken = tr.access_token;
            if (!string.IsNullOrEmpty(tr.refresh_token)) cfg.RefreshToken = tr.refresh_token;
            if (string.IsNullOrEmpty(cfg.RefreshToken))
                throw new CloudException("Google 未返回 refresh_token，请到 Google 账号的「第三方应用权限」里移除本应用后重试。");
            cfg.ExpiresAtUnix = NowUnix() + Math.Max(60, tr.expires_in - 60);
            SaveConfig(cfg);
            if (log != null) log("Google 账号授权成功");
        }

        private static TokenResponse PostToken(Dictionary<string, string> fields)
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, string> kv in fields)
            {
                if (sb.Length > 0) sb.Append('&');
                sb.Append(Uri.EscapeDataString(kv.Key)).Append('=').Append(Uri.EscapeDataString(kv.Value ?? ""));
            }
            byte[] body = Encoding.UTF8.GetBytes(sb.ToString());
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(TokenEndpoint);
            req.Method = "POST";
            req.ContentType = "application/x-www-form-urlencoded";
            req.ContentLength = body.Length;
            req.Timeout = 60000;
            req.ReadWriteTimeout = 120000;
            req.UserAgent = "BrowserExtBackup/" + Core.AppVersion;
            try
            {
                using (Stream s = req.GetRequestStream()) s.Write(body, 0, body.Length);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string text = sr.ReadToEnd();
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    TokenResponse tr = js.Deserialize<TokenResponse>(text);
                    if (tr != null && !string.IsNullOrEmpty(tr.error))
                        throw new CloudException(DescribeOAuthError(tr.error, tr.error_description));
                    return tr;
                }
            }
            catch (WebException we)
            {
                string errText = WebErrorBody(we);
                string code = "";
                string desc = "";
                try
                {
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    TokenResponse tr = js.Deserialize<TokenResponse>(errText);
                    if (tr != null) { code = tr.error ?? ""; desc = tr.error_description ?? ""; }
                }
                catch { }
                if (code.Length > 0) throw new CloudException(DescribeOAuthError(code, desc));
                throw new CloudException("连接 Google 授权服务器失败：" + we.Message);
            }
        }

        private static string DescribeOAuthError(string code, string desc)
        {
            if (code == "invalid_grant")
                return "Google 授权已失效或被撤销（refresh token 过期、修改了密码或在 Google 账号里取消了授权）。请点击「登录 Google 账号」重新授权。";
            if (code == "invalid_client" || code == "unauthorized_client")
                return "OAuth 客户端凭据无效（" + desc + "）。请检查自定义 OAuth 客户端配置，或改用官方发布的内置版本。";
            if (code == "redirect_uri_mismatch")
                return "OAuth 客户端类型不正确：请确认创建的是「桌面应用（Desktop app）」类型的 OAuth 客户端 ID。";
            if (code == "access_denied")
                return "你取消了 Google 授权（access_denied）。";
            return "Google 授权错误：" + code + (string.IsNullOrEmpty(desc) ? "" : "（" + desc + "）");
        }

        private static string EnsureAccessToken(CloudConfig cfg)
        {
            if (cfg == null) throw new CloudException("Google 云配置为空。");
            string clientId = GetEffectiveClientId(cfg);
            string clientSecret = GetEffectiveClientSecret(cfg);
            if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(clientSecret))
                throw new CloudException("当前程序没有内置 Google 登录凭据。请使用官方发布的 exe，或在命令行用 --drive-config 配置自定义 OAuth 客户端。");
            long now = NowUnix();
            if (!string.IsNullOrEmpty(cfg.AccessToken) && cfg.ExpiresAtUnix > now + 30) return cfg.AccessToken;
            if (string.IsNullOrEmpty(cfg.RefreshToken))
                throw new CloudException("尚未登录 Google 账号，请先点击「登录 Google 账号」完成授权。");
            Dictionary<string, string> fields = new Dictionary<string, string>();
            fields["client_id"] = clientId;
            fields["client_secret"] = clientSecret;
            fields["refresh_token"] = cfg.RefreshToken;
            fields["grant_type"] = "refresh_token";
            TokenResponse tr = PostToken(fields);
            if (tr == null || string.IsNullOrEmpty(tr.access_token))
                throw new CloudException("刷新 Google 授权失败：未返回 access_token");
            cfg.AccessToken = tr.access_token;
            if (!string.IsNullOrEmpty(tr.refresh_token)) cfg.RefreshToken = tr.refresh_token;
            cfg.ExpiresAtUnix = now + Math.Max(60, tr.expires_in - 60);
            SaveConfig(cfg);
            return cfg.AccessToken;
        }

        // ------------------------------------------------------------------
        // HTTP 工具
        // ------------------------------------------------------------------
        private static string WebErrorBody(WebException we)
        {
            try
            {
                if (we.Response != null)
                {
                    using (Stream s = we.Response.GetResponseStream())
                    using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                        return sr.ReadToEnd();
                }
            }
            catch { }
            return we.Message ?? "";
        }

        private static int WebErrorStatus(WebException we)
        {
            try
            {
                HttpWebResponse r = we.Response as HttpWebResponse;
                if (r != null) return (int)r.StatusCode;
            }
            catch { }
            return 0;
        }

        private static string ExtractApiError(string body, string fallback)
        {
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(body);
                if (d != null && d.ContainsKey("error"))
                {
                    Dictionary<string, object> ed = d["error"] as Dictionary<string, object>;
                    if (ed != null && ed.ContainsKey("message")) return Convert.ToString(ed["message"]);
                    if (d["error"] is string) return Convert.ToString(d["error"]);
                }
                if (d != null && d.ContainsKey("error_description")) return Convert.ToString(d["error_description"]);
            }
            catch { }
            string s = body ?? "";
            s = s.Trim();
            if (s.Length > 300) s = s.Substring(0, 300);
            return s.Length > 0 ? s : fallback;
        }

        private static HttpWebRequest CreateApiRequest(string url, string method, string accessToken)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = 60000;
            req.ReadWriteTimeout = 600000;
            req.UserAgent = "BrowserExtBackup/" + Core.AppVersion;
            if (!string.IsNullOrEmpty(accessToken)) req.Headers["Authorization"] = "Bearer " + accessToken;
            return req;
        }

        private static string ReadResponseText(HttpWebResponse resp)
        {
            using (Stream s = resp.GetResponseStream())
            using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                return sr.ReadToEnd();
        }

        private static CloudException ApiError(WebException we, string prefix)
        {
            int status = WebErrorStatus(we);
            string body = WebErrorBody(we);
            string msg = ExtractApiError(body, we.Message);
            if (status == 401)
                return new CloudException(prefix + "：Google 授权失效，请重新点击「登录 Google 账号」授权。（" + msg + "）");
            if (status == 403)
                return new CloudException(prefix + "：没有权限或已达到 Google Drive 限制（" + msg + "）。请确认已在 Google Cloud 启用 Google Drive API。");
            if (status == 404)
                return new CloudException(prefix + "：云端文件不存在或已被删除（" + msg + "）。");
            return new CloudException(prefix + "：" + msg + (status > 0 ? "（HTTP " + status + "）" : ""));
        }

        private static string ExtractId(string json, string fallbackName)
        {
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                CloudFileInfo f = js.Deserialize<CloudFileInfo>(json);
                if (f != null && !string.IsNullOrEmpty(f.Id)) return f.Id;
            }
            catch { }
            throw new CloudException("解析 Google Drive 返回结果失败" + (fallbackName != null ? "：" + fallbackName : ""));
        }

        // ------------------------------------------------------------------
        // 备份文件夹（My Drive / 浏览器扩展备份，由本程序创建，仅本程序可见）
        // ------------------------------------------------------------------
        private static string EnsureBackupFolder(CloudConfig cfg, string token, Action<string, int> progress)
        {
            if (progress != null) progress("正在定位 Google Drive 备份文件夹…", 0);
            string q = "trashed=false and mimeType='application/vnd.google-apps.folder' and name='" + FolderName.Replace("'", "\\'") + "'";
            string url = DriveApi + "?spaces=drive&q=" + Uri.EscapeDataString(q)
                + "&pageSize=10&fields=" + Uri.EscapeDataString("files(id,name)");
            DriveFileListResponse found;
            try
            {
                HttpWebRequest req = CreateApiRequest(url, "GET", token);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    string text = ReadResponseText(resp);
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    found = js.Deserialize<DriveFileListResponse>(text);
                }
            }
            catch (WebException we) { throw ApiError(we, "读取 Google Drive 备份文件夹失败"); }
            if (found != null && found.files != null && found.files.Count > 0 && !string.IsNullOrEmpty(found.files[0].Id))
                return found.files[0].Id;

            Dictionary<string, object> meta = new Dictionary<string, object>();
            meta["name"] = FolderName;
            meta["mimeType"] = "application/vnd.google-apps.folder";
            meta["description"] = "浏览器扩展备份工具的云端备份文件";
            Dictionary<string, string> props = new Dictionary<string, string>();
            props["app"] = "browser-ext-backup";
            meta["appProperties"] = props;
            JavaScriptSerializer js2 = new JavaScriptSerializer();
            byte[] metaBytes = Encoding.UTF8.GetBytes(js2.Serialize(meta));
            string createUrl = DriveApi + "?fields=id,name";
            HttpWebRequest create = CreateApiRequest(createUrl, "POST", token);
            create.ContentType = "application/json; charset=UTF-8";
            create.ContentLength = metaBytes.Length;
            string respText;
            try
            {
                using (Stream s = create.GetRequestStream()) s.Write(metaBytes, 0, metaBytes.Length);
                using (HttpWebResponse resp = (HttpWebResponse)create.GetResponse())
                    respText = ReadResponseText(resp);
            }
            catch (WebException we) { throw ApiError(we, "创建 Google Drive 备份文件夹失败"); }
            string folderId = ExtractId(respText, FolderName);
            return folderId;
        }

        // ------------------------------------------------------------------
        // 上传（可恢复上传 resumable upload，大文件流式上传）
        // ------------------------------------------------------------------
        public static CloudFileInfo UploadBackup(CloudConfig cfg, string zipPath, Action<string, int> progress)
        {
            if (!File.Exists(zipPath)) throw new CloudException("找不到要上传的备份文件：" + zipPath);
            long len = new FileInfo(zipPath).Length;
            if (len <= 0) throw new CloudException("备份文件为空，无法上传。");
            string token = EnsureAccessToken(cfg);
            string folderId = EnsureBackupFolder(cfg, token, progress);

            if (progress != null) progress("正在初始化云端的断点续传会话…", 0);

            Dictionary<string, object> meta = new Dictionary<string, object>();
            meta["name"] = Path.GetFileName(zipPath);
            meta["parents"] = new string[] { folderId };
            meta["description"] = "浏览器扩展备份 · " + Environment.MachineName + " · " + DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            Dictionary<string, string> props = new Dictionary<string, string>();
            props["app"] = "browser-ext-backup";
            props["appVersion"] = Core.AppVersion;
            props["createdAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            props["computer"] = Environment.MachineName;
            meta["appProperties"] = props;
            JavaScriptSerializer js = new JavaScriptSerializer();
            byte[] metaBytes = Encoding.UTF8.GetBytes(js.Serialize(meta));

            string initUrl = UploadApi + "?uploadType=resumable&fields=id,name,size,modifiedTime,description";
            HttpWebRequest init = CreateApiRequest(initUrl, "POST", token);
            init.ContentType = "application/json; charset=UTF-8";
            init.Headers["X-Upload-Content-Type"] = "application/zip";
            init.Headers["X-Upload-Content-Length"] = len.ToString();
            init.ContentLength = metaBytes.Length;
            string sessionUrl = null;
            try
            {
                using (Stream s = init.GetRequestStream()) s.Write(metaBytes, 0, metaBytes.Length);
                using (HttpWebResponse resp = (HttpWebResponse)init.GetResponse())
                    sessionUrl = resp.Headers["Location"];
            }
            catch (WebException we) { throw ApiError(we, "在 Google Drive 创建上传任务失败"); }
            if (string.IsNullOrEmpty(sessionUrl)) throw new CloudException("Google Drive 未返回上传会话地址。");

            if (progress != null) progress("正在上传到 Google Drive…", 1);
            HttpWebRequest put = (HttpWebRequest)WebRequest.Create(sessionUrl);
            put.Method = "PUT";
            put.ContentType = "application/zip";
            put.ContentLength = len;
            put.AllowWriteStreamBuffering = false;
            put.Timeout = 900000;
            put.ReadWriteTimeout = 900000;
            put.UserAgent = "BrowserExtBackup/" + Core.AppVersion;
            string respText = "";
            try
            {
                using (Stream outS = put.GetRequestStream())
                using (FileStream inS = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    byte[] buf = new byte[262144];
                    long sent = 0;
                    int lastPct = -1;
                    DateTime lastTime = DateTime.UtcNow;
                    int n;
                    while ((n = inS.Read(buf, 0, buf.Length)) > 0)
                    {
                        outS.Write(buf, 0, n);
                        sent += n;
                        int pct = (int)(sent * 100 / len);
                        if (progress != null && (pct - lastPct >= 1 || DateTime.UtcNow.Subtract(lastTime).TotalMilliseconds > 800))
                        {
                            lastPct = pct;
                            lastTime = DateTime.UtcNow;
                            progress(string.Format("正在上传到 Google Drive… {0} / {1}（{2}%）", Core.FormatSize(sent), Core.FormatSize(len), pct), pct);
                        }
                    }
                }
                using (HttpWebResponse resp = (HttpWebResponse)put.GetResponse())
                    respText = ReadResponseText(resp);
            }
            catch (WebException we) { throw ApiError(we, "上传备份到 Google Drive 失败"); }

            CloudFileInfo file;
            try { file = js.Deserialize<CloudFileInfo>(respText); }
            catch { file = null; }
            if (file == null || string.IsNullOrEmpty(file.Id)) throw new CloudException("上传完成但解析 Google Drive 返回结果失败。");
            if (string.IsNullOrEmpty(file.Name)) file.Name = Path.GetFileName(zipPath);
            if (string.IsNullOrEmpty(file.Size)) file.Size = len.ToString();
            if (progress != null) progress("上传完成", 100);
            return file;
        }

        // ------------------------------------------------------------------
        // 列出云端备份
        // ------------------------------------------------------------------
        public static List<CloudFileInfo> ListBackups(CloudConfig cfg, Action<string, int> progress)
        {
            List<CloudFileInfo> result = new List<CloudFileInfo>();
            if (progress != null) progress("正在读取 Google Drive 云端备份列表…", 0);
            string token = EnsureAccessToken(cfg);
            string folderId = EnsureBackupFolder(cfg, token, progress);
            string pageToken = "";
            int pages = 0;
            while (true)
            {
                pages++;
                if (pages > 20) break;
                string q = "'" + folderId.Replace("'", "\\'") + "' in parents and trashed=false";
                string url = DriveApi + "?spaces=drive&q=" + Uri.EscapeDataString(q)
                    + "&orderBy=" + Uri.EscapeDataString("modifiedTime desc")
                    + "&pageSize=100&fields=" + Uri.EscapeDataString("files(id,name,size,modifiedTime,description),nextPageToken")
                    + (string.IsNullOrEmpty(pageToken) ? "" : "&pageToken=" + Uri.EscapeDataString(pageToken));
                DriveFileListResponse respObj;
                try
                {
                    HttpWebRequest req = CreateApiRequest(url, "GET", token);
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        string text = ReadResponseText(resp);
                        JavaScriptSerializer js = new JavaScriptSerializer();
                        respObj = js.Deserialize<DriveFileListResponse>(text);
                    }
                }
                catch (WebException we) { throw ApiError(we, "读取 Google Drive 云端备份列表失败"); }
                if (respObj != null && respObj.files != null) result.AddRange(respObj.files);
                if (respObj == null || string.IsNullOrEmpty(respObj.nextPageToken)) break;
                pageToken = respObj.nextPageToken;
            }
            if (progress != null) progress("已读取云端备份列表", 100);
            return result;
        }

        // ------------------------------------------------------------------
        // 下载
        // ------------------------------------------------------------------
        public static string DownloadBackup(CloudConfig cfg, CloudFileInfo file, string destPath, Action<string, int> progress)
        {
            if (file == null || string.IsNullOrEmpty(file.Id)) throw new CloudException("云端备份信息无效。");
            string token = EnsureAccessToken(cfg);
            string dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string part = destPath + ".part";
            string url = DriveApi + "/" + Uri.EscapeDataString(file.Id) + "?alt=media";
            try
            {
                HttpWebRequest req = CreateApiRequest(url, "GET", token);
                req.ReadWriteTimeout = 600000;
                if (progress != null) progress("正在从 Google Drive 下载 " + file.Name + " …", 0);
                try
                {
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream s = resp.GetResponseStream())
                    using (FileStream fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        long total = resp.ContentLength;
                        long done = 0;
                        byte[] buf = new byte[262144];
                        int lastPct = -1;
                        DateTime lastTime = DateTime.UtcNow;
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            fs.Write(buf, 0, n);
                            done += n;
                            int pct = total > 0 ? (int)(done * 100 / total) : -1;
                            if (progress != null && total > 0 && (pct - lastPct >= 1 || DateTime.UtcNow.Subtract(lastTime).TotalMilliseconds > 800))
                            {
                                lastPct = pct;
                                lastTime = DateTime.UtcNow;
                                progress(string.Format("正在从 Google Drive 下载… {0} / {1}（{2}%）", Core.FormatSize(done), Core.FormatSize(total), pct), pct);
                            }
                        }
                    }
                }
                catch (WebException we) { throw ApiError(we, "从 Google Drive 下载备份失败"); }
                if (File.Exists(destPath)) { try { File.Delete(destPath); } catch { } }
                File.Move(part, destPath);
                if (progress != null) progress("下载完成", 100);
                return destPath;
            }
            catch
            {
                try { if (File.Exists(part)) File.Delete(part); } catch { }
                throw;
            }
        }

        // ------------------------------------------------------------------
        // 删除 & 清理旧备份
        // ------------------------------------------------------------------
        public static void DeleteBackup(CloudConfig cfg, CloudFileInfo file)
        {
            if (file == null || string.IsNullOrEmpty(file.Id)) throw new CloudException("云端备份信息无效。");
            string token = EnsureAccessToken(cfg);
            string url = DriveApi + "/" + Uri.EscapeDataString(file.Id);
            try
            {
                HttpWebRequest req = CreateApiRequest(url, "DELETE", token);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse()) { }
            }
            catch (WebException we)
            {
                int st = WebErrorStatus(we);
                if (st == 404) return; // 已不存在
                throw ApiError(we, "删除云端备份失败");
            }
        }

        public static List<CloudFileInfo> PruneOldBackups(CloudConfig cfg, int keep, List<CloudFileInfo> files, Action<string, int> progress)
        {
            List<CloudFileInfo> deleted = new List<CloudFileInfo>();
            if (keep <= 0 || files == null) return deleted;
            List<CloudFileInfo> list = new List<CloudFileInfo>(files);
            list.Sort(delegate(CloudFileInfo a, CloudFileInfo b)
            {
                DateTime ta = ParseTime(a.ModifiedTime);
                DateTime tb = ParseTime(b.ModifiedTime);
                return tb.CompareTo(ta);
            });
            for (int i = keep; i < list.Count; i++)
            {
                if (progress != null) progress("正在清理旧云端备份：" + list[i].Name, 99);
                try { DeleteBackup(cfg, list[i]); deleted.Add(list[i]); } catch { }
            }
            return deleted;
        }

        public static DateTime ParseTime(string s)
        {
            DateTime dt;
            if (!string.IsNullOrEmpty(s) && DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out dt)) return dt.ToUniversalTime();
            return DateTime.MinValue;
        }
    }
}