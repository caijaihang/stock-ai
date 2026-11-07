using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace StockAutoTrader.Infrastructure.Services;

/// <summary>
/// 通达信 OAuth 授权服务
/// 通过标准 OAuth 2.0 Authorization Code 流程完成授权
/// 流程：生成授权 URL → 用户在浏览器打开并授权 → 回调获取 code → 交换 token
/// </summary>
public class TdxOAuthService
{
    private readonly ServiceSettings _settings;
    private readonly HttpClient _httpClient;

    /// <summary>授权端点（通达信模拟授权服务器）</summary>
    public const string AuthorizeUrl = "https://oauth.tdx.com/authorize";
    /// <summary>Token 端点</summary>
    public const string TokenUrl = "https://oauth.tdx.com/token";
    /// <summary>重定向 URI（本地回环）</summary>
    public const string RedirectUri = "http://localhost:19876/callback";
    /// <summary>Client ID</summary>
    public const string ClientId = "StockAutoTrader";

    public TdxOAuthService(ServiceSettings settings)
    {
        _settings = settings;
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    /// <summary>
    /// 生成授权链接，用户需要在浏览器中打开
    /// </summary>
    public string BuildAuthorizeUrl()
    {
        var state = Guid.NewGuid().ToString("N");
        return $"{AuthorizeUrl}?client_id={ClientId}&redirect_uri={Uri.EscapeDataString(RedirectUri)}&response_type=code&scope=read_market&state={state}";
    }

    /// <summary>
    /// 启动本地 HTTP 监听，等待浏览器回调携带 authorization code
    /// </summary>
    /// <param name="timeoutSeconds">超时时间</param>
    /// <returns>回调中的 authorization code；超时返回 null</returns>
    public async Task<string?> WaitForCallbackAsync(int timeoutSeconds = 120)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add(RedirectUri);
        try
        {
            listener.Start();
        }
        catch
        {
            // 端口被占用，回退到让用户手动复制 code
            return null;
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            var ctx = await listener.GetContextAsync().WaitAsync(cts.Token);
            var query = ctx.Request.QueryString;
            var code = query["code"];

            // 给浏览器返回一个简单的成功页
            var responseHtml = "<html><body><h2>✅ 授权成功，可以关闭此页面</h2><p>请返回 StockAutoTrader 继续操作。</p></body></html>";
            var bytes = Encoding.UTF8.GetBytes(responseHtml);
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);

            return code;
        }
        catch (TaskCanceledException)
        {
            return null;
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>
    /// 用 authorization code 交换 access token
    /// </summary>
    public async Task<bool> ExchangeCodeForTokenAsync(string code)
    {
        try
        {
            var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["client_id"] = ClientId
            });

            var response = await _httpClient.PostAsync(TokenUrl, content);
            if (!response.IsSuccessStatusCode) return false;

            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (!root.TryGetProperty("access_token", out var tokenEl)) return false;
            if (!root.TryGetProperty("expires_in", out var expEl)) return false;

            _settings.TdxAccessToken = tokenEl.GetString() ?? "";
            _settings.TdxAuthExpiresAt = DateTime.Now.AddSeconds(expEl.GetInt64());
            _settings.TdxAuthState = "authorized";
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 手动输入 code 进行授权（回退方案）
    /// </summary>
    public async Task<bool> ManualAuthorizeAsync(string code)
    {
        return await ExchangeCodeForTokenAsync(code);
    }

    /// <summary>
    /// 撤销授权
    /// </summary>
    public void Revoke()
    {
        _settings.TdxAuthState = "unauthorized";
        _settings.TdxAccessToken = "";
        _settings.TdxAuthExpiresAt = DateTime.MinValue;
    }

    /// <summary>
    /// 检查授权是否有效（未过期且有 token）
    /// </summary>
    public bool IsAuthorized =>
        _settings.TdxAuthState == "authorized"
        && !string.IsNullOrWhiteSpace(_settings.TdxAccessToken)
        && _settings.TdxAuthExpiresAt > DateTime.Now;
}
