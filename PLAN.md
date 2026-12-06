# แผนการพัฒนาม็อด Library of Ruina — RuinaSimpleCoop (PvE Co-op)

> **สถานะล่าสุด:**
> - **Phase 1:** ✅ เสร็จสมบูรณ์และทดสอบในเกมแล้ว (Roster Override 1–5 ตัว, Live UI Refresh, Unlock Exclusive Pages, Overlay UI กด `F6`)
> - **Phase 2:** ✅ เสร็จสมบูรณ์และทดสอบในเกมแล้ว (TCP LAN/Radmin, Lobby, Floor Affinity, Add Assistant, `coop_profiles.json`, Headless Dummy Client, Host Heartbeat 3s)
> - **Phase 3:** ✅ เสร็จสมบูรณ์และทดสอบในเกมแล้ว (Save Isolation, คลังกลางแบบ **FCFS**, Ownership Lock, Sync Key Page / Deck / Appearance Projection ทั้ง Vanilla & Modded, Story & Stage Entry Sync, Re-entrant `IsApplyingNetworkSync`, Built-in Black Silence + Binah + Angela Replica Pages ใน `F6 → Roster`)
> - **Phase 4:** ✅ เสร็จสมบูรณ์และทดสอบในเกมแล้ว (Battle RNG Seed & Speed Sync, Card/Target Sync + Target Lines, Purple Tear / Instant Card Mid-Round Hand Sync, Ownership Lock, Battle HUD + Ready Indicator, Disconnect Takeover & Reconnect)
> - **Phase 5:** ✅ เสร็จสมบูรณ์ (Per-Player 1-of-3 Abno & Personal E.G.O, ปิดระบบชั้นทีมเดิม, ข้าม Spectator/คนตาย, `banned_abno_pages.json`)
> - **Phase 6:** ✅ เสร็จสมบูรณ์ (Steam P2P SDR Relay + Steam Lobby & Friends Invite + Copy/Paste Lobby ID โดยยังเก็บ TCP LAN/Radmin ไว้ครบ)
> - **Phase 7 (Optional Polish):** ⏳ แยกหัว Custom บนสกิน Black Silence / Binah โดยยังเก็บชุดและแอนิเมชันอาวุธเดิมไว้ครบ
> - **Phase 8 (Release, Private Workshop & Open Source Prep):** ✅ เสร็จสมบูรณ์ (Dynamic `PackageId` จาก `ModContentInfo`, UI `v1.0.0-beta`, `package_workshop.ps1` + `workshop_upload.vdf`, `.gitignore`, `LICENSE` (MIT), `README.md`)

---

## 1. สรุปสเปกหลัก (Design Specification)

### โครงสร้างการเล่น (Core Gameplay)
- **โหมดการเล่น:** PvE Co-op เท่านั้น (Host-Authoritative)
- **การเชื่อมต่อ:** LAN / Radmin VPN ผ่าน **TCP** (ต่อยอด Steam P2P ทีหลังได้)
- **บทบาทผู้เล่น:**
  - **Host:** คุมระบบหลักทั้งหมด (เนื้อเรื่อง, เผาหนังสือ, เลือกด่าน, กดเข้าด่าน, กดเริ่ม/จบเทิร์น, ความเร็ว 1x/2x) และลงสู้ในตำแหน่ง **Patron** (ช่อง 0)
  - **Client (เพื่อน):** ใช้ **UI จัดตัวละครเดิมของเกม** (ไม่สร้าง UI จัดเด็คแยก) และพึ่งฝั่ง Host เป็นหลัก — ตอน Host เปิดเนื้อเรื่องให้ดึง Client ดูเนื้อเรื่องพร้อมกันเลย
- **จำนวนตัวละคร & Assistant:**
  - ทุกคนมีตัวหลักคนละ 1 ตัว (ทิ้งตัวทั่วไปของด่านได้เลย)
  - Host สามารถกด **Add Assistant** มอบให้ผู้เล่นคนไหนก็ได้คุมเพิ่มอีก 1 ตัว
  - **เพดานตัวละครในสนาม:** สูงสุด **5 ตัว** (รวม Host + เพื่อน + Assistant) เพื่อให้ตรงกับ Formation และ UI เดิมของเกม
- **ด่าน Story-locked (เช่น Black Silence / Realization ที่ล็อก Patron):** ให้ **Host โซโล่** ตามเงื่อนไขด่านเพื่อไม่ให้สคริปต์ด่านพัง โดย **Client เข้าไปดูแบบ Spectator** พร้อมกันได้

### ระบบคลังและอุปกรณ์ (Inventory & Loadout)
- **Exclusive Pages (Red Mist / Arbiter / Black Silence ฯลฯ):** ปลดล็อกให้ทุกคนสวมใส่ได้ (Patch ข้ามเช็กชั้น)
- **ระบบคลังกลางแบบ First-Come, First-Served (FCFS):** ใช้คลังกลางฝั่ง Host — ของชิ้นไหน (Key Page / Passive Source / Combat Page ใบสุดท้าย) ที่ผู้เล่นคนอื่นใส่อยู่แล้วจะ **ล็อกไม่ให้ดึงแย่ง** จนกว่าเจ้าของจะถอดคืนคลัง (แต่ย้ายข้ามตัวหลักกับ Assistant ของตัวเองได้) และแต่ละคนแก้ไขได้เฉพาะตัวละครของตัวเอง (ตัวของเพื่อนดูได้อย่างเดียว)

### ระบบ Abnormality & E.G.O Page
- **เลือกพลังชั้น (Floor Affinity):** ทุกคนเลือกได้ว่าจะใช้พลังของชั้นไหน (ซ้ำกันได้; ถ้า Host ไม่เลือก จะยึดตามชั้นที่กดเข้าด่าน) และปลดตาม Progress ของเซฟ Host
- **จังหวะแจก:** แจกพร้อมกันตอน **Team Emotion Level** อัป (1→5) โดยนับสิทธิ์ **ต่อผู้เล่น** (ไม่ได้แถมเพิ่มตาม Assistant ที่ Add แต่เลือกติด Abno Page ให้ Assistant ของตัวเองได้)
- **มือ E.G.O:** แยกมือ E.G.O รายผู้เล่น
- **Blacklist การ์ดเกรียน:** ตัด Abno Page สายฆ่า/ป่วนเพื่อน (เช่น *Mountain of Corpses* ฯลฯ) ผ่านไฟล์ `banned_abno_pages.json` ที่ Host แก้เองได้

### UX ระหว่างสู้ & การกันพัง (Safety)
- **ไม่แสดงเมาส์เพื่อน** (ลดแลคและโค้ด) แสดงแค่เส้นเล็งเป้า/ลูกเต๋าที่เพื่อนลง
- **ดูการ์ดเพื่อนได้** แต่ล็อกไม่ให้แก้การ์ดของคนอื่น
- **เริ่มเทิร์น:** เพื่อนกดปุ่ม **Ready** ขึ้นไฟเขียว แล้ว **Host กดเริ่มเทิร์นคนเดียว**
- **ความเร็วเกม (1x / 2x):** Sync ตาม Host ตลอด
- **เพื่อนเน็ตหลุดกลางด่าน & การกลับเข้าห้อง (Reconnect):**
  - ทันทีที่หลุด → โอนสิทธิ์คุมตัวละครของเพื่อนมาให้ **Host คุมแทนชั่วคราวทันที** ไม่ให้เกมค้าง
  - ถ้าเพื่อนจอยกลับมาขณะที่ยังสู้ไม่จบ → เข้ามาอยู่ในห้องรอได้เลย และ **คืนสิทธิ์คุมตัวละครเดิมให้อัตโนมัติทันทีที่จบด่าน**
- **ป้องกันเซฟฝั่ง Client (Save Isolation):** ขณะเป็น Client ม็อดจะบล็อกการเซฟทับไฟล์เกม (`SaveManager`) และใช้ข้อมูลคลัง/Progress ของ Host ใน Memory ชั่วคราวเท่านั้น — พอเพื่อนออกจากห้อง เซฟเดิมของเพื่อนจะอยู่ครบ 100%
- **เซฟตัวละครเพื่อน:** เก็บโปรไฟล์ (ชั้นที่เลือก, Key Page, Deck, Passive, Assistant) ไว้ฝั่ง Host (`coop_profiles.json`)

---

## 2. แนวทางทดสอบคนเดียว (Solo Testing)

1. **โหมด Debug / Headless Dummy Client (ใช้ใน Phase 1–3):** ทำเครื่องมือจำลอง Client ส่ง-รับ Packet ผ่าน `127.0.0.1` เพื่อเทสการสร้างห้อง, ดึงแย่งของ, และ Sync ข้อมูลได้โดยไม่ต้องเปิดเกม 2 จอ
2. **เปิดเกม 2 หน้าต่างเชื่อม `127.0.0.1` (ใช้เทสฉากสู้จริง Phase 4–5):** ใช้ `steam_appid.txt` (`1256670`) + ปิด Unity `single-instance` ใน `boot.config` (หรือใช้ Sandboxie) เพื่อเปิด Host และ Client วางคู่กันบนเครื่องเดียว

---

## 3. แผนการพัฒนาแบบแบ่ง 5 เฟส (Phased Roadmap)

### ✅ Phase 1: โครงม็อด & ระบบจัดตัวละครพื้นฐาน (DONE)
- `RuinaSimpleCoop.csproj` (`.NET Framework 4.7.2` คอมไพล์เทียบ `LibraryOfRuina_Data\Managed` โดยตรง) + `StageModInfo.xml` + `deploy.ps1`
- `Core/`: `ModInitializer.cs`, `CoopSessionState.cs`, `CoopRuntimeBehaviour.cs`
- `Config/`: `ModConfig.cs`
- `Features/Roster/`: `FloorRosterService.cs` (ใช้ `AccessTools.FieldRefAccess` อ่าน `_unitDataList` ตรงๆ + `RefreshActiveRosterUi()`), `RosterPatches.cs`, `ExclusivePagePatches.cs`
- `UI/`: `CoopOverlayGui.cs` (กด `F6` เปิด/ปิด)

### ✅ Phase 2: ระบบเชื่อมต่อ TCP (LAN/Radmin) & Lobby + Save Profile + Dummy Client (BUILT — รอเทส)
- สร้าง `Network/TcpHostServer.cs`, `Network/TcpClientConnection.cs`, `Network/PacketCodec.cs` (Length-prefixed TCP framing + JSON)
- สร้าง `Network/Packets/LobbyPackets.cs` (`JoinRequest`, `JoinAccepted`, `JoinRejected`, `LobbyState`, `FloorAffinityChange`, `AddAssistantRequest`, `ReadyToggle`, `DisconnectNotice`)
- สร้าง `Features/Lobby/CoopLobbyManager.cs` + `Features/Lobby/DummyClientManager.cs` (Spawn Local Dummy Client ผ่าน `127.0.0.1` จริง)
- อัปเกรด `UI/CoopOverlayGui.cs` ให้มีแท็บ **Lobby / Solo Test / Roster** (Host เปิดห้อง / Client ใส่ IP:Port จอยห้อง / เลือก Floor Affinity / Host กด Add Assistant / Kick)
- สร้าง `Config/ProfileStore.cs` (Save/Load `coop_profiles.json` ฝั่ง Host)

### ✅ Phase 3: คลังกลาง (FCFS) + Sync จัดตัวละคร + พาเข้าด่าน/ดูเนื้อเรื่อง + Save Isolation (BUILT — รอเทส)
- `Features/Save/`: `SaveIsolationPatches.cs` (บล็อก `SaveManager` ฝั่ง Client + Backup/Restore เซฟเดิมใน Memory อัตโนมัติตอนออกห้อง), `HostSaveSnapshotService.cs` (บีบอัด GZip + BinaryFormatter ส่งคลัง/Progress ของ Host)
- `Features/Loadout/`: `UnitOwnershipService.cs` (ผูกเจ้าของ Slot + ป้ายชื่อ `[You]`/`[Name]` + เช็กสิทธิ์ **FCFS**), `SharedInventoryService.cs` (Host-Authoritative Key Page / Deck / Passive + Dummy FCFS Test), `LoadoutPatches.cs` (ดัก UI จัดตัวเดิมของเกม)
- `Features/StageSync/`: `StageSyncService.cs`, `StageSyncPatches.cs` (Sync Story เปิด/ปิดพร้อม Host, Sync `PrepareBattle` & `StartBattle`, ตรวจด่าน Story-locked ให้ Host โซโล่และ Client เป็น Spectator)
- `Network/Packets/Phase3Packets.cs` + อัปเดต `CoopLobbyManager.cs`, `CoopOverlayGui.cs`

### ✅ Phase 4: Battle Sync & Combat UX (BUILT — รอเทส)
- `Network/Packets/Phase4Packets.cs` + `PacketCodec.cs` (`ProtocolVersion = "0.4.0"`)
- `Features/BattleSync/BattleRngAndSpeedService.cs`: Sync **RNG Seed** (`UnityEngine.Random` + `RandomUtil.randomValue`) ทุกรอบ + Sync ความเร็ว 1x/2x ตาม Host (`StageController.SetTimeLevel`)
- `Features/BattleSync/BattleCardSyncService.cs`: ตรวจสิทธิ์คุมตัวละคร (รวม Host Takeover), Sync การลง/ถอด/เปลี่ยนเป้าการ์ด (Speed Dice) + อัปเดตเส้นเล็งเป้า (`ui_TargetArrow`), และ Authoritative Turn Snapshot ตอนเริ่มเทิร์น
- `Features/BattleSync/BattleTurnSyncService.cs` + `BattlePhasePatches.cs` + `BattleControlPatches.cs`: ล็อกสิทธิ์คุมเฉพาะตัวของตัวเอง (ดูมือเพื่อนได้แต่แก้ไม่ได้), ปุ่ม **Ready** (Indicator) ฝั่ง Client + **Host กดเริ่มเทิร์นคนเดียว** (กดได้ตลอด), **Disconnect Takeover & Reconnect** (เพื่อนหลุดกลางด่าน → Host คุมแทนทันที; จอยกลับมา → รอจบด่านและคืนตัวอัตโนมัติ; Host หลุด = ปิดห้องหลุดหมด)
- `UI/BattleHudOverlay.cs`: แถบ Battle HUD มุมบนขวาแสดงไฟสถานะ Ready / Takeover / Waiting + ปุ่ม Ready / Start Turn

### ✅ Phase 5: ระบบ Abnormality & E.G.O แยกชั้นรายคน (BUILT)
- Hook จังหวะ **Team Emotion Level Up (1→5)** เพื่อสุ่ม Abno Page ตามชั้นที่แต่ละคนเลือก (ปลดตาม Progress เซฟ Host)
- กรองการ์ดเกรียนด้วย `banned_abno_pages.json`
- ให้ผู้เล่นเลือกติด Abno Page ให้ตัวหลักหรือ Assistant ของตัวเองได้
- แยกมือ **E.G.O Page** รายผู้เล่นและ Sync การใช้งานข้ามเครื่อง

### ✅ Phase 6: Steam P2P & Steam Friends Invite (BUILT — รอเทส)
- อ้างอิง `Facepunch.Steamworks.Win64.dll` ที่ติดมากับ `LibraryOfRuina_Data\Managed` โดยตรง
- แยกชั้น Transport (`Network/ICoopTransport.cs`, `Network/FrameReassembler.cs`) ให้ `CoopLobbyManager` รองรับทั้ง **TCP (LAN/Radmin)** และ **Steam P2P (`SteamNetworkingSockets` SDR Relay + Chunked Reliable 256 KB)** โดยไม่ต้องแก้โค้ด Lobby / Loadout / BattleSync
- **Steam Lobby & Invite (`Network/Steam/SteamLobbyHelper.cs`, `SteamHostTransport.cs`, `SteamClientTransport.cs`):**
  - Host กด **Host via Steam** → สร้าง Steam Lobby (`SteamMatchmaking.CreateLobbyAsync`) + ปุ่ม **Invite Friend** เปิด Steam Overlay (`SteamFriends.OpenGameInviteOverlay`) และปุ่ม **Copy ID**
  - Client กดรับ Invite / **Join Game** จาก Steam Friends (`OnGameLobbyJoinRequested` + `+connect_lobby`) หรือวาง Lobby ID กด **Join Steam** → เชื่อมต่อผ่าน Valve SDR Relay อัตโนมัติ ไม่ต้องใช้ Radmin / Port Forward
  - เก็บโหมด TCP LAN/Radmin ไว้เป็นทางเลือกสำรองสำหรับเทส 2 หน้าต่างบนเครื่องเดียวกัน (`127.0.0.1`)

### ⏳ Phase 7 (Optional Polish): Custom Head บนสกิน Black Silence / Binah & QoL
- ศึกษา Prefab `BlackSilence` / `Binah` เพื่อสลับเฉพาะส่วนหัวเป็นหัว Custom ของผู้เล่น โดยยังเก็บชุดและแอนิเมชันอาวุธเฉพาะ (`S8`/`S9`/Binah) ไว้ครบ
- ปรับปรุง QoL จากการเล่นจริงกับเพื่อน (เช่น แจ้งเตือนตอนเพื่อน Ready ครบ, ปรับขนาด/ตำแหน่ง Overlay UI)

### ✅ Phase 8: Release, Private Steam Workshop & Open Source Prep (DONE)
- **Dynamic Workshop `PackageId`:** แก้ `ReplicaPagesService.PackageId` ให้ดึง `uniqueId` จริงจาก `ModContentManager` / `ModContentInfo` ตอนโหลดม็อด (fallback เป็น `local.ruinasimplecoop`) รองรับทั้ง Local และ Steam Workshop
- **UI Version:** อัปเดตหัวหน้าต่าง `F6` เป็น `Ruina Simple Co-op (F6) — v1.0.0-beta`
- **Steam Workshop Packaging:** เพิ่ม `package_workshop.ps1` (แพ็กเฉพาะไฟล์รันไทม์ลง `dist/Workshop/`) และ `workshop_upload.vdf` (เทมเพลต SteamCMD ตั้ง `visibility = 1` Friends-Only)
- **Open Source Prep:** เพิ่ม `.gitignore`, `LICENSE` (MIT), และ `README.md` (ภาษาอังกฤษล้วน ครอบคลุม Vibe-Coded Disclaimer, Features, Save System, Caveats, Compatibility, Build Guide, Credits)

---

## 4. คำสั่ง Build ในโปรเจกต์
```powershell
$env:APPDATA = (Join-Path $PWD "obj\appdata")
dotnet build RuinaSimpleCoop.csproj -c Release -p:RestoreConfigFile=NuGet.Config -p:RestorePackagesPath=obj/packages
```
*(ถ้าไม่อยากให้ Auto-deploy เข้าโฟลเดอร์เกม ให้เติม `-p:SkipModDeploy=true`)*
