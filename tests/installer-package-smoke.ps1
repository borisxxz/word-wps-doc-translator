# Inspect a trusted local x64 build without starting Setup or changing Office.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Version)

$ErrorActionPreference = "Stop"
$dist = Join-Path (Split-Path -Parent $PSScriptRoot) "dist"
$name = "WordDocTranslator-Setup-v$Version.exe"
if ([IO.Path]::GetFileName($name) -cne $name) { throw "Expected a version, not a path" }
$exe = Get-Item -LiteralPath (Join-Path $dist $name)
$numeric = ($Version -split '[-+]', 2)[0] + ".0"
$info = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe.FullName)
if ($exe.Name -cne $name -or $info.ProductVersion -cne $Version -or $info.FileVersion -cne $numeric) {
    throw "Wrong installer file or product version"
}

# Loading bytes avoids locking the installer. No entry point or UI is invoked.
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe.FullName))
$config = $assembly.GetType("PluginSetup.SetupConfig", $true)
$versionField = $config.GetField("Version")
if ($assembly.GetName().Version.ToString() -cne $numeric -or $versionField.GetRawConstantValue() -cne $Version) {
    throw "Wrong installer assembly or display version"
}
Write-Host "[PASS] Installer file, product and wizard versions agree ($Version)"
foreach ($language in "Zh", "En") {
    $notice = $config.GetField("Requirements$language").GetRawConstantValue()
    if ($notice -notmatch '64.*Windows.*64.*Word.*WPS' -or $notice -notmatch '(\u4e0d\u652f\u6301\s*32|No 32-bit support)') {
        throw "Missing Windows and Office bitness requirements in $language"
    }
}
Write-Host "[PASS] Both wizard languages include the Windows and Office requirements"

Add-Type -AssemblyName System.IO.Compression
$expected = @("DocTranslatorAddIn.dll", "native/x64/doc_translator_core.dll", "app.ico")
$stream = $assembly.GetManifestResourceStream("Payload.zip")
if (!$stream) { throw "Missing embedded Payload.zip" }
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read)
    try {
        $paths = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
        if (Compare-Object -CaseSensitive $expected $paths) { throw "Unexpected installer contents" }
        foreach ($entry in $zip.Entries) {
            $path = $entry.FullName.Replace('\', '/')
            $data = $entry.Open()
            try {
                if ($path -ceq "app.ico") {
                    $reader = [IO.BinaryReader]::new($data)
                    try {
                        if ($reader.ReadUInt16() -ne 0 -or $reader.ReadUInt16() -ne 1 -or $reader.ReadUInt16() -ne 4) {
                            throw "Expected a four-size installer icon"
                        }
                    } finally { $reader.Dispose() }
                } else {
                    $original = Join-Path $dist "win-com/$path"
                    if ((Get-FileHash -InputStream $data -Algorithm SHA256).Hash -ne
                        (Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash) {
                        throw "Installer payload differs from build output: $path"
                    }
                }
            } finally { $data.Dispose() }
        }
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
Write-Host "[PASS] Installer contains the matching COM add-in, x64 core and application icon"
