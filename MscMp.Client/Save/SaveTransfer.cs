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

        /// <summary>Собранные файлы (после завершения приёма).</summary>
        public List<SaveIo.SaveFile> ReceivedFiles { get; private set; }

        public bool IsComplete { get; private set; }

        public void Reset()
        {
            _incoming.Clear();
            ReceivedFiles = null;
            IsComplete = false;
            _expectedFiles = -1;
        }

        // ---------- приём ----------

        public void HandleSaveBegin(PacketReader r)
        {
            int fileIndex = r.ReadInt32();
            int fileCount = r.ReadInt32();
            string name = r.ReadString();
            int size = r.ReadInt32();
            byte[] sha = r.ReadBytes();

            _expectedFiles = fileCount;
            if (fileIndex >= 0 && fileIndex < fileCount && size <= 64 * 1024 * 1024)
            {
                _incoming[fileIndex] = new IncomingFile
                {
                    Name = Path.GetFileName(name),
                    Size = size,
                    Sha = sha,
                };
            }
        }

        public void HandleSaveChunk(PacketReader r)
        {
            int fileIndex = r.ReadInt32();
            byte[] chunk = r.ReadBytes();
            IncomingFile f;
            if (_incoming.TryGetValue(fileIndex, out f))
                f.Data.Write(chunk, 0, chunk.Length);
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
                // Проверка целостности, если клиент умеет SHA256 (net35 — SHA256Managed)
                try
                {
                    byte[] actual;
#if NET35
                    using (var sha = new SHA256Managed()) actual = sha.ComputeHash(data);
#else
                    actual = SHA256.HashData(data);
#endif
                    if (f.Sha != null && f.Sha.Length == actual.Length)
                    {
                        bool ok = true;
                        for (int i = 0; i < actual.Length; i++)
                            if (actual[i] != f.Sha[i]) { ok = false; break; }
                        if (!ok) continue;
                    }
                }
                catch { }
                files.Add(new SaveIo.SaveFile { Name = f.Name, Data = data });
            }
            _incoming.Clear();

            if (_expectedFiles >= 0 && files.Count >= _expectedFiles)
            {
                ReceivedFiles = files;
                IsComplete = true;
            }
        }

        // ---------- отправка ----------

        /// <summary>Залить локальный сейв на сервер.</summary>
        public void Upload(MpConnection conn)
        {
            var files = SaveIo.ReadAll();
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
                conn.SendTcp(MsgType.SaveBegin, w =>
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
                    conn.SendTcp(MsgType.SaveChunk, w => { w.WriteInt32(fi); w.WriteBytes(cc); });
                }
            }
            conn.SendTcp(MsgType.SaveEnd, w => w.WriteInt32(-1));
        }
    }
}
