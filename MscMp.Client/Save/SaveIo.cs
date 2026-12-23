using System;
using System.Collections.Generic;
using System.IO;
using MscMp.Shared;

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
        public static List<SaveFile> ReadAll()
        {
            var files = new List<SaveFile>();
            foreach (string name in WorldFiles.Names)
            {
                byte[] data;
                try { data = File.ReadAllBytes(Path.Combine(SaveDir, name)); }
                catch (FileNotFoundException)
                {
                    if (name == WorldFiles.Main) throw;
                    continue;
                }
                if (!WorldFiles.Valid(name, data.Length)) throw new IOException(name);
                files.Add(new SaveFile { Name = name, Data = data });
            }
            return files;
        }

        public static void WriteAll(List<SaveFile> files)
        {
            var names = new HashSet<string>();
            foreach (var f in files)
                if (!WorldFiles.Valid(f.Name, f.Data.Length) || !names.Add(f.Name))
                    throw new IOException("Некорректный файл мира: " + f.Name);
            if (!names.Contains(WorldFiles.Main)) throw new IOException("Нет основного файла мира");

            string dir = SaveDir;
            string id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff") + "-" + Guid.NewGuid().ToString("N");
            string staging = dir + "_mp_" + id;
            string backup = Path.Combine(BackupRoot, id);
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(staging);
            var installed = new List<string>();
            try
            {
                foreach (var file in files)
                    File.WriteAllBytes(Path.Combine(staging, file.Name), file.Data);

                // Копируем весь старый мир до первой замены, включая отсутствующие в новом файлы.
                string pendingBackup = Path.Combine(staging, "backup");
                Directory.CreateDirectory(pendingBackup);
                foreach (string name in WorldFiles.Names)
                {
                    string original = Path.Combine(dir, name);
                    if (File.Exists(original)) File.Copy(original, Path.Combine(pendingBackup, name));
                }
                Directory.CreateDirectory(BackupRoot);
                Directory.Move(pendingBackup, backup);
                try
                {
                    foreach (string name in WorldFiles.Names)
                    {
                        string original = Path.Combine(dir, name);
                        string source = Path.Combine(staging, name);
                        bool existed = File.Exists(Path.Combine(backup, name));
                        if (!names.Contains(name))
                        {
                            if (!existed) continue;
                            File.Delete(original);
                        }
                        else if (existed) File.Replace(source, original, null);
                        else File.Move(source, original);
                        installed.Add(name);
                    }
                }
                catch
                {
                    foreach (string name in installed)
                    {
                        string original = Path.Combine(dir, name);
                        string previous = Path.Combine(backup, name);
                        if (File.Exists(previous)) File.Copy(previous, original, true);
                        else File.Delete(original);
                    }
                    throw;
                }
            }
            finally
            {
                try { Directory.Delete(staging, true); } catch (IOException) { }
            }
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
                // Первую копию одиночного мира не ротируем.
                for (int i = 1; i < dirs.Length - keep; i++)
                    Directory.Delete(dirs[i], true);
            }
            catch { }
        }
    }
}
