# Release & Project Links (GitHub + Steam Workshop)

ไฟล์นี้ใช้บันทึกช่องทางหลักของโปรเจกต์ **Ruina Simple Co-op** และคำสั่งสำหรับอัปเดตทั้ง **GitHub** และ **Steam Workshop**

---

## 1. GitHub (Source Code — Open Source / MIT License)
- **Repository:** https://github.com/bosszaza2547/LOR-Multiplayer-Mod
- **Remote URL:** `https://github.com/bosszaza2547/LOR-Multiplayer-Mod.git`
- **Branch หลัก:** `main`

### คำสั่งอัปเดตโค้ดขึ้น GitHub
```powershell
git status
git add .
git commit -m "อธิบายสิ่งที่แก้/เพิ่ม"
git push
```

---

## 2. Steam Workshop (Mod Distribution)
- **Workshop Page:** https://steamcommunity.com/sharedfiles/filedetails/?id=3852003201
- **Workshop ID (`publishedfileid`):** `3852003201`
- **App ID (Library of Ruina):** `1256670`
- **VDF Config:** `workshop_upload.vdf`
- **SteamCMD Path (เครื่องนี้):** `C:\Users\ASUS\Desktop\Mr Boss Works\steamcmd\steamcmd.exe`

### คำสั่งอัปเดตม็อดขึ้น Steam Workshop (ทับตัวเดิม เพื่อนอัปเดตอัตโนมัติ)
1. แพ็กไฟล์ใหม่ลง `dist\Workshop\`:
   ```powershell
   .\package_workshop.ps1
   ```
2. แก้ `"changenote"` ใน `workshop_upload.vdf` *(ถ้าแก้ Description บนเว็บ Steam ไว้แล้ว ให้ลบบรรทัด `"description"` ใน `workshop_upload.vdf` ออก เพื่อไม่ให้ SteamCMD เขียนทับ)*
3. อัปโหลดด้วย SteamCMD (เปลี่ยน `YOUR_STEAM_LOGIN` เป็นชื่อ Login Steam):
   ```powershell
   & "C:\Users\ASUS\Desktop\Mr Boss Works\steamcmd\steamcmd.exe" +login YOUR_STEAM_LOGIN +workshop_build_item "C:\Users\ASUS\Desktop\Mr Boss Works\Library of Ruina Multiplayer Mod\workshop_upload.vdf" +quit
   ```

---

## 3. ข้อควรจำตอนเทสในเครื่อง
- **ห้ามเปิดม็อด Local กับตัว Steam Workshop พร้อมกัน** (เกมจะโหลดซ้ำ 2 ตัว) — ตอนเทสตัว Workshop ให้ปิดตัว Local ในหน้า Mod ของเกม หรือย้าย `LibraryOfRuina_Data\Mods\RuinaSimpleCoop` ออกก่อน
- เวลา Build ปกติไม่อยากให้ Auto-deploy ทับโฟลเดอร์เกม ให้เติม `-p:SkipModDeploy=true`
