namespace StockAutoTrader.Infrastructure.Services;

/// <summary>TdxQuant 本机连接与资金账号测试结果。</summary>
public sealed record TdxQuantConnectionResult(int AccountId, DateTime TestedAt);

/// <summary>
/// 通达信 TQ 本机连接服务。保留旧类名以兼容现有 DI，但不再实现任何 OAuth 或回调流程。
/// 连接测试通过 stock_account 获取真实 account_id，成功后仅保存连接配置和测试状态。
/// </summary>
public class TdxOAuthService
{
    /// <summary>通达信 TQ 官方文档。</summary>
    public const string DocumentationUrl = "https://help.tdx.com.cn/quant/";

    private readonly ServiceSettings _settings;

    /// <summary>创建连接服务，并清理旧版虚构 OAuth 的运行时状态。</summary>
    public TdxOAuthService(ServiceSettings settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        if (_settings.TdxAuthState != "connected")
        {
            ResetAuthorizationState();
        }
    }

    /// <summary>当前保存的本机 URL，供连接窗口显示。</summary>
    public string BaseUrl => _settings.TdxQuantUrl;

    /// <summary>当前保存的资金账号，供连接窗口显示。</summary>
    public string Account => _settings.TdxQuantAccount;

    /// <summary>当前保存的账户类型，供连接窗口显示。</summary>
    public string AccountType => _settings.TdxQuantAccountType;

    /// <summary>旧 UI 兼容属性：表示最近一次真实 stock_account 测试成功，并非 OAuth token 有效。</summary>
    public bool IsAuthorized => _settings.TdxAuthState == "connected" && _settings.TdxQuantAccountId > 0;

    /// <summary>使用窗口输入执行真实连接及资金账号测试。</summary>
    public async Task<TdxQuantConnectionResult> TestConnectionAsync(
        string baseUrl,
        string account,
        string accountType = "STOCK",
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(account))
        {
            throw new ArgumentException("请输入资金账号", nameof(account));
        }
        if (string.IsNullOrWhiteSpace(accountType))
        {
            throw new ArgumentException("请输入账户类型", nameof(accountType));
        }

        try
        {
            using var client = new TdxQuantClient(baseUrl, _settings.TdxQuantTimeoutMs);
            var accountId = await client.GetStockAccountIdAsync(account, accountType, cancellationToken)
                .ConfigureAwait(false);
            var testedAt = DateTime.Now;
            _settings.TdxQuantUrl = baseUrl.Trim();
            _settings.TdxQuantAccount = account.Trim();
            _settings.TdxQuantAccountType = accountType.Trim();
            _settings.TdxQuantAccountId = accountId;
            _settings.TdxAuthState = "connected";
            _settings.TdxLastConnectionAt = testedAt;
            ClearLegacyToken();
            return new TdxQuantConnectionResult(accountId, testedAt);
        }
        catch
        {
            ResetAuthorizationState();
            throw;
        }
    }

    /// <summary>使用已保存设置重新执行真实连接测试。</summary>
    public Task<TdxQuantConnectionResult> TestConnectionAsync(CancellationToken cancellationToken = default)
        => TestConnectionAsync(_settings.TdxQuantUrl, _settings.TdxQuantAccount, _settings.TdxQuantAccountType, cancellationToken);

    /// <summary>清除本地连接状态；不会伪造远程 OAuth 撤销请求，也不会删除账号输入。</summary>
    public void Revoke()
    {
        ResetAuthorizationState();
        ClearLegacyToken();
    }

    /// <summary>重置连接测试结果。</summary>
    private void ResetAuthorizationState()
    {
        _settings.TdxAuthState = "unauthorized";
        _settings.TdxQuantAccountId = 0;
        _settings.TdxLastConnectionAt = null;
        ClearLegacyToken();
    }

    /// <summary>清除不再使用的旧 OAuth 字段。</summary>
    private void ClearLegacyToken()
    {
        _settings.TdxAccessToken = "";
        _settings.TdxAuthExpiresAt = default;
    }
}
