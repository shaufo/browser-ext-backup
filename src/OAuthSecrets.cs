namespace BrowserExtBackup
{
    // 正式发布版由 build.ps1 读取本地 oauth-client.local.json 生成同名类替换本文件；
    // 直接从 GitHub 源码编译时使用下面的空占位，可在命令行用 --drive-config 配置自己的 OAuth 客户端。
    internal static class OAuthSecrets
    {
        public const string ClientId = "";
        public const string ClientSecret = "";
    }
}