# TV Banners – rotating ad "cubes" on the Xiaomi TV Box

A small Android TV app that shows a banner (photo or video + text) in a corner of the TV,
**on top of whatever is playing** (TV channels, YouTube, Netflix…). Banners rotate, appear at
set intervals, and update automatically from the internet. You manage them from a folder on your computer.

```
Your PC: banners folder ──(double-click publish)──► GitHub ──► online feed (playlist.json)
                                                                  │  checked every 10 min
                                                  Xiaomi TV Box ◄─┘  shows a cube every N minutes
```

## Every place has its own banners (from version 1.1)

**TV Banners Manager** (Windows) keeps a separate, private list on each computer. A new installation starts empty,
and the banners go straight from that computer to its TV over the local network. No GitHub account is needed and
nothing is uploaded. The TV keeps showing the banners when the computer is off.

The online list described below (the `banners` folder in this repository) is used only on computers where its owner chose
**Timing & look → Advanced → Use my online list** and signed in to GitHub.

---

## 1. One-time setup on GitHub (~5 min)

1. Create a **public** repository named `tv-banners` on GitHub (account `duduyag`).
   Public is needed for free GitHub Pages hosting. Nothing secret is in it, only your banners.
2. Upload the contents of this folder to it (or push it with git, see below).
3. Repo **Settings → Pages → Build and deployment → Source: "GitHub Actions"**.
4. Repo **Actions** tab: run both workflows once (or they run automatically on the first push):
   - **Build TV app (APK)** builds the app. When it finishes, the APK is at
     `https://github.com/duduyag/tv-banners/releases/latest/download/tv-banners.apk`
   - **Publish banners** puts the feed online at
     `https://duduyag.github.io/tv-banners/playlist.json`. A browser preview is at
     `https://duduyag.github.io/tv-banners/`

If you use a different GitHub user or repo name, nothing else needs changing in the app, only the address
in `pc\install-on-tv.bat`.

## 2. One-time install on the Xiaomi TV Box S (~10 min)

**On the TV box**
1. Settings → System → About → click **Android TV OS build** 7 times ("You are now a developer").
2. Settings → System → Developer options → turn on **USB debugging**.
3. Note the box IP address: Settings → Network & Internet → your network.

**On a Windows PC on the same network**
1. Download *SDK Platform-Tools for Windows* from Google (developer.android.com/tools/releases/platform-tools)
   and unzip it, e.g. to `C:\platform-tools`.
2. Copy `pc\install-on-tv.bat` into that folder and double-click it. It downloads the APK, installs it,
   grants the "display over other apps" permission, and opens the app.
   When the TV asks **"Allow USB debugging?"**, choose **Always allow**.

Or run it by hand in a Command Prompt inside `C:\platform-tools`, replacing the IP:

```
adb connect 192.168.1.50:5555
adb install -r tv-banners.apk
adb shell appops set com.drdudu.tvbanners SYSTEM_ALERT_WINDOW allow
adb shell am start -n com.drdudu.tvbanners/.MainActivity --es feed https://duduyag.github.io/tv-banners/playlist.json --ez reload true
```

On the TV, the app screen shows *Overlay permission: GRANTED*. Press **Show a banner now**, then **HOME**:
the cube appears over the home screen and any app. After a reboot the app starts on its own.

> Google TV has no on-screen switch for "display over other apps", so the `appops` command above is
> the way to grant it. You only do it once. It stays granted through app updates.

## 3. Day-to-day: changing the banners (on your computer)

Everything is in the **`banners`** folder:

| File | What it does |
|---|---|
| `01-something.jpg` / `.png` / `.webp` | A photo banner |
| `02-something.mp4` | A video banner (plays muted; MP4/H.264 is best, keep it under ~20 MB) |
| `01-something.txt` | *Optional* caption for the file with the same name |
| `settings.json` | Timing, position, size, colors, working hours |

* **Order** = file name order (`01-`, `02-`, …).
* **Disable** a banner without deleting it: add `_` at the start of its name (`_03-old.jpg`).
* **Caption file** (`.txt`, UTF-8, Hebrew is fine):
  ```
  מבצע חורף במרפאה          ← first line = bold title
  בדיקה וייעוץ ללא עלות      ← the rest = smaller text (2-4 short lines)
  duration: 20              ← optional: seconds on screen (videos loop until then)
  from: 2026-12-20          ← optional: first day to show
  until: 2027-01-31         ← optional: last day to show
  ```

After editing, **double-click `pc\publish-banners.bat`**. The TV picks up the change within about 10 minutes.
You can check the result first at `https://duduyag.github.io/tv-banners/`.
(The bat file needs Git for Windows and a one-time `git clone` of the repo. See section 5.
No git? Upload or delete files in the `banners` folder directly on github.com instead.)

### settings.json

| Setting | Default | Meaning |
|---|---|---|
| `intervalSeconds` | 180 | Pause between two appearances |
| `durationSeconds` | 15 | How long a photo banner stays (per-banner `duration:` overrides) |
| `maxVideoSeconds` | 45 | Safety limit for videos with no `duration:` (they play once) |
| `firstDelaySeconds` | 15 | Wait after the box starts |
| `position` | `bottom-right` | `top-left`, `top-right`, `bottom-left`, `bottom-right` |
| `widthPercent` | 28 | Cube width as % of the screen |
| `marginPercent` | 4 | Distance from the screen edge |
| `refreshMinutes` | 10 | How often the TV checks for new banners |
| `activeHours` | `08:00-20:00` | Show only in these hours (`""` = always) |
| `activeDays` | sun–fri | Days to show (`[]` = every day) |
| `mute` | true | Mute video sound (so it doesn't talk over the TV) |
| `background` / `textColor` / `accentColor` | dark / white / light blue | Colors, `#AARRGGBB` or `#RRGGBB` |

## 4. Notes

* The TV saves banners locally, so it keeps showing the last set if the internet drops.
* The cube never takes focus from the remote. It only displays.
* To stop banners: open the TV Banners app → **Stop banners**. **Save & start** turns them back on.
* You can point the app to another feed address (e.g. your own website) from the app screen.
* App updates: change code in `app/`, push, and GitHub builds a new APK. Then reinstall with `adb install -r`.

## 5. Optional: publish from your PC with one double-click

Once, in a Command Prompt (needs Git for Windows):

```
cd %USERPROFILE%\Documents
git clone https://github.com/duduyag/tv-banners.git
```

Then work in `Documents\tv-banners\banners` and double-click `Documents\tv-banners\pc\publish-banners.bat`.
