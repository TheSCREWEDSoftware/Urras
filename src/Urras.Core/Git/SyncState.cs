using Urras.Core.Localization;
using Urras.Core.Settings;

namespace Urras.Core.Git;

public enum SyncKind
{
    Fetch,
    Pull,
    Push,
    Publish,
    PublishRepository,
    ForcePush
}

// What the main sync button offers, like GitHub Desktop's: publish, pull, push, or fetch when there's nothing else
public sealed record SyncState(SyncKind Kind, string Title, string Detail, int Ahead, int Behind)
{
    private const string DEFAULT_REMOTE = "origin";

    // Offers Publish repository without a remote or again once it's deleted, and force push after a rewrite
    public static SyncState For(RepositoryStatus status, DateTimeOffset? lastFetched, DateTimeOffset now,
                                bool hasRemote = true, bool rewritten = false, bool remoteMissing = false)
    {
        if (!hasRemote)
            return new SyncState(SyncKind.PublishRepository, Tr.T("SYNC.PUBLISH_REPOSITORY"),
                                 Tr.T("SYNC.PUBLISH_REPOSITORY_GITHUB"), 0, 0);
        if (remoteMissing)
            return new SyncState(SyncKind.PublishRepository, Tr.T("SYNC.PUBLISH_REPOSITORY_AGAIN"),
                                 Tr.T("SYNC.ONLINE_REPOSITORY_GONE"), 0, 0);

        string remote = Remote(status.Upstream) ?? DEFAULT_REMOTE;
        string fetched = lastFetched is { } when
            ? Tr.T("SYNC.LAST_FETCHED", ("when", RelativeTime.Describe(when, now)))
            : Tr.T("SYNC.NEVER_FETCHED_CAPITAL");

        if (!status.IsDetached && status.Upstream == null)
            return new SyncState(SyncKind.Publish, Tr.T("NO_CHANGES.PUBLISH_BRANCH"),
                                 Tr.T("SYNC.PUBLISH_BRANCH_TO", ("remote", remote)),
                                 status.Unpublished, 0);
        if (rewritten && status.Ahead > 0 && status.Behind > 0)
            return new SyncState(SyncKind.ForcePush, Tr.T("SYNC.FORCE_PUSH_TO", ("remote", remote)),
                                 Tr.T("SYNC.REPLACE_OLD_COPIES"),
                                 status.Ahead, status.Behind);
        if (status.Behind > 0)
            return new SyncState(SyncKind.Pull, Tr.T("SYNC.PULL_FROM", ("remote", remote)), fetched, status.Ahead,
                                 status.Behind);
        if (status.Ahead > 0)
            return new SyncState(SyncKind.Push, Tr.T("SYNC.PUSH_TO", ("remote", remote)), fetched, status.Ahead, 0);
        return new SyncState(SyncKind.Fetch, Tr.T("SYNC.FETCH_FROM", ("remote", remote)), fetched, 0, 0);
    }

    // Beside the branch name: "13 ↑  2 ↓" as on the push button, "up to date", "not published", or nothing
    public static string BranchCounts(RepositoryStatus status)
    {
        if (status.IsDetached)
            return string.Empty;
        if (status.Upstream == null)
            return Tr.T("TREE.NOT_PUBLISHED_SHORT");
        if (status.Ahead == 0 && status.Behind == 0)
            return Tr.T("SYNC.UP_TO_DATE_SHORT");
        return Counts(status.Ahead, status.Behind);
    }

    // A branch not published yet: how many of its commits a publish would send, for the badge beside it
    public static string UnpublishedCounts(RepositoryStatus status)
    {
        return !status.IsDetached && status.Upstream == null && status.Unpublished > 0
            ? Counts(status.Unpublished, 0)
            : string.Empty;
    }

    // Whether BranchCounts is numbers, drawn in a badge, rather than words
    public static bool BranchHasCounts(RepositoryStatus status)
    {
        return !status.IsDetached && status.Upstream != null && (status.Ahead > 0 || status.Behind > 0);
    }

    // "13 ↑  2 ↓": the number, then the arrow, the same on the branch and push buttons
    public static string Counts(int ahead, int behind)
    {
        List<string> parts = new List<string>();
        if (ahead > 0)
            parts.Add(ahead + " ↑");
        if (behind > 0)
            parts.Add(behind + " ↓");
        return string.Join("  ", parts);
    }

    // Above the branch name: "Current branch · fetched 5 minutes ago"
    public static string BranchCaption(DateTimeOffset? lastFetched, DateTimeOffset now)
    {
        return Tr.T("SYNC.CURRENT_BRANCH_CAPTION", ("fetched", lastFetched is { } when
            ? Tr.T("SYNC.FETCHED_WHEN", ("when", RelativeTime.Describe(when, now)))
            : Tr.T("SYNC.NEVER_FETCHED")));
    }

    // The remote part of an upstream: origin for origin/main
    public static string? Remote(string? upstream)
    {
        int slash = upstream?.IndexOf('/') ?? -1;
        return slash > 0 ? upstream![..slash] : null;
    }

    // The counts beside the title: "13 ↑", "164 ↓" or both; empty when there's nothing to move
    public string Badge => Counts(Ahead, Behind);
}
