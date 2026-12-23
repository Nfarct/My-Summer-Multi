using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using MscMp.Shared;
using MscMp.Client.Net;

namespace MscMp.Client.Save
{
    /// <summary>
    /// Передача сейва мира между сервером и клиентом по TCP (чанками).
    /// Вход: SaveBegin/SaveChunk*/SaveEnd(-1) = «все файлы переданы».
    /// Выход: аналогично.
    /// </summary>
    public sealed class SaveTransfer
    {
        private sealed class IncomingFile
        {
            public string Name;
            public int Size;
            public byte[] Sha;
            public MemoryStream Data = new MemoryStream();
        }

        private readonly Dictionary<int, IncomingFile> _incoming = new Dictionary<int, IncomingFile>();
        private int _expectedFiles = -1;
        private bool _invalid;

        /// <summary>Собранные файлы (после завершения приёма).</summary>
        public List<SaveIo.SaveFile> ReceivedFiles { get; private set; }

        public bool IsComplete { get; private set; }

        public void Reset()
        {
            _incoming.Clear();
            ReceivedFiles = null;
            IsComplete = false;
            _expectedFiles = -1;
            _invalid = false;
        }

        // ---------- приём ----------

        public void HandleSaveBegin(PacketReader r)
        {
            int fileIndex = r.ReadInt32();
            int fileCount = r.ReadInt32();
            string name = r.ReadString();
            int size = r.ReadInt32();
            byte[] sha = r.ReadBytes();

            if (fileCount < 1 || fileCount > WorldFiles.Names.Count ||
                (_expectedFiles != -1 && _expectedFiles != fileCount) ||
                fileIndex < 0 || fileIndex >= fileCount || _incoming.ContainsKey(fileIndex) ||
                !WorldFiles.Valid(name, size) || sha.Length != 32)
            {
                _invalid = true;
                return;
            }
            _expectedFiles = fileCount;
            _incoming[fileIndex] = new IncomingFile { Name = name, Size = size, Sha = sha };
        }

        public void HandleSaveChunk(PacketReader r)
        {
            int fileIndex = r.ReadInt32();
            byte[] chunk = r.ReadBytes();
            IncomingFile f;
            if (_incoming.TryGetValue(fileIndex, out f) && chunk.Length <= f.Size - f.Data.Length)
                f.Data.Write(chunk, 0, chunk.Length);
            else _invalid = true;
        }

        public void HandleSaveEnd(PacketReader r)
        {
            int fileIndex = r.ReadInt32();
            if (fileIndex != -1) return;

            var files = new List<SaveIo.SaveFile>();
            foreach (var kv in _incoming)
            {
                var f = kv.Value;
                if (f.Data.Length != f.Size) continue;
                byte[] data = f.Data.ToArray();
                byte[] actual;
#if NET35
                using (var sha = new SHA256Managed()) actual = sha.ComputeHash(data);
#else
                actual = SHA256.HashData(data);
#endif
                if (f.Sha == null || f.Sha.Length != actual.Length) continue;
                bool valid = true;
                for (int i = 0; i < actual.Length; i++)
                    if (actual[i] != f.Sha[i]) { valid = false; break; }
                if (!valid) continue;
                files.Add(new SaveIo.SaveFile { Name = f.Name, Data = data });
            }
            _incoming.Clear();

            if (!_invalid && ((_expectedFiles == -1 && files.Count == 0) ||
                (files.Count == _expectedFiles && files.Exists(f => f.Name == WorldFiles.Main))))
            {
                ReceivedFiles = files;
                IsComplete = true;
            }
        }

        // ---------- отправка ----------

        private volatile bool _uploading;
        private System.Threading.Thread _worker;
        public void FlushOnExit()
        {
            var task = _worker;
            if (task != null && task.IsAlive && !task.Join(4000))
                MscMpClient.LogLine("Время ожидания отправки сохранения истекло");
        }

        /// <summary>
        /// Залить локальный сейв на сервер. Файлы читаются сразу, а отправка (несколько МБ)
        /// идёт в фоновом потоке — иначе игра замирала на время передачи каждые 120 с.
        /// SendTcp потокобезопасен: кадры не перемешиваются.
        /// </summary>
        public void Upload(MpConnection conn)
        {
            if (_uploading) return;
            List<SaveIo.SaveFile> files;
            try { files = SaveIo.ReadAll(); }
            catch (Exception e)
            {
                MscMpClient.LogLine("Отправка мира отменена: " + e.Message);
                return;
            }
            var send = conn.CaptureSender();
            _uploading = true;
            var thread = new System.Threading.Thread(() =>
            {
                try { SendFiles(send, files); }
                catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
                finally { _uploading = false; }
            }) { IsBackground = true, Name = "mscmp-save-upload" };
            _worker = thread;
            thread.Start();
        }

        private static void SendFiles(Action<MsgType, Action<PacketWriter>> send, List<SaveIo.SaveFile> files)
        {
            int total = files.Count;
            for (int i = 0; i < total; i++)
            {
                var f = files[i];
                byte[] sha;
#if NET35
                using (var h = new SHA256Managed()) sha = h.ComputeHash(f.Data);
#else
                sha = SHA256.HashData(f.Data);
#endif
                var fi = i;
                var ff = f;
                send(MsgType.SaveBegin, w =>
                {
                    w.WriteInt32(fi);
                    w.WriteInt32(total);
                    w.WriteString(ff.Name);
                    w.WriteInt32(ff.Data.Length);
                    w.WriteBytes(sha);
                });
                for (int off = 0; off < f.Data.Length; off += Protocol.SaveChunkSize)
                {
                    int n = Math.Min(Protocol.SaveChunkSize, f.Data.Length - off);
                    var chunk = new byte[n];
                    Buffer.BlockCopy(f.Data, off, chunk, 0, n);
                    var cc = chunk;
                    send(MsgType.SaveChunk, w => { w.WriteInt32(fi); w.WriteBytes(cc); });
                }
            }
            send(MsgType.SaveEnd, w => w.WriteInt32(-1));
        }
    }
}
