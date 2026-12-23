using System;
using System.IO;
using System.Text;

namespace MscMp.Shared
{
    /// <summary>
    /// Двоичная сериализация пакетов. Little-endian, как у BinaryWriter по умолчанию.
    /// Работает и на net35 (мод), и на net8.0 (сервер).
    /// </summary>
    public sealed class PacketWriter : IDisposable
    {
        private readonly MemoryStream _stream = new MemoryStream();
        private readonly BinaryWriter _writer;

        public PacketWriter()
        {
            _writer = new BinaryWriter(_stream, Encoding.UTF8);
        }

        public PacketWriter WriteByte(byte v) { _writer.Write(v); return this; }
        public PacketWriter WriteSByte(sbyte v) { _writer.Write(v); return this; }
        public PacketWriter WriteBool(bool v) { _writer.Write(v); return this; }
        public PacketWriter WriteInt16(short v) { _writer.Write(v); return this; }
        public PacketWriter WriteUInt16(ushort v) { _writer.Write(v); return this; }
        public PacketWriter WriteInt32(int v) { _writer.Write(v); return this; }
        public PacketWriter WriteUInt32(uint v) { _writer.Write(v); return this; }
        public PacketWriter WriteInt64(long v) { _writer.Write(v); return this; }
        public PacketWriter WriteUInt64(ulong v) { _writer.Write(v); return this; }
        public PacketWriter WriteSingle(float v) { _writer.Write(v); return this; }
        public PacketWriter WriteDouble(double v) { _writer.Write(v); return this; }

        public PacketWriter WriteString(string v)
        {
            if (v == null) v = string.Empty;
            byte[] bytes = Encoding.UTF8.GetBytes(v);
            _writer.Write(bytes.Length);
            _writer.Write(bytes);
            return this;
        }

        public PacketWriter WriteBytes(byte[] v)
        {
            _writer.Write(v.Length);
            _writer.Write(v);
            return this;
        }

        /// <summary>Сырые байты без префикса длины (вложенный сериализованный payload).</summary>
        public PacketWriter WriteRaw(byte[] v)
        {
            _writer.Write(v);
            return this;
        }

        /// <summary>Payload без типа пакета (для сборки фреймов вручную).</summary>
        public byte[] ToRawArray()
        {
            return _stream.ToArray();
        }

        // The socket frame is built directly from the writer buffer, without
        // allocating an intermediate payload or a second typed packet.
        public byte[] Frame(byte type, uint? token)
        {
            int length = checked((int)_stream.Length);
            var frame = new byte[length+5];
            uint prefix = token ?? (uint)(length+1);
            frame[0]=(byte)prefix; frame[1]=(byte)(prefix>>8);
            frame[2]=(byte)(prefix>>16); frame[3]=(byte)(prefix>>24);
            frame[4]=type;
            Buffer.BlockCopy(_stream.GetBuffer(),0,frame,5,length);
            return frame;
        }

        /// <summary>Тип пакета — первый байт payload.</summary>
        public byte[] ToArray(byte msgType)
        {
            byte[] payload = _stream.ToArray();
            byte[] result = new byte[payload.Length + 1];
            result[0] = msgType;
            Buffer.BlockCopy(payload, 0, result, 1, payload.Length);
            return result;
        }

        public void Dispose()
        {
            // net35: Dispose() защищён у BinaryWriter/BinaryReader — закрываем явно
            _writer.Close();
            _stream.Close();
        }
    }

    public sealed class PacketReader : IDisposable
    {
        private readonly MemoryStream _stream;
        private readonly BinaryReader _reader;

        public PacketReader(byte[] payload, int offset, int count)
        {
            _stream = new MemoryStream(payload, offset, count, false);
            _reader = new BinaryReader(_stream, Encoding.UTF8);
        }

        public byte ReadByte() { return _reader.ReadByte(); }
        public sbyte ReadSByte() { return _reader.ReadSByte(); }
        public bool ReadBool() { return _reader.ReadBoolean(); }
        public short ReadInt16() { return _reader.ReadInt16(); }
        public ushort ReadUInt16() { return _reader.ReadUInt16(); }
        public int ReadInt32() { return _reader.ReadInt32(); }
        public uint ReadUInt32() { return _reader.ReadUInt32(); }
        public long ReadInt64() { return _reader.ReadInt64(); }
        public ulong ReadUInt64() { return _reader.ReadUInt64(); }
        public float ReadSingle() { return _reader.ReadSingle(); }
        public double ReadDouble() { return _reader.ReadDouble(); }

        public string ReadString()
        {
            int len = _reader.ReadInt32();
            if (len < 0 || len > Remaining) throw new EndOfStreamException();
            if (len == 0) return string.Empty;
            return Encoding.UTF8.GetString(_reader.ReadBytes(len));
        }

        public byte[] ReadBytes()
        {
            int len = _reader.ReadInt32();
            if (len < 0 || len > Remaining) throw new EndOfStreamException();
            if (len == 0) return new byte[0];
            return _reader.ReadBytes(len);
        }

        public long Position { get { return _stream.Position; } set { _stream.Position = value; } }
        public int Remaining { get { return (int)(_stream.Length - _stream.Position); } }

        public void Dispose()
        {
            _reader.Close();
            _stream.Close();
        }
    }
}
