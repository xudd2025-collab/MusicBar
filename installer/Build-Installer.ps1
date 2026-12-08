param([string]$CompilerPath, [switch]$SkipBuild, [switch]$Signed, [switch]$LocalSigned)
$ErrorActionPreference = 'Stop'
$projectDirectory = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $PSScriptRoot 'Signing.ps1')
if ($LocalSigned -and $Signed) { throw 'Select one signing mode.' }
if ($Signed) {
    if ([string]::IsNullOrWhiteSpace($env:SIGNING_PUBLISHER)) { throw 'Configure SIGNING_PUBLISHER before building a release.' }
    $tool = (Get-Command signtool.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $signArgs = @(Get-MusicBarSigningArgs)
}
if (-not $SkipBuild) { & (Join-Path $projectDirectory 'build.ps1'); if ($LASTEXITCODE) { throw '构建失败。' } }
$configPath = Join-Path $projectDirectory 'update-source.json'
if (-not (Test-Path -LiteralPath $configPath)) { throw '请先在 update-source.json 设置 GitHub repository，格式 owner/MusicBar。' }
$repository = (Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json).repository
if ($repository -notmatch '^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}$') { throw '更新仓库配置无效。' }
$exePath = Join-Path $projectDirectory 'release\MusicBar.exe'
$packageVersion = [Version](Get-Item -LiteralPath $exePath).VersionInfo.FileVersion
$version = $packageVersion.ToString(3)
$distPath = Join-Path $projectDirectory 'dist'
if ($LocalSigned) { $distPath = Join-Path $distPath 'local' }
$stagePath = Join-Path $distPath 'stage\MusicBar'
New-Item -ItemType Directory -Path $stagePath -Force | Out-Null
# Stage contains only these explicitly allowed files. User data is never copied.
$files = @('MusicBar.exe','MusicBar.exe.config','MusicBar.ico','update-source.json','LICENSE','LICENSE.zh-CN.txt','README.md','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','runtimes\win-x86\native\WebView2Loader.dll','runtimes\win-x64\native\WebView2Loader.dll','runtimes\win-arm64\native\WebView2Loader.dll','third-party\WebView2\LICENSE.txt','third-party\WebView2\NOTICE.txt')
$allowedDirectories = @('runtimes','runtimes\win-x86','runtimes\win-x86\native','runtimes\win-x64','runtimes\win-x64\native','runtimes\win-arm64','runtimes\win-arm64\native','third-party','third-party\WebView2')
foreach ($existing in Get-ChildItem -LiteralPath $stagePath -Recurse -Force) {
    $relative = $existing.FullName.Substring($stagePath.Length).TrimStart('\')
    if (($existing.PSIsContainer -and $relative -notin $allowedDirectories) -or (-not $existing.PSIsContainer -and $relative -notin $files)) { throw '分发暂存目录存在额外文件，请检查后使用干净目录。' }
}
foreach ($file in $files) {
    # The GitHub homepage uses repository-only images and links; ship an offline quick start instead.
    $source = if ($file -eq 'README.md') { Join-Path $projectDirectory 'docs\QUICKSTART.md' } elseif ($file -in @('update-source.json','LICENSE','LICENSE.zh-CN.txt')) { Join-Path $projectDirectory $file } else { Join-Path $projectDirectory ('release\' + $file) }
    $destination = Join-Path $stagePath $file
    New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
    Copy-Item -LiteralPath $source -Destination $destination -Force
}
if (-not $CompilerPath) {
    foreach ($candidate in @((Join-Path $projectDirectory '.tools\inno\ISCC.exe'), "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 7\ISCC.exe")) {
        if (Test-Path -LiteralPath $candidate) { $CompilerPath = $candidate; break }
    }
}
if (-not $CompilerPath -or -not (Test-Path -LiteralPath $CompilerPath)) { throw '需要 Inno Setup 6 或 7，请安装官方版本并用 -CompilerPath 指定 ISCC.exe。' }
$isccArgs = @()
if ($LocalSigned) {
    $subject = 'CN=MusicBar Local Development'
    $cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Where-Object {
        $_.Subject -eq $subject -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date)
    } | Sort-Object NotAfter -Descending | Select-Object -First 1
    if (!$cert) {
        $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy NonExportable -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -NotAfter (Get-Date).AddYears(1)
    }
    $certificatePath = Join-Path $distPath 'MusicBar-Local.cer'
    $null = Export-Certificate -Cert $cert -FilePath $certificatePath
    $certificateHash = (Get-FileHash -LiteralPath $certificatePath -Algorithm SHA256).Hash
    $signScript = Join-Path $PSScriptRoot 'Sign-LocalFile.ps1'
    & $signScript -Path (Join-Path $stagePath 'MusicBar.exe') -Thumbprint $cert.Thumbprint
    $powershellExe = if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh.exe' } else { 'powershell.exe' }
    $powershell = Join-Path $PSHOME $powershellExe
    $signCommand = '$q' + $powershell.Replace('$','$$') + '$q -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $q' + $signScript.Replace('$','$$') + '$q -Thumbprint ' + $cert.Thumbprint + ' -Path $f'
    $isccArgs = @('/DSignRelease', "/DLocalCertificatePath=$certificatePath", "/DLocalCertificateThumbprint=$($cert.Thumbprint)", "/DLocalCertificateHash=$certificateHash", ('/SMusicBarSign=' + $signCommand))
}
if ($Signed) {
    $app = Join-Path $stagePath 'MusicBar.exe'
    & $tool @signArgs $app
    if ($LASTEXITCODE -ne 0) { throw 'Application signing failed.' }
    Assert-MusicBarSignature $app $env:SIGNING_PUBLISHER
    # $q / $f are ISCC SignTool placeholders. Quote each literal and escape its dollars.
    $quoted = foreach ($word in (@($tool) + $signArgs)) { '$q' + $word.Replace('$','$$') + '$q' }
    $isccArgs = @('/DSignRelease', ('/SMusicBarSign=' + ($quoted -join ' ') + ' $f'))
}
& $CompilerPath @isccArgs "/DAppVersion=$version" "/DPackageVersion=$packageVersion" "/DSourceDir=$stagePath" "/DOutputDir=$distPath" (Join-Path $PSScriptRoot 'MusicBar.iss')
if ($LASTEXITCODE -ne 0) { throw '安装包编译失败。' }
$portablePath = Join-Path $distPath "MusicBar-Portable-$version.zip"
Compress-Archive -LiteralPath $stagePath -DestinationPath $portablePath -Force
$installerName = "MusicBar-Setup-$version.exe"
$installerPath = Join-Path $distPath $installerName
if ($LocalSigned) {
    Assert-MusicBarLocalSignature $installerPath $cert.Thumbprint
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    if (-not (Test-Path -LiteralPath (Join-Path $framework 'csc.exe'))) {
        $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
    }
    $compiler = Join-Path $framework 'csc.exe'
    $launcherPath = Join-Path $distPath "MusicBar-Install-$version.exe"
    $launcherBuild = Join-Path $distPath ('launcher-' + [Guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($launcherBuild) | Out-Null
    $compressedInstaller = Join-Path $launcherBuild 'Setup.gz'
    $hashFile = Join-Path $launcherBuild 'Setup.sha256'
    $unsignedLauncher = Join-Path $launcherBuild (Split-Path -Leaf $launcherPath)
    try {
        $file = [IO.File]::Create($compressedInstaller)
        try {
            $gzip = [IO.Compression.GZipStream]::new($file, [IO.Compression.CompressionMode]::Compress)
            try {
                $source = [IO.File]::OpenRead($installerPath)
                try { $source.CopyTo($gzip) } finally { $source.Dispose() }
            } finally { $gzip.Dispose() }
        } finally { $file.Dispose() }
        (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash | Set-Content -LiteralPath $hashFile -Encoding ascii
        $launcherArgs = @('/nologo','/target:winexe','/platform:anycpu','/optimize+','/utf8output','/r:System.Windows.Forms.dll',
            "/out:$unsignedLauncher", ('/win32manifest:' + (Join-Path $projectDirectory 'app.manifest')),
            ('/win32icon:' + (Join-Path $projectDirectory 'assets\MusicBar.ico')),
            "/resource:$certificatePath,MusicBar.Certificate.cer",
            "/resource:$compressedInstaller,MusicBar.Setup.gz", "/resource:$hashFile,MusicBar.Setup.sha256")
        & $compiler @launcherArgs (Join-Path $projectDirectory 'AssemblyInfo.cs') (Join-Path $PSScriptRoot 'CertificateFirstLauncher.cs')
        if ($LASTEXITCODE -ne 0) { throw '单文件安装启动器编译失败。' }
        & $signScript -Path $unsignedLauncher -Thumbprint $cert.Thumbprint
        Move-Item -LiteralPath $unsignedLauncher -Destination $launcherPath -Force
    } finally {
        foreach ($launcherFile in @($compressedInstaller, $hashFile, $unsignedLauncher)) {
            if (Test-Path -LiteralPath $launcherFile) { Remove-Item -LiteralPath $launcherFile -Force }
        }
        [IO.Directory]::Delete($launcherBuild)
    }
    # Existing updaters require the Setup filename. Keep the certificate-first
    # launcher for updates separate from the inner Inno Setup executable.
    $updatePath = Join-Path $distPath 'update'
    New-Item -ItemType Directory -Path $updatePath -Force | Out-Null
    $updateInstallerPath = Join-Path $updatePath $installerName
    Copy-Item -LiteralPath $launcherPath -Destination $updateInstallerPath -Force
    $checksums = foreach ($asset in @($installerPath,$portablePath,$certificatePath,$launcherPath)) { '{0}  {1}' -f (Get-FileHash -LiteralPath $asset).Hash, (Split-Path -Leaf $asset) }
    $checksums | Set-Content -LiteralPath (Join-Path $distPath 'SHA256SUMS.txt') -Encoding ascii
    Write-Output "Local installer: $installerPath"
    Write-Output "Local portable: $portablePath"
    Write-Output "Certificate-first launcher: $launcherPath"
    Write-Output "Certificate-first updater: $updateInstallerPath"
    return
}
if ($Signed) { Assert-MusicBarSignature $installerPath $env:SIGNING_PUBLISHER }
$installerHash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()
$baseUrl = "https://github.com/$repository/releases/download/v$version"
$releaseNotes = '查看发布页面了解本次更新内容。'
$changelog = Get-Content -LiteralPath (Join-Path $projectDirectory 'CHANGELOG.md') -Raw
$section = [regex]::Match($changelog, '(?ms)^##\s+' + [regex]::Escape($version) + '[^\r\n]*\r?\n(?<notes>.*?)(?=^##\s|\z)')
if ($section.Success -and $section.Groups['notes'].Value.Trim().Length -gt 0) { $releaseNotes = $section.Groups['notes'].Value.Trim() }
$manifest = [ordered]@{
    version = $version
    build = $packageVersion.Revision
    notes = $releaseNotes
    release_url = "https://github.com/$repository/releases/tag/v$version"
    installer = [ordered]@{
        name = $installerName
        sha256 = $installerHash
        urls = @("$baseUrl/$installerName", "https://raw.githubusercontent.com/$repository/updates/releases/v$version/$installerName", "https://cdn.jsdelivr.net/gh/$repository@updates/releases/v$version/$installerName", "https://fastly.jsdelivr.net/gh/$repository@updates/releases/v$version/$installerName")
    }
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $distPath 'update.json') -Encoding utf8
$checksums = foreach ($asset in @($installerPath, $portablePath)) { '{0}  {1}' -f (Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash.ToLowerInvariant(), (Split-Path -Leaf $asset) }
$checksums | Set-Content -LiteralPath (Join-Path $distPath 'SHA256SUMS.txt') -Encoding ascii
Write-Output "Installer: $installerPath"
Write-Output "Portable: $portablePath"
