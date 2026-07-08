# CallSentry Desktop — Build Prompt

## Kontekst

Mavjud "CallSentry" Android ilovasi bor — u telefonga o'rnatilib, telefon SIM-kartasidagi qo'ng'iroqlarni kuzatadi, yozib oladi va CRM backend bilan WebSocket+REST orqali sinxronlanadi. Endi shu funksionallikning **Windows desktop (.exe) versiyasini** qurish kerak — bu safar SIM karta telefonda emas, balki kompyuterga tarmoq orqali ulangan **GSM-to-VoIP shlyuzda** (masalan GoIP, Dinstar, Yeastar TG, OpenVox — model keyinroq tanlanadi) joylashgan bo'ladi. Shlyuz SIM liniyasini SIP orqali ochib beradi.

Backend allaqachon mavjud va **o'zgarmaydi** — desktop dastur xuddi Android ilova ishlatgan xuddi shu WebSocket va REST shartnomasidan foydalanadi (pastda keltirilgan). Vazifa — shu shartnomani SIP/RTP orqali GSM shlyuz bilan gaplasha oladigan Windows dasturga bog'lab beruvchi klient yozish.

## Texnologik stack (tavsiya)

- **Til/platforma:** C# / .NET 8, `dotnet publish -r win-x64 --self-contained -p:PublishSingleFile=true` orqali bitta `.exe` chiqariladi.
- **SIP/RTP stack:** [SIPSorcery](https://github.com/sipsorcery-org/sipsorcery) (ochiq manba, .NET uchun to'liq SIP UA + RTP media stack, registrar/server rejimini ham qo'llab-quvvatlaydi).
- **WebSocket:** `System.Net.WebSockets.ClientWebSocket`.
- **HTTP/REST:** `HttpClient` + `System.Text.Json`.
- **Lokal DB (offline navbat):** SQLite (`Microsoft.Data.Sqlite` yoki `LiteDB`).
- **Ishga tushirish/uzluksizlik:** Windows Service sifatida o'rnatiladigan bo'lishi kerak (`Microsoft.Extensions.Hosting.WindowsServices`), Service Recovery orqali crash bo'lsa avtomatik qayta ishga tushadi. Ixtiyoriy: status ko'rsatuvchi tray-icon UI (WPF/WinForms, alohida jarayon emas — servis bilan bir xil exe ichida ham bo'lishi mumkin).
- **Logging:** Serilog, fayl+konsolga, kunlik rotatsiya bilan.

## Funktsional talablar

### 1. Login / sozlash
- Ilk ishga tushirishda (yoki tray-icon konfiguratsiya oynasida): Server URL, Login, Parol kiritiladi.
- `POST {serverUrl}/api/mobile/auth/login` — body `{login, password}` → javob `{token, agentId, wsUrl}`.
- Token va sozlamalar mahalliy shifrlangan holda saqlanadi (masalan Windows DPAPI — `ProtectedData.Protect`).

### 2. GSM shlyuz bilan SIP integratsiyasi
- Dastur o'zi engil SIP registrar/server bo'ladi — shlyuz shu dasturga REGISTER qiladi (shlyuz tomonida "SIP server = <bu kompyuter IP>:5060" deb sozlanadi).
- Kiruvchi qo'ng'iroq: shlyuzdan INVITE keladi → holat "ringing" → chaqiruvchi raqam SIP `From`/`P-Asserted-Identity` headerdan olinadi → 180 Ringing qaytariladi → foydalanuvchi/avto javob strategiyasiga qarab 200 OK bilan javob beriladi → holat "offhook".
- Chiquvchi qo'ng'iroq (click-to-call): backend WS orqali `{"action":"dial","number":"+998...","commandId":".."}` yuborganda, shlyuz orqali SIP INVITE originatsiya qilinadi (raqamga).
- Qo'ng'iroq tugashi: BYE/CANCEL kelganda yoki yuborilganda → holat "idle", yakuniy yozuv shakllantiriladi (Android'dagi `onIdle()` mantig'iga o'xshash: direction, startedAt, answeredAt, endedAt, durationSec, remoteNumber, contactName — agar mahalliy kontaktlar bazasi bo'lmasa, bu maydon backend orqali to'ldirilishi mumkin).
- Kodek: shlyuz odatda G.711 (PCMA/PCMU) beradi — SIPSorcery shu kodeklarni default qo'llab-quvvatlaydi.

### 3. Qo'ng'iroq yozib olish
- Har ikki yo'nalishdagi RTP audio oqimini alohida yoki mikslangan holda WAV faylga yozish (SIPSorcery'ning `RTPSession`/media pipeline orqali PCM frame'larni ushlab, `NAudio` yoki oddiy WAV yozuvchi bilan diskka saqlash).
- Fayl nomlash/joylashuv Android'dagi kabi: `call_recordings/{callId}.wav` (yoki mp3'ga siqish, agar hajmni kamaytirish kerak bo'lsa — ixtiyoriy).

### 4. Backend bilan WebSocket protokoli (Android bilan bir xil — o'zgartirmang)

**Ulanish:** `wss://.../ws?token=<JWT>` (query param) + `Authorization: Bearer <JWT>` header (ikkalasi ham, chunki mavjud backend shuni kutadi).

**Server → klient (kiruvchi JSON):**
```json
{"action":"dial|ping|logout|config_update|send_sms","commandId":"..","number":"+998..","to":"+998..","text":"...","config":{...}}
```

**Klient → server (chiquvchi):**
```json
{"type":"ack","commandId":"..","status":"done|failed"}
{"type":"presence","agentId":"..","online":true}
```

**Heartbeat/reconnect mantig'i (Android'dagi `WebSocketClient.kt` bilan bir xil bo'lsin):**
- WS-protokol darajasidagi ping har 20s (`ClientWebSocket` o'zida ping/pong avtomatik emas — .NET'da qo'lda timer bilan `WebSocketMessageType` orqali amalga oshiring, yoki `keepAliveInterval` ni `ClientWebSocketOptions.KeepAliveInterval = TimeSpan.FromSeconds(20)` ga o'rnating).
- Ilova darajasidagi `presence` heartbeat har 30s.
- Serverdan `{"action":"ping"}` kelsa — darhol `presence` bilan javob beriladi (bu backend shartnomasi bo'yicha "pong" o'rnini bosadi).
- Uzilganda: eksponensial backoff bilan qayta ulanish — 2s, 4s, 8s, 16s, 32s, keyin 60s'da qotadi.
- Windows tarmoq holati o'zgarganda (`NetworkChange.NetworkAvailabilityChanged` yoki `NetworkChange.NetworkAddressChanged` eventi) darhol (backoff kutmasdan) qayta ulanishga urinish.

### 5. REST sinxronizatsiya (backend endpointlari — o'zgarmaydi)

| Metod | Endpoint | Tavsif |
|---|---|---|
| POST | `/api/mobile/auth/login` | `{login,password}` → `{token, agentId, wsUrl}` |
| POST | `/api/mobile/calls` | qo'ng'iroq metadatasi → `{id}` |
| POST | `/api/mobile/calls/{serverCallId}/audio` | audio fayl (`multipart/form-data`) → `200 OK` |
| POST | `/api/mobile/calls/{serverCallId}/events` | `{type, at}` (ringing/answered/ended) |
| POST | `/api/mobile/agents/heartbeat` | onlayn holatni yangilaydi |

- Qo'ng'iroq tugagach: avval metadata (`/calls`) yuboriladi, javobdagi `id` bilan audio fayl (`/calls/{id}/audio`) va event'lar (`/calls/{id}/events`) yuboriladi.
- Tarmoq yo'q bo'lsa — SQLite navbatga yoziladi, tarmoq qaytganda avtomatik qayta yuboriladi (retry bilan, Android'dagi WorkManager sync mantig'iga o'xshash — masalan `System.Threading.Timer` yoki oddiy background loop bilan).

### 6. SMS yuborish (`send_sms` buyrug'i)
- WS orqali `{"action":"send_sms","commandId":"..","to":"+998...","text":"..."}` kelganda, tanlangan GSM shlyuzning **o'ziga xos** SMS API'si orqali (odatda HTTP GET/POST so'rov yoki AT-buyruq interfeysi) yuboriladi.
- **Diqqat:** bu qism shlyuz modeliga qattiq bog'liq — model tanlangach, o'sha shlyuzning texnik hujjatidagi SMS HTTP API (masalan GoIP: `http://<gateway-ip>/sendSMS?...`) ga moslab yozish kerak. Muvaffaqiyat/xato holatiga qarab `ack` (`done`/`failed`) yuboriladi.

### 7. Boshqa buyruqlar
- `logout` — token/sessiyani tozalash, WS/SIP ulanishlarni yopish, dastur "logged out" holatiga o'tadi (lekin servis o'zi ishlab turadi, keyingi login'ni kutadi).
- `config_update` — hozircha faqat qabul qilinganini `ack` bilan tasdiqlash (Android bilan bir xil, keyinchalik kengaytirilishi mumkin).

## Nofunktsional talablar

- **Uzluksizlik:** Windows Service sifatida o'rnatiladi (`sc create` yoki installer orqali), "Recovery" tab'da crash bo'lsa avtomatik restart sozlansin. Bu Android'dagi foreground-service/OEM-killer muammosidan tubdan ishonchliroq.
- **Xavfsizlik:** barcha aloqa HTTPS/WSS orqali; token/parol log fayllarga ochiq matnda yozilmasin.
- **Loglash:** har bir WS ulanish/uzilish, SIP holat o'zgarishi, sinxronizatsiya xatosi log fayliga yoziladi (diagnostika uchun).
- **Paketlash:** yakuniy natija — bitta `.exe` fayl (self-contained, .NET runtime alohida o'rnatilishi shart bo'lmasin), + Windows Service sifatida o'rnatish uchun oddiy installer skript (masalan Inno Setup).

## Hozircha noaniq va hal qilinishi kerak bo'lgan narsalar

1. **Aniq GSM shlyuz modeli** — SIP registratsiya rejimi va SMS API formati modelga qarab farq qiladi; birinchi qadam sifatida model tanlab, uning texnik hujjatini o'rganish kerak.
2. **Bir nechta agent/liniya bo'lsa** — bitta shlyuz+dastur bitta SIM liniyasiga mo'ljallanganmi yoki bir nechta liniyani bitta dastur boshqaradimi (ko'p-kanalli shlyuzlar bir nechta SIM'ni bitta qurilmada ushlaydi) — talabga qarab dastur bitta yoki ko'p SIP account bilan ishlashi kerak bo'lishi mumkin.
3. **Kontakt nomini aniqlash** — Android'da telefon kontaktlaridan olingan (`PhoneUtils.resolveContactName`); desktop versiyada bu manba yo'q, backend'dan yoki CRM'ning o'z kontakt bazasidan olinishi kerak bo'ladi.

---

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
