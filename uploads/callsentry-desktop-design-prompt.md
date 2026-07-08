# CallSentry Desktop — UI/UX Design Prompt

## Kontekst

"CallSentry" — call-markaz operatorlari uchun qo'ng'iroqlarni kuzatuvchi/yozib oluvchi tizim. Hozir Android versiyasi bor (Material 3, yashil brend rangi); endi shu tizimning **Windows desktop versiyasi** uchun UI/UX dizayn kerak. Dastur asosan orqa fonda **Windows Service** sifatida ishlaydi (GSM shlyuz orqali qo'ng'iroqlarni kuzatadi), operator bilan aloqasi **system tray icon + undan ochiladigan bitta oyna** orqali bo'ladi (Docker Desktop / Slack / softphone dasturlar kabi patterns).

## Brend / vizual identifika

Android ilovadan meros qoluvchi rang tizimi (Material 3, "yashil" brend):

**Light theme:**
- Primary: `#1B6C3F` (to'q yashil), Primary Container: `#A6F2BB`
- Secondary: `#4F6353`, Tertiary (ko'k-yashil aksent): `#3A646F`
- Background/Surface: `#F6FBF3`, On-surface: `#181D18`
- Error: `#BA1A1A`

**Dark theme:**
- Primary: `#8BD5A0`, Primary Container: `#00522C`
- Background/Surface: `#101511`, On-surface: `#DFE4DC`
- Error: `#FFB4AB`

Bu ranglarni Windows'ning **Fluent Design / WinUI 3** tizimiga accent-color sifatida moslashtiring (native Windows react qiladigan komponentlar — Mica/Acrylic fon, standart Segoe UI Variable shrift — lekin accent rang Android bilan bir xil yashil bo'lsin, shunda ikkala platforma bir brend sifatida tanilsin).

## Ilova turi va navigatsiya modeli

- **System tray icon** — doimiy ko'rinadi. Holatga qarab icon rangi/belgisi o'zgaradi: yashil (onlayn+ulangan), sarg'ish (ulanmoqda/qisman muammo), qizil/kulrang (oflayn/uzilgan).
- Tray icon ustiga bosilganda **bitta asosiy oyna** ochiladi (popup emas, to'liq resizable window — chunki tarix jadvali va sozlamalar ko'p joy talab qiladi).
- Oyna ichida chap tomonda **yon panel navigatsiya** (ikonka + label): Boshqaruv paneli, Qo'ng'iroqlar tarixi, Sozlamalar.
- Oyna yopilganda dastur to'xtamaydi — faqat tray'ga yashiriladi (minimize-to-tray), chunki asosiy ish fon jarayonida davom etadi.
- Tray kontekst-menyusi (o'ng klik): "Oynani ochish", "Xizmatni to'xtatish/yoqish", "Chiqish".

## Ekranlar

### 1. Login / Sozlash (birinchi ishga tushirish)
Android `LoginScreen`ga mos, desktopga moslashtirilgan:
- Markazlashgan karta-shakldagi forma (400px kenglik taxminan): Server URL, Login, Parol maydonlari.
- "Ulanish" tugmasi, xato holatida forma ostida qizil xabar (masalan "Login yoki parol xato").
- Yuklanish holatida tugma ichida spinner.
- Muvaffaqiyatli login'dan so'ng avtomatik Dashboard'ga o'tadi.

### 2. Dashboard (Boshqaruv paneli) — asosiy ekran
Android `DashboardScreen`dagi status-karta patternini davom ettiring, lekin desktop uchun GSM/SIP qatlamini qo'shing:

Status kartalari (grid yoki vertikal ro'yxat, har biri ikonka+sarlavha+izoh+rang-kod: yashil=yaxshi, kulrang/qizil=muammo):
1. **Sessiya** — onlayn/oflayn, agent nomi.
2. **WebSocket** — Ulangan / Ulanmoqda… / Uzilgan (server bilan real-vaqt aloqa).
3. **GSM shlyuz / SIP** — Ro'yxatdan o'tgan / Kutilmoqda / Uzilgan (yangi karta — Android'da yo'q edi, chunki bu yerda SIM fizik qurilmada emas).
4. **Xizmat holati** — Ishlamoqda / To'xtatilgan.
5. **Oxirgi sinxronizatsiya** — vaqt + jami/navbatdagi qo'ng'iroqlar soni.

Harakat tugmalari (kartalar ostida, gorizontal yoki vertikal qator): Xizmatni yoqish/o'chirish, Hozir sinxronlash, Tarixni ochish, Sozlamalarni ochish, Chiqish (qizil rangda, pastda ajratilgan).

**Joriy qo'ng'iroq indikatori (yangi, desktopga xos):** agar hozir faol qo'ng'iroq bo'lsa, Dashboard tepasida alohida ajralib turuvchi banner — raqam, davomiyligi (jonli hisoblagich), yo'nalish (kiruvchi/chiquvchi) ikonkasi bilan.

### 3. Qo'ng'iroqlar tarixi
Android `HistoryScreen`ga mos, lekin desktop uchun jadval (table) ko'rinishida:
- Ustunlar: Vaqt, Raqam/Kontakt, Yo'nalish (ikonka: kiruvchi/chiquvchi/o'tkazib yuborilgan), Davomiylik, Sinxronizatsiya holati (✓/⏳/✗).
- Yuqorida qidiruv maydoni + sana filtri.
- Qator ustiga bosilganda tafsilot paneli o'ng tomonda ochiladi (master-detail layout) — Android'dagi alohida `CallDetailScreen` o'rniga, desktopda ko'proq joy borligi uchun yon panel qulayroq.
- Tafsilot panelida: audio pleer (agar yozuv bo'lsa, waveform + play/pause), qo'ng'iroq metama'lumotlari, qayta yuborish tugmasi (agar sync xato bo'lsa).

### 4. Sozlamalar
Android `SettingsScreen` + `PermissionsScreen` mantig'ini birlashtiring, bo'limlarga ajrating (chap tomonda kichik ichki tab yoki accordion):
- **Hisob** — server URL, agent ma'lumoti, chiqish tugmasi.
- **GSM shlyuz** — shlyuz IP/port, SIP registratsiya sozlamalari, SMS API sozlamalari (URL/kalit), "Test ulanish" tugmasi (natija darhol ko'rinadi: ✓/✗ + xato matni).
- **Xizmat** — Windows'da avtomatik ishga tushirish (checkbox), qayta ishga tushirish tugmasi.
- **Diagnostika** — log fayllarni ochish tugmasi, oxirgi N ta WS/SIP hodisasi ro'yxati (jonli yangilanadigan kichik konsol/log oynasi) — bu WS uzilish muammolarini operatorning o'zi ko'rishi uchun juda foydali.

## Holatlar (har bir ekran uchun dizaynerga eslatma)
Har bir asosiy ekran uchun quyidagi holatlarni ham loyihalang:
- Bo'sh holat (masalan tarix bo'sh bo'lsa).
- Yuklanish holati (skeleton/spinner).
- Xato holati (tarmoq yo'q, server javob bermayapti — aniq, tushunarli xabar bilan).
- Light va Dark rejim — ikkalasi ham.

## Dizayn yetkazib berish formati
Dizaynerdan/AI vositasidan so'rang:
- Har bir ekran uchun wireframe/mockup (Figma yoki PNG), light+dark variantlari bilan.
- Umumiy komponent kutubxonasi: tugmalar, status-kartalar, jadval qatori, banner, tray-icon holat variantlari (kamida 3 rang holati) — alohida asset sifatida.
- Oyna o'lchami: minimal 900×600px, resizable, minimal kenglik cheklovi bilan (masalan 720px'dan kichik bo'lmasin — tarix jadvali siqilib qolmasin).
