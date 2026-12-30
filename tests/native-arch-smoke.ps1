param(
    [string]$BinDir = (Join-Path (Split-Path -Parent $PSScriptRoot) "dist\win-com"),
    [switch]$RequireX86
)

$ErrorActionPreference = "Stop"
$dllPath = Join-Path $BinDir "DocTranslatorAddIn.dll"
if (-not (Test-Path $dllPath)) { throw "Missing managed DLL: $dllPath" }

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("dt_arch_smoke_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null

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

    Copy-Item $dllPath $tmp -Force
    Copy-Item -Recurse -Force (Join-Path $BinDir "native") (Join-Path $tmp "native")

    $archs = @(
        @{ Name = "x64"; Csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"; Platform = "x64"; Native = (Join-Path $tmp "native\x64\doc_translator_core.dll"); Required = $true },
        @{ Name = "x86"; Csc = "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe";   Platform = "x86"; Native = (Join-Path $tmp "native\x86\doc_translator_core.dll"); Required = [bool]$RequireX86 }
    )

    foreach ($a in $archs) {
        if (-not (Test-Path $a.Native)) {
            if ($a.Required) { throw "Missing required $($a.Name) native DLL: $($a.Native)" }
            Write-Host "[SKIP] $($a.Name) native DLL not present."
            continue
        }
        $exe = Join-Path $tmp "smoke_$($a.Name).exe"
        & $a.Csc /nologo /platform:$($a.Platform) /out:$exe "/r:$(Join-Path $tmp 'DocTranslatorAddIn.dll')" $csPath (Join-Path $PSScriptRoot "WriteBackSmoke.cs")
        if ($LASTEXITCODE -ne 0) { throw "csc failed for $($a.Name)" }
        & $exe
        if ($LASTEXITCODE -ne 0) { throw "Native $($a.Name) FFI smoke test failed ($LASTEXITCODE)" }
    }
} finally {
    Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
}
