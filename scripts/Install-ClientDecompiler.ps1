#requires -Version 5.1
$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
$toolDirectory = Join-Path $workspace 'tmp/decompiler-tools'
$downloadDirectory = Join-Path $toolDirectory 'downloads'
New-Item -ItemType Directory -Path $downloadDirectory -Force | Out-Null

function Install-Archive([string] $Url, [string] $Archive, [string] $Sha256, [string] $EntryPoint) {
    if (Test-Path -LiteralPath (Join-Path $toolDirectory $EntryPoint) -PathType Leaf) { return }

    $path = Join-Path $downloadDirectory $Archive
    if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ine $Sha256) {
        $staging = $path + '.' + [Guid]::NewGuid().ToString('N') + '.partial'
        try {
            & curl.exe --fail --location --retry 2 --connect-timeout 20 --speed-time 30 --speed-limit 1024 --ssl-revoke-best-effort --output $staging $Url
            if ($LASTEXITCODE -ne 0) { throw "下载失败：$Archive" }
            if ((Get-FileHash -LiteralPath $staging -Algorithm SHA256).Hash -ine $Sha256) {
                throw "SHA-256 校验失败：$Archive"
            }
            Move-Item -LiteralPath $staging -Destination $path -Force
        } finally {
            if (Test-Path -LiteralPath $staging -PathType Leaf) { Remove-Item -LiteralPath $staging }
        }
    }
    & tar.exe -xf $path -C $toolDirectory
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $toolDirectory $EntryPoint) -PathType Leaf)) {
        throw "解压失败：$Archive"
    }
}

Install-Archive 'https://github.com/NationalSecurityAgency/ghidra/releases/download/Ghidra_12.2_build/ghidra_12.2_PUBLIC_20261016.zip' `
    'ghidra_12.2_PUBLIC_20261016.zip' '2c2cd776db3c1f6a097ba418922378ac3649cadd5e844a6f5f088ae628a7be67' `
    'ghidra_12.2_PUBLIC/support/analyzeHeadless.bat'
Install-Archive 'https://github.com/adoptium/temurin25-binaries/releases/download/jdk-25.0.5.1%2B2/OpenJDK25U-jdk_x64_windows_hotspot_25.0.5.1_2.zip' `
    'OpenJDK25U-jdk_x64_windows_hotspot_25.0.5.1_2.zip' '849d380ab0a64d9098e7d3a2de28beb73841c3b255c8284f019ccd8748c5eb5b' `
    'jdk-25.0.5.1+2/bin/javac.exe'
Write-Output "本地反编译工具已就绪：$toolDirectory"
