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

    public static void FollowsAFolderThatMoved()
    {
        string moved = string.Join("|", RepositoryScan.MovedTheSameWay(
            Path.Combine("/old", "Echo", "A", "Game"), Path.Combine("/new", "Work", "Echo", "A", "Game"),
            new[] { Path.Combine("/old", "Echo", "B"), Path.Combine("/elsewhere", "C") }));
        Assert.Equal(Path.Combine("/new", "Work", "Echo", "B"), moved, "the same move, only for those inside it");
    }

    public static void SearchesNearbyAndStopsOnceAllAreFound()
    {
        string root = Path.Combine(Path.GetTempPath(), "urras-search-" + Guid.NewGuid().ToString("N"));
        try
        {
            string now = Path.Combine(root, "new", "Echo");
            foreach (string folder in new[] { "A/Game/.git", "B/.git", "Kept/.git" })
                Directory.CreateDirectory(Path.Combine(now, folder));
            File.WriteAllText(Path.Combine(now, "A", "Game", ".git", "config"),
                              "[remote \"origin\"]\n\turl = https://github.com/me/game.git\n");
            string was = Path.Combine(root, "old", "Echo");
            List<string> missing = new List<string>
            {
                Path.Combine(was, "A", "Game"), Path.Combine(was, "B")
            };
            Dictionary<string, string> addresses = new Dictionary<string, string>
            {
                [missing[0]] = "git@github.com:me/game"
            };
            List<string> known = new List<string> { Path.Combine(now, "Kept") };

            ScanResult result = RepositoryScan.Search(missing, addresses, known, new[] { root }, false);
            Assert.True(result.Early, "both found near the repository still there");
            Assert.Equal(Path.Combine(now, "A", "Game"), result.Matches[0].Candidates[0].Path, "by name and remote");
            Assert.Equal(Path.Combine(now, "B"), result.Matches[1].Candidates[0].Path, "moved the same way");

            missing.Add(Path.Combine(was, "Gone"));
            result = RepositoryScan.Search(missing, addresses, known, new[] { root }, false);
            Assert.True(!result.Early, "one never turns up, so the drives are walked to the end");
            Assert.Equal(0, result.Matches[2].Candidates.Count, "nothing for it");
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }
}
