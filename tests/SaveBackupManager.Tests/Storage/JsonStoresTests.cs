using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using SaveBackupManager.Core.Models;
using SaveBackupManager.Core.Storage;
using SaveBackupManager.Tests.Helpers;

namespace SaveBackupManager.Tests.Storage;

public sealed class JsonStoresTests
{
    [Fact]
    public async Task JsonSettingsStore_ReturnsDefaultsWhenFileMissing()
    {
        using var fixture = new TempDirectoryFixture();
        using var store = new JsonSettingsStore(fixture.RootPath);

        var settings = await store.LoadAsync();

        Assert.Equal(1, settings.SchemaVersion);
        Assert.Equal(CompressionLevel.Fastest, settings.CompressionLevel);
        Assert.True(settings.CheckRunningProcesses);
        Assert.Null(settings.LastManifestUpdatedUtc);
    }

    [Fact]
    public async Task JsonSettingsStore_RoundTripsAtomicallyWithoutLeavingTmpFile()
    {
        using var fixture = new TempDirectoryFixture();
        using var store = new JsonSettingsStore(fixture.RootPath);

        var custom = new AppSettings
        {
            BackupRootPath = Path.Combine(fixture.RootPath, "Backups"),
            CompressionLevel = CompressionLevel.Optimal,
            CheckRunningProcesses = false,
            ManifestUrl = "https://example.com/manifest.json",
            LastManifestUpdatedUtc = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero)
        };

        await store.SaveAsync(custom);
        var loaded = await store.LoadAsync();

        Assert.Equal(custom.BackupRootPath, loaded.BackupRootPath);
        Assert.Equal(custom.CompressionLevel, loaded.CompressionLevel);
        Assert.Equal(custom.CheckRunningProcesses, loaded.CheckRunningProcesses);
        Assert.Equal(custom.ManifestUrl, loaded.ManifestUrl);
        Assert.Equal(custom.LastManifestUpdatedUtc, loaded.LastManifestUpdatedUtc);
        Assert.False(File.Exists(Path.Combine(fixture.RootPath, "settings.json.tmp")));
    }

    [Fact]
    public async Task JsonGameLibraryStore_ReturnsEmptyWhenMissingAndRoundTripsWithSchemaVersion()
    {
        using var fixture = new TempDirectoryFixture();
        using var store = new JsonGameLibraryStore(fixture.RootPath);

        var initial = await store.LoadAsync();
        Assert.Empty(initial);

        var games = new List<GameEntry>
        {
            new()
            {
                Id = "cyberpunk-2077",
                Name = "Cyberpunk 2077",
                SavePaths = [@"C:\Saves\CP2077"],
                ProcessNames = ["Cyberpunk2077"],
                ActiveProfile = "Modded",
                Profiles = ["Default", "Modded"],
                IsCustomGame = false,
                IsUserCustomized = true
            }
        };

        await store.SaveAsync(games);
        var loaded = await store.LoadAsync();

        Assert.Single(loaded);
        Assert.Equal("cyberpunk-2077", loaded[0].Id);
        Assert.Equal("Modded", loaded[0].ActiveProfile);
        Assert.True(loaded[0].IsUserCustomized);
        Assert.False(File.Exists(Path.Combine(fixture.RootPath, "games.json.tmp")));

        var rawJson = await File.ReadAllTextAsync(Path.Combine(fixture.RootPath, "games.json"));
        using var doc = JsonDocument.Parse(rawJson);
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
    }

    [Fact]
    public async Task ManifestRepository_LoadsEmbeddedGzippedManifestWithFullCatalog()
    {
        using var fixture = new TempDirectoryFixture();
        using var repo = new ManifestRepository(fixture.RootPath);

        var manifest = await repo.LoadAsync();

        Assert.Equal(1, manifest.SchemaVersion);
        Assert.True(manifest.Games.Count > 1000);
        var cyberpunk = Assert.Single(manifest.Games, g => g.Id == "cyberpunk-2077");
        Assert.Equal(1091500, cyberpunk.SteamAppId);
        Assert.Contains(manifest.Games, g => g.Id == "stellaris");
        Assert.Contains(manifest.Games, g => g.Id == "deus-ex-mankind-divided");
    }

    [Fact]
    public async Task ManifestRepository_PrefersCachedManifestWhenPresent()
    {
        using var fixture = new TempDirectoryFixture();
        var cachedManifest = new ManifestFile
        {
            SchemaVersion = 1,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            Games =
            [
                new ManifestEntry
                {
                    Id = "custom-cached-game",
                    Name = "Custom Cached Game",
                    SavePathTemplates = ["<winDocuments>/CachedGame"],
                    ProcessNames = ["CachedGame"]
                }
            ]
        };

        var json = JsonSerializer.Serialize(cachedManifest, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        fixture.CreateFile("manifest.json", json);

        using var repo = new ManifestRepository(fixture.RootPath);
        var loaded = await repo.LoadAsync();

        Assert.Single(loaded.Games);
        Assert.Equal("custom-cached-game", loaded.Games[0].Id);
    }

    [Fact]
    public async Task ManifestRepository_UpdateFromRemote_SavesManifestAndUpdatesSettingsTimestamp()
    {
        using var fixture = new TempDirectoryFixture();
        using var settingsStore = new JsonSettingsStore(fixture.RootPath);
        var remoteManifest = new ManifestFile
        {
            SchemaVersion = 1,
            UpdatedAtUtc = new DateTimeOffset(2026, 11, 30, 18, 0, 0, TimeSpan.Zero),
            Games =
            [
                new ManifestEntry
                {
                    Id = "remote-title",
                    Name = "Remote Title",
                    SavePathTemplates = ["<winSavedGames>/RemoteTitle"],
                    ProcessNames = ["RemoteTitle"]
                }
            ]
        };
        var payload = JsonSerializer.Serialize(remoteManifest, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            }));

        using var repo = new ManifestRepository(fixture.RootPath, httpClient);
        var settings = new AppSettings { ManifestUrl = "https://example.com/manifest.json" };

        var result = await repo.UpdateFromRemoteAsync(settings, settingsStore);

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.GameCount);
        Assert.NotNull(result.UpdatedAtUtc);
        Assert.Null(result.ErrorMessage);

        var loadedManifest = await repo.LoadAsync();
        Assert.Single(loadedManifest.Games);
        Assert.Equal("remote-title", loadedManifest.Games[0].Id);

        var updatedSettings = await settingsStore.LoadAsync();
        Assert.Equal(result.UpdatedAtUtc, updatedSettings.LastManifestUpdatedUtc);
    }

    [Fact]
    public async Task ManifestRepository_UpdateFromRemoteYaml_ParsesAndSavesConvertedManifest()
    {
        using var fixture = new TempDirectoryFixture();
        using var settingsStore = new JsonSettingsStore(fixture.RootPath);
        const string yamlPayload = """
            ---
            "Remote Yaml Game":
              files:
                "<home>/Saved Games/RemoteYamlGame/<storeUserId>":
                  tags:
                    - save
                  when:
                    - os: windows
              steam:
                id: 998877
            """;

        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(yamlPayload, Encoding.UTF8, "text/yaml")
            }));

        using var repo = new ManifestRepository(fixture.RootPath, httpClient);
        var settings = new AppSettings { ManifestUrl = "https://example.com/manifest.yaml" };

        var result = await repo.UpdateFromRemoteAsync(settings, settingsStore);

        Assert.True(result.Succeeded);
        Assert.Equal(1, result.GameCount);
        Assert.NotNull(result.UpdatedAtUtc);

        var loaded = await repo.LoadAsync();
        var game = Assert.Single(loaded.Games);
        Assert.Equal("remote-yaml-game", game.Id);
        Assert.Equal(998877, game.SteamAppId);
        Assert.Equal(["<winUserProfile>/Saved Games/RemoteYamlGame/<storeUserId>"], game.SavePathTemplates);
    }

    [Fact]
    public async Task ManifestRepository_UpdateFromRemote_HandlesHttpFailureGracefully()
    {
        using var fixture = new TempDirectoryFixture();
        using var settingsStore = new JsonSettingsStore(fixture.RootPath);

        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            throw new HttpRequestException("Network unavailable")));

        using var repo = new ManifestRepository(fixture.RootPath, httpClient);
        var settings = new AppSettings { ManifestUrl = "https://example.com/manifest.json" };

        var result = await repo.UpdateFromRemoteAsync(settings, settingsStore);

        Assert.False(result.Succeeded);
        Assert.Equal(0, result.GameCount);
        Assert.Null(result.UpdatedAtUtc);
        Assert.Contains("Network unavailable", result.ErrorMessage);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
