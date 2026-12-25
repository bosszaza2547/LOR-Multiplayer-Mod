# Ruina Simple Co-op — ภาพรวมทั้ง Mod

> เอกสารนี้อธิบายว่า mod **ทำงานอย่างไรในปัจจุบัน** (อ้างอิง commit `e7f48b9`, v1.0.4-beta WIP)
> สิ่งที่จะเปลี่ยน: [PLAN_V2.md](PLAN_V2.md) · วิธีเทสต์: [TESTING.md](TESTING.md) · ประวัติ Phase 1–8: [PLAN.md](PLAN.md)

## 1. Mod นี้คืออะไร

Mod ที่ทำให้ Library of Ruina เล่น PvE ด้วยกันได้ 1–5 ตัวละคร

- **Host** เป็นเจ้าของเซฟ คลัง เนื้อเรื่อง และการเริ่มเทิร์น
- **Client** คุมตัวละครของตัวเอง โดยใช้ UI เดิมของเกม และเซฟของตัวเองไม่ถูกแตะ
- ต่อกันผ่าน **Steam P2P** หรือ **TCP** (LAN / Radmin / ทดสอบในเครื่อง)
- เขียนด้วย C# (`net472`) และแทรกการทำงานของเกมด้วย Harmony กด `F6` เปิดเมนู

## 2. ภาพรวมชั้นของระบบ

```mermaid
flowchart TB
    Game["Library of Ruina<br/>StageController, UnitDataModel, LibraryModel, UI"]
    Patches["Harmony Patches<br/>ไฟล์ *Patches.cs"]
    Features["Features<br/>กติกาของ co-op แต่ละเรื่อง"]
    State["CoopSessionState<br/>Role, Players, Slots"]
    Lobby["CoopLobbyManager<br/>ศูนย์กลางรับและส่ง packet"]
    Net["Transport<br/>TCP หรือ Steam P2P"]
    UI["UI<br/>เมนู F6 และ HUD"]
    Disk["Config และโปรไฟล์ในเครื่อง"]

    Game <--> Patches
    Patches --> Features
    Features --> Game
    Features <--> State
    Features --> Lobby
    Lobby --> Features
    Lobby <--> Net
    UI --> Features
    UI --> Lobby
    Features <--> Disk
```

เส้นทางปกติของหนึ่งการกระทำ: ผู้เล่นกด UI เดิม → patch ดักไว้ → feature ตรวจสิทธิ์ → ส่ง packet → Host ตรวจและทำจริง → Host ประกาศให้ทุกคน

## 3. โครงสร้างโฟลเดอร์

| โฟลเดอร์ | หน้าที่ |
|---|---|
| `Core/` | จุดเริ่ม mod, สถานะ session, ลูปต่อเฟรม |
| `Config/` | ค่าตั้ง, โปรไฟล์ผู้เล่น, รายการ Abnormality ที่แบน |
| `Network/` | Transport, การเข้ารหัส packet, โครงสร้าง packet |
| `Features/` | กติกา co-op แยกตามเรื่อง (ดูข้อ 5) |
| `UI/` | เมนู `F6`, HUD, หน้าเลือก Emotion |
| `Data/`, `StaticInfo/`, `Resource/` | หน้าและภาพของ Replica Pages |

จุดเริ่ม: [ModInitializer.cs](Core/ModInitializer.cs) โหลด config, ติดตั้ง patch ทั้งหมด แล้วสร้าง [CoopRuntimeBehaviour.cs](Core/CoopRuntimeBehaviour.cs) ซึ่งเรียก `Tick` ของแต่ละระบบทุกเฟรมและวาด UI

## 4. ใครเป็นเจ้าของอะไร

| ข้อมูล | เจ้าของ | หมายเหตุ |
|---|---|---|
| เซฟ เนื้อเรื่อง หนังสือ คลัง | Host | Client ใช้สำเนาในหน่วยความจำ |
| เซฟส่วนตัวของ Client | Client | ถูกบล็อกการเขียนระหว่างเชื่อมต่อ และคืนค่าเมื่อออก |
| Loadout และหน้าตาของแต่ละคน | เจ้าของ slot | Host เก็บถาวรใน `coop_profiles.json` |
| การลงการ์ดและเล็งเป้า | เจ้าของยูนิต | Host ตรวจสิทธิ์ ถ้าเจ้าของหลุด Host คุมแทน |
| เริ่มเทิร์น ความเร็วเกม เลือกด่าน | Host | Ready เป็นแค่สัญญาณ ไม่บล็อก Host |
| ผลการต่อสู้ | Host | **แต่ Client ยังคำนวณคู่ขนานเอง** ดูข้อ 8 |

Slot 0 คือ Patron ของ Host และรวมทุกคนกับ Assistant ได้ไม่เกิน 5 ตัว

## 5. ระบบทั้งหมด (`Features/`)

| ระบบ | ทำอะไร | ไฟล์หลัก |
|---|---|---|
| **Lobby** | เข้า/ออกห้อง, ส่ง packet ให้ระบบที่เกี่ยวข้อง, heartbeat, Dummy Client | [CoopLobbyManager.cs](Features/Lobby/CoopLobbyManager.cs) |
| **Roster** | กำหนดจำนวนตัวละคร 1–5, ปลดล็อก Exclusive Pages, Replica Pages | [FloorRosterService.cs](Features/Roster/FloorRosterService.cs) |
| **Loadout** | คลังร่วมแบบมาก่อนได้ก่อน (FCFS), ล็อกของตามเจ้าของ, ส่งเฉพาะส่วนที่เปลี่ยน | [SharedInventoryService.cs](Features/Loadout/SharedInventoryService.cs), [LoadoutDeltaService.cs](Features/Loadout/LoadoutDeltaService.cs) |
| **Appearance** | หน้าตา ชื่อ สกิน Battle Symbol และโปรไฟล์ผู้เล่นรายชั้น | [PlayerLoadoutProfileService.cs](Features/Appearance/PlayerLoadoutProfileService.cs) |
| **Save** | ส่งเซฟ Host ให้ Client, แยกเซฟ Client, backup loadout ของ Host | [SaveIsolationPatches.cs](Features/Save/SaveIsolationPatches.cs), [HostLobbyBackupService.cs](Features/Save/HostLobbyBackupService.cs) |
| **StageSync** | เนื้อเรื่อง, หน้าเตรียมสู้, เข้าด่าน, Spectator ในด่านที่ล็อกตัวละคร | [StageSyncService.cs](Features/StageSync/StageSyncService.cs) |
| **BattleSync** | การ์ด เป้า เต๋า เทิร์น และ state ระหว่างสู้ | ดูข้อ 7 |
| **EmotionEgo** | แต่ละคนเลือก Abnormality 1 จาก 3 และมีมือ E.G.O ของตัวเอง | [PerPlayerEmotionService.cs](Features/EmotionEgo/PerPlayerEmotionService.cs) |

## 6. เส้นทางการเล่นหนึ่งรอบ

```mermaid
sequenceDiagram
    participant H as Host
    participant C as Client
    H->>H: เปิดห้อง และ backup loadout เดิม
    C->>H: JoinRequest
    H->>C: JoinAccepted + LobbyState
    H->>C: HostStateSnapshot (เซฟแบบบีบอัด)
    C->>C: สำรองเซฟตัวเองในหน่วยความจำ แล้วใช้ของ Host
    C->>H: ขอแก้ Loadout
    H->>C: LoadoutDeltaSync
    H->>C: StoryOpenSync / StagePrepareSync
    H->>C: StageStartBattleSync
    C->>H: BattleSceneReady
    Note over H,C: ต่อสู้ (ข้อ 7)
    H->>H: บันทึกรางวัลลงเซฟ Host
    Note over H,C: ปิดห้อง Host คืน loadout เดิม และ Client คืนเซฟเดิม
```

## 7. การต่อสู้ในปัจจุบัน

| ช่วง | Host ส่ง | Client ทำ |
|---|---|---|
| เริ่มรอบ | Seed และค่าสถานะก่อนทอย | รอ seed แล้วจำลองเอง |
| เลือกการ์ด | เต๋าความเร็ว มือ และแผนศัตรู | ใช้ค่า Host แล้วส่งคำขอลงการ์ด |
| เริ่มเทิร์น | การ์ดทั้งหมด + combat seed | ปรับแผนให้ตรง |
| เรียงคิว | ลำดับแอ็กชัน | รอสูงสุด 3 วินาที |
| ทอยเต๋า | ผลเต๋าทีละลูก | ใช้ถ้ามาทัน ไม่ทันคำนวณเอง |
| จบแอ็กชัน | HP, Stagger, Light, buff | ใช้ถ้ามาทันใน 0.25 วินาที |

ไฟล์ตามหน้าที่:

- [BattleTurnSyncService.cs](Features/BattleSync/BattleTurnSyncService.cs): วงจรการต่อสู้, Ready, หลุด/ต่อใหม่
- [BattlePhasePatches.cs](Features/BattleSync/BattlePhasePatches.cs): ดัก phase ของเกมและแยก RNG
- [BattleCardSyncService.cs](Features/BattleSync/BattleCardSyncService.cs), [BattleControlPatches.cs](Features/BattleSync/BattleControlPatches.cs): การ์ด เป้า สิทธิ์คุม
- [BattleRoundStateSyncService.cs](Features/BattleSync/BattleRoundStateSyncService.cs): state ต้นรอบ
- [BattleActionQueueSyncService.cs](Features/BattleSync/BattleActionQueueSyncService.cs): ลำดับแอ็กชัน
- [BattleCombatDiceStreamService.cs](Features/BattleSync/BattleCombatDiceStreamService.cs), [BattleDiceDeterminismService.cs](Features/BattleSync/BattleDiceDeterminismService.cs): ผลเต๋า
- [BattlePostActionSyncService.cs](Features/BattleSync/BattlePostActionSyncService.cs): state หลังแอ็กชัน
- [BattleRngAndSpeedService.cs](Features/BattleSync/BattleRngAndSpeedService.cs): seed และความเร็วเกม

### ข้อเท็จจริงของเกมที่ใช้ออกแบบ

ตรวจจากลำดับการเรียก method ใน `Assembly-CSharp.dll`:

- **การปะทะ** (`BattleParryingManager`) และ **โจมตีฝ่ายเดียว** (`BattleOneSidePlayManager`) เรียกต่อกันจนจบในครั้งเดียว แล้วจึงเริ่มแอนิเมชันผ่าน `RencounterManager`
- **Mass Attack** (`BattleFarAreaPlayManager`) เดินผ่าน `FixedUpdate` เป็นช่วง: ทอยเต๋า → เอฟเฟกต์ → แอ็กชัน → จบ
- โค้ดภาพบางส่วนเรียก `RandomUtil` ตัวเดียวกับ gameplay เช่น `DamagedBloodEffect.Init`

## 8. จุดอ่อนที่รู้แล้ว

**อยู่คนละที่กับ Host**

- เนื้อเรื่อง, เข้าด่าน, ทอยเต๋า และปิด Victory เป็นคำสั่งครั้งเดียว ถ้า Client ยังไม่พร้อมก็หลุดหรือค้างได้
- ไม่มีตัวเช็กว่าอยู่ Act เดียวกันหรือมีศัตรูชุดเดียวกัน HUD แสดงแค่รอบกับ phase จึงขึ้นเหมือนกันได้แม้อยู่คนละ Act
- State จับคู่ยูนิตด้วยลำดับช่อง ถ้าอยู่คนละ Act ค่าจะไปลงผิดตัว

**ค่าไม่ตรงกัน**

1. Client รอ state หลังแอ็กชันแค่ 0.25 วินาที และ **ทิ้ง** snapshot ที่มาช้ากว่านั้น
2. ผลเต๋าที่มาไม่ทันถูกคำนวณเอง ซึ่งผิดได้เมื่อ min/max หรือ buff ไม่ตรง
3. State ไม่ครบ: buff ที่ไม่ใช่ keyword, buff เทิร์นหน้า, ตัวนับใน passive, emotion coin, ลำดับเด็ค, มือศัตรู, ค่าร่ายที่เปลี่ยน และมือที่ว่าง
4. RNG ของ gameplay กับภาพใช้ stream เดียวกัน และ method ฝั่ง gameplay 249 ตัวเรียก `UnityEngine.Random` ตรงๆ ซึ่งตั้ง seed แค่ต้นรอบกับต้น combat
5. ไม่มีตัวตรวจจับ desync ค่า `Overrides` ใน log เทียบกับค่าสุ่มเดิมของเกม จึงใช้วัดไม่ได้
6. การ์ดอ้างอิงด้วย card ID และตำแหน่งในมือ จึงแยกการ์ดซ้ำกันได้ไม่แน่นอน
7. Dummy Client ทดสอบได้แค่ Lobby และ Loadout ไม่จำลองการต่อสู้

ข้อ 1–6 มาจากการอ่านโค้ด อาการจริงมีภาพคู่ Host/Client ยืนยัน แต่ยังไม่ได้วัดว่าแต่ละข้อทำให้เพี้ยนบ่อยแค่ไหน

## 9. Network

- ช่องส่ง: [ICoopTransport.cs](Network/ICoopTransport.cs) มี TCP และ Steam เป็นตัวจริง
- รูปแบบ: ความยาว 4 byte + ชนิด 2 byte + ข้อความ UTF-8 สูงสุด 16 MB ([PacketCodec.cs](Network/PacketCodec.cs))
- **ข้อมูลที่มี `List` ของ class ให้ใช้ [PacketSerializer.cs](Network/PacketSerializer.cs)** เพราะ `JsonUtility` ทิ้งข้อมูลซ้อนใน mod DLL แบบเงียบๆ
- packet ทุกตัวถูกแจกจ่ายใน `CoopLobbyManager`

| ช่วงหมายเลข | เรื่อง |
|---|---|
| 1–10 | Lobby, Ready, Ping |
| 20–35 | Snapshot, Loadout, เนื้อเรื่อง, เข้าด่าน |
| 40–55 | การต่อสู้ และหน้าตาตัวละคร (49–51) |
| 60–63 | Emotion / E.G.O |

## 10. ไฟล์ที่เก็บในเครื่อง

อยู่ที่ `%USERPROFILE%\AppData\LocalLow\Project Moon\LibraryOfRuina\RuinaSimpleCoop\`

| ไฟล์ | เก็บอะไร |
|---|---|
| `config.json` | ชื่อ, PlayerId, port, ค่าตั้ง |
| `coop_profiles.json` | โปรไฟล์ของผู้เล่นทุกคน (ฝั่ง Host) |
| `banned_abno_pages.json` | Abnormality ที่ห้ามสุ่ม |
| `host_pre_lobby_backup.json` | Loadout เดิมของ Host ใช้กู้เมื่อเกมหลุด |

## 11. กฎเวลาแก้โค้ด

- ตอนใช้ข้อมูลจาก network ให้เปิด guard เช่น `IsApplyingNetworkSync` หรือ `IsApplyingRemoteCardAction` ไม่อย่างนั้น patch จะส่งกลับวนไม่จบ
- ทุก patch ต้องไม่ทำอะไรเมื่อ `CoopRole.Offline` เพื่อไม่กระทบการเล่นคนเดียว
- Host ต้องตรวจสิทธิ์ทุกคำขอ ห้ามเชื่อ Client
- Class ของ passive script ต้องอยู่ใน global namespace เกมจึงจะหาเจอ
- เปลี่ยนรูปแบบ packet ต้องเพิ่ม `ProtocolVersion`

## 12. Build และปล่อย

| งาน | คำสั่ง |
|---|---|
| Build อย่างเดียว | `dotnet build RuinaSimpleCoop.csproj -c Release -p:SkipModDeploy=true` |
| ลง mod ในเครื่อง | `.\deploy.ps1` (ปิดเกมก่อน และต้อง build ก่อน เพราะสคริปต์แค่ก๊อปไฟล์) |
| แพ็ก Workshop | `.\package_workshop.ps1` |

ขั้นตอนปล่อยเต็มอยู่ใน [RELEASE.md](RELEASE.md) และห้ามเปิด mod ตัว Local กับ Workshop พร้อมกัน
