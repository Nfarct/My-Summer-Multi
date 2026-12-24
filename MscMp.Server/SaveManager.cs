using System;
using System.Collections.Generic;
using System.IO;
using MscMp.Shared;
using System.Security.Cryptography;

namespace MscMp.Server
{
    /// <summary>
    /// Хранение сейва мира на сервере. Сейв — набор файлов из папки сохранений игры.
    /// Входящий сейв пишется во временную папку и атомарно подменяет текущий.
    /// </summary>
    public sealed class SaveManager
    {
        public sealed class SaveFile
        {
            public string Name;
            public byte[] Data;
            public byte[] Sha256;
        }

        private readonly string _dir;
        private readonly object _gate = new object();

        public SaveManager(string dataDir, string worldName)
        {
            _dir = Path.Combine(dataDir, worldName);
            if (!Directory.Exists(_dir) && Directory.Exists(_dir + ".previous"))
                Directory.Move(_dir + ".previous", _dir);
            Directory.CreateDirectory(_dir);
        }

        /// <summary>
        /// Имя игрока, чей сейв является миром (первый заливший). Сейв от другого
        /// игрока принимается, только если он на сервере один — иначе передача
        /// authority после выхода хоста затирала бы мир чужой (неполной) копией.
        /// </summary>
        public string HostName
        {
            get
            {
                lock (_gate)
                {
                    try { return File.Exists(_dir + ".host") ? File.ReadAllText(_dir + ".host").Trim() : null; }
                    catch { return null; }
                }
            }
            set
            {
                lock (_gate)
                {
                    try { File.WriteAllText(_dir + ".host", value ?? string.Empty); }
                    catch (Exception e) { Log.Warn("Не удалось записать хоста мира: " + e.Message); }
                }
            }
        }

        public bool HasSave()
        {
            lock (_gate)
                return Directory.Exists(_dir) && Array.Exists(Directory.GetFiles(_dir),
                    path => WorldFiles.Names.Contains(Path.GetFileName(path)));
        }

        public List<SaveFile> LoadAll()
        {
            var result = new List<SaveFile>();
            lock (_gate)
            {
                foreach (var path in Directory.GetFiles(_dir))
                {
                    var name = Path.GetFileName(path);
                    if (!WorldFiles.Names.Contains(name)) continue;
                    byte[] data = File.ReadAllBytes(path);
                    if (!WorldFiles.Valid(name, data.Length)) throw new InvalidDataException(name);
                    result.Add(new SaveFile { Name = name, Data = data, Sha256 = SHA256.HashData(data) });
                }
                if (HasSave() && !result.Exists(f => f.Name == WorldFiles.Main))
                    throw new InvalidDataException("В мире отсутствует " + WorldFiles.Main);
            }
            return result;
        }

        /// <summary>Атомарно заменить сейв мира.</summary>
        public byte[] ReadNetworkState()
        {
            lock (_gate)
            {
                string path = Path.Combine(_dir, "network.v1");
                if (!File.Exists(path) || new FileInfo(path).Length > 8 * 1024 * 1024) return null;
                byte[] blob = File.ReadAllBytes(path);
                if (blob.Length < 32 || !SHA256.HashData(blob.AsSpan(32)).AsSpan().SequenceEqual(blob.AsSpan(0,32)))
                {
                    Log.Warn("Пропущен поврежденный сетевой снимок");
                    return null;
                }
                return blob[32..];
            }
        }

        // A network checkpoint must never replace the native files or
        // discard the last complete snapshot if writing fails.
        public void StoreNetwork(byte[] state)
        {
            if (state.Length > 8 * 1024 * 1024 - 32) throw new InvalidDataException("Снимок слишком большой");
            lock (_gate)
            {
                string path = Path.Combine(_dir, "network.v1");
                string temp = path + ".tmp";
                using (var file = File.Create(temp))
                {
                    file.Write(SHA256.HashData(state));
                    file.Write(state);
                    file.Flush(true);
                }
                File.Move(temp, path, true);
            }
        }

        public bool StoreAll(List<SaveFile> files, byte[] network = null)
        {
            var names = new HashSet<string>();
            foreach (var f in files)
                if (!WorldFiles.Valid(f.Name, f.Data.Length) || !names.Add(f.Name)) return false;
            if (!names.Contains(WorldFiles.Main)) return false;
            string tmp = _dir + ".tmp";
            lock (_gate)
            {
                try
                {
                    if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                    Directory.CreateDirectory(tmp);
                    foreach (var f in files)
                    {
                        string safeName = Path.GetFileName(f.Name); // защита от path traversal
                        File.WriteAllBytes(Path.Combine(tmp, safeName), f.Data);
                    }
                    if (network != null)
                    {
                        using var snapshot = File.Create(Path.Combine(tmp, "network.v1"));
                        snapshot.Write(SHA256.HashData(network));
                        snapshot.Write(network);
                        snapshot.Flush(true);
                    }
                    string previous = _dir + ".previous";
                    if (Directory.Exists(_dir))
                    {
                        if (Directory.Exists(previous)) Directory.Delete(previous, true);
                        Directory.Move(_dir, previous);
                    }
                    try { Directory.Move(tmp, _dir); }
                    catch
                    {
                        if (!Directory.Exists(_dir) && Directory.Exists(previous))
                            Directory.Move(previous, _dir);
                        throw;
                    }
                    Log.Info(string.Format("Сейв мира обновлён: {0} файлов, {1} байт.",
                        files.Count, files.TrueForAll(f => f.Data != null) ? SumSize(files) : 0));
                    return true;
                }
                catch (Exception e)
                {
                    Log.Error("Не удалось сохранить сейв мира: " + e.Message);
                    try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
                    return false;
                }
            }
        }

        private static long SumSize(List<SaveFile> files)
        {
            long s = 0;
            foreach (var f in files) if (f.Data != null) s += f.Data.Length;
            return s;
        }
    }
}
