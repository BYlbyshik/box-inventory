# Run the HTTP, update and journal checks in separate processes on a test emulator.
param(
    [Parameter(Mandatory)][string]$Serial,
    [string]$Sdk = $env:ANDROID_HOME,
    [string]$Adb = "$Sdk/platform-tools/adb.exe"
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$jar = Join-Path $Sdk 'platforms/android-35/android.jar'
$d8 = Join-Path $Sdk 'build-tools/36.1.0/d8.bat'
$repo = Split-Path $PSScriptRoot
$work = Join-Path $repo 'build/docspace-http'
New-Item -ItemType Directory -Force "$work/classes", "$work/dex" | Out-Null
$files = 'CloudStorage','DocSpace','DocSpaceIssue','DocSpaceReport','DocSpaceTrace','DocSpacePath','Inventory','InventoryFiles','SyncJournal','GitHubRelease','ApkUpdate','UpdateShare' |
    ForEach-Object { "$repo/src/inventory/boxes/$_.java" }
javac --release 11 -encoding UTF-8 -cp $jar -d "$work/classes" $files "$PSScriptRoot/android/DocSpaceHttpChecks.java" "$PSScriptRoot/android/ReleaseChecks.java" "$PSScriptRoot/android/DeletionChecks.java"
jar -cf "$work/tests.jar" -C "$work/classes" .
& $d8 --lib $jar --min-api 28 --output "$work/dex" "$work/tests.jar"
[IO.File]::WriteAllText("$work/sample.zip", 'DEMO-BYTES')
& $Adb -s $Serial push "$work/dex/classes.dex" /data/local/tmp/boxinventory-http.dex
& $Adb -s $Serial push "$work/sample.zip" /data/local/tmp/boxinventory-sample.zip
& $Adb -s $Serial shell 'CLASSPATH=/data/local/tmp/boxinventory-http.dex app_process /system/bin inventory.boxes.DocSpaceHttpChecks /data/local/tmp/boxinventory-sample.zip'
& $Adb -s $Serial shell 'CLASSPATH=/data/local/tmp/boxinventory-http.dex app_process /system/bin inventory.boxes.ReleaseChecks'
& $Adb -s $Serial shell 'CLASSPATH=/data/local/tmp/boxinventory-http.dex app_process /system/bin inventory.boxes.DeletionChecks'
