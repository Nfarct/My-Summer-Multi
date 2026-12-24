using System;

namespace MscMp.Shared
{
    // A snapshot only, never a permanent joint. Stored relative to the
    // vehicle so a parked boat and the groceries aboard it move together.
    public sealed class CargoState
    {
        public const byte World = 255;
        public string Key;
        public byte Vehicle;
        public NetVector3 Position;
        public NetQuaternion Rotation;

        public void Write(PacketWriter w)
        {
            w.WriteString(Key).WriteByte(Vehicle)
                .WriteSingle(Position.X).WriteSingle(Position.Y).WriteSingle(Position.Z)
                .WriteSingle(Rotation.X).WriteSingle(Rotation.Y).WriteSingle(Rotation.Z).WriteSingle(Rotation.W);
        }

        public static CargoState Read(PacketReader r)
        {
            if (r.Remaining < 34 || r.Remaining > 545) return null;
            var key = r.ReadString();
            if (key.Length == 0 || key.Length > 512 || r.Remaining != 29) return null;
            byte id = r.ReadByte();
            if (id != World && id >= (int)VehicleId.Count) return null;
            var p = new NetVector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var q = new NetQuaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            float limit = id == World ? 10000 : 12;
            if (!(Math.Abs(p.X) < limit && Math.Abs(p.Y) < limit && Math.Abs(p.Z) < limit && InteractionState.Valid(q)))
                return null;
            return new CargoState { Key = key, Vehicle = id, Position = p, Rotation = q };
        }
    }
}
