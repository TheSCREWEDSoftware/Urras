using Avalonia.Controls;
using Avalonia.Threading;
using Urras.Core.Accounts;
using Urras.Core.Localization;

namespace Urras.App;

// Accounts on GitHub, GitLab, Gitea and Bitbucket, signed in with tokens
public partial class MainWindow
{
    private const int ACCOUNTS_TIMEOUT_SECONDS = 20;
    private static readonly HttpClient AccountsHttp = CreateAccountsHttp();
    private AccountManager? _accounts;

    // Git's questions: a signed-in account answers HTTPS logins by itself, anything else is asked in a dialog
    public async Task<string?> AnswerGitAsync(string prompt)
    {
        if (_accounts != null && await _accounts.AnswerGitAsync(prompt) is { } answer)
            return answer;
        return await Dialogs.AskPassAsync(this, prompt);
    }

    private static HttpClient CreateAccountsHttp()
    {
        return new HttpClient { Timeout = TimeSpan.FromSeconds(ACCOUNTS_TIMEOUT_SECONDS) };
    }

    private void InitializeAccounts()
    {
        string pictures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                       "Urras", "pictures.json");
        _accounts = new AccountManager(_settings, TokenStores.ForThisSystem(), AccountsHttp, pictures);
        _accounts.PicturesChanged += () => Dispatcher.UIThread.Post(AvatarView.RefreshAll);
        AvatarView.Accounts = _accounts;
        AccountsButton.Click += async (_, _) => await ManageAccountsAsync();
        NotificationsButton.Click += async (_, _) => await ShowNotificationsAsync();
        Opened += async (_, _) => await LoadOwnOrganizationsAsync();
    }

    private Task ManageAccountsAsync()
    {
        return OpenOptionsAsync(OptionsWindow.AccountsSection);
    }

    // Asks for the server where the platform can be self-hosted, opens the token page, then signs in
    private async Task AddAccountAsync(Window owner, AccountKind kind)
    {
        if (_accounts == null)
            return;

        string name = Account.PlatformName(kind);
        string? server = null;
        if (kind is not (AccountKind.GitHub or AccountKind.Bitbucket))
        {
            string suggestion = kind switch
            {
                AccountKind.GitLab => "https://gitlab.com",
                AccountKind.Gitea => "https://codeberg.org",
                _ => "https://"
            };
            server = await Dialogs.PromptAsync(owner, name, Tr.T("ACCOUNTS.SERVER_ADDRESS"), suggestion);
            if (server == null)
                return;
        }

        await SignInAsync(owner, kind, server);
    }

    // Signs in through the browser (or a pasted token) and saves the account; null if cancelled or refused
    private async Task<Account?> SignInAsync(Window owner, AccountKind kind, string? server)
    {
        if (_accounts == null)
            return null;

        string name = Account.PlatformName(kind);
        (string? token, OAuthGrant? grant) = await SignInThroughBrowserAsync(owner, kind, name,
                                                                             server ?? string.Empty);
        if (token == DeviceSignInWindow.TOKEN_INSTEAD)
            token = await AskForTokenAsync(owner, kind, name, server);
        if (token == null)
            return null;

        try
        {
            // A pasted token has no refresh token; one from the browser may, if it expires
            bool fromBrowser = grant != null && grant.AccessToken == token;
            Account account = await _accounts.AddAsync(kind, token, Account.ApiFor(kind, server),
                                                       fromBrowser ? grant!.RefreshToken : null,
                                                       fromBrowser ? grant!.ExpiresAt : null);
            SetStatus(Tr.T("ACCOUNTS.SIGNED", ("name", name), ("account", account.Username)), false);
            return account;
        }
        catch (PlatformException exception)
        {
            SetStatus(Tr.T("ACCOUNTS.COULDN_ADD_ACCOUNT", ("exception", exception.Message)), true);
            await Dialogs.ShowTextAsync(owner, Tr.T("ACCOUNTS.COULDN_ADD_ACCOUNT_2"), exception.Message);
            return null;
        }
    }

    // A refused token: the same account signs in again, on the same server; returns the new client
    private async Task<PlatformClient?> SignInAgainAsync(Window owner, Account account)
    {
        string? server = account.Kind is AccountKind.GitHub or AccountKind.Bitbucket
            ? null
            : "https://" + account.WebHost;
        Account? fresh = await SignInAsync(owner, account.Kind, server);
        return fresh == null || _accounts == null ? null : await _accounts.ClientAsync(fresh);
    }

    // The browser flow when the platform supports it and an app id is set; TOKEN_INSTEAD otherwise
    private async Task<(string? Token, OAuthGrant? Grant)> SignInThroughBrowserAsync(Window owner, AccountKind kind,
                                                                                      string name, string server)
    {
        string? appId = kind is AccountKind.GitLab ? _settings.GitLabClientId : _settings.GitHubClientId;
        DeviceSignIn? flow = DeviceSignIn.For(kind, server, AccountsHttp, appId);
        if (flow == null)
            return (DeviceSignInWindow.TOKEN_INSTEAD, null);

        try
        {
            DeviceCode code = await flow.StartAsync();
            DeviceSignInWindow window = new DeviceSignInWindow(name, flow, code);
            string? token = await window.ShowDialog<string?>(owner);
            return (token, window.Grant);
        }
        catch (PlatformException exception)
        {
            SetStatus(Tr.T("ACCOUNTS.BROWSER_SIGN_ISN_AVAILABLE", ("exception", exception.Message)), true);
            return (DeviceSignInWindow.TOKEN_INSTEAD, null);
        }
    }

    private async Task<string?> AskForTokenAsync(Window owner, AccountKind kind, string name, string? server)
    {
        await Report(SystemShell.OpenUrl(TokenPage(kind, server?.TrimEnd('/') ?? string.Empty)));
        string hint = kind == AccountKind.Bitbucket
            ? Tr.T("ACCOUNTS.PASTE_ACCESS_TOKEN_USERNAME")
            : Tr.T("ACCOUNTS.PASTE_PERSONAL_ACCESS_TOKEN");
        return await Dialogs.PromptAsync(owner, Tr.T("ACCOUNTS.SIGN", ("name", name)),
                                         Tr.T("ACCOUNTS.KEPT_YOUR_SYSTEM_CREDENTIAL", ("hint", hint)));
    }

    // Where each platform creates tokens, with the right permissions ticked where the page allows it
    private static string TokenPage(AccountKind kind, string server)
    {
        return kind switch
        {
            AccountKind.GitHub => "https://github.com/settings/tokens/new?description=Urras&scopes=repo,read:user," +
                                  "notifications",
            AccountKind.GitHubEnterprise => server + "/settings/tokens/new?description=Urras&scopes=repo,read:user," +
                                            "notifications",
            AccountKind.GitLab => server + "/-/user_settings/personal_access_tokens?name=Urras&scopes=api,read_user",
            AccountKind.Gitea => server + "/user/settings/applications",
            AccountKind.Bitbucket => "https://bitbucket.org/account/settings/app-passwords/",
            _ => server + "/plugins/servlet/access-tokens/manage"
        };
    }
}
