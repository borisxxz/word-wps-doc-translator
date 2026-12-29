param(
    [switch]$PurgeData
)

$ErrorActionPreference = "Stop"

$connectGuid = "{B2F56E20-7D3C-4C0F-8B22-6F91E3020001}"
$connectProg = "DocTranslatorAddIn.Connect"
$paneGuid    = "{B2F56E20-7D3C-4C0F-8B22-6F91E3020002}"
$paneProg    = "DocTranslatorAddIn.TaskPaneControl"

foreach ($view in @([Microsoft.Win32.RegistryView]::Registry64, [Microsoft.Win32.RegistryView]::Registry32)) {
    $hkcu = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser, $view)
    try {
        foreach ($sub in @(
            "Software\Classes\$connectProg",
            "Software\Classes\CLSID\$connectGuid",
            "Software\Classes\$paneProg",
            "Software\Classes\CLSID\$paneGuid"
        )) {
            $hkcu.DeleteSubKeyTree($sub, $false)
        }
    } finally {
        $hkcu.Close()
    }
}

$wordAddin = "HKCU:\Software\Microsoft\Office\Word\Addins\$connectProg"
if (Test-Path $wordAddin) { Remove-Item -Path $wordAddin -Recurse -Force }

$officeRoot = "HKCU:\Software\Microsoft\Office"
if (Test-Path $officeRoot) {
    Get-ChildItem -Path $officeRoot -ErrorAction SilentlyContinue | ForEach-Object {
        if ($_.PSChildName -match '^\d+\.\d+$') {
            $dnd = "HKCU:\Software\Microsoft\Office\$($_.PSChildName)\Word\Resiliency\DoNotDisableAddinList"
            if (Test-Path $dnd) {
                Remove-ItemProperty -Path $dnd -Name $connectProg -Force -ErrorAction SilentlyContinue
            }
        }
    }
}

foreach ($wl in @(
    "HKCU:\Software\Kingsoft\Office\WPS\AddinsWL",
    "HKCU:\Software\Kingsoft\Office\6.0\wps\AddinsWL"
)) {
    if (Test-Path $wl) {
        Remove-ItemProperty -Path $wl -Name $connectProg -Force -ErrorAction SilentlyContinue
    }
}

if ($PurgeData) {
    $dataDir = Join-Path $env:APPDATA "WordDocTranslator"
    if (Test-Path $dataDir) {
        Remove-Item -Path $dataDir -Recurse -Force
        Write-Host "[清理] 已删除本地加密配置与日志目录: $dataDir" -ForegroundColor Yellow
    }
}

Write-Host "[完成] 插件二「文档翻译」已从当前用户注册表卸载清理。" -ForegroundColor Green
