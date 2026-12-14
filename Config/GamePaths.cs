using System;
using System.IO;

namespace Vintagestory.API.Config
{
    public static class GamePaths
    {
        public static string AllowedNameChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz1234567890_-";

        public static string DataPath;
        public static string? CustomLogPath;
        public static string AssetsPath { get; private set; }
        public static string ApplicationData { get; private set; }
        public static string UserProfile { get; private set; }

        static GamePaths()
        {
            ApplicationData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            UserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);

            if (RuntimeEnv.IsDevEnvironment)
            {
                DataPath = AppDomain.CurrentDomain.BaseDirectory;
                AssetsPath = Path.GetFullPath(Path.Join(Binaries, "..", "..", "assets"));
            }
            else
            {
                DataPath = Path.Join(ApplicationData, "VintagestoryData");
                AssetsPath = RuntimeEnv.OS switch
                {
                    OS.Mac => Path.GetFullPath(Path.Join(Binaries, "..", "Resources", "assets")),
                    _ => Path.Join(Binaries, "assets")
                };
            }
        }

        public static string Binaries => AppDomain.CurrentDomain.BaseDirectory;
        public static string BinariesMods => Path.Join(Binaries, "Mods");
        public static string BinariesLib => Path.Join(Binaries, "Lib");

        public static string Config => DataPath;
        public static string ModConfig => Path.Join(DataPath, "ModConfig");
        public static string Cache => Path.Join(DataPath, "Cache");
        public static string Saves => Path.Join(DataPath, "Saves");
        public static string OldSaves => Path.Join(DataPath, "OldSaves");
        public static string BackupSaves => Path.Join(DataPath, "BackupSaves");
        public static string PlayerData => Path.Join(DataPath, "Playerdata");
        public static string Backups => Path.Join(DataPath, "Backups");
        public static string Logs => CustomLogPath ?? Path.Join(DataPath, "Logs");
        public static string Macros => Path.Join(DataPath, "Macros");
        public static string Screenshots => Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.DoNotVerify), "Vintagestory");
        public static string Videos => Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos, Environment.SpecialFolderOption.DoNotVerify), "Vintagestory");
        public static string DataPathMods => Path.Join(DataPath, "Mods");
        public static string DataPathServerMods => Path.Join(DataPath, "ModsByServer");


        public static string DefaultSaveFilenameWithoutExtension = "default";


        public static void EnsurePathExists(string path)
        {
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }
        }

        public static void EnsurePathsExist()
        {
            if (!Directory.Exists(Config))
            {
                if (RuntimeEnv.OS == OS.Mac)
                {
                    var newPath = Path.Join(ApplicationData, "VintagestoryData");
                    // in Net8 the ApplicationData folder on mac was moved from /Users/username/.config to /Users/username/Library/Application Support
                    // if we are using the new path then we need to move, if we use a custom path (--dataPath) then lets not move files
                    if (Config.Equals(newPath))
                    {
                        var oldPath = Path.Join(UserProfile, ".config", "VintagestoryData");
                        if (Directory.Exists(oldPath))
                        {
                            Directory.Move(oldPath, Config);
                        }
                    }
                }
                Directory.CreateDirectory(Config);
            }

            if (!Directory.Exists(Cache))
            {
                Directory.CreateDirectory(Cache);
            }
            if (!Directory.Exists(Saves))
            {
                Directory.CreateDirectory(Saves);
            }
            if (!Directory.Exists(BackupSaves))
            {
                Directory.CreateDirectory(BackupSaves);
            }
            if (!Directory.Exists(PlayerData))
            {
                Directory.CreateDirectory(PlayerData);
            }
            if (!Directory.Exists(Backups))
            {
                Directory.CreateDirectory(Backups);
            }
            if (!Directory.Exists(Logs))
            {
                Directory.CreateDirectory(Logs);
            }
            if (!Directory.Exists(Macros))
            {
                Directory.CreateDirectory(Macros);
            }

            if (!Directory.Exists(DataPathMods))
            {
                Directory.CreateDirectory(DataPathMods);
            }

            if (!File.Exists(Path.Join(DataPathMods, "Creating_Mods.txt")) && File.Exists(Path.Join(Binaries, "Creating_Mods.txt")))
            {
                File.Copy(Path.Join(Binaries, "Creating_Mods.txt"),Path.Join(DataPathMods, "Creating_Mods.txt"));
            }
        }

        public static bool IsValidName(string s)
        {
            if (s.Length < 1 || s.Length > 128)
            {
                return false;
            }
            for (int i = 0; i < s.Length; i++)
            {
                if (!AllowedNameChars.Contains(s[i].ToString()))
                {
                    return false;
                }
            }
            return true;
        }


        public static string ReplaceInvalidChars(string filename)
        {
            return string.Join("_", filename.Split(Path.GetInvalidFileNameChars()));
        }


        /// <summary>
        /// Remove username from paths printed in log files
        /// </summary>
        /// <param name="path"></param>
        /// <returns></returns>
        public static string RemoveUsername(string path)
        {
            if (RuntimeEnv.OS == OS.Windows && !string.IsNullOrEmpty(ApplicationData))
            {
                return path.Replace(ApplicationData, "%appdata%");
            }

            if (string.IsNullOrEmpty(UserProfile)) return path;

            return RuntimeEnv.OS switch
            {
                OS.Windows => path.Replace(UserProfile, "%userprofile%"),
                OS.Linux or OS.Mac => path.Replace(UserProfile, "~"),
                _ => path
            };
        }

    }
}
