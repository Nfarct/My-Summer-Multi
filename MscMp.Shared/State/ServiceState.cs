using System;

namespace MscMp.Shared
{
    // Keys select registered bindings only. They are never evaluated as Unity paths.
    public sealed class ServiceValue
    {
        // Shared controls use a reserved scope, never a vehicle index.
        public const byte World = byte.MaxValue;
        public byte Vehicle;
        public string Key;
        public float Value;
        public string Id { get { return Vehicle + ":" + Key; } }
        public bool Running { get { return Key.StartsWith("Engine/", StringComparison.Ordinal); } }
        public bool Simulated { get { return Running || Key.StartsWith("Wear/", StringComparison.Ordinal); } }

        public bool Valid()
        {
            if (string.IsNullOrEmpty(Key) || Key.Length > 80 ||
                float.IsNaN(Value) || float.IsInfinity(Value)) return false;
            if (Vehicle == World)
            {
                switch (Key)
                {
                    case "Well/1": case "Well/2": case "Well/3": case "Well/4": case "Well/5":
                        return Value >= 0f && Value <= 5f;
                    case "Sauna/Power": return Value >= 1f && Value <= 150f;
                    case "Sauna/Timer": return Value >= 0f && Value <= 120f;
                    case "Stove/Power1": case "Stove/Power2": case "Stove/Power3": case "Stove/Power4":
                        return Value >= 0f && Value <= 330f;
                    default: return false;
                }
            }
            if (Vehicle >= (int)VehicleId.Count) return false;
            foreach (char ch in Key)
                if (!(ch >= 'A' && ch <= 'Z' || ch >= 'a' && ch <= 'z' || ch >= '0' && ch <= '9' ||
                    ch == '_' || ch == '/' || ch == ' ')) return false;
            if (Key == "Tank/Level" || Key == "Tank/Oil") return Vehicle >= 2 && Value >= 0 && Value <= 200;
            if (Vehicle > 1) return false;
            if (Key == "Terminal/Starter" || Key == "Terminal/Positive" || Key == "Terminal/Negative")
                return Value >= 0 && Value <= 8 && Value == (int)Value;
            if (Key == "Timing/Distributor") return Vehicle == 0 && Value >= 0f && Value <= 20f;
            if (Key == "Timing/CamshaftGear" || Key == "Timing/GearMesh") return Vehicle == 0 && Value >= 0f && Value <= 360f;
            if (Key == "Engine/Temperature") return Vehicle == 0 && Value >= -60 && Value <= 300;
            if (Key == "Engine/Key") return Value >= 0 && Value <= 4 && Value == (int)Value;
            if (Key == "Wear/GearboxDamageType") return Value >= 0 && Value <= 32 && Value == (int)Value;
            if (Key.StartsWith("Wear/", StringComparison.Ordinal)) return Value >= -100 && Value <= 100;
            if (Key.StartsWith("Fluid/", StringComparison.Ordinal)) return Vehicle == 0 && Value >= 0 && Value <= 40;
            if (Value != 0 && Value != 1) return false;
            return Running || Vehicle == 0 && (Key.StartsWith("Wire/", StringComparison.Ordinal) ||
                Key.StartsWith("Damage/", StringComparison.Ordinal));
        }

        public void Write(PacketWriter w) { w.WriteByte(Vehicle).WriteString(Key).WriteSingle(Value); }
        public static ServiceValue Read(PacketReader r, bool allowOrigin = false)
        {
            if (r.Remaining > 96) return null;
            var v = new ServiceValue { Vehicle = r.ReadByte(), Key = r.ReadString(), Value = r.ReadSingle() };
            return (r.Remaining == 0 || allowOrigin && r.Remaining == 4) && v.Valid() ? v : null;
        }
    }

    // One block replaces its predecessor, including when a repair resets all offsets.
    public sealed class BodyPatch
    {
        public const int Block = 128;
        public byte Vehicle, Mesh, Page;
        public short[] Offset;
        public int Id { get { return (Vehicle << 16) | (Mesh << 8) | Page; } }

        public void Write(PacketWriter w)
        {
            w.WriteByte(Vehicle).WriteByte(Mesh).WriteByte(Page);
            foreach (short v in Offset) w.WriteInt16(v);
        }

        public static BodyPatch Read(PacketReader r)
        {
            if (r.Remaining < 9 || r.Remaining > 3 + Block * 6 || (r.Remaining - 3) % 6 != 0) return null;
            var p = new BodyPatch { Vehicle = r.ReadByte(), Mesh = r.ReadByte(), Page = r.ReadByte() };
            if (p.Vehicle > 1 || p.Mesh > 1 || p.Page >= 96) return null;
            p.Offset = new short[r.Remaining / 2];
            for (int i = 0; i < p.Offset.Length; i++)
            {
                short v = r.ReadInt16();
                if (v < -500 || v > 500) return null;
                p.Offset[i] = v;
            }
            return p;
        }
    }

    // A hook number encodes vehicle * 2 + rear. CAS prevents an old release
    // from breaking another player's newer connection.
    public struct TowLink
    {
        public byte A, B;
        public int Revision;
        public bool Attached { get { return A != 255; } }
        public static TowLink Empty { get { return new TowLink { A = 255, B = 255 }; } }
        public int Other(int vehicle)
        {
            if (!Attached) return -1;
            return vehicle == A / 2 ? B / 2 : vehicle == B / 2 ? A / 2 : -1;
        }
        public bool Valid()
        {
            return !Attached ? B == 255 : A < 2 * (int)VehicleId.Count && B < 2 * (int)VehicleId.Count && A / 2 != B / 2;
        }
        public void Write(PacketWriter w) { w.WriteByte(A).WriteByte(B).WriteInt32(Revision); }
        public static TowLink Read(PacketReader r)
        {
            return new TowLink { A = r.ReadByte(), B = r.ReadByte(), Revision = r.ReadInt32() };
        }
    }
}
