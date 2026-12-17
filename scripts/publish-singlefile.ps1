$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo

$env:DOTNET_ROOT = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
$env:DOTNET_MULTILEVEL_LOOKUP = '0'
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"

Write-Output '==> 1. Build Solution (Release)'
dotnet build 'AegisDivina.sln' -c Release
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }

Write-Output '==> 2. Run Core Offline Unit Tests'
& '.\tests\AegisDivina.Tests\bin\Release\net8.0-windows\AegisDivina.Tests.exe'
if ($LASTEXITCODE -ne 0) { throw "Unit tests failed with exit code $LASTEXITCODE" }

$dist = Join-Path $repo 'artifacts\dist'
if (Test-Path -LiteralPath $dist) {
    Remove-Item -LiteralPath $dist -Recurse -Force
}
New-Item -ItemType Directory -Path $dist -Force | Out-Null

Write-Output '==> 3. Publish Self-Contained Single-File (win-x64)'
dotnet publish 'src\AegisDivina.App\AegisDivina.App.csproj' `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $dist
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

Get-ChildItem -LiteralPath $dist -Filter '*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force

$exe = Join-Path $dist 'AegisDivina.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "Missing published executable: $exe" }

$hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$shaFile = "$exe.sha256"
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
[System.IO.File]::WriteAllText($shaFile, "$hash  AegisDivina.exe`n", $utf8NoBom)

Write-Output '==> 4. Smoke-Check Published Single-File Executable'
$outFile = Join-Path $env:TEMP ("aegdivina_pub_out_{0}.txt" -f [Guid]::NewGuid().ToString('N'))
$errFile = Join-Path $env:TEMP ("aegdivina_pub_err_{0}.txt" -f [Guid]::NewGuid().ToString('N'))
try {
    $proc = Start-Process -FilePath $exe -ArgumentList '--smoke-check' `
        -RedirectStandardOutput $outFile `
        -RedirectStandardError $errFile `
        -Wait -PassThru -NoNewWindow
    $stdout = if (Test-Path $outFile) { Get-Content -Raw $outFile } else { '' }
    $stderr = if (Test-Path $errFile) { Get-Content -Raw $errFile } else { '' }
    Write-Output $stdout.Trim()
    if (-not [string]::IsNullOrWhiteSpace($stderr)) {
        Write-Warning $stderr.Trim()
    }
    if ($proc.ExitCode -ne 0 -or $stdout -notmatch '\[SMOKE PASS\]') {
        throw "Smoke check failed (ExitCode=$($proc.ExitCode))"
    }
}
finally {
    Remove-Item -Force $outFile, $errFile -ErrorAction SilentlyContinue
}

$item = Get-Item -LiteralPath $exe
Write-Output ("Published: {0} | Bytes={1} ({2:N2} MB) | SHA256={3}" -f $item.FullName, $item.Length, ($item.Length / 1MB), $hash)
Get-ChildItem -LiteralPath $dist | Select-Object Name, Length | Format-Table -AutoSize
