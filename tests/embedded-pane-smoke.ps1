[CmdletBinding(DefaultParameterSetName = "Host")]
param(
    [Parameter(ParameterSetName = "Host")]
    [ValidateSet("Word", "WPS", "Both")]
    [string]$HostApp = "Both",
    [Parameter(ParameterSetName = "Host")]
    [switch]$ClickWpsRibbon,
    [Parameter(Mandatory, ParameterSetName = "CompileOnly")]
    [switch]$CompileOnly
)

# Explicit, interactive-session integration test for 64-bit Windows hosts.
# Register only a new test identity. Never replace the installed add-in, load
# the user's settings, auto-load the test in other hosts, or switch desktops.
$ErrorActionPreference = "Stop"
$buildOnly = $PSCmdlet.ParameterSetName -eq "CompileOnly"
if (-not [Environment]::Is64BitProcess) { throw "Use a 64-bit PowerShell process." }
if ($ClickWpsRibbon -and $HostApp -eq "Word") { throw "-ClickWpsRibbon requires -HostApp WPS or Both." }
$root = Split-Path -Parent $PSScriptRoot
$native = Join-Path $root 'dist\win-com\native\x64\doc_translator_core.dll'
if (!$buildOnly -and !(Test-Path -LiteralPath $native)) { throw "Run build.ps1 first." }
$token = [Guid]::NewGuid().ToString("N")
$name = "DtPaneTest" + $token.Substring(0, 16)
$connectGuid = [Guid]::NewGuid().ToString("D")
$paneGuid = [Guid]::NewGuid().ToString("D")
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$work = Join-Path $tempRoot "dt_embedded_$token"
$dll = Join-Path $work "$name.dll"
$exe = Join-Path $work "EmbeddedPaneSmoke.exe"
if (!$buildOnly) {
    $user = [Microsoft.Win32.Registry]::CurrentUser
    $volatile = [Microsoft.Win32.RegistryOptions]::Volatile
    $keys = [Collections.Generic.Stack[string]]::new()
    $allowList = 'Software\Kingsoft\Office\WPS\AddinsWL'
    $allowed = $false
    $createdList = $false
    $counter = "Software\Microsoft\Office\Word\AddinsData\$name.Connect"
    if ($null -ne $user.OpenSubKey($counter)) { throw "Existing test ID" }
}

function Set-TestSourceText([string]$source, [string]$marker, [string]$replacement, [int]$expected = 1) {
    # Stop before registration if a renamed ProgID or hook would leave the test
    # copy pointing at the installed control or skip part of the probe.
    if ([regex]::Matches($source, [regex]::Escape($marker)).Count -ne $expected) {
        throw "Expected $expected occurrence(s) of '$marker' in the add-in source."
    }
    return $source.Replace($marker, $replacement)
}

function New-TestRegistrationKey([string]$path) {
    if ($null -ne $user.OpenSubKey($path)) { throw "Existing registration: $path" }
    $key = $user.CreateSubKey($path, $true, $volatile)
    $keys.Push($path)
    return $key
}

function Register-TestPaneClass([string]$suffix, [string]$guid, [string]$className) {
    $prog = "$name.$suffix"
    $key = New-TestRegistrationKey "Software\Classes\$prog"
    try {
        $key.SetValue("", $className)
        $link = $key.CreateSubKey("CLSID", $true, $volatile)
        $link.SetValue("", "{$guid}")
        $link.Close()
    } finally { $key.Close() }

    $key = New-TestRegistrationKey "Software\Classes\CLSID\{$guid}"
    try {
        $key.SetValue("", $className)
        $server = $key.CreateSubKey("InprocServer32", $true, $volatile)
        $server.SetValue("", "mscoree.dll")
        $server.SetValue("ThreadingModel", "Both")
        $server.SetValue("Class", $className)
        $server.SetValue("Assembly", [Reflection.AssemblyName]::GetAssemblyName($dll).FullName)
        $server.SetValue("RuntimeVersion", "v4.0.30319")
        $server.SetValue("CodeBase", ([Uri]$dll).AbsoluteUri)
        $server.Close()
        $link = $key.CreateSubKey("ProgId", $true, $volatile)
        $link.SetValue("", $prog)
        $link.Close()
        $key.CreateSubKey('Implemented Categories\{62C8FE65-4EBB-45E7-B440-6E39B2CDBF29}', $true, $volatile).Close()
        if ($suffix -eq "Pane") {
            $key.CreateSubKey("Control", $true, $volatile).Close()
            $misc = $key.CreateSubKey("MiscStatus", $true, $volatile)
            $misc.SetValue("", "0")
            $opt = $misc.CreateSubKey("1", $true, $volatile)
            $opt.SetValue("", "131473")
            $opt.Close()
            $misc.Close()
        }
    } finally { $key.Close() }
}

New-Item -ItemType Directory -Path $work | Out-Null
try {
    # Generate private ProgIDs in copies. Expose the test probe only in this build.
    $connect = Get-Content -LiteralPath (Join-Path $root "win-com\Connect.cs") -Encoding UTF8 -Raw
    $connect = Set-TestSourceText $connect "B2F56E20-7D3C-4C0F-8B22-6F91E3020001" $connectGuid
    $connect = Set-TestSourceText $connect "DocTranslatorAddIn.Connect" "$name.Connect"
    $connect = Set-TestSourceText $connect "DocTranslatorAddIn.TaskPaneControl" "$name.Pane" 2
    $connect = Set-TestSourceText $connect "public class Connect :" "public partial class Connect :"
    $connect = Set-TestSourceText $connect "_application = Application;" "_application = Application; _testThread.CreateControl(); ((dynamic)AddInInst).Object = this;"
    $connect = Set-TestSourceText $connect "_panesByWin.Clear();" "_panesByWin.Clear(); _testThread.Dispose();"
    $connect = Set-TestSourceText $connect "var pane = ShowPane(true);" "RecordRibbonToggle(c); var pane = ShowPane(true);"
    $pane = Get-Content -LiteralPath (Join-Path $root "win-com\TranslatorPaneControl.cs") -Encoding UTF8 -Raw
    $pane = Set-TestSourceText $pane "B2F56E20-7D3C-4C0F-8B22-6F91E3020002" $paneGuid
    $pane = Set-TestSourceText $pane "DocTranslatorAddIn.TaskPaneControl" "$name.Pane"
    $connect | Set-Content -LiteralPath (Join-Path $work "Connect.cs") -Encoding UTF8
    $pane | Set-Content -LiteralPath (Join-Path $work "TranslatorPaneControl.cs") -Encoding UTF8
    $sources = @("OfficeComInterop", "RibbonIcons", "RustCoreBridge", "WordTranslateAdapter") |
        ForEach-Object { Join-Path $root "win-com\$_.cs" }
    $sources += Join-Path $work "Connect.cs"
    $sources += Join-Path $work "TranslatorPaneControl.cs"
    $sources += Join-Path $PSScriptRoot "EmbeddedPaneProbe.cs"
    $sources += Join-Path $PSScriptRoot "OfflineServices.cs"
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $csc = Join-Path $framework "csc.exe"
    $variants = if ($buildOnly) { $false, $true } else { [bool]$ClickWpsRibbon }
    foreach ($click in $variants) {
        $files = $sources
        if ($click) { $files += Join-Path $PSScriptRoot "WpsRibbonClick.cs" }
        $output = if ($buildOnly -and $click) { Join-Path $work "$name.Click.dll" } else { $dll }
        & $csc /nologo /platform:x64 /codepage:65001 /target:library "/out:$output" /r:Microsoft.CSharp.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll $files
        if ($LASTEXITCODE -ne 0) { throw "Test add-in compilation failed." }
        if ($buildOnly) {
            $binary = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($output))
            if (!$binary.Contains("TestRibbonToggles") -or $binary.Contains("TestClickRibbon") -ne $click) {
                throw "Unexpected embedded pane probe methods."
            }
            Write-Output "[PASS] Compiled x64 embedded pane probe, WPS click support: $click"
        }
    }
    & $csc /nologo /platform:x64 /codepage:65001 "/out:$exe" /r:Microsoft.CSharp.dll /r:System.Management.dll "/r:$framework\WPF\WindowsBase.dll" "/r:$framework\WPF\UIAutomationClient.dll" "/r:$framework\WPF\UIAutomationTypes.dll" (Join-Path $PSScriptRoot "EmbeddedPaneSmoke.cs")
    if ($LASTEXITCODE -ne 0) { throw "Test driver compilation failed." }
    if ($buildOnly) {
        Write-Output "[PASS] Compiled x64 UI Automation driver, no registration or Office host"
        return
    }
    Copy-Item -LiteralPath $native -Destination $work

    Register-TestPaneClass "Connect" $connectGuid "DocTranslatorAddIn.Connect"
    Register-TestPaneClass "Pane" $paneGuid "DocTranslatorAddIn.TranslatorPaneControl"
    $key = New-TestRegistrationKey "Software\Microsoft\Office\Word\Addins\$name.Connect"
    $key.SetValue("FriendlyName", "$name offline pane test")
    $key.SetValue("LoadBehavior", 0, [Microsoft.Win32.RegistryValueKind]::DWord)
    $key.Close()
    $hosts = if ($HostApp -eq "Both") { "Word", "WPS" } else { $HostApp }
    foreach ($kind in $hosts) {
        if ($kind -eq "WPS") {
            $list = $user.OpenSubKey($allowList, $true)
            if (!$list) { $list = $user.CreateSubKey($allowList, $true); $createdList = $true }
            try {
                if ($null -ne $list.GetValue("$name.Connect")) { throw "Existing WPS test ID" }
                $list.SetValue("$name.Connect", "")
                $allowed = $true
            } finally { $list.Close() }
        }
        if ($ClickWpsRibbon -and $kind -eq "WPS") {
            & $exe $kind $name "click"
        } else {
            & $exe $kind $name
        }
        if ($LASTEXITCODE -ne 0) { throw "Embedded pane smoke failed for $kind." }
    }
} finally {
    if (!$buildOnly) {
        foreach ($path in $keys) { $user.DeleteSubKeyTree($path, $false) }
        if ($allowed) {
            $list = $user.OpenSubKey($allowList, $true)
            if ($list) {
                $list.DeleteValue("$name.Connect", $false)
                $empty = $list.ValueCount -eq 0 -and $list.SubKeyCount -eq 0
                $list.Close()
                if ($createdList -and $empty) { $user.DeleteSubKey($allowList, $false) }
            }
        }
        # Word may create its own counter when the temporary add-in loads.
        $key = $user.OpenSubKey($counter)
        if ($key) {
            $ours = $key.SubKeyCount -eq 0 -and $key.ValueCount -eq 1 -and $key.GetValueNames()[0] -eq "LoadCount"
            $key.Close()
            if ($ours) { $user.DeleteSubKey($counter, $false) }
        }
    }
    $target = [IO.Path]::GetFullPath($work)
    if ([IO.Path]::GetDirectoryName($target) -eq $tempRoot.TrimEnd('\') -and
        [IO.Path]::GetFileName($target) -eq "dt_embedded_$token") {
        # WPS may still be unloading the native DLL when Quit returns.
        for ($attempt = 0; Test-Path -LiteralPath $target; $attempt++) {
            try {
                Remove-Item -LiteralPath $target -Recurse -Force
            } catch {
                if ($attempt -ge 40) { throw }
                Start-Sleep -Milliseconds 250
            }
        }
    }
}
