using System.Net;
using System.Text;
using SaveBackupManager.Core.Models;
using SaveBackupManager.Core.Services;
using SaveBackupManager.Tests.Helpers;

namespace SaveBackupManager.Tests.Services;

public sealed class CoverArtServiceTests
{
    [Fact]
    public async Task ResolveCoverImagePathAsync_PrefersExistingCustomCoverPath()
    {
        using var fixture = new TempDirectoryFixture();
        var cacheDir = fixture.CreateSubDirectory("cache");
        var customFile = fixture.CreateFile("custom-art.png", "png-bytes");
        fixture.CreateFile(Path.Combine("cache", "cyberpunk-2077.jpg"), "cached-bytes");

        var httpCalls = 0;
        using var httpClient = new HttpClient(new StubHttpHandler(_ =>
        {
            httpCalls++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        using var service = new CoverArtService(cacheDir, [], httpClient);
        var game = new GameEntry
        {
            Id = "cyberpunk-2077",
            Name = "Cyberpunk 2077",
            SteamAppId = 1091500,
            CustomCoverPath = customFile
        };

        var resolved = await service.ResolveCoverImagePathAsync(game);

        Assert.Equal(customFile, resolved);
        Assert.Equal(0, httpCalls);
    }

    [Fact]
    public async Task ResolveCoverImagePathAsync_LocalCacheHitSkipsHttpCalls()
    {
        using var fixture = new TempDirectoryFixture();
        var cacheDir = fixture.CreateSubDirectory("cache");
        var cachedFile = fixture.CreateFile(Path.Combine("cache", "elden-ring.jpg"), "cached-jpg");

        var httpCalls = 0;
        using var httpClient = new HttpClient(new StubHttpHandler(_ =>
        {
            httpCalls++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        using var service = new CoverArtService(cacheDir, [], httpClient);
        var game = new GameEntry
        {
            Id = "elden-ring",
            Name = "Elden Ring",
            SteamAppId = 1245620
        };

        var resolved = await service.ResolveCoverImagePathAsync(game);

        Assert.Equal(cachedFile, resolved);
        Assert.Equal(0, httpCalls);
    }

    [Fact]
    public async Task ResolveCoverImagePathAsync_FetchesFromSteamCdnAndWritesAtomically()
    {
        using var fixture = new TempDirectoryFixture();
        var cacheDir = fixture.CreateSubDirectory("cache");
        var expectedBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02 };

        using var httpClient = new HttpClient(new StubHttpHandler(req =>
        {
            if (req.RequestUri?.AbsoluteUri.Contains("/1091500/header.jpg", StringComparison.Ordinal) == true)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(expectedBytes)
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        using var service = new CoverArtService(cacheDir, [], httpClient);
        var game = new GameEntry
        {
            Id = "cyberpunk-2077",
            Name = "Cyberpunk 2077",
            SteamAppId = 1091500
        };

        var resolved = await service.ResolveCoverImagePathAsync(game);
        var expectedCachePath = Path.Combine(cacheDir, "cyberpunk-2077.jpg");

        Assert.Equal(expectedCachePath, resolved);
        Assert.True(File.Exists(expectedCachePath));
        Assert.False(File.Exists(expectedCachePath + ".tmp"));
        Assert.Equal(expectedBytes, await File.ReadAllBytesAsync(expectedCachePath));
    }

    [Fact]
    public async Task ResolveCoverImagePathAsync_OfflineHttpFailureReturnsNullGracefullyAndCachesSessionMiss()
    {
        using var fixture = new TempDirectoryFixture();
        var cacheDir = fixture.CreateSubDirectory("cache");

        var httpCalls = 0;
        using var httpClient = new HttpClient(new StubHttpHandler(_ =>
        {
            httpCalls++;
            throw new HttpRequestException("Offline");
        }));

        using var service = new CoverArtService(cacheDir, [], httpClient);
        var game = new GameEntry
        {
            Id = "hollow-knight",
            Name = "Hollow Knight",
            SteamAppId = 367520
        };

        var first = await service.ResolveCoverImagePathAsync(game);
        var callsAfterFirst = httpCalls;
        var second = await service.ResolveCoverImagePathAsync(game);

        Assert.Null(first);
        Assert.Null(second);
        Assert.True(callsAfterFirst > 0);
        Assert.Equal(callsAfterFirst, httpCalls);
        Assert.False(File.Exists(Path.Combine(cacheDir, "hollow-knight.jpg.tmp")));
    }

    [Fact]
    public async Task ResolveCoverImagePathAsync_FindsLocalSteamLibraryCacheBeforeHttp()
    {
        using var fixture = new TempDirectoryFixture();
        var cacheDir = fixture.CreateSubDirectory("cache");
        var steamLibCache = fixture.CreateSubDirectory("Steam", "appcache", "librarycache");
        var localHeader = fixture.CreateFile(Path.Combine("Steam", "appcache", "librarycache", "337000_header.jpg"), "local-steam");

        var httpCalls = 0;
        using var httpClient = new HttpClient(new StubHttpHandler(_ =>
        {
            httpCalls++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        using var service = new CoverArtService(cacheDir, [steamLibCache], httpClient);
        var game = new GameEntry
        {
            Id = "deus-ex-mankind-divided",
            Name = "Deus Ex: Mankind Divided",
            SteamAppId = 337000
        };

        var resolved = await service.ResolveCoverImagePathAsync(game);

        Assert.Equal(localHeader, resolved);
        Assert.Equal(0, httpCalls);
    }

    [Fact]
    public async Task ResolveCoverImagePathAsync_CustomGameWithoutSteamId_SearchesStoreAndCachesCover()
    {
        using var fixture = new TempDirectoryFixture();
        var cacheDir = fixture.CreateSubDirectory("cache");
        var coverBytes = Encoding.UTF8.GetBytes("jpeg-payload");

        using var httpClient = new HttpClient(new StubHttpHandler(req =>
        {
            var url = req.RequestUri?.AbsoluteUri ?? string.Empty;
            if (url.Contains("storesearch", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"items":[{"id":367520,"name":"Hollow Knight"}]}""", Encoding.UTF8, "application/json")
                };
            }

            if (url.Contains("/367520/header.jpg", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(coverBytes)
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        using var service = new CoverArtService(cacheDir, [], httpClient);
        var customGame = new GameEntry
        {
            Id = "hollow-knight",
            Name = "Hollow Knight",
            IsCustomGame = true
        };

        var resolved = await service.ResolveCoverImagePathAsync(customGame);

        Assert.Equal(Path.Combine(cacheDir, "hollow-knight.jpg"), resolved);
        Assert.Equal(coverBytes, await File.ReadAllBytesAsync(resolved!));
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
