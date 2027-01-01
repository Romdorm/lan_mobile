using System;
using System.IO;

namespace LanWebcam.VirtualCamera
{
    internal static class SettingsStore
    {
        private static string FilePath
        {
            get
            {
                string directory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "LAN Webcam");
                return Path.Combine(directory, "VirtualCamera.txt");
            }
        }

        public static string LoadUrl()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    return File.ReadAllText(FilePath).Trim();
                }
            }
            catch
            {
            }
            return "";
        }

        public static void SaveUrl(string address)
        {
            try
            {
                string path = FilePath;
                string directory = Path.GetDirectoryName(path);
                if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
                File.WriteAllText(path, address ?? "");
            }
            catch
            {
            }
        }
    }
}
