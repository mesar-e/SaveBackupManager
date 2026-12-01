using SaveBackupManager.Core.Models;
using SaveBackupManager.Core.Services;
using SaveBackupManager.Tests.Helpers;

namespace SaveBackupManager.Tests.Services;

public sealed class ProcessLockCheckerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckAsync_UnlockedFiles_ReturnsClear(bool requireWriteAccess)
    {
        using var fixture = new TempDirectoryFixture();
        var dir = fixture.CreateSubDirectory("saves");
        fixture.CreateFile(Path.Combine("saves", "slot1.sav"), "save-data");

        var checker = new ProcessLockChecker(() => ["explorer"]);
        var result = await checker.CheckAsync(["Cyberpunk2077"], [dir], requireWriteAccess);

        Assert.False(result.IsBlocked);
        Assert.Empty(result.RunningProcesses);
        Assert.Empty(result.LockedFiles);
    }

    [Fact]
    public async Task CheckAsync_LockedFileDuringBackup_DetectsExclusiveLock()
    {
        using var fixture = new TempDirectoryFixture();
        var dir = fixture.CreateSubDirectory("saves");
        var filePath = fixture.CreateFile(Path.Combine("saves", "save.dat"), "locked-content");

        using var exclusiveLock = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var checker = new ProcessLockChecker(() => []);
        var result = await checker.CheckAsync([], [dir], requireWriteAccess: false);

        Assert.True(result.IsBlocked);
        Assert.Empty(result.RunningProcesses);
        Assert.Contains(filePath, result.LockedFiles);
    }

    [Fact]
    public async Task CheckAsync_SharedReadLockDuringRestore_DetectsWriteBlock()
    {
        using var fixture = new TempDirectoryFixture();
        var dir = fixture.CreateSubDirectory("saves");
        var filePath = fixture.CreateFile(Path.Combine("saves", "save.dat"), "shared-read-content");

        using var sharedReader = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        var checker = new ProcessLockChecker(() => []);
        var result = await checker.CheckAsync([], [dir], requireWriteAccess: true);

        Assert.True(result.IsBlocked);
        Assert.Empty(result.RunningProcesses);
        Assert.Contains(filePath, result.LockedFiles);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckAsync_NormalizesAndMatchesRunningProcesses(bool requireWriteAccess)
    {
        using var fixture = new TempDirectoryFixture();
        var dir = fixture.CreateSubDirectory("saves");
        fixture.CreateFile(Path.Combine("saves", "save.dat"), "ok");

        var checker = new ProcessLockChecker(() => ["Cyberpunk2077", "explorer"]);
        var result = await checker.CheckAsync(
            [" cyberpunk2077.exe ", "STELLARIS", "CYBERPUNK2077"],
            [dir],
            requireWriteAccess);

        Assert.True(result.IsBlocked);
        Assert.Single(result.RunningProcesses);
        Assert.Equal("cyberpunk2077", result.RunningProcesses[0], StringComparer.OrdinalIgnoreCase);
        Assert.Empty(result.LockedFiles);
    }

    [Fact]
    public async Task CheckAsync_NoProcessesAndMissingPath_ReturnsClear()
    {
        using var fixture = new TempDirectoryFixture();
        var missingPath = Path.Combine(fixture.RootPath, "missing-saves");

        var checker = new ProcessLockChecker(() => ["explorer"]);
        var result = await checker.CheckAsync([], [missingPath], requireWriteAccess: true);

        Assert.Equal(LockCheckResult.Clear, result);
    }
}
