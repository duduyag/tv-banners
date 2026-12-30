@echo off
REM One-time install of the TV Banners app on the Xiaomi TV Box (needs adb.exe in this folder or on PATH).
REM Change GH_REPO if your GitHub user/repo differ:
set GH_REPO=duduyag/tv-banners
cd /d "%~dp0"
if not exist tv-banners.apk (echo Downloading the app... & curl -L -o tv-banners.apk https://github.com/%GH_REPO%/releases/latest/download/tv-banners.apk)
set /p TVIP=Enter the TV box IP address (Settings ^> Network ^& Internet): 
adb connect %TVIP%:5555
echo If the TV asks "Allow USB debugging?" choose "Always allow" and press any key here.
pause
adb connect %TVIP%:5555
adb -s %TVIP%:5555 install -r tv-banners.apk
adb -s %TVIP%:5555 shell appops set com.drdudu.tvbanners SYSTEM_ALERT_WINDOW allow
adb -s %TVIP%:5555 shell am start -n com.drdudu.tvbanners/.MainActivity --es feed https://duduyag.github.io/tv-banners/playlist.json --ez reload true
echo.
echo Done. On the TV press "Show a banner now", then HOME - the banner appears over any app.
pause
