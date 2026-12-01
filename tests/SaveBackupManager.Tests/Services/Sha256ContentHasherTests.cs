using SaveBackupManager.Core.Services;
using SaveBackupManager.Tests.Helpers;

namespace SaveBackupManager.Tests.Services;

public sealed class Sha256ContentHasherTests
{
    private readonly Sha256ContentHasher _hasher = new();

    [Fact]
    public async Task ComputeHashAsync_IsDeterministicAcrossIdenticalDirectories()
    {
        using var fixture = new TempDirectoryFixture();
        var dirA = fixture.CreateSubDirectory("dirA");
        var dirB = fixture.CreateSubDirectory("dirB");

        fixture.CreateFile(Path.Combine("dirA", "profile.dat"), "save-header");
        fixture.CreateFile(Path.Combine("dirA", "sub", "slot1.bin"), "payload-123");

        fixture.CreateFile(Path.Combine("dirB", "sub", "slot1.bin"), "payload-123");
        fixture.CreateFile(Path.Combine("dirB", "profile.dat"), "save-header");

        var hashA = await _hasher.ComputeHashAsync([dirA]);
        var hashB = await _hasher.ComputeHashAsync([dirB]);

        Assert.Equal(64, hashA.Length);
        Assert.Matches("^[0-9a-f]{64}$", hashA);
        Assert.Equal(hashA, hashB);
    }

    [Fact]
    public async Task ComputeHashAsync_DetectsSingleByteContentChangeInNestedFile()
    {
        using var fixture = new TempDirectoryFixture();
        var dir = fixture.CreateSubDirectory("saves");
        var nested = fixture.CreateFile(Path.Combine("saves", "nested", "data.bin"), "ABCD");

        var originalHash = await _hasher.ComputeHashAsync([dir]);

        await File.WriteAllTextAsync(nested, "ABCE");
        var modifiedHash = await _hasher.ComputeHashAsync([dir]);

        Assert.NotEqual(originalHash, modifiedHash);
    }

    [Fact]
    public async Task ComputeHashAsync_DetectsFileRenameAndSubfolderMove()
    {
        using var fixture = new TempDirectoryFixture();
        var dir = fixture.CreateSubDirectory("saves");
        var file = fixture.CreateFile(Path.Combine("saves", "slot1.sav"), "identical-content");

        var initialHash = await _hasher.ComputeHashAsync([dir]);

        var renamed = Path.Combine(dir, "slot2.sav");
        File.Move(file, renamed);
        var renamedHash = await _hasher.ComputeHashAsync([dir]);

        var subDir = fixture.CreateSubDirectory("saves", "archive");
        var moved = Path.Combine(subDir, "slot2.sav");
        File.Move(renamed, moved);
        var movedHash = await _hasher.ComputeHashAsync([dir]);

        Assert.NotEqual(initialHash, renamedHash);
        Assert.NotEqual(renamedHash, movedHash);
        Assert.NotEqual(initialHash, movedHash);
    }

    [Fact]
    public async Task ComputeHashAsync_DetectsZeroByteFileAdditionAndDeletion()
    {
        using var fixture = new TempDirectoryFixture();
        var dir = fixture.CreateSubDirectory("saves");
        fixture.CreateFile(Path.Combine("saves", "main.sav"), "abc");

        var baseline = await _hasher.ComputeHashAsync([dir]);

        var emptyFile = Path.Combine(dir, "marker.empty");
        await File.WriteAllBytesAsync(emptyFile, []);
        var withEmpty = await _hasher.ComputeHashAsync([dir]);

        Assert.NotEqual(baseline, withEmpty);

        File.Delete(emptyFile);
        var afterDelete = await _hasher.ComputeHashAsync([dir]);

        Assert.Equal(baseline, afterDelete);
    }

    [Fact]
    public async Task ComputeHashAsync_IsSensitiveToMultiSlotOrdering()
    {
        using var fixture = new TempDirectoryFixture();
        var slotA = fixture.CreateSubDirectory("slotA");
        var slotB = fixture.CreateSubDirectory("slotB");
        fixture.CreateFile(Path.Combine("slotA", "save.dat"), "AAA");
        fixture.CreateFile(Path.Combine("slotB", "save.dat"), "BBB");

        var hashAB = await _hasher.ComputeHashAsync([slotA, slotB]);
        var hashBA = await _hasher.ComputeHashAsync([slotB, slotA]);

        Assert.NotEqual(hashAB, hashBA);
    }

    [Fact]
    public async Task ComputeHashAsync_EmptyAndMissingSlots_DoNotThrowAndProduceDistinctHashes()
    {
        using var fixture = new TempDirectoryFixture();
        var emptyDir = fixture.CreateSubDirectory("empty");
        var missingDir = Path.Combine(fixture.RootPath, "does-not-exist");

        var emptyHash1 = await _hasher.ComputeHashAsync([emptyDir]);
        var emptyHash2 = await _hasher.ComputeHashAsync([emptyDir]);
        var missingHash1 = await _hasher.ComputeHashAsync([missingDir]);
        var missingHash2 = await _hasher.ComputeHashAsync([missingDir]);

        Assert.Equal(emptyHash1, emptyHash2);
        Assert.Equal(missingHash1, missingHash2);
        Assert.NotEqual(emptyHash1, missingHash1);
    }

    [Fact]
    public async Task ComputeHashAsync_IgnoresVolatileFileTimestamps()
    {
        using var fixture = new TempDirectoryFixture();
        var dir = fixture.CreateSubDirectory("saves");
        var file = fixture.CreateFile(Path.Combine("saves", "player.sav"), "unchanged-save-bytes");

        var before = await _hasher.ComputeHashAsync([dir]);

        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(5));
        File.SetLastAccessTimeUtc(file, DateTime.UtcNow.AddDays(10));

        var after = await _hasher.ComputeHashAsync([dir]);

        Assert.Equal(before, after);
    }
}
