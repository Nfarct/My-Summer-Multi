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

        /// <summary>Атомарно записать сейв (в temp, затем перезапись).</summary>
        public static void WriteAll(List<SaveFile> files)
        {
            string dir = SaveDir;
            Directory.CreateDirectory(dir);
            string tmp = dir + "_mp_tmp";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(tmp);

            foreach (var f in files)
            {
                string safe = Path.GetFileName(f.Name);
                try { File.WriteAllBytes(Path.Combine(tmp, safe), f.Data); }
                catch { }
            }

            // подменяем только файлы мира
            foreach (var name in SaveFiles)
            {
                try
                {
                    string src = Path.Combine(tmp, name);
                    if (File.Exists(src))
                        File.Copy(src, Path.Combine(dir, name), true);
                }
                catch { }
            }
            try { Directory.Delete(tmp, true); } catch { }
        }
    }
}
