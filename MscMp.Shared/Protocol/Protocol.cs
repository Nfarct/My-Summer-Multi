using System;

namespace MscMp.Shared
{
    /// <summary>
    /// Типы сообщений протокола. Первый байт каждого пакета.
    /// TCP — надёжный канал (события, чат, сейв, сделки), UDP — частые состояния (трансформы).
    /// </summary>
    public enum MsgType : byte
    {
        // ---- TCP: рукопожатие ----
        Hello = 1,          // C->S: строка версии, имя, пароль
        Welcome = 2,        // S->C: id игрока, слот, токен UDP, время суток
        Kick = 3,           // S->C: причина
        Ping = 4,           // обе стороны
        Pong = 5,

        // ---- TCP: игроки ----
        PlayerJoined = 10,  // S->C: id, имя, слот
        PlayerLeft = 11,    // S->C: id

        // ---- TCP: сейв мира ----
        SaveRequest = 20,   // C->S
        SaveBegin = 21,     // S->C: имя файла, размер, sha256
        SaveChunk = 22,     // S->C / C->S: индекс, данные
        SaveEnd = 23,       // C->S: подтверждение/завершение загрузки сейва на сервер

        SaveResult = 24,    // S->C: bool stored, string message
        SaveError = 25,     // S->C: не удалось прочитать мир

        // ---- TCP: состояние ----
        Chat = 30,          // обе стороны: текст
        Vitals = 31,        // C->S свои виталсы; S->C виталсы других
        WalletDelta = 32,   // C->S: дельта денег + причина
        WalletSet = 33,     // S->C: твоё значение кошелька
        Clock = 34,         // S->C: время суток; C->S (clock authority): новое время
        SleepRequest = 35,  // C->S: лёг спать
        WakeUp = 36,        // S->C: всем — утро наступило
        Death = 37,         // C->S: умер; S->C: другой игрок умер
        Respawn = 38,       // C->S: точка возрождения

        // ---- TCP: техника и предметы ----
        EnterVehicle = 40,  // C->S: vehicleId, место (водитель/пассажир); S->C: relay
        ExitVehicle = 41,   // vehicleId, S->C driverId (-1 for replay), optional stopped VehicleNetState
        VehicleOwnership = 42, // S->C: кто владеет состоянием техники
        ItemClaim = 43,     // C->S: itemId — я держу/передвигаю
        ItemRelease = 44,   // C->S: itemId, поза
        ItemTransform = 45, // C->S: я владелец — трансформ (reliable, редкие события)
        NpcBatch = 46,      // authority -> S -> остальные: состояния NPC
        ItemHeld = 47,      // S->C: string key, int32 playerId (-1 = свободен) — кто держит предмет

        // ---- TCP: мир и обслуживание ----
        Interaction = 48,   // scene key, open/on, optional local rotation
        Product = 49,       // server-ordered creation, contents and consumption
        Service = 55,       // maintenance values (vehicle, key, value)
        Tow = 56,           // one native rope: two hook IDs or 255 for detached
        BodyPatch = 57,     // bounded changes to a deformable mesh
        Resume = 59,         // C->S last reliable player sample, S->C private spawn
        Parking = 60,        // C->S unoccupied vehicles from the world authority
        Cargo = 61,          // vehicle-local pose of a loose item
        Stock = 54,         // shop shelf key, previous and current Bought count

        // ---- UDP ----
        UdpBind = 50,       // C->S: токен (привязка UDP endpoint к сессии)
        UdpPlayerState = 51,// C->S / S->C(+playerId): поза игрока
        UdpVehicleState = 52,// C->S / S->C(+vehicleId): трансформ техники
        UdpItemState = 53,  // поза держимого предмета
        UdpTowed = 58,      // pose of an unoccupied vehicle pulled by a driver
    }

    /// <summary>Место в технике.</summary>
    public enum SeatKind : byte
    {
        None = 0,
        Driver = 1,
        Passenger = 2,
    }

    public static class WorldFiles
    {
        public const string Main = "defaultES2File.txt";
        public const int Limit = 64 * 1024 * 1024;
        public static readonly System.Collections.ObjectModel.ReadOnlyCollection<string> Names =
            Array.AsReadOnly(new[] { Main, "items.txt", "graveyard.txt", "trophies.txt" });

        public static bool Valid(string name, int size)
        {
            return Names.Contains(name) && size >= 0 && size <= Limit && (name != Main || size > 0);
        }
    }

    public static class Protocol
    {
        public const int Version = 5;
        /// <summary>Сетевой идентификатор второй сатсумы (первая — 0).</summary>
        public const int Satsuma2VehicleId = 1;

        public const int DefaultTcpPort = 17877;
        public const int DefaultUdpPort = 17878;

        /// <summary>Размер чанка при передаче сейва по TCP.</summary>
        public const int SaveChunkSize = 64 * 1024;
    }
}
