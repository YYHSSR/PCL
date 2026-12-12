<#
  把 PCL 的一个版本隔离实例打包成 MCBBS 格式整合包（.zip），可在 PCL2 / HMCL 中直接导入。

  压缩包结构：
    mcbbs.packmeta           游戏版本与 Mod 加载器安装信息（导入时由启动器自动下载原版和加载器）
    overrides/...            实例目录里的 mods、config、scripts 等内容，排除本机缓存和个人记录
    overrides/PCL/Setup.ini  仅携带实例的内存与 JVM/游戏参数设置（不含 Java 路径等本机信息）

  用法（在 PowerShell 中）：
    .\Tool\pack-modpack.ps1
    .\Tool\pack-modpack.ps1 -IncludeSaves
    .\Tool\pack-modpack.ps1 -StableName -Force  # 固定文件名，校验通过后覆盖旧包
    .\Tool\pack-modpack.ps1 -PackVersion 1.0 -OutDir 'D:\备份'
    .\Tool\pack-modpack.ps1 -Instance 'E:\PCL\.minecraft\versions\你的实例名'
#>
param(
    [string]$Instance,
    [string]$OutDir,
    [string]$PackName,
    [string]$PackVersion = (Get-Date -Format 'yyyy.MM.dd-HHmm'),
    [switch]$IncludeSaves,
    [switch]$StableName,
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$PclRoot = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $PclRoot 'Pack' }
if (-not $Instance) {
    $versionsDir = Join-Path $PclRoot '.minecraft\versions'
    if (-not (Test-Path -LiteralPath $versionsDir)) { throw "未找到版本目录：$versionsDir（请使用 -Instance 指定实例路径）" }
    $candidates = @(Get-ChildItem -LiteralPath $versionsDir -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'mods') })
    if ($candidates.Count -eq 1) {
        $Instance = $candidates[0].FullName
    } elseif ($candidates.Count -eq 0) {
        throw "在 $versionsDir 中未找到包含 mods 的整合包实例（请使用 -Instance 指定实例路径）。"
    } else {
        $names = ($candidates | ForEach-Object { $_.Name }) -join '、'
        throw "发现多个整合包实例（$names），请使用 -Instance 指定要打包的实例路径。"
    }
}

$Instance = (Resolve-Path -LiteralPath $Instance).Path.TrimEnd('\')
$InstanceName = Split-Path -Leaf $Instance
if (-not $PackName) { $PackName = $InstanceName }
foreach ($value in @($PackName, $PackVersion)) {
    if ([string]::IsNullOrWhiteSpace($value) -or $value.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0) {
        throw '整合包名称和版本必须是有效的文件名片段。'
    }
}
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
if (($OutDir + '\').StartsWith($Instance + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw '输出目录不能位于实例内。'
}
if (-not (Test-Path -LiteralPath (Join-Path $Instance 'mods'))) { throw "不是有效的 Mod 实例目录（缺少 mods）：$Instance" }

# ---------- 游戏正在运行时不打包，避免文件被占用或打进半写入的配置 ----------
$javaProcs = @(Get-Process -Name 'java', 'javaw' -ErrorAction SilentlyContinue)
if ($javaProcs.Count -gt 0) {
    $running = $null
    try {
        $running = Get-CimInstance Win32_Process -Filter "Name='java.exe' OR Name='javaw.exe'" -ErrorAction Stop |
            Where-Object { $_.CommandLine -and $_.CommandLine.IndexOf($Instance, [StringComparison]::OrdinalIgnoreCase) -ge 0 }
    } catch {
        # WMI/CIM 受限时，改用检测日志锁文件判断实例是否在运行
        $latestLog = Join-Path $Instance 'logs\latest.log'
        if (Test-Path -LiteralPath $latestLog) {
            try {
                $fs = [IO.File]::Open($latestLog, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
                $fs.Dispose()
            } catch {
                $running = $javaProcs
            }
        }
    }
    if ($running) { throw '游戏正在运行，请先退出 Minecraft 再打包。' }
}

# ---------- 读取游戏版本与加载器版本 ----------
function Read-Ini([string]$Path) {
    $map = [ordered]@{}
    if (Test-Path -LiteralPath $Path) {
        foreach ($line in [IO.File]::ReadAllLines($Path, [Text.Encoding]::UTF8)) {
            $i = $line.IndexOf(':')
            if ($i -gt 0) { $map[$line.Substring(0, $i)] = $line.Substring($i + 1) }
        }
    }
    return $map
}
$ini = Read-Ini (Join-Path $Instance 'PCL\Setup.ini')
$mcVersion = $ini['VersionVanillaName']
$loaders = [ordered]@{}
if ($ini['VersionForge']) { $loaders['forge'] = $ini['VersionForge'] }
if ($ini['VersionNeoForge']) { $loaders['neoforge'] = $ini['VersionNeoForge'] }
if ($ini['VersionFabric']) { $loaders['fabric'] = $ini['VersionFabric'] }

$pclConfigPath = Join-Path $Instance 'PCL\config.json'
if ((-not $mcVersion -or $loaders.Count -eq 0) -and (Test-Path -LiteralPath $pclConfigPath)) {
    $cfg = Get-Content -LiteralPath $pclConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $comp = $cfg.MinecraftInstallManifest.Components
    if ($comp) {
        if (-not $mcVersion -and $comp.MinecraftVersion) { $mcVersion = [string]$comp.MinecraftVersion }
        if ($loaders.Count -eq 0 -and $comp.ModLoaderVersions) {
            foreach ($prop in $comp.ModLoaderVersions.PSObject.Properties) {
                $id = $prop.Name.ToLowerInvariant()
                if ($id -in @('forge', 'neoforge', 'fabric') -and $prop.Value) { $loaders[$id] = [string]$prop.Value }
            }
        }
    }
}

$versionJson = Join-Path $Instance "$InstanceName.json"
if ((-not $mcVersion -or $loaders.Count -eq 0) -and (Test-Path -LiteralPath $versionJson)) {
    $gameArgs = @((Get-Content -LiteralPath $versionJson -Raw -Encoding UTF8 | ConvertFrom-Json).arguments.game | Where-Object { $_ -is [string] })
    for ($i = 0; $i -lt $gameArgs.Count - 1; $i++) {
        if ($gameArgs[$i] -eq '--fml.mcVersion' -and -not $mcVersion) { $mcVersion = $gameArgs[$i + 1] }
        if ($gameArgs[$i] -eq '--fml.forgeVersion' -and -not $loaders.Contains('forge')) { $loaders['forge'] = $gameArgs[$i + 1] }
        if ($gameArgs[$i] -eq '--fml.neoForgeVersion' -and -not $loaders.Contains('neoforge')) { $loaders['neoforge'] = $gameArgs[$i + 1] }
    }
}
if (-not $mcVersion) { throw '无法确定 Minecraft 版本。' }
if ($loaders.Count -eq 0) { throw '无法确定 Mod 加载器版本（支持 Forge / NeoForge / Fabric）。' }

$loaderSummary = (@($loaders.GetEnumerator() | ForEach-Object { "$($_.Key) $($_.Value)" })) -join ' + '

# ---------- 排除规则（相对实例目录，不区分大小写） ----------
# 由启动器在导入时重新生成，或属于本机运行时数据，不应带走
$excludeDirs = @('PCL', 'logs', 'crash-reports', 'screenshots', 'debug', '.mixin.out', 'backups', 'downloads')
$excludeDirs += 'xaero', 'XaeroWaypoints', 'XaeroWorldMap', 'modernfix\structureCacheV1',
    'local\ftbchunks\data', 'rs_integration\cache', 'config\touhou_little_maid\sites'
if (-not $IncludeSaves) { $excludeDirs += 'saves' }
$excludeFiles = @("$InstanceName.jar", "$InstanceName.json", 'command_history.txt', 'usercache.json',
    'usernamecache.json', 'launcher_accounts.json', 'launcher_profiles.json', 'realms_persistence.json',
    'enigmatic_persistence.dat', 'patchouli_data.json', 'TrashSlotSaveState.json',
    'local\yuusha-maid-cache.properties', 'config\xaeropatreon.txt',
    'config\touhou_little_maid\available_sites.yml', 'config\touhou_little_maid\info.json')

# 跳过整个排除目录，避免扫描存档和地图中的大量文件，也不跟随指向实例外的链接。
function Get-PackFiles([string]$Dir) {
    foreach ($item in Get-ChildItem -LiteralPath $Dir -Force) {
        $rel = $item.FullName.Substring($Instance.Length + 1)
        if ($item.PSIsContainer) {
            if ($excludeDirs -contains $rel) { continue }
            if ($Dir -eq $Instance -and ($rel -like '*natives*' -or $rel -like '_removed_mod_configs*' -or
                $rel -like 'XaeroWaypoints_BACKUP*' -or $rel -like 'XaeroWorldMap_BACKUP*')) { continue }
        } elseif ($excludeFiles -contains $rel -or $rel -like 'hs_err_pid*.log' -or $rel -like 'servers.dat*') {
            continue
        }
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "请检查实例中的链接：$rel" }
        if ($item.PSIsContainer) {
            Get-PackFiles $item.FullName
        } else {
            [pscustomobject]@{ Full = $item.FullName; Rel = $rel; Length = $item.Length; LastWriteTime = $item.LastWriteTime }
        }
    }
}
$files = @(Get-PackFiles $Instance)
$totalBytes = ($files | Measure-Object Length -Sum).Sum

# ---------- 只携带内存与参数设置（Java 路径因电脑而异，不携带） ----------
$carryKeys = 'VersionRamType', 'VersionRamCustom', 'VersionAdvanceJvm', 'VersionAdvanceGame'
$carried = @($carryKeys | Where-Object { $ini.Contains($_) -and $ini[$_] -ne '' } | ForEach-Object { "${_}:$($ini[$_])" })

# ---------- 安装信息 ----------
$addons = @([ordered]@{ id = 'game'; version = $mcVersion })
foreach ($entry in $loaders.GetEnumerator()) {
    $addons += [ordered]@{ id = $entry.Key; version = $entry.Value }
}
$meta = [ordered]@{
    manifestType    = 'minecraftModpack'
    manifestVersion = 2
    name            = $PackName
    version         = $PackVersion
    author          = ''
    description     = "Minecraft $mcVersion / $loaderSummary"
    addons          = $addons
    files           = @()
}
$metaJson = $meta | ConvertTo-Json -Depth 5

# ---------- 写入压缩包（先写临时文件，成功后再改名） ----------
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$zipName = if ($StableName) { "$PackName.zip" } else { "$PackName $PackVersion.zip" }
$zipPath = Join-Path $OutDir $zipName
if ((Test-Path -LiteralPath $zipPath) -and -not $Force) { throw "文件已存在：$zipPath（加 -Force 覆盖）" }
$partPath = "$zipPath.$([guid]::NewGuid().ToString('N')).partial"

$utf8 = New-Object Text.UTF8Encoding($false)
$strictUtf8 = New-Object Text.UTF8Encoding($false, $true)
$storeExt = '.jar', '.zip', '.png', '.ogg', '.jpg', '.jpeg', '.webp', '.mp3', '.mp4', '.ysm', '.mrpack', '.7z', '.gz'
$minTime = [DateTimeOffset]'1980-01-02'
Write-Host "实例：$Instance"
Write-Host ("版本：Minecraft {0} + {1}；文件 {2} 个，共 {3:N0} MB" -f $mcVersion, $loaderSummary, $files.Count, ($totalBytes / 1MB))
try {
    $stream = [IO.File]::Open($partPath, [IO.FileMode]::CreateNew)
    try {
        # 文件名编码必须传 Encoding.UTF8 本身：.NET Framework 只在这种情况下给中文文件名打上 UTF-8 标志，
        # 否则资源管理器、HMCL 等会按 GBK 解读，解压出乱码文件名
        $zip = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create, $false, [Text.Encoding]::UTF8)
        try {
            function Add-Text([string]$Name, [string]$Text) {
                $w = New-Object IO.StreamWriter($zip.CreateEntry($Name).Open(), $utf8)
                try { $w.Write($Text) } finally { $w.Dispose() }
            }
            Add-Text 'mcbbs.packmeta' $metaJson
            if ($carried.Count) { Add-Text 'overrides/PCL/Setup.ini' (($carried -join "`r`n") + "`r`n") }
            $done = 0L; $n = 0
            foreach ($f in $files) {
                $n++
                if ($n % 100 -eq 0) { Write-Progress -Activity '正在打包' -Status $f.Rel -PercentComplete ([int](100 * $done / [Math]::Max(1, $totalBytes))) }
                $ext = [IO.Path]::GetExtension($f.Rel).ToLowerInvariant()
                $level = if ($storeExt -contains $ext) { [IO.Compression.CompressionLevel]::NoCompression } else { [IO.Compression.CompressionLevel]::Optimal }
                $entry = $zip.CreateEntry('overrides/' + $f.Rel.Replace('\', '/'), $level)
                $time = [DateTimeOffset]$f.LastWriteTime
                $entry.LastWriteTime = if ($time -lt $minTime) { [DateTimeOffset]::Now } else { $time }
                $src = [IO.File]::Open($f.Full, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
                try { $dst = $entry.Open(); try { $src.CopyTo($dst) } finally { $dst.Dispose() } } finally { $src.Dispose() }
                $done += $f.Length
            }
            Write-Progress -Activity '正在打包' -Completed
        } finally { $zip.Dispose() }
    } finally { $stream.Dispose() }

    # ---------- 校验（按 UTF-8 严格解码打开，与 PCL2 一致） ----------
    $check = [IO.Compression.ZipFile]::Open($partPath, [IO.Compression.ZipArchiveMode]::Read, $strictUtf8)
    try {
        $entries = @($check.Entries)
        $r = New-Object IO.StreamReader($check.GetEntry('mcbbs.packmeta').Open(), $utf8)
        try { $parsed = $r.ReadToEnd() | ConvertFrom-Json } finally { $r.Dispose() }
        $modsInZip = @($entries | Where-Object { $_.FullName -like 'overrides/mods/*' -and $_.FullName -notlike 'overrides/mods/*/*' }).Count
        $modsOnDisk = @(Get-ChildItem -LiteralPath (Join-Path $Instance 'mods') -File -Force).Count
        if ($entries.Count -ne $files.Count + 1 + [int]($carried.Count -gt 0)) { throw "条目数量不符：$($entries.Count)" }
        if ($modsInZip -ne $modsOnDisk) { throw "mod 数量不符：压缩包 $modsInZip / 实例 $modsOnDisk" }
        if (($parsed.addons | Where-Object id -eq 'game').version -ne $mcVersion) { throw 'mcbbs.packmeta 游戏版本校验失败' }
        foreach ($entry in $loaders.GetEnumerator()) {
            if (($parsed.addons | Where-Object id -eq $entry.Key).version -ne $entry.Value) { throw "mcbbs.packmeta $($entry.Key) 版本校验失败" }
        }
    } finally { $check.Dispose() }
    if ($Force -and [IO.File]::Exists($zipPath)) {
        [IO.File]::Replace($partPath, $zipPath, [NullString]::Value)
    } else {
        [IO.File]::Move($partPath, $zipPath)
    }
} catch {
    if (Test-Path -LiteralPath $partPath) { Remove-Item -LiteralPath $partPath -Force -ErrorAction SilentlyContinue }
    throw
}

Write-Host ''
Write-Host "打包完成：$zipPath" -ForegroundColor Green
Write-Host ("大小 {0:N0} MB；mod {1} 个；携带设置：{2}" -f ((Get-Item -LiteralPath $zipPath).Length / 1MB), $modsInZip, $(if ($carried.Count) { $carried.Count.ToString() + ' 项' } else { '无（使用导入方电脑的全局设置）' }))
Write-Host ("未打包：{0}" -f (($excludeDirs | ForEach-Object { "$_\" }) + $excludeFiles -join '、'))
