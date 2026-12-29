using Urras.Core.Git;

namespace Urras.Core.Tests;

public static class ScanTests
{
    public static void FindsRepositoriesAndTheirRemotes()
    {
        string root = Path.Combine(Path.GetTempPath(), "urras-scan-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (string folder in new[] { "Games/Y_Anarres/.git", "Work/renamed/.git", "Work/renamed/sub/.git",
                                              "Windows/Z_Urras/.git", ".hidden/Z_Urras/.git", "plain" })
                Directory.CreateDirectory(Path.Combine(root, folder));
            File.WriteAllText(Path.Combine(root, "Games", "Y_Anarres", ".git", "config"),
                              "[core]\n\tbare = false\n[remote \"upstream\"]\n\turl = https://example.com/u.git\n" +
                              "[remote \"origin\"]\n\turl = https://github.com/TheSCREWEDSoftware/Y_Anarres.git\n");
            File.WriteAllText(Path.Combine(root, "Work", "renamed", ".git", "config"),
                              "[remote \"origin\"]\n\turl = git@github.com:TheSCREWEDSoftware/Z_Urras\n");

            List<FoundRepository> found = RepositoryScan.Find(new[] { root });
            Assert.Equal("Games/Y_Anarres|Work/renamed",
                         string.Join("|", found.Select(repository => Path.GetRelativePath(root, repository.Path)
                                                                           .Replace('\\', '/'))),
                         "not inside repositories, system or hidden folders");
            Assert.Equal("https://github.com/TheSCREWEDSoftware/Y_Anarres.git", found[0].Origin,
                         "origin, not upstream");
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    public static void MatchesByRemoteThenName()
    {
        FoundRepository byName = new FoundRepository("/b/Z_Urras", "https://github.com/someone/fork");
        FoundRepository byRemote = new FoundRepository("/c/urras-copy",
                                                       "git@github.com:TheSCREWEDSoftware/Z_Urras.git");
        FoundRepository both = new FoundRepository("/d/Z_Urras", "https://github.com/TheSCREWEDSoftware/Z_Urras");
        FoundRepository other = new FoundRepository("/e/Other", null);
        Dictionary<string, string> addresses = new Dictionary<string, string>
        {
            ["/a/Z_Urras"] = "https://github.com/TheSCREWEDSoftware/Z_Urras.git"
        };

        List<MissingMatch> matches = RepositoryScan.Match(new[] { "/a/Z_Urras", "/a/Gone" }, addresses,
                                                          new[] { byName, byRemote, both, other });
        Assert.Equal("/d/Z_Urras|/c/urras-copy|/b/Z_Urras",
                     string.Join("|", matches[0].Candidates.Select(candidate => candidate.Path)),
                     "both first, then the same remote, then the same name");
        Assert.Equal(0, matches[1].Candidates.Count, "nothing found for a name no folder has");
        Assert.Equal("github.com/a/b", RepositoryScan.SameRemote("ssh://git@GitHub.com/a/b.git/"), "ssh with a scheme");
    }
}
