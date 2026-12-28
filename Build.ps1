[CmdletBinding()]
param(
    [string] $Sdk = $env:ANDROID_SDK_ROOT,
    [string] $Gradle,
    [string] $QrLibrary,
    [string] $Output = (Join-Path $PSScriptRoot 'BoxInventory.apk'),
    [string] $SigningKey = (Join-Path $env:USERPROFILE '.android/debug.keystore')
)

$ErrorActionPreference = 'Stop'
if (!$Sdk) { $Sdk = $env:ANDROID_HOME }
if (!$Sdk) { $Sdk = Join-Path $env:LOCALAPPDATA 'Android/Sdk' }
if (!(Test-Path -LiteralPath (Join-Path $Sdk 'platforms/android-35/android.jar'))) {
    throw 'Install Android SDK Platform 35 and Build Tools 36.1.0, or pass their SDK directory with -Sdk.'
}
if (!(Test-Path -LiteralPath $SigningKey -PathType Leaf)) {
    throw 'Run gradle assembleDebug once to create a local key, or pass an existing Android debug keystore with -SigningKey. Upgrades require the original key.'
}
if (!$Gradle) {
    $installed = Get-Command gradle.bat -ErrorAction SilentlyContinue
    if ($installed) { $Gradle = $installed.Source }
    else {
        $distributions = Join-Path $env:USERPROFILE '.gradle/wrapper/dists/gradle-8.14.3-bin'
        if (Test-Path -LiteralPath $distributions) {
            $Gradle = Get-ChildItem -LiteralPath $distributions -Filter gradle.bat -File -Recurse |
                Select-Object -First 1 -ExpandProperty FullName
        }
    }
}
if (!$Gradle) { throw 'Pass the Gradle 8.14.3 executable path with -Gradle.' }

$project = Join-Path ([IO.Path]::GetTempPath()) ('boxinventory-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $project | Out-Null
$project = (Resolve-Path -LiteralPath $project).Path
try {
    foreach ($inputName in @('AndroidManifest.xml', 'res', 'assets', 'src', 'build.gradle', 'settings.gradle', 'gradle.properties')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $inputName) -Destination $project -Recurse
    }
    $sdkPath = (Resolve-Path -LiteralPath $Sdk).Path.Replace('\','/')
    $keyPath = (Resolve-Path -LiteralPath $SigningKey).Path
    $sdkPath = [regex]::Replace($sdkPath, '[^\x20-\x7e]', { param($m) '\u{0:x4}' -f [int][char]$m.Value })
    Set-Content -LiteralPath (Join-Path $project 'local.properties') -Encoding ASCII -Value "sdk.dir=$sdkPath"
    $gradleArgs = @('--project-dir',$project,'--no-daemon','--console=plain','assembleRelease',"-PboxSigningKey=$keyPath")
    if ($QrLibrary) {
        if ((Get-FileHash -LiteralPath $QrLibrary -Algorithm SHA256).Hash -ne
            '71DE5D89341B5FCF5DD89DA7F44E84D825D0E084CDF3EC77C9ABE26B0F0CEB13') {
            throw 'ZXing Core 3.5.4 checksum does not match.'
        }
        $library = Join-Path $project 'zxing.jar'
        Copy-Item -LiteralPath $QrLibrary -Destination $library
        $gradleArgs += "-PboxQrLibrary=$library"
    }
    & $Gradle @gradleArgs
    if ($LASTEXITCODE) { throw "Gradle failed with code $LASTEXITCODE." }
    $apk = Get-ChildItem -LiteralPath (Join-Path $project 'build/outputs/apk/release') -Filter '*.apk' -File |
        Select-Object -First 1 -ExpandProperty FullName
    & (Join-Path $Sdk 'build-tools/36.1.0/apksigner.bat') verify --verbose --print-certs $apk
    if ($LASTEXITCODE) { throw 'APK signature verification failed.' }
    # Android 14+ rejects network-constrained JobScheduler requests without this permission.
    $permissions = & (Join-Path $Sdk 'build-tools/36.1.0/aapt.exe') dump permissions $apk
    if ($LASTEXITCODE -or !($permissions -match 'android\.permission\.ACCESS_NETWORK_STATE\b')) {
        throw 'Missing ACCESS_NETWORK_STATE in the packaged manifest. Cloud sync would fail on Android 14+.'
    }
    if (!($permissions -match 'android\.permission\.REQUEST_INSTALL_PACKAGES\b')) {
        throw 'Missing REQUEST_INSTALL_PACKAGES in the APK. In-app updates require this permission.'
    }
    $target = [IO.Path]::GetFullPath($Output, (Get-Location).Path)
    New-Item -ItemType Directory -Force -Path ([IO.Path]::GetDirectoryName($target)) | Out-Null
    Copy-Item -LiteralPath $apk -Destination $target -Force
    Write-Output $target
} finally {
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if ($project.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($project) -match '^boxinventory-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $project -Recurse -Force
    }
}
