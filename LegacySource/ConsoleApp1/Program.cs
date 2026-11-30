using System;
using System.IO;
using System.Text.Json;
using System.Collections.Generic;

// 1. Read the JSON file
string jsonFilePath = "games.json";
string jsonString = File.ReadAllText(jsonFilePath);

// 2. Deserialize the JSON into objects
List<GameConfig> games = JsonSerializer.Deserialize<List<GameConfig>>(jsonString);

string backupRootFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "GameBackups");
Directory.CreateDirectory(backupRootFolder);

// 3. Loop through every game in the JSON file
foreach (GameConfig game in games)
{
    string actualSavePath = Environment.ExpandEnvironmentVariables(game.SavePath);
    
    // 1. Generate a path-safe timestamp (e.g., "2026-08-14_17-43-16")
    string timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
    
    // 2. Nest the backup inside a specific game folder, then the date folder
    // Example: Documents\GameBackups\Cyberpunk 2077\2026-08-14_17-43-16
    string gameBackupFolder = Path.Combine(backupRootFolder, game.GameName, timestamp);

    Console.WriteLine($"\nChecking {game.GameName}...");

    if (Directory.Exists(actualSavePath))
    {
        // 3. Call your recursive helper method to copy the raw, unzipped files
        CopyDirectoryContents(actualSavePath, gameBackupFolder);
        
        Console.WriteLine($"Success: Backed up {game.GameName} to the {timestamp} folder!");
    }
    else
    {
        Console.WriteLine($"Skipped: Could not find folder at {actualSavePath}");
    }
}

// ==========================================
//             HELPER METHODS
// ==========================================

// This function handles the heavy lifting of digging through subfolders
static void CopyDirectoryContents(string sourceDir, string targetDir)
{
    // Ensure the target directory exists
    Directory.CreateDirectory(targetDir);

    // Step A: Copy all standalone files in the current directory
    foreach (string file in Directory.GetFiles(sourceDir))
    {
        string fileName = Path.GetFileName(file);
        string destFile = Path.Combine(targetDir, fileName);
        File.Copy(file, destFile, true); 
    }

    // Step B: Find all subdirectories, and recursively call this exact same function
    foreach (string subFolder in Directory.GetDirectories(sourceDir))
    {
        string folderName = Path.GetFileName(subFolder);
        string destFolder = Path.Combine(targetDir, folderName);
        CopyDirectoryContents(subFolder, destFolder); 
    }
}

// ==========================================
//               MODELS
// ==========================================

public class GameConfig
{
    public string GameName { get; set; } = string.Empty;
    public string SavePath { get; set; } = string.Empty;
}