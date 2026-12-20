# Mist Site Monitor

**Mist Technologies** · Windows 11 desktop dashboard for your UptimeRobot monitors

Mist Site Monitor shows, at a glance, whether your websites are up:

- **GREEN** `ALL SYSTEMS OPERATIONAL`: every selected website reports UP.
- **RED** `SYSTEM OUTAGE DETECTED`: at least one website is confirmed DOWN. The affected sites are listed in red.
- **AMBER**: something is uncertain (UptimeRobot can't be reached, a monitor is paused or still being re-checked). Amber never claims an outage that hasn't been confirmed.

It runs in the system tray, sends a Windows notification when a site goes down or recovers, and gives you one-click **LAUNCH IN CHROME** and **OPEN UPTIMEROBOT DASHBOARD** buttons.

The app **only reads** from UptimeRobot. It never creates, edits, pauses or deletes monitors.

---

## 1. Installation

### From the package (no .NET install needed)

1. Unzip `MistSiteMonitor-1.0.0-win-x64.zip`.
2. Double-click **Install.cmd**.
   - It copies the app to `%LOCALAPPDATA%\Programs\MistSiteMonitor`.
   - It creates a **Desktop** shortcut and a **Start > Mist Technologies** shortcut.
   - No administrator rights are needed.
3. The app starts and shows the welcome screen.

To uninstall, run **Uninstall.cmd** from the install folder. Add `-RemoveSettings -RemoveApiKey` to also erase settings and the saved key:

```powershell
powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\MistSiteMonitor\uninstall.ps1" -RemoveSettings -RemoveApiKey
```

> **Windows SmartScreen:** because the .exe isn't code-signed, Windows may say "Windows protected your PC". Click **More info > Run anyway**. That's normal for apps you build yourself.

---

## 2. Getting an UptimeRobot API key

1. Sign in at <https://dashboard.uptimerobot.com/>.
2. Go to **Integrations & API**.
3. Create a **Read-only API key**. This is the safest choice: it can view monitors but can't change anything.
4. Copy the key. You'll paste it into the app.

Don't paste your key into chats, emails or GitHub.

---

## 3. First-time setup

1. **Welcome screen**: paste the API key and click **CONNECT**. The app tests the key against UptimeRobot.
2. **Choose websites**: tick up to **three** monitors from your account. The SearXNG health check (`https://search.misttechnologies.net/healthz`) is pre-ticked if it's in your account.
3. Click **FINISH**. The dashboard opens and the first status check runs immediately.

Monitors are matched by their **unique UptimeRobot ID**, so renaming a monitor in UptimeRobot won't break anything.

> Your account currently needs at least one monitor. If you have fewer than three, the dashboard shows the ones you have. Add more monitors in UptimeRobot later and select them in **Settings**.

---

## 4. Using the dashboard

| Area | What it shows |
|---|---|
| Big light | Overall health (green / red / amber) |
| Headline | `ALL SYSTEMS OPERATIONAL`, `SYSTEM OUTAGE DETECTED`, `CONNECTION PROBLEM`, or `STATUS UNCERTAIN` |
| Red list | Each website that is DOWN |
| Amber notes | Why the status is uncertain (e.g. "Can't reach UptimeRobot... showing last status from 3:05 PM") |
| Cards | One per website: name, URL, ONLINE / DOWN label, response time, last update, **LAUNCH IN CHROME** |
| Footer | Last successful update and the next scheduled refresh |

- **REFRESH NOW** asks UptimeRobot for the latest status immediately.
- **LAUNCH IN CHROME** opens that website in Google Chrome. If Chrome isn't installed, the app tells you (it never silently uses a different browser).
- **OPEN UPTIMEROBOT DASHBOARD** opens dashboard.uptimerobot.com in your default browser. It turns big and red during an outage.

### System tray

- Closing or minimizing the window keeps monitoring running in the tray (if "Minimize and close to the system tray" is on).
- The tray dot is green, red or amber.
- **Double-click** the dot to open the dashboard.
- **Right-click** for: Show Application, Refresh Now, Open UptimeRobot Dashboard, Exit.

### Notifications

- **MIST TECHNOLOGIES ALERT / Website DOWN: site.com** when a site goes down.
- **MIST TECHNOLOGIES RECOVERED / Website ONLINE: site.com** when it comes back.
- You get exactly one alert per outage, not one every minute. If a site recovers and goes down again, you get a new alert.
- If a site is already down when the app starts, you get one alert for it.

---

## 5. Settings

| Section | Options |
|---|---|
| API key | Test connection, save a new key, remove the saved key |
| Websites | Load the monitor list and choose up to three |
| Refresh | Every 30 s, 60 s (default), 2 min, 5 min, or manual only |
| Notifications | On/off, outage alerts, recovery alerts |
| Application | Start with Windows, minimize/close to tray, launch minimized, dark/light appearance, open log folder |

**About refresh speed:** this only controls how often the app *asks* UptimeRobot. How often UptimeRobot *checks your sites* is set in UptimeRobot (every 5 minutes on the free plan). UptimeRobot's free API allows 10 requests per minute; the app stays under 8 and slows down automatically if UptimeRobot asks it to.

---

## 6. Where things are stored

| What | Where |
|---|---|
| API key | **Windows Credential Manager** (Control Panel > Credential Manager > Windows Credentials > `MistTechnologies/MistSiteMonitor/UptimeRobotApiKey`). Encrypted with your Windows login. Never in a file. |
| Settings | `%APPDATA%\MistTechnologies\MistSiteMonitor\settings.json` (monitor IDs and preferences only, no key) |
| Logs | `%LOCALAPPDATA%\MistTechnologies\MistSiteMonitor\logs\` (kept 7 days; the key is always redacted) |
| Program | `%LOCALAPPDATA%\Programs\MistSiteMonitor\MistSiteMonitor.exe` |

---

## 7. Troubleshooting

| Problem | Fix |
|---|---|
| Amber `CONNECTION PROBLEM` | Check your internet connection. The app retries automatically (30 s, 1 min, 2 min, 4 min, then every 5 min). |
| "UptimeRobot rejected the API key (401)" | The key is wrong or was deleted. Settings > paste a new key > **SAVE KEY**. |
| "Request limit was reached" | Too many requests. The app waits the time UptimeRobot asks for. Try a slower refresh interval. |
| A card says **NOT FOUND** | That monitor was deleted in UptimeRobot. Settings > **LOAD MONITORS** > pick another. |
| A card says **VERIFYING** | UptimeRobot saw a failure and is re-checking (`LOOKS_DOWN`). It becomes DOWN or ONLINE shortly. |
| **PAUSED** | The monitor is paused in UptimeRobot, so it isn't being checked. |
| "Google Chrome could not be found" | Install Chrome, or copy the URL shown and open it in another browser. |
| "Already running" message | Look for the dot in the tray (click the ^ arrow by the clock if it's hidden). |
| Something else | Settings > **OPEN LOG FOLDER** and look at today's log. |

---

## 8. Building from source

### Requirements
- Windows 10/11 x64
- **.NET 10 SDK**: `winget install Microsoft.DotNet.SDK.10`

### Commands (PowerShell, in this folder)

```powershell
# Run the automated tests (84 tests, no extra packages needed)
dotnet run --project tests\MistSiteMonitor.Tests -c Release

# Build and run the app
dotnet run --project src\MistSiteMonitor.App -c Release

# Full release: tests + self-contained single .exe + installer + zip in dist\
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

### Project layout

```
MistSiteMonitor.sln
src/
  MistSiteMonitor.Core/     The brain: plain .NET 10, runs anywhere, fully tested
    Api/                    UptimeRobot v3 client (Bearer auth, pagination, errors, rate limits)
    Status/                 Green/red/amber rules + "one alert per outage" tracker
    Polling/                Background refresh loop, backoff, request budget
    Settings/               settings.json load/save
    Browsers/               Chrome locator + URL safety checks
    Security/               Credential store interface, key validation
    Logging/                File logger with secret redaction
  MistSiteMonitor.App/      The Windows app (WPF)
    Views/                  MainWindow, SetupWindow, SettingsWindow (XAML)
    ViewModels/             What each window displays (MVVM)
    Services/               Credential Manager, Chrome, tray icon, startup, themes
    Themes/                 Dark/Light colours and button styles
    AppController.cs        Creates and connects everything
tests/
  MistSiteMonitor.Tests/    Automated tests with a fake UptimeRobot server
installer/                  Install/uninstall scripts
scripts/build.ps1           Build + package script
docs/                       PDF user manual
```

### How the pieces fit (for learning)

1. **`PollingScheduler`** wakes up every N seconds (or when you click REFRESH NOW) and calls...
2. **`MonitorService.RefreshAsync`**, which asks...
3. **`UptimeRobotClient`** for `GET https://api.uptimerobot.com/v3/monitors` with `Authorization: Bearer <key>`.
4. The results go through **`StatusEvaluator`** (green/red/amber rules) and **`TransitionTracker`** (did anything just go down or recover?).
5. **`MainViewModel`** turns that into text and colours; the **XAML** in `MainWindow.xaml` draws it.
6. **`TrayIconManager`** updates the tray dot and shows notifications.

Only one refresh can run at a time (a `SemaphoreSlim` gate), and the UI thread never waits on the network.

### Design decisions
- **No NuGet packages.** Everything uses .NET 10 itself, so there's less to break and nothing third-party touches your key.
- **Windows Credential Manager** is reached through Windows' own `CredRead`/`CredWrite` functions (advapi32).
- **Tests use a built-in mini test runner** instead of xUnit, so they run with plain `dotnet run`.
- **LOOKS_DOWN is amber, not red**: UptimeRobot hasn't confirmed the outage yet.
- **Response times** come from `/v3/monitors/{id}/stats/response-time` on a slower 5-minute schedule, to stay within the free plan's rate limit.

## License

Copyright (c) 2026 Mist Technologies

Licensed under the GNU Affero General Public License v3.0. See [LICENSE](LICENSE).
For commercial licensing, contact support@misttechnologies.net.

Not affiliated with or endorsed by UptimeRobot.
