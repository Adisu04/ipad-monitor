# iPad Monitor

Z iPadu udělá druhý monitor pro Windows laptop. Obraz jde přes **USB-C kabel**, je to zdarma a bez časového limitu.

```
Windows                                              iPad
┌─────────────────────────────────┐   USB-C kabel   ┌───────────────────────┐
│ Virtual Display Driver           │                 │ aplikace „Monitor“     │
│   → druhý (virtuální) monitor    │                 │  - hardwarové dekódování│
│ IpadMonitorHost.exe              │ ─── H.264 ────▶ │  - zobrazí hned, bez   │
│   ffmpeg: snímání + kódování GPU │                 │    vyrovnávací paměti  │
│   usbmuxd (Apple Devices)        │ ◀── dotyky ──── │  - dotyk = myš          │
└─────────────────────────────────┘                 └───────────────────────┘
```

## 1. Jednorázová příprava na laptopu

1. Nainstalujte **iTunes a iCloud z webu Applu** ([iTunes 64bit](https://www.apple.com/itunes/download/win64)), ne z Microsoft Storu. Přidají ovladač pro iPad přes kabel a potřebuje je i Sideloadly. Verze ze Storu (včetně Apple Devices) nejdřív odinstalujte.
2. Nainstalujte **[Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver/releases)**: stáhněte `VDD.Control.25.7.23.zip`, rozbalte, spusťte VDD Control a klikněte na Install. Přidá do Windows další monitor.
   - Do `C:\VirtualDisplayDriver\vdd_settings.xml` přidejte pod `<resolutions>` rozlišení **2360 × 1640** @ 60 a restartujte PC.
   - V Nastavení › Systém › Obrazovka zvolte **Rozšířit tyto displeje** a monitor přesuňte tam, kde iPad fyzicky leží. Měřítko nastavte třeba na 200 %, aby text nebyl drobný.
3. V [Releases](../../releases/latest) stáhněte `IpadMonitorHost-win-x64.zip` (pro Intel/AMD) nebo `IpadMonitorHost-win-arm64.zip` (pro Snapdragon) a rozbalte ho do libovolné složky.

## 2. Instalace aplikace do iPadu (bez Macu)

1. Na laptop nainstalujte **[Sideloadly](https://sideloadly.io)** (zdarma).
2. Z [Releases](../../releases/latest) stáhněte `iPadMonitor.ipa`.
3. Připojte iPad kabelem, v Sideloadly vyberte iPad, zadejte své Apple ID, přetáhněte do okna `iPadMonitor.ipa` a klikněte na **Start**.
4. Na iPadu zapněte **Nastavení › Soukromí a zabezpečení › Režim pro vývojáře** (iPad se restartuje).
5. Na iPadu v **Nastavení › Obecné › Správa VPN a zařízení** potvrďte důvěru svému Apple ID.

### Omezení 7 dní a jak ho obejít

S bezplatným Apple ID platí podpis aplikace **7 dní**. Potom se aplikace nespustí, dokud ji znovu nepodepíšete. Data se neztratí, jen zopakujete krok 3 (asi minuta).

Automaticky:
- **Sideloadly:** u nainstalované aplikace zapněte automatické obnovování (auto-refresh). Sideloadly ji pak sám obnoví, když je zapnutý laptop a iPad je na stejné Wi-Fi nebo připojený kabelem.
- V Apple Devices zapněte u iPadu volbu **„Zobrazit tento iPad, když je na Wi-Fi“**, aby se obnova dala udělat i bez kabelu.
- Jako alternativu lze použít **AltStore + AltServer** pro Windows, který obnovuje aplikace na pozadí přes Wi-Fi.

Bez obnovování by to šlo jen s placeným Apple Developer účtem (99 $ ročně, podpis platí 1 rok).

## 3. Používání

1. Připojte iPad kabelem a odemkněte ho. Při prvním připojení potvrďte „Důvěřovat tomuto počítači“.
2. Na laptopu spusťte `IpadMonitorHost.exe`. Otevře se malé okno se stavem a nastavením (snímky za sekundu, ostrost, ovládání dotykem). Při prvním spuštění sám vybere nejrychlejší kodér (NVIDIA / AMD / Intel / Windows / software) a uloží ho do `config.json`. Minimalizací se okno schová k hodinám a program běží dál.
3. Na iPadu otevřete aplikaci **Monitor**. Obraz naskočí během chvilky.

Ovládání dotykem:
- klepnutí = levé kliknutí, tažení prstem = tažení myší
- dva prsty = posouvání (scroll)
- dlouhé podržení = pravé kliknutí

### Nastavení (`config.json` vedle exe)

| Klíč | Výchozí | Význam |
|---|---|---|
| `Fps` | 60 | snímky za sekundu (při sekání zkuste 30) |
| `BitrateMbps` | 15 | ostrost obrazu; vyšší = ostřejší, ale víc dat přes kabel |
| `Encoder` | (auto) | `nvenc`, `amf`, `qsv`, `mf`, `x264` |
| `Adapter`, `Output` | -1 | který monitor posílat (-1 = automaticky ten, který není hlavní) |
| `TouchInput` | true | ovládání PC dotykem z iPadu |
| `AutoExtend` | true | při spuštění přepne Windows z „Zobrazit pouze na 1“ na „Rozšířit“ |
| `RestoreOnExit` | true | po zavření programu vrátí „Zobrazit pouze na 1“ (jen když přepnul program) |

Volby příkazové řádky: `--fps 30`, `--bitrate 40`, `--encoder x264`, `--redetect`, `--ip 192.168.x.x` (přes Wi-Fi místo kabelu, adresa se ukáže na iPadu).

## Řešení potíží

- **„Nevidím službu Apple Mobile Device Service“:** nainstalujte iTunes z webu Applu.
- **„Čekám na iPad na USB kabelu“:** odemkněte iPad, potvrďte důvěru, zkuste jiný kabel nebo port.
- **„Otevřete na něm aplikaci Monitor“:** aplikace musí být na iPadu otevřená v popředí.
- **„Nenašel jsem žádný druhý monitor“:** zkontrolujte Virtual Display Driver a režim „Rozšířit“.
- **Černá obrazovka nebo chyba kodéru:** spusťte s `--redetect`, případně `--encoder x264`.

## Sestavení

Vše se sestavuje automaticky na GitHub Actions (`.github/workflows/build.yml`) při každém pushi do `main`:
- aplikace pro iPad na macOS runneru (XcodeGen + xcodebuild, bez podpisu, podepíše ji až Sideloadly)
- program pro Windows (.NET 8, jeden exe soubor) + ffmpeg z [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds)

Hotové soubory se objeví v Releases pod štítkem `latest`.
