param(
    [string]$BinDir = (Join-Path (Split-Path -Parent $PSScriptRoot) "dist\win-com"),
    [switch]$RequireX86
)

$ErrorActionPreference = "Stop"
$dllPath = Join-Path $BinDir "DocTranslatorAddIn.dll"
if (-not (Test-Path -LiteralPath $dllPath)) { throw "Missing managed DLL: $dllPath" }

$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$tmp = Join-Path $tempRoot ("dt_arch_smoke_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tmp | Out-Null

try {
    $csPath = Join-Path $tmp "ArchSmoke.cs"
    $code = @'
using System;
using System.Collections.Generic;
using DocTranslatorAddIn;

public static class ArchSmoke
{
    public static int Main()
    {
        try
        {
            WriteBackSmoke.Run();
            NativeDispatchSmoke.Run();
            string arch = IntPtr.Size == 8 ? "x64" : "x86";
            var req = new Dictionary<string, object>
            {
                { "text", "Hello Microsoft Word and WPS Office!" },
                { "targetLang", "zh-CHS" }
            };
            var res = RustCoreBridge.Invoke("should_skip", req) as Dictionary<string, object>;
            if (res == null || !res.ContainsKey("skip"))
                throw new InvalidOperationException("Invalid response from RustCoreBridge (" + arch + ")");
            if (Convert.ToBoolean(res["skip"]))
                throw new InvalidOperationException("Expected skip=false in " + arch);
            Console.WriteLine("[PASS] DocTranslator RustCoreBridge (" + arch + ") verified cleanly.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[FAIL] " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
    }
}
'@
    [IO.File]::WriteAllText($csPath, $code, [Text.Encoding]::UTF8)

    Copy-Item -LiteralPath $dllPath -Destination $tmp
    # Never opt in to another architecture just because an older DLL is present.
    $archs = if ($RequireX86) { "x64", "x86" } else { "x64" }
    foreach ($arch in $archs) {
        $native = Join-Path $BinDir "native\$arch\doc_translator_core.dll"
        if (!(Test-Path -LiteralPath $native -PathType Leaf)) { throw "Missing required $arch native DLL: $native" }
        $targetDir = Join-Path $tmp "native\$arch"
        New-Item -ItemType Directory -Path $targetDir | Out-Null
        Copy-Item -LiteralPath $native -Destination $targetDir
        $framework = if ($arch -eq "x64") { "Framework64" } else { "Framework" }
        $csc = Join-Path $env:WINDIR "Microsoft.NET\$framework\v4.0.30319\csc.exe"
        Write-Host "[$arch] Production DLL, loopback HTTP and offline WinForms queue"
        $exe = Join-Path $tmp "smoke_$arch.exe"
        & $csc /nologo /platform:$arch /out:$exe "/r:$(Join-Path $tmp 'DocTranslatorAddIn.dll')" $csPath (Join-Path $PSScriptRoot "WriteBackSmoke.cs") (Join-Path $PSScriptRoot "NativeDispatchSmoke.cs")
        if ($LASTEXITCODE -ne 0) { throw "csc failed for $arch" }
        & $exe
        if ($LASTEXITCODE -ne 0) { throw "Native $arch FFI smoke test failed ($LASTEXITCODE)" }
        # Exercise the same isolated, provider-free runner as the portable kit.
        & (Join-Path $PSScriptRoot "offline-com-smoke.ps1") -SelfTest -IncludeQueue -Platform $arch -BinDir $tmp
    }
} finally {
    $target = [IO.Path]::GetFullPath($tmp)
    if ([IO.Path]::GetDirectoryName($target) -eq $tempRoot.TrimEnd('\') -and
        [IO.Path]::GetFileName($target) -match '^dt_arch_smoke_[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
