using System;
using System.IO;

namespace FaceRec.Win
{
    /// <summary>记住用户上次选择的摄像头名称（%LocalAppData%\FaceRec\camera.txt）。</summary>
    internal static class CameraPreferences
    {
        private static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FaceRec", "camera.txt");

        public static string Load()
        {
            try
            {
                string path = FilePath;
                return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            }
            catch
            {
                return null;
            }
        }

        public static void Save(string name)
        {
            try
            {
                string path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, name ?? "");
            }
            catch { }
        }
    }
}
