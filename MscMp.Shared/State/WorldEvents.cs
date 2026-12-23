using System;

namespace MscMp.Shared
{
    public sealed class WeatherState
    {
        public byte Type;
        public float X, Z, Speed, Rotation, Thunder;
        public void Write(PacketWriter w)
        {
            w.WriteByte(Type).WriteSingle(X).WriteSingle(Z).WriteSingle(Speed).WriteSingle(Rotation).WriteSingle(Thunder);
        }
        public static WeatherState Read(PacketReader r)
        {
            if (r.Remaining != 21) return null;
            var s = new WeatherState
            {
                Type = r.ReadByte(),
                X = r.ReadSingle(),
                Z = r.ReadSingle(),
                Speed = r.ReadSingle(),
                Rotation = r.ReadSingle(),
                Thunder = r.ReadSingle()
            };
            if (s.Type > 2 || !(Math.Abs(s.X) < 100000 && Math.Abs(s.Z) < 100000 && Math.Abs(s.Speed) < 200 &&
                Math.Abs(s.Rotation) <= 360 && Math.Abs(s.Thunder) < 10000)) return null;
            return s;
        }
    }

    public sealed class InteractionState
    {
        public string Key;
        public bool Open, Angle;
        public int Origin = -1;
        public NetQuaternion Rotation;
        public void Write(PacketWriter w)
        {
            w.WriteString(Key).WriteBool(Open).WriteBool(Angle);
            if (Angle) w.WriteSingle(Rotation.X).WriteSingle(Rotation.Y).WriteSingle(Rotation.Z).WriteSingle(Rotation.W);
        }

        public static InteractionState Read(PacketReader r)
        {
            var s = new InteractionState { Key = r.ReadString(), Open = r.ReadBool(), Angle = r.ReadBool() };
            int size = s.Angle ? 16 : 0;
            if (s.Key.Length == 0 || s.Key.Length > 240 || (r.Remaining != size && r.Remaining != size + 4)) return null;
            if (s.Angle)
            {
                var q = new NetQuaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                if (!Valid(q)) return null;
                s.Rotation = q;
            }
            if (r.Remaining == 4) s.Origin = r.ReadInt32();
            return s;
        }

        public static bool Valid(NetQuaternion q)
        {
            float n = q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W;
            return n > .98f && n < 1.02f;
        }
    }

    public sealed class ProductState
    {
        public string Key, Kind;
        public NetVector3 Position;
        public NetQuaternion Rotation;
        public float Condition;
        // Optional suffix for service parts. Loose products retain the original layout.
        public byte Socket;
        public float Tightness, Resource;

        public static bool Fits(string kind, byte socket)
        {
            switch (kind)
            {
                case "Battery": return socket == 1;
                case "Sparkplug": return socket >= 2 && socket <= 5;
                case "Oilfilter": return socket == 6;
                case "Alternatorbelt": return socket == 7;
                default: return false;
            }
        }

        public byte[] Items = new byte[0], Paint = new byte[0];
        public void Write(PacketWriter w)
        {
            w.WriteString(Key).WriteString(Kind);
            if (Kind.Length == 0) return;
            w.WriteSingle(Position.X).WriteSingle(Position.Y).WriteSingle(Position.Z);
            w.WriteSingle(Rotation.X).WriteSingle(Rotation.Y).WriteSingle(Rotation.Z).WriteSingle(Rotation.W);
            w.WriteSingle(Condition);
            w.WriteByte((byte)Items.Length).WriteRaw(Items);
            w.WriteByte((byte)Paint.Length).WriteRaw(Paint);
            if (Socket != 0) w.WriteByte(Socket).WriteSingle(Tightness).WriteSingle(Resource);
        }

        public static ProductState Read(PacketReader r)
        {
            var s = new ProductState { Key = r.ReadString(), Kind = r.ReadString() };
            if (s.Key.Length != 35 || !s.Key.StartsWith("mp/", StringComparison.Ordinal) || s.Kind.Length > 48) return null;
            for (int i = 3; i < s.Key.Length; i++) if (!Uri.IsHexDigit(s.Key[i])) return null;
            if (s.Kind.Length == 0) return r.Remaining == 0 ? s : null;
            s.Position = new NetVector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            s.Rotation = new NetQuaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            s.Condition = r.ReadSingle();
            if (!(Math.Abs(s.Position.X) < 10000 && Math.Abs(s.Position.Y) < 10000 && Math.Abs(s.Position.Z) < 10000 &&
                s.Condition >= 0 && s.Condition <= 100 && InteractionState.Valid(s.Rotation))) return null;
            s.Items = ReadList(r);
            s.Paint = ReadList(r);
            if (r.Remaining == 9)
            {
                s.Socket = r.ReadByte();
                s.Tightness = r.ReadSingle();
                s.Resource = r.ReadSingle();
                if (!Fits(s.Kind, s.Socket) || !(s.Tightness >= 0 && s.Tightness <= 8) ||
                    !(s.Resource >= 0 && s.Resource <= (s.Socket == 1 ? 200 : 100))) return null;
            }
            return r.Remaining == 0 && s.Items.Length <= 64 && s.Paint.Length <= 64 ? s : null;
        }

        private static byte[] ReadList(PacketReader r)
        {
            var result = new byte[r.ReadByte()];
            for (int i = 0; i < result.Length; i++) result[i] = r.ReadByte();
            return result;
        }
    }
}
