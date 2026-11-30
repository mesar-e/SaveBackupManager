using SaveBackupManager.Core.Services;
using SaveBackupManager.Tests.Helpers;

namespace SaveBackupManager.Tests.Services;

public sealed class PathResolverTests
{
    [Fact]
    public void ResolvePaths_ExpandsAllWindowsKnownPlaceholders()
    {
        using var fixture = new TempDirectoryFixture();
        var env = new PathResolverEnvironment
        {
            UserProfile = Path.Combine(fixture.RootPath, "User"),
            Documents = Path.Combine(fixture.RootPath, "User", "Documents"),
            AppData = Path.Combine(fixture.RootPath, "User", "AppData", "Roaming"),
            LocalAppData = Path.Combine(fixture.RootPath, "User", "AppData", "Local"),
            LocalAppDataLow = Path.Combine(fixture.RootPath, "User", "AppData", "LocalLow"),
            SavedGames = Path.Combine(fixture.RootPath, "User", "Saved Games"),
            Public = Path.Combine(fixture.RootPath, "Public")
        };

        var resolver = new PathResolver(env);

        var resolved = resolver.ResolvePaths(
        [
            "<winUserProfile>/CustomSave",
            "<winDocuments>/My Games/GameA",
            "<winAppData>/GameB",
            "<winLocalAppData>/GameC",
            "<winLocalAppDataLow>/GameD",
            "<winSavedGames>/GameE",
            "<winPublic>/GameF"
        ]);

        Assert.Equal(7, resolved.Count);
        Assert.Equal(Path.Combine(env.UserProfile, "CustomSave"), resolved[0]);
        Assert.Equal(Path.Combine(env.Documents, "My Games", "GameA"), resolved[1]);
        Assert.Equal(Path.Combine(env.AppData, "GameB"), resolved[2]);
        Assert.Equal(Path.Combine(env.LocalAppData, "GameC"), resolved[3]);
        Assert.Equal(Path.Combine(env.LocalAppDataLow, "GameD"), resolved[4]);
        Assert.Equal(Path.Combine(env.SavedGames, "GameE"), resolved[5]);
        Assert.Equal(Path.Combine(env.Public, "GameF"), resolved[6]);
    }

    [Fact]
    public void ResolvePaths_ExpandsEnvironmentVariablesViaDelegate()
    {
        using var fixture = new TempDirectoryFixture();
        var env = new PathResolverEnvironment
        {
            ExpandEnvironmentVariables = input =>
                input.Replace("%CUSTOM_ROOT%", fixture.RootPath, StringComparison.OrdinalIgnoreCase)
        };

        var resolver = new PathResolver(env);
        var resolved = resolver.ResolvePaths([@"%CUSTOM_ROOT%\Saves\Slot1"]);

        Assert.Single(resolved);
        Assert.Equal(Path.Combine(fixture.RootPath, "Saves", "Slot1"), resolved[0]);
    }

    [Fact]
    public void ResolvePaths_SteamUserdata_ExpandsNumericAccountsAndSkipsNonNumeric()
    {
        using var fixture = new TempDirectoryFixture();
        var steamRoot = fixture.CreateSubDirectory("Steam", "userdata");
        fixture.CreateSubDirectory("Steam", "userdata", "111111");
        fixture.CreateSubDirectory("Steam", "userdata", "222222");
        fixture.CreateSubDirectory("Steam", "userdata", "anonymous");
        fixture.CreateSubDirectory("Steam", "userdata", "ac");

        var env = new PathResolverEnvironment
        {
            SteamUserdataRoots = [steamRoot]
        };

        var resolver = new PathResolver(env);
        var resolved = resolver.ResolvePaths(["<steamUserdata>/337000/remote"]);

        Assert.Equal(2, resolved.Count);
        Assert.Contains(Path.Combine(steamRoot, "111111", "337000", "remote"), resolved);
        Assert.Contains(Path.Combine(steamRoot, "222222", "337000", "remote"), resolved);
    }

    [Fact]
    public void ResolvePaths_SteamUserdata_ReturnsEmptyWhenNoSteamRootExists()
    {
        var env = new PathResolverEnvironment
        {
            SteamUserdataRoots = []
        };

        var resolver = new PathResolver(env);
        var resolved = resolver.ResolvePaths(["<steamUserdata>/337000/remote"]);

        Assert.Empty(resolved);
    }

    [Fact]
    public void ResolvePaths_NormalizesSeparatorsDeduplicatesAndSkipsUnresolvedTokens()
    {
        using var fixture = new TempDirectoryFixture();
        var env = new PathResolverEnvironment
        {
            SavedGames = Path.Combine(fixture.RootPath, "Saved Games")
        };

        var resolver = new PathResolver(env);
        var resolved = resolver.ResolvePaths(
        [
            "<winSavedGames>/CD Projekt Red/Cyberpunk 2077/",
            "<WINSAVEDGAMES>\\cd projekt red\\cyberpunk 2077\\",
            "<unknownToken>/SomePath",
            "   ",
            ""
        ]);

        if (OperatingSystem.IsWindows())
        {
            Assert.Single(resolved);
        }
        else
        {
            Assert.Equal(2, resolved.Count);
        }

        Assert.Equal(Path.Combine(env.SavedGames, "CD Projekt Red", "Cyberpunk 2077"), resolved[0]);
        Assert.DoesNotContain(resolved, p => p.Contains("unknownToken", StringComparison.OrdinalIgnoreCase));
    }
}
