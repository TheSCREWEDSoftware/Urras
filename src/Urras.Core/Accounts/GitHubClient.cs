using System.Net.Http.Headers;
using System.Text.Json;
using Urras.Core.Git;
using Urras.Core.Localization;

namespace Urras.Core.Accounts;

// GitHub's REST API; also GitHub Enterprise Server, given its API address
public sealed class GitHubClient : PlatformClient
{
    // How long a new fork is waited for: a few seconds is usual
    private const int FORK_WAITS = 10;
    private static readonly TimeSpan ForkWait = TimeSpan.FromSeconds(2);

    public const string GITHUB_API = "https://api.github.com";
    private const string NOREPLY_DOMAIN = "@users.noreply.github.com";

    public GitHubClient(HttpClient http, string? token, string api = GITHUB_API) : base(http, token, api)
    {
    }

    public override string PlatformName => "GitHub";

    protected override void Authorize(HttpRequestMessage request)
    {
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (Token != null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
    }

    // The signed-in user, which also checks that the token works
    public override async Task<Account> GetAccountAsync()
    {
        using JsonDocument user = await GetAsync("/user");
        JsonElement root = user.RootElement;
        return new Account
        {
            Kind = Api == GITHUB_API ? AccountKind.GitHub : AccountKind.GitHubEnterprise,
            ApiUrl = Api,
            Id = Number(root, "id"),
            Username = Text(root, "login") ?? string.Empty,
            Name = Text(root, "name"),
            Email = Text(root, "email"),
            AvatarUrl = Text(root, "avatar_url")
        };
    }

    public override async Task<PlatformUser?> GetUserAsync(string login)
    {
        try
        {
            using JsonDocument user = await GetAsync("/users/" + Uri.EscapeDataString(login));
            return ReadUser(user.RootElement);
        }
        catch (PlatformException exception) when (exception.Message.StartsWith("Not found"))
        {
            return null;
        }
    }

    public override async Task<List<PlatformUser>> SearchUsersAsync(string query, int count = SEARCH_RESULTS)
    {
        using JsonDocument result = await GetAsync("/search/users?per_page=" + count + "&q=" +
                                                   Uri.EscapeDataString(query + " in:login in:name"));
        return result.RootElement.GetProperty("items").EnumerateArray().Select(ReadUser).ToList();
    }

    // Every repository the signed-in user can see: their own, their organisations' and ones they collaborate on
    public override async Task<List<PlatformRepository>> GetRepositoriesAsync(int maxPages = MAX_PAGES)
    {
        List<PlatformRepository> repositories = new List<PlatformRepository>();
        for (int page = 1; page <= maxPages; ++page)
        {
            string path = "/user/repos?per_page=" + PAGE_SIZE + "&sort=pushed&page=" + page;
            using JsonDocument result = await GetAsync(path);
            List<JsonElement> items = result.RootElement.EnumerateArray().ToList();
            repositories.AddRange(items.Select(item => new PlatformRepository(
                Text(item, "full_name") ?? string.Empty, Text(item, "clone_url") ?? string.Empty,
                Text(item, "description"), Flag(item, "private"), Flag(item, "fork"))));
            if (items.Count < PAGE_SIZE)
                break;
        }

        return repositories;
    }

    public override bool CanCreateRepositories => true;

    // Organisations the signed-in user belongs to, like GitHub Desktop's list when publishing
    public override async Task<List<PlatformOrganization>> GetOrganizationsAsync()
    {
        using JsonDocument result = await GetAsync("/user/orgs?per_page=" + PAGE_SIZE);
        return result.RootElement.EnumerateArray()
                     .Select(item => new PlatformOrganization(Number(item, "id"), Text(item, "login") ?? string.Empty,
                                                              Text(item, "avatar_url")))
                     .Where(organization => organization.Login.Length > 0)
                     .OrderBy(organization => organization.Login, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public override async Task<PlatformRepository> CreateRepositoryAsync(NewRemoteRepository repository)
    {
        string path = repository.Organization is { } organization
            ? "/orgs/" + Uri.EscapeDataString(organization.Login) + "/repos"
            : "/user/repos";
        using JsonDocument result = await SendAsync(HttpMethod.Post, path, new Dictionary<string, object>
        {
            ["name"] = repository.Name,
            ["description"] = repository.Description,
            ["private"] = repository.IsPrivate
        });
        JsonElement item = result.RootElement;
        return new PlatformRepository(Text(item, "full_name") ?? repository.Name, Text(item, "clone_url") ??
                                          throw new PlatformException(Tr.T("PLATFORM.GITHUB_NO_REPOSITORY")),
                                      Text(item, "description"), Flag(item, "private"), false);
    }

    // GitHub answers straight away but makes the fork in the background, so it waits until the fork can be read
    public override async Task<PlatformRepository> ForkAsync(string owner, string repository)
    {
        using JsonDocument result = await SendAsync(HttpMethod.Post, "/repos/" + Uri.EscapeDataString(owner) + "/" +
                                                                     Uri.EscapeDataString(repository) + "/forks",
                                                    new Dictionary<string, object>());
        JsonElement item = result.RootElement;
        PlatformRepository fork = new PlatformRepository(
            Text(item, "full_name") ?? throw new PlatformException(Tr.T("PLATFORM.GITHUB_NO_FORK")),
            Text(item, "clone_url") ?? throw new PlatformException(Tr.T("PLATFORM.GITHUB_NO_FORK")),
            Text(item, "description"), Flag(item, "private"), true);
        for (int attempt = 0; attempt < FORK_WAITS; attempt++)
        {
            try
            {
                using JsonDocument ready = await GetAsync("/repos/" + fork.FullName);
                return fork;
            }
            catch (PlatformException)
            {
                await Task.Delay(ForkWait);
            }
        }

        return fork;
    }

    // GitHub's .gitignore templates by name (C++, Node, Unity…); they need no sign-in
    public async Task<List<string>> GetGitIgnoreNamesAsync()
    {
        using JsonDocument result = await GetAsync("/gitignore/templates");
        return result.RootElement.EnumerateArray().Select(item => item.GetString() ?? string.Empty)
                     .Where(name => name.Length > 0).ToList();
    }

    public async Task<string> GetGitIgnoreAsync(string name)
    {
        using JsonDocument result = await GetAsync("/gitignore/templates/" + Uri.EscapeDataString(name));
        return Text(result.RootElement, "source") ?? string.Empty;
    }

    // GitHub's licence list: its key (mit) and name (MIT License)
    public async Task<List<(string Key, string Name)>> GetLicensesAsync()
    {
        using JsonDocument result = await GetAsync("/licenses");
        return result.RootElement.EnumerateArray()
                     .Select(item => (Text(item, "key") ?? string.Empty, Text(item, "name") ?? string.Empty))
                     .Where(license => license.Item1.Length > 0).ToList();
    }

    // A licence's text, with placeholders such as [year] and [fullname] still in it
    public async Task<string> GetLicenseAsync(string key)
    {
        using JsonDocument result = await GetAsync("/licenses/" + Uri.EscapeDataString(key));
        return Text(result.RootElement, "body") ?? string.Empty;
    }

    // permissions.push is only there when signed in; parent only when the repository is a fork
    public override async Task<PlatformAccess?> GetAccessAsync(string owner, string repository)
    {
        using JsonDocument result = await GetAsync("/repos/" + Uri.EscapeDataString(owner) + "/" +
                                                   Uri.EscapeDataString(repository));
        JsonElement root = result.RootElement;
        bool push = root.TryGetProperty("permissions", out JsonElement permissions) && Flag(permissions, "push");
        (string? parentOwner, string? parentName) = root.TryGetProperty("parent", out JsonElement parent) &&
                                                    parent.ValueKind == JsonValueKind.Object
            ? PlatformAccess.Split(Text(parent, "full_name"))
            : (null, null);
        return new PlatformAccess(push, parentOwner, parentName, Text(root, "default_branch"));
    }

    public override async Task<List<PlatformPullRequest>> GetPullRequestsAsync(string owner, string repository)
    {
        string path = "/repos/" + owner + "/" + repository + "/pulls?state=open&per_page=" + PAGE_SIZE;
        using JsonDocument result = await GetAsync(path);
        return result.RootElement.EnumerateArray().Select(item => new PlatformPullRequest(
            (int)Number(item, "number"), Text(item, "title") ?? string.Empty,
            item.TryGetProperty("user", out JsonElement user) ? Text(user, "login") ?? "?" : "?",
            item.GetProperty("head").TryGetProperty("ref", out JsonElement head) ? head.GetString() ?? "" : "",
            item.GetProperty("base").TryGetProperty("ref", out JsonElement target) ? target.GetString() ?? "" : "",
            Text(item, "html_url") ?? string.Empty, Flag(item, "draft"))).ToList();
    }

    public override async Task<PlatformUser?> GetCommitAuthorAsync(string owner, string repository, string hash,
                                                                   string email)
    {
        try
        {
            using JsonDocument commit = await GetAsync("/repos/" + owner + "/" + repository + "/commits/" + hash);
            return commit.RootElement.TryGetProperty("author", out JsonElement author) &&
                   author.ValueKind == JsonValueKind.Object
                ? ReadUser(author)
                : null;
        }
        catch (PlatformException exception) when (exception.Message.StartsWith("Not found"))
        {
            return null;
        }
    }

    // Check runs (GitHub Actions and apps) and the older commit statuses together
    public override async Task<CommitChecks?> GetChecksAsync(string owner, string repository, string hash)
    {
        string commit = "/repos/" + owner + "/" + repository + "/commits/" + hash;
        List<CheckState> states = new List<CheckState>();
        using (JsonDocument runs = await GetAsync(commit + "/check-runs?per_page=" + PAGE_SIZE))
        {
            if (runs.RootElement.TryGetProperty("check_runs", out JsonElement list))
                states.AddRange(list.EnumerateArray().Select(run => Text(run, "status") != "completed"
                                                                 ? CheckState.Running
                                                                 : RunState(Text(run, "conclusion"))));
        }

        using (JsonDocument combined = await GetAsync(commit + "/status"))
        {
            if (combined.RootElement.TryGetProperty("statuses", out JsonElement list))
                states.AddRange(list.EnumerateArray().Select(status => Text(status, "state") switch
                {
                    "success" => CheckState.Passed,
                    "pending" => CheckState.Running,
                    _ => CheckState.Failed
                }));
        }

        return CommitChecks.Count(states, WebUrl + "/" + owner + "/" + repository + "/commit/" + hash);
    }

    // Cancelled and stale runs are left out of the verdict, as GitHub's own summary does
    private static CheckState RunState(string? conclusion)
    {
        return conclusion switch
        {
            "success" or "neutral" => CheckState.Passed,
            "skipped" or "cancelled" or "stale" => CheckState.Skipped,
            _ => CheckState.Failed
        };
    }

    public override async Task<List<PlatformNotification>> GetNotificationsAsync()
    {
        using JsonDocument result = await GetAsync("/notifications?per_page=" + PAGE_SIZE);
        return result.RootElement.EnumerateArray().Select(item =>
        {
            JsonElement subject = item.GetProperty("subject");
            string repository = item.TryGetProperty("repository", out JsonElement repo)
                ? Text(repo, "full_name") ?? string.Empty
                : string.Empty;
            return new PlatformNotification(Text(item, "id") ?? string.Empty, repository,
                                            Text(subject, "title") ?? string.Empty, Text(subject, "type") ?? "",
                                            Text(item, "reason") ?? string.Empty, WebPageFor(Text(subject, "url")),
                                            PlatformNotification.Time(Text(item, "updated_at")));
        }).ToList();
    }

    public override async Task MarkNotificationReadAsync(PlatformNotification notification)
    {
        using JsonDocument _ = await SendAsync(HttpMethod.Patch, "/notifications/threads/" + notification.Id, null);
    }

    public override CoAuthor CoAuthorFor(PlatformUser user)
    {
        return CoAuthor.FromGitHub(user.Id, user.Login, user.Name);
    }

    public override string NewForkPullRequestUrl(string owner, string repository, string forkOwner, string branch,
                                                 string target)
    {
        return WebUrl + "/" + owner + "/" + repository + "/compare/" + Uri.EscapeDataString(target) + "..." +
               Uri.EscapeDataString(forkOwner) + ":" + Uri.EscapeDataString(branch);
    }

    public override string NewPullRequestUrl(string owner, string repository, string branch, string target)
    {
        return WebUrl + "/" + owner + "/" + repository + "/compare/" + Uri.EscapeDataString(target) + "..." +
               Uri.EscapeDataString(branch) + "?expand=1";
    }

    public override string WebUrl => Api == GITHUB_API ? "https://github.com" : Api.Replace("/api/v3", string.Empty);

    // API addresses of pull requests and issues, turned into their web pages
    public static string? WebPageFor(string? apiUrl)
    {
        if (apiUrl == null)
            return null;
        return apiUrl.Replace("://api.github.com/repos/", "://github.com/").Replace("/api/v3/repos/", "/")
                     .Replace("/pulls/", "/pull/");
    }

    private static PlatformUser ReadUser(JsonElement user)
    {
        return new PlatformUser(Number(user, "id"), Text(user, "login") ?? string.Empty, Text(user, "name"),
                                Text(user, "avatar_url"));
    }

    private const string BOT_SUFFIX = "[bot]";

    // Bots that often commit with an address carrying no id, such as GitHub Actions' own commits
    private static readonly Dictionary<string, long> KnownBots = new Dictionary<string, long>(
        StringComparer.OrdinalIgnoreCase)
    {
        ["github-actions[bot]"] = 41898282,
        ["dependabot[bot]"] = 49699333,
        ["renovate[bot]"] = 29139614
    };

    // Addresses common in co-author lines whose GitHub account is known, so they get its picture and page
    private static readonly Dictionary<string, string> KnownAddresses = new Dictionary<string, string>(
        StringComparer.OrdinalIgnoreCase)
    {
        ["noreply@anthropic.com"] = "claude"
    };

    // The picture for a GitHub user id, at a size in pixels; works without signing in
    public static string AvatarUrl(long id, int size = AVATAR_SIZE, string host = "avatars.githubusercontent.com")
    {
        return "https://" + host + "/u/" + id + "?s=" + size;
    }

    // "123+login@users.noreply.github.com" (or the older "login@users.noreply.github.com") gives the user
    public static (long? Id, string Login)? FromNoreplyEmail(string email)
    {
        if (!email.EndsWith(NOREPLY_DOMAIN, StringComparison.OrdinalIgnoreCase))
            return null;

        string local = email[..^NOREPLY_DOMAIN.Length];
        int plus = local.IndexOf('+');
        if (plus > 0 && long.TryParse(local[..plus], out long id))
            return (id, local[(plus + 1)..]);
        return (KnownBots.TryGetValue(local, out long botId) ? botId : null, local);
    }

    // The GitHub account behind an address that isn't a noreply one but that GitHub links to an account
    public static string? KnownLogin(string email)
    {
        return KnownAddresses.GetValueOrDefault(email.Trim());
    }

    // A bot's page is under /apps; anyone else's is their own
    public static string ProfileUrl(string login)
    {
        return login.EndsWith(BOT_SUFFIX, StringComparison.OrdinalIgnoreCase)
            ? "https://github.com/apps/" + Uri.EscapeDataString(login[..^BOT_SUFFIX.Length])
            : "https://github.com/" + Uri.EscapeDataString(login);
    }
}
