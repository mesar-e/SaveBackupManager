using SaveBackupManager.Core.Services;

namespace SaveBackupManager.Tests.Services;

public sealed class LudusaviManifestConverterTests
{
    [Fact]
    public void ConvertFromYaml_FiltersOsTagsRegistryAndNormalizesPathsAndSteamId()
    {
        const string yaml = """
            ---
            "God of War Ragnarök":
              files:
                "<base>/settings.ini":
                  tags:
                    - config
                  when:
                    - os: windows
                "<home>/Saved Games/God of War Ragnarök/<storeUserId>":
                  tags:
                    - config
                    - save
                  when:
                    - os: windows
                "<xdgData>/gowr":
                  tags:
                    - save
                  when:
                    - os: linux
              steam:
                id: 2322010
            "Linux Only Game":
              files:
                "<xdgData>/linux-game/saves":
                  tags:
                    - save
                  when:
                    - os: linux
              steam:
                id: 111111
            "Registry Only Game":
              registry:
                HKEY_CURRENT_USER/Software/TestGame:
                  tags:
                    - save
              steam:
                id: 222222
            "Config Only Game":
              files:
                "<winAppData>/ConfigOnly/settings.ini":
                  tags:
                    - config
                  when:
                    - os: windows
            "Untagged Unspecified OS Game":
              files:
                "<root>/userdata/<storeUserId>/337000/remote": {}
                "<winLocalAppData>/Test/Saves/**/*.sav": {}
                "<winDocuments>/SingleFileGame/profile.dat": {}
                "<winDocuments>/*.sav": {}
              steam:
                id: 337000
            "Test: Game":
              files:
                "<winSavedGames>/Test1":
                  tags:
                    - save
            "Test - Game":
              files:
                "<winSavedGames>/Test2":
                  tags:
                    - save
            """;

        var manifest = LudusaviManifestConverter.ConvertFromYaml(yaml);

        Assert.Equal(1, manifest.SchemaVersion);
        Assert.Equal(4, manifest.Games.Count);

        var gowr = Assert.Single(manifest.Games, g => g.Name == "God of War Ragnarök");
        Assert.Equal(2322010, gowr.SteamAppId);
        Assert.Equal(["<winUserProfile>/Saved Games/God of War Ragnarök/<storeUserId>"], gowr.SavePathTemplates);

        var untagged = Assert.Single(manifest.Games, g => g.Name == "Untagged Unspecified OS Game");
        Assert.Equal(337000, untagged.SteamAppId);
        Assert.Equal(
        [
            "<steamUserdata>/337000/remote",
            "<winLocalAppData>/Test/Saves",
            "<winDocuments>/SingleFileGame/profile.dat"
        ],
        untagged.SavePathTemplates);

        Assert.DoesNotContain(manifest.Games, g => g.Name == "Linux Only Game");
        Assert.DoesNotContain(manifest.Games, g => g.Name == "Registry Only Game");
        Assert.DoesNotContain(manifest.Games, g => g.Name == "Config Only Game");

        Assert.Contains(manifest.Games, g => g.Id == "test-game");
        Assert.Contains(manifest.Games, g => g.Id == "test-game-2");
    }

    [Fact]
    public void TryNormalizeLudusaviPath_RejectsBareDriveRootsBroadContainersAndMalformedPaths()
    {
        Assert.Null(LudusaviManifestConverter.TryNormalizeLudusaviPath("C:/*.TIM"));
        Assert.Null(LudusaviManifestConverter.TryNormalizeLudusaviPath("C:/"));
        Assert.Null(LudusaviManifestConverter.TryNormalizeLudusaviPath("<winDocuments>/*.sav"));
        Assert.Null(LudusaviManifestConverter.TryNormalizeLudusaviPath("<winUserProfile>/Documents/*"));
        Assert.Null(LudusaviManifestConverter.TryNormalizeLudusaviPath("HKEY_CURRENT_USER/Software/Test/Game"));
        Assert.Null(LudusaviManifestConverter.TryNormalizeLudusaviPath("persist.dat"));
        Assert.Null(LudusaviManifestConverter.TryNormalizeLudusaviPath("No save function available"));
        Assert.Null(LudusaviManifestConverter.TryNormalizeLudusaviPath("<home><home>/.prefs"));
        Assert.Null(LudusaviManifestConverter.TryNormalizeLudusaviPath("/AppData/Local/Game/Saves"));

        Assert.Equal(
            "<winUserProfile>/Documents/My Games/Test",
            LudusaviManifestConverter.TryNormalizeLudusaviPath("C:/Users/<osUserName>/Documents/My Games/Test/*"));
        Assert.Equal(
            "<winProgramData>/Studio/Game",
            LudusaviManifestConverter.TryNormalizeLudusaviPath("C:/ProgramData/Studio/Game"));
        Assert.Equal(
            "C:/TIM.SAV",
            LudusaviManifestConverter.TryNormalizeLudusaviPath("C:/TIM.SAV"));
    }
}
