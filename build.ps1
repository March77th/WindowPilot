#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:ProgramFiles 'Inno Setup 7\ISCC.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    $compiler = (Get-Command ISCC.exe).Source
}

Push-Location $PSScriptRoot
try {
    # 安装脚本收录所有顶层 DLL，每次都从空目录发布。
    $publish = Join-Path $PSScriptRoot 'artifacts\publish'
    foreach ($path in 'artifacts', $publish) {
        if ((Test-Path -LiteralPath $path) -and (Get-Item -LiteralPath $path -Force).LinkType) {
            throw "发布路径是链接，已停止清理。$path"
        }
    }
    if (Test-Path -LiteralPath $publish) {
        Remove-Item -LiteralPath $publish -Recurse -Force
    }

    dotnet publish src/WindowPilot/WindowPilot.csproj -c Release -r win-x64 --self-contained false -m:1 `
        -p:DebugType=None -p:DebugSymbols=false -p:IncludeSourceRevisionInInformationalVersion=false -o $publish
    if ($LASTEXITCODE) { throw '发布失败。' }

    & $compiler /Q installer/WindowPilot.iss
    if ($LASTEXITCODE) { throw '安装包编译失败。' }

    $version = (Get-Item "$publish\WindowPilot.exe").VersionInfo.ProductVersion
    $package = Get-Item "artifacts\installer\WindowPilot-$version-win-x64-Setup.exe"
    Write-Host "安装包  $($package.FullName)"
    Write-Host "版本    $version"
    Write-Host "大小    $($package.Length) 字节"
    Write-Host "SHA256  $((Get-FileHash -LiteralPath $package.FullName).Hash)"
}
finally {
    Pop-Location
}
