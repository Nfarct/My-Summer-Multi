using System;
using System.Collections.Generic;
using System.IO;

namespace MscMp.Client.Save
{
    /// <summary>
    /// Доступ к файлам сейва игры. MSC хранит сейв в
    /// %USERPROFILE%\AppData\LocalLow\Amistech\My Summer Car\
    /// (набор файлов, точный список — аудит). Класс читает/пишет папку целиком.
    /// </summary>
    public static class SaveIo
    {
        public static string SaveDir
        {
            get
            {
                string profile = Environment.GetEnvironmentVariable("USERPROFILE");
                if (string.IsNullOrEmpty(profile))
                    profile = Environment.GetFolderPath(Environment.SpecialFolder.Personal) + "\\..";
                return Path.Combine(Path.Combine(Path.Combine(profile, "AppData"), "LocalLow"),
                    Path.Combine("Amistech", "My Summer Car"));
            }
        }

        public sealed class SaveFile
        {
            public string Name;
            public byte[] Data;
        }

        /// <summary>
        /// Файлы сейва мира (подтверждено аудитом). options.txt (настройки игры)
        /// и Mods.txt (MSCLoader) не переносим — они локальные для клиента.
        /// </summary>
        private static readonly string[] SaveFiles =
        {
            "defaultES2File.txt", "items.txt", "graveyard.txt", "trophies.txt"
        };

        /// <summary>Прочитать все файлы сейва.</summary>
        public static List<SaveFile> ReadAll()
        {
            var result = new List<SaveFile>();
            string dir = SaveDir;
            if (!Directory.Exists(dir)) return result;

            foreach (var name in SaveFiles)
            {
                string path = Path.Combine(dir, name);
                if (!File.Exists(path)) continue;
                try
                {
                    result.Add(new SaveFile { Name = name, Data = File.ReadAllBytes(path) });
                }
                catch { }
            }
            return result;
        }

        public static void WriteAll(List<SaveFile> files)
        {
            if (files.Count == 0) return;
            string dir = SaveDir;
            string staging = dir + "_mp_" + Guid.NewGuid().ToString("N");
            // Резервная копия своего сейва — в постоянной папке (раньше удалялась вместе со staging,
            // и одиночный сейв игрока пропадал безвозвратно после первого входа на сервер).
            string backup = Path.Combine(BackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(staging);
            Directory.CreateDirectory(backup);
            var prepared = new List<string>();
            var installed = new List<string>();
            foreach (var file in files)
            {
                if (Array.IndexOf(SaveFiles, file.Name) < 0)
                    throw new IOException("Unknown save file: " + file.Name);
                File.WriteAllBytes(Path.Combine(staging, file.Name), file.Data);
                string original = Path.Combine(dir, file.Name);
                if (File.Exists(original)) File.Copy(original, Path.Combine(backup, file.Name));
                prepared.Add(file.Name);
            }

            try
            {
                foreach (var name in prepared)
                {
                    string original = Path.Combine(dir, name);
                    string source = Path.Combine(staging, name);
                    if (File.Exists(original)) File.Replace(source, original, null);
                    else File.Move(source, original);
                    installed.Add(name);
                }
            }
            catch
            {
                foreach (var name in installed)
                {
                    string original = Path.Combine(dir, name);
                    string previous = Path.Combine(backup, name);
                    if (File.Exists(previous)) File.Copy(previous, original, true);
                    else File.Delete(original);
                }
                throw;
            }
            try { Directory.Delete(staging, true); } catch (IOException) { }
            PruneBackups(10);
        }

        /// <summary>Папка с резервными копиями локального сейва (до перезаписи миром сервера).</summary>
        public static string BackupRoot
        {
            get { return SaveDir + "_mp_backup"; }
        }

        private static void PruneBackups(int keep)
        {
            try
            {
                var dirs = Directory.GetDirectories(BackupRoot);
                Array.Sort(dirs, StringComparer.Ordinal);
                for (int i = 0; i < dirs.Length - keep; i++)
                    Directory.Delete(dirs[i], true);
            }
            catch { }
        }
    }
}
