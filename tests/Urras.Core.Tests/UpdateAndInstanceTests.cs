using System.Net;
using System.Text;
using Urras.Core.Settings;

namespace Urras.Core.Tests;

public static class UpdateAndInstanceTests
{
    // GitHub's list: a pre-release, a required release with notes, an older release and a draft
    private const string RELEASES = """
        [
          {"tag_name": "v0.4.0-beta.1", "prerelease": true, "html_url": "https://x/v0.4.0-beta.1", "body": ""},
          {"tag_name": "v0.3.0", "name": "Urras 0.3.0", "html_url": "https://x/v0.3.0",
           "published_at": "2026-12-20T10:00:00Z",
           "body": "Mandatory: yes\r\n## What's Changed\r\n* feat(UI): Badges in colour by @ryan in https://github.com/TheSCREWEDSoftware/Urras/pull/12\r\nFixed: A crash on start (#9)\r\n**Full Changelog**: v0.2.0...v0.3.0"},
          {"tag_name": "v0.2.0", "html_url": "https://x/v0.2.0", "body": "Added: Tabs"},
          {"tag_name": "v9.0.0", "draft": true, "html_url": "https://x/v9", "body": ""}
        ]
        """;

    // Answers every request with the list above
    private sealed class FakeGitHub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
                                                               CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(RELEASES, Encoding.UTF8, "application/json")
            });
        }
    }

    public static void ReadsVersions()
    {
        Assert.Equal(new Version(0, 2, 0), UpdateCheck.Parse("v0.2.0"), "a tag");
        Assert.Equal(new Version(0, 1, 0), UpdateCheck.Parse("0.1.0+7a41306f2ab2"), "the app's own version");
        Assert.Equal(new Version(0, 2, 0), UpdateCheck.Parse("v0.2-beta.1"), "short, with a pre-release part");
        Assert.True(UpdateCheck.Parse("nightly") == null, "not a version");
    }

    public static async Task OffersOnlyNewerReleases()
    {
        List<Release>? releases = await UpdateCheck.ReleasesAsync(new HttpClient(new FakeGitHub()), "0.1.0+abc");
        Assert.Equal("v0.3.0,v0.2.0", string.Join(",", releases!.Select(release => release.Tag)),
                     "newest first, without pre-releases and drafts");
        Assert.Equal(2, UpdateCheck.Newer(releases, "0.1.0").Count, "both are newer than 0.1.0");
        Assert.Equal("v0.3.0", UpdateCheck.Newer(releases, "0.2.0").Single().Tag, "only 0.3.0 after 0.2.0");
        Assert.True(UpdateCheck.Newer(releases, "0.3.0").Count == 0, "nothing after the latest");
        Assert.True(releases[0].Mandatory && !releases[1].Mandatory, "the Mandatory line marks a required one");
        Assert.Equal("Urras 0.2.0", releases[1].Name, "a release without a name gets one");
    }

    public static void ReadsReleaseNotes()
    {
        Release release = UpdateCheck.Read(RELEASES)[0];
        Assert.Equal("Heading:What's Changed|New:Badges in colour by @ryan in #12|Fixed:A crash on start (#9)|" +
                     "Text:Full Changelog: v0.2.0...v0.3.0",
                     string.Join("|", release.Notes.Select(line => line.Kind + ":" + line.Text)),
                     "the Mandatory line is hidden; commit titles and Fixed: lines get their kind");
        List<ReleasePiece> pieces = ReleaseNotes.Pieces("Badges by @ryan in #12", UpdateCheck.REPOSITORY);
        Assert.Equal(UpdateCheck.REPOSITORY + "/issues/12", pieces[^1].Link, "#12 links to it");
        Assert.Equal("https://github.com/ryan", pieces[1].Link, "@ryan links to the profile");
    }

    public static async Task ASecondStartHandsOverToTheFirst()
    {
        string pipe = "Urras.Test." + Guid.NewGuid().ToString("N");
        Assert.True(!SingleInstance.HandOver(pipe), "nothing is listening yet");

        TaskCompletionSource activated = new TaskCompletionSource();
        using SingleInstance first = SingleInstance.Listen(() => activated.TrySetResult(), pipe);
        bool handed = false;
        for (int attempt = 0; attempt < 20 && !handed; attempt++)
        {
            handed = SingleInstance.HandOver(pipe);
            if (!handed)
                await Task.Delay(50);
        }

        Assert.True(handed, "the second start found the first");
        Assert.True(await Task.WhenAny(activated.Task, Task.Delay(2000)) == activated.Task, "the first came forward");
    }
}
