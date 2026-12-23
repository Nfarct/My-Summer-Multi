# Протокол (v3)

Все пакеты: little-endian. Строки — UTF-8 с префиксом int32 длины.
Типы — в `MscMp.Shared/Protocol/Protocol.cs` (`MsgType`), сериализация — в `PacketIO.cs`.

## Кадры

TCP: `[int32 len][byte msgType][payload]`
UDP клиент→сервер: `[uint32 token][byte msgType][payload]`
UDP сервер→клиент: `[uint32 0][byte msgType][int32 ownerId][payload]`

## Рукопожатие

| Направление | Тип | Payload |
|---|---|---|
| C→S | Hello | string protocolVersion, string name, string password |
| S→C | Welcome | int32 playerId, int32 slot, uint32 udpToken, float clockMinutes, int32 clockAuthorityId, int32 npcAuthorityId, float wallet, byte featureFlags (bit0 = 2 сатсумы, bit1 = двойные запчасти, bit2 = кошелёк восстановлен из профиля) |
| S→C | Kick | string reason |
| обе | Ping/Pong | int64 timestamp |

## Игроки

| Направление | Тип | Payload |
|---|---|---|
| S→C | PlayerJoined | int32 id, string name, int32 slot |
| S→C | PlayerLeft | int32 id, int32 clockAuthorityId, int32 npcAuthorityId |
| C→S | Vitals | 6×float (Fatigue, Stress, Hunger, Thirst, Urine, Dirtiness) |
| S→C | Vitals | int32 playerId + 6×float |
| обе | Chat | (S→C: int32 playerId +) string text (≤300) |
| C→S | Death | bool dead |
| S→C | Death | int32 playerId, bool dead |
| C→S | Respawn | Без данных. Сервер сбрасывает сон и рассылает Death с флагом false |

## Экономика и время

| Направление | Тип | Payload |
|---|---|---|
| C→S | WalletDelta | float delta, byte reason |
| S→C | WalletSet | int32 playerId, float balance |
| C→S | Clock | float minutes (только clock authority) |
| S→C | Clock | float minutes (broadcast, раз в 5 с и по изменению) |
| C→S | SleepRequest | — |
| S→C | WakeUp | float minutes (07:00 = 420) |

## Техника и предметы

| Направление | Тип | Payload |
|---|---|---|
| C→S | EnterVehicle | int32 vehicleId, byte seat (1=водитель, 2=пассажир) |
| S→C | EnterVehicle | int32 vehicleId, int32 driverId, byte seat, bool accepted |
| C→S | ExitVehicle | int32 vehicleId |
| S→C | ExitVehicle | int32 vehicleId, int32 playerId |
| S→C | VehicleOwnership | int32 vehicleId, int32 playerId (-1 = свободна) |
| C→S | ItemClaim | string key |
| S→C | ItemClaim | string key, bool ok |
| C→S | ItemRelease | string key, затем 3×float pos и 4×float rot для свободного предмета. Для установленной детали передаётся только ключ |
| S→C | ItemRelease | string key (+ 28 байт pos/rot, если есть) |
| обе | ItemTransform | string key, 3×float pos, 4×float rot, необязательный блок крепления. Сервер принимает данные только от держателя и не отправляет их ему обратно |
| S→C | ItemHeld | string key, int32 playerId (-1 = освобождён) |
| обе | NpcBatch | byte count, затем на NPC: byte id, 3×float pos, 4×float rot, float speed |

### Восстановление предметов при подключении

Блок крепления состоит из байта версии (1), байта номера машины (0 — снято, 1 или 2 — установлено),
байта числа болтов (0…64) и одного байта стадии (0…32) на болт.
После Welcome сервер передаёт последнее подтверждённое событие для каждого ключа,
затем список держателей. Для установленной детали это ItemTransform с блоком крепления,
для отпущенного предмета — ItemRelease с позой. Освобождение без позы сохраняет данные крепления.
Обновления UDP в снимок не входят. Клиент откладывает применение снимка до загрузки сцены.
Новый захват отменяет отложенную позу для этого ключа.

Кэш рассчитан на 2048 ключей в рамках работы сервера. Он не меняет формат файлов мира
и очищается при перезапуске процесса.

## Сейв

| Направление | Тип | Payload |
|---|---|---|
| C→S | SaveRequest | — |
| S→C | SaveBegin | int32 fileIndex, int32 fileCount, string name, int32 size, int32 hashLength=32, 32×byte sha256 |
| S→C | SaveChunk | int32 fileIndex, byte[] data (≤64 КБ) |
| S→C | SaveEnd | int32 fileIndex (-1 = все файлы переданы) |
| S→C | SaveResult | bool stored, string message — результат записи после аплоада |
| S→C | SaveError | string message — ошибка чтения мира, загрузка отменена |

Аплоад C→S зеркален (SaveBegin/SaveChunk/SaveEnd). Каждый непустой снимок содержит
`defaultES2File.txt` и до трёх дополнительных файлов из `WorldFiles.Names`. Отсутствие
дополнительного файла означает его удаление из активной локальной копии после резервирования.
Пустой мир сервер обозначает одиночным SaveEnd. После ошибки установки аплоад запрещён.

После EnterVehicle пассажир ждёт подтверждения, водитель сохраняет владение.
Для NPC закреплены ID 0 Teimo, 1 Police, 2 Suski, 3 Tohvakka, 4 ChurchGrandma.
Отсутствующий персонаж пропускается без перенумерации. Пакеты v2 с v3 несовместимы.

## UDP-состояния (частые)

| Тип | Payload |
|---|---|
| UdpBind | uint32 token (клиент повторяет каждые 2 с) |
| UdpPlayerState | 3×float pos, 4×float rot, float speed, byte flags, byte animId, uint16 seq |
| UdpVehicleState | byte vehicleId, 3×float pos, 4×float rot, 3×float vel, 3×float angVel, byte flags, float fuel, uint16 seq |
| UdpItemState | string key, 3×float pos, 4×float rot |

Флаги игрока: Crouch=1, Sit=2, InVehicle=4, Carrying=8, Dead=16.
Флаги техники: EngineOn=1, Handbrake=2, Anchored=4 (лодка), Lights=8, Reversed=16.

VehicleId: 0=Satsuma, 1=Satsuma2, 2=Jonnez, 3=Kekmet, 4=Gifu, 5=Hayosiko,
6=Ferndale, 7=Ruscko, 8=Boat, 9=Flatbed, 10=Fittan. Диапазон 64+ — динамические.
