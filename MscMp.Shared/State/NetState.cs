using System;

namespace MscMp.Shared
{
    /// <summary>Компактные сетевые векторы (без зависимости от Unity).</summary>
    public struct NetVector3
    {
        public float X, Y, Z;

        public NetVector3(float x, float y, float z)
        {
            X = x; Y = y; Z = z;
        }

        public static NetVector3 Zero { get { return new NetVector3(0, 0, 0); } }
    }

    public struct NetQuaternion
    {
        public float X, Y, Z, W;

        public NetQuaternion(float x, float y, float z, float w)
        {
            X = x; Y = y; Z = z; W = w;
        }

        public static NetQuaternion Identity { get { return new NetQuaternion(0, 0, 0, 1); } }
    }

    /// <summary>
    /// Реестр техники: стабильные сетевые id, общие для клиента и сервера.
    /// id < 64 — одиночная техника, 64..127 — второй экземпляр (вторая сатсума и т.д.).
    /// </summary>
    public enum VehicleId : byte
    {
        Satsuma = 0,
        Satsuma2 = 1,
        Jonnez = 2,       // мотоцикл
        Kekmet = 3,       // трактор
        Gifu = 4,         // септиковоз
        Hayosiko = 5,     // фургон
        Ferndale = 6,
        Ruscko = 7,
        Boat = 8,
        Flatbed = 9,      // прицеп
        Fittan = 10,      // коротышка-пикап (при наличии в сейве)
        Count
    }

    /// <summary>Флаги состояния игрока (упакованы в битовое поле).</summary>
    [Flags]
    public enum PlayerFlags : byte
    {
        None = 0,
        Crouch = 1 << 0,
        Sit = 1 << 1,
        InVehicle = 1 << 2,
        Carrying = 1 << 3,
        Dead = 1 << 4,
        Smoking = 1 << 5,
        Low = 1 << 6,
        Airborne = 1 << 7,
    }

    /// <summary>Состояние игрока, летает по UDP каждый тик.</summary>
    public struct PlayerNetState
    {
        public NetVector3 Position;
        public NetQuaternion Rotation;
        public float Speed;        // горизонтальная скорость для анимации бега
        public PlayerFlags Flags;
        public byte AnimationId;   // упрощённый id анимации (ходьба/бег/сидит/в машине...)
        public ushort Sequence;
        // Optional avatar extension. Zero = no seat, otherwise vehicle id + 1.
        public byte Seat, Model, Outfit, Tint, Look;

        public static PlayerNetState Create()
        {
            return new PlayerNetState
            {
                Position = NetVector3.Zero,
                Rotation = NetQuaternion.Identity,
                Speed = 0,
                Flags = PlayerFlags.None,
                AnimationId = 0,
                Sequence = 0,
            };
        }

        public byte[] Serialize()
        {
            using (var w = new PacketWriter())
            {
                WriteTo(w);
                return w.ToArray((byte)MsgType.UdpPlayerState);
            }
        }

        /// <summary>Payload без байта типа (для вложения в другие пакеты).</summary>
        public byte[] SerializePayload()
        {
            using (var w = new PacketWriter())
            {
                WriteTo(w);
                return w.ToRawArray();
            }
        }

        public void WriteTo(PacketWriter w)
        {
            w.WriteSingle(Position.X).WriteSingle(Position.Y).WriteSingle(Position.Z);
            w.WriteSingle(Rotation.X).WriteSingle(Rotation.Y).WriteSingle(Rotation.Z).WriteSingle(Rotation.W);
            w.WriteSingle(Speed);
            w.WriteByte((byte)Flags);
            w.WriteByte(AnimationId);
            w.WriteUInt16(Sequence);
            if ((Seat | Model | Outfit | Tint | Look) != 0)
                w.WriteByte(Seat).WriteByte(Model).WriteByte(Outfit).WriteByte(Tint).WriteByte(Look);
        }

        public static PlayerNetState Deserialize(PacketReader r)
        {
            var s = Create();
            s.Position = new NetVector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            s.Rotation = new NetQuaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            s.Speed = r.ReadSingle();
            s.Flags = (PlayerFlags)r.ReadByte();
            s.AnimationId = r.ReadByte();
            s.Sequence = r.ReadUInt16();
            if (r.Remaining >= 5)
            {
                s.Seat = r.ReadByte();
                s.Model = r.ReadByte();
                s.Outfit = r.ReadByte();
                s.Tint = r.ReadByte();
                s.Look = r.ReadByte();
            }
            return s;
        }
    }

    [Flags]
    public enum VehicleFlags : byte
    {
        None = 0,
        EngineOn = 1 << 0,
        Handbrake = 1 << 1,
        Anchored = 1 << 2,   // лодка: якорь
        Lights = 1 << 3,
        Reversed = 1 << 4,
        Starter = 1 << 5,
    }

    /// <summary>Состояние техники, летает по UDP (владелец -> сервер -> остальные).</summary>
    public struct VehicleNetState
    {
        public byte Vehicle;     // (byte)VehicleId
        public NetVector3 Position;
        public NetQuaternion Rotation;
        public NetVector3 Velocity;
        public NetVector3 AngularVelocity;
        public VehicleFlags Flags;
        public bool HasDrive;
        public float Steering, Rpm;
        public byte Gear;
        public float Fuel;       // топливо/заряд, -1 = не применимо
        public ushort Sequence;

        public byte[] Serialize()
        {
            using (var w = new PacketWriter())
            {
                WriteTo(w);
                return w.ToArray((byte)MsgType.UdpVehicleState);
            }
        }

        /// <summary>Payload без байта типа.</summary>
        public byte[] SerializePayload()
        {
            using (var w = new PacketWriter())
            {
                WriteTo(w);
                return w.ToRawArray();
            }
        }

        public void WriteTo(PacketWriter w)
        {
            w.WriteByte(Vehicle);
            w.WriteSingle(Position.X).WriteSingle(Position.Y).WriteSingle(Position.Z);
            w.WriteSingle(Rotation.X).WriteSingle(Rotation.Y).WriteSingle(Rotation.Z).WriteSingle(Rotation.W);
            w.WriteSingle(Velocity.X).WriteSingle(Velocity.Y).WriteSingle(Velocity.Z);
            w.WriteSingle(AngularVelocity.X).WriteSingle(AngularVelocity.Y).WriteSingle(AngularVelocity.Z);
            w.WriteByte((byte)Flags);
            w.WriteSingle(Fuel);
            w.WriteUInt16(Sequence);
            if (HasDrive) w.WriteSingle(Steering).WriteSingle(Rpm).WriteByte(Gear);
        }

        public static VehicleNetState Deserialize(PacketReader r)
        {
            var s = new VehicleNetState();
            s.Vehicle = r.ReadByte();
            s.Position = new NetVector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            s.Rotation = new NetQuaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            s.Velocity = new NetVector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            s.AngularVelocity = new NetVector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            s.Flags = (VehicleFlags)r.ReadByte();
            s.Fuel = r.ReadSingle();
            s.Sequence = r.ReadUInt16();
            if (r.Remaining == 9)
            {
                s.HasDrive = true;
                s.Steering = r.ReadSingle(); s.Rpm = r.ReadSingle(); s.Gear = r.ReadByte();
            }
            return s;
        }
    }

    /// <summary>Виталсы игрока: усталость, стресс, голод, жажда, мочевой пузырь, грязь.</summary>
    public struct VitalsState
    {
        public float Fatigue;
        public float Stress;
        public float Hunger;
        public float Thirst;
        public float Urine;
        public float Dirtiness;

        public byte[] Serialize()
        {
            using (var w = new PacketWriter())
            {
                w.WriteSingle(Fatigue).WriteSingle(Stress).WriteSingle(Hunger);
                w.WriteSingle(Thirst).WriteSingle(Urine).WriteSingle(Dirtiness);
                return w.ToArray((byte)MsgType.Vitals);
            }
        }

        /// <summary>Payload без байта типа.</summary>
        public byte[] SerializePayload()
        {
            using (var w = new PacketWriter())
            {
                w.WriteSingle(Fatigue).WriteSingle(Stress).WriteSingle(Hunger);
                w.WriteSingle(Thirst).WriteSingle(Urine).WriteSingle(Dirtiness);
                return w.ToRawArray();
            }
        }

        public static VitalsState Deserialize(PacketReader r)
        {
            return new VitalsState
            {
                Fatigue = r.ReadSingle(),
                Stress = r.ReadSingle(),
                Hunger = r.ReadSingle(),
                Thirst = r.ReadSingle(),
                Urine = r.ReadSingle(),
                Dirtiness = r.ReadSingle(),
            };
        }
    }
}
