# Builds the self-contained Windows x64 libespeak-ng.dll (dynamic MSVC CRT /MD)
# and stages pruned espeak-ng-data into Engines/Native/espeak-ng/ for Kitten and Sano workers.
$ErrorActionPreference = 'Stop'

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
$WorkDir = Join-Path ([System.IO.Path]::GetTempPath()) ("moontts-espeak-build-" + [System.Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null

try {
    # Locate Visual Studio vcvars64.bat
    $VcVars = $null
    $VsWhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $VsWhere) {
        $VsInstallDir = & $VsWhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if ($VsInstallDir) {
            $Candidate = Join-Path $VsInstallDir "VC\Auxiliary\Build\vcvars64.bat"
            if (Test-Path $Candidate) {
                $VcVars = $Candidate
            }
        }
    }
    if (-not $VcVars) {
        $FallbackPaths = @(
            "C:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvars64.bat",
            "C:\Program Files\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat",
            "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat",
            "C:\Program Files\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
        )
        foreach ($p in $FallbackPaths) {
            if (Test-Path $p) {
                $VcVars = $p
                break
            }
        }
    }
    if (-not $VcVars) {
        throw "Could not find Visual Studio vcvars64.bat. Please install Visual Studio C++ Build Tools."
    }

    $EspeakVersion = "1.52.0"
    $EspeakSha256 = "bb4338102ff3b49a81423da8a1a158b420124b055b60fa76cfb4b18677130a23"
    $EspeakUrl = "https://github.com/espeak-ng/espeak-ng/archive/refs/tags/$EspeakVersion.tar.gz"

    Write-Host "[1/4] Downloading eSpeak NG $EspeakVersion source..."
    & curl.exe -fsSL $EspeakUrl -o "$WorkDir\espeak-ng.tar.gz"
    if ($LASTEXITCODE -ne 0) { throw "Failed to download espeak-ng.tar.gz" }

    $ActualEspeakSha = (Get-FileHash -Path "$WorkDir\espeak-ng.tar.gz" -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($ActualEspeakSha -ne $EspeakSha256) { throw "SHA-256 mismatch for espeak-ng.tar.gz (expected $EspeakSha256, got $ActualEspeakSha)" }

    # Extract tarball (exclude Unix symlink src/include/espeak/speak_lib.h and copy header explicitly)
    & tar.exe --exclude="*/src/include/espeak/speak_lib.h" -xzf "$WorkDir\espeak-ng.tar.gz" -C $WorkDir
    if ($LASTEXITCODE -ne 0) { throw "Failed to extract espeak-ng.tar.gz" }

    $EspeakSrc = Join-Path $WorkDir "espeak-ng-$EspeakVersion"

    New-Item -ItemType Directory -Force -Path "$EspeakSrc\src\include\espeak" | Out-Null
    Copy-Item "$EspeakSrc\src\include\espeak-ng\speak_lib.h" "$EspeakSrc\src\include\espeak\speak_lib.h" -Force

    Write-Host "[2/4] Compiling libespeak-ng.dll..."
    $ConfigH = @"
#define HAVE_MKSTEMP 0
#define USE_ASYNC 0
#define USE_KLATT 0
#define USE_LIBPCAUDIO 0
#define USE_LIBSONIC 0
#define USE_MBROLA 0
#define USE_SPEECHPLAYER 0
#define PACKAGE_VERSION "$EspeakVersion"
"@
    [System.IO.File]::WriteAllText("$EspeakSrc\src\libespeak-ng\config.h", $ConfigH)

    $UcdSources = @(
        "$EspeakSrc\src\ucd-tools\src\case.c",
        "$EspeakSrc\src\ucd-tools\src\categories.c",
        "$EspeakSrc\src\ucd-tools\src\ctype.c",
        "$EspeakSrc\src\ucd-tools\src\proplist.c",
        "$EspeakSrc\src\ucd-tools\src\scripts.c",
        "$EspeakSrc\src\ucd-tools\src\tostring.c"
    )
    $EspeakSources = @(
        "$EspeakSrc\src\libespeak-ng\common.c",
        "$EspeakSrc\src\libespeak-ng\mnemonics.c",
        "$EspeakSrc\src\libespeak-ng\error.c",
        "$EspeakSrc\src\libespeak-ng\ieee80.c",
        "$EspeakSrc\src\libespeak-ng\compiledata.c",
        "$EspeakSrc\src\libespeak-ng\compiledict.c",
        "$EspeakSrc\src\libespeak-ng\dictionary.c",
        "$EspeakSrc\src\libespeak-ng\encoding.c",
        "$EspeakSrc\src\libespeak-ng\intonation.c",
        "$EspeakSrc\src\libespeak-ng\langopts.c",
        "$EspeakSrc\src\libespeak-ng\numbers.c",
        "$EspeakSrc\src\libespeak-ng\phoneme.c",
        "$EspeakSrc\src\libespeak-ng\phonemelist.c",
        "$EspeakSrc\src\libespeak-ng\readclause.c",
        "$EspeakSrc\src\libespeak-ng\setlengths.c",
        "$EspeakSrc\src\libespeak-ng\soundicon.c",
        "$EspeakSrc\src\libespeak-ng\spect.c",
        "$EspeakSrc\src\libespeak-ng\ssml.c",
        "$EspeakSrc\src\libespeak-ng\synthdata.c",
        "$EspeakSrc\src\libespeak-ng\synthesize.c",
        "$EspeakSrc\src\libespeak-ng\tr_languages.c",
        "$EspeakSrc\src\libespeak-ng\translate.c",
        "$EspeakSrc\src\libespeak-ng\translateword.c",
        "$EspeakSrc\src\libespeak-ng\voices.c",
        "$EspeakSrc\src\libespeak-ng\wavegen.c",
        "$EspeakSrc\src\libespeak-ng\speech.c",
        "$EspeakSrc\src\libespeak-ng\espeak_api.c"
    )

    New-Item -ItemType Directory -Force -Path "$WorkDir\objs" | Out-Null
    $AllSrcQuoted = ($UcdSources + $EspeakSources | ForEach-Object { "`"$_`"" }) -join " "
    $DllOut = "$WorkDir\libespeak-ng.dll"
    $LibOut = "$WorkDir\libespeak-ng.lib"
    $ExeOut = "$WorkDir\espeak-ng.exe"

    $ClEspeak = "`"$VcVars`" >nul && cl /nologo /O2 /MD /MP /DLIBESPEAK_NG_EXPORT=1 /D_CRT_SECURE_NO_WARNINGS /DPATH_ESPEAK_DATA=\`"/usr/share/espeak-ng-data\`" /I`"$EspeakSrc\src\include\compat`" /I`"$EspeakSrc\src\include`" /I`"$EspeakSrc\src\ucd-tools\src\include`" /I`"$EspeakSrc\src\libespeak-ng`" $AllSrcQuoted /Fo`"$WorkDir\objs\\`" /LD /Fe`"$DllOut`" /link /IMPLIB:`"$LibOut`" advapi32.lib && cl /nologo /O2 /MD /D_CRT_SECURE_NO_WARNINGS /I`"$EspeakSrc\src\include\compat`" /I`"$EspeakSrc\src\include`" /I`"$EspeakSrc\src\libespeak-ng`" `"$EspeakSrc\src\espeak-ng.c`" `"$EspeakSrc\src\compat\getopt.c`" `"$LibOut`" /Fo`"$WorkDir\objs\\`" /Fe`"$ExeOut`""
    cmd /c $ClEspeak
    if ($LASTEXITCODE -ne 0) { throw "Failed to compile libespeak-ng.dll and espeak-ng.exe" }

    Write-Host "[3/4] Compiling phoneme tables and language dictionaries..."
    $env:ESPEAK_DATA_PATH = $EspeakSrc

    Push-Location "$EspeakSrc\phsource"
    & $ExeOut --compile-intonations
    if ($LASTEXITCODE -ne 0) { throw "compile-intonations failed" }
    & $ExeOut --compile-phonemes
    if ($LASTEXITCODE -ne 0) { throw "compile-phonemes failed" }
    Pop-Location

    $Langs = @("af","ar","pt","fr","zh","hr","cs","da","de","et","en","es","el","fi","he","hu","is","id","hi","fa","it","ja","ko","la","lt","ms","nl","mi","pl","ro","ru","sv","sw","te","tr")
    Push-Location "$EspeakSrc\dictsource"
    foreach ($l in $Langs) {
        & $ExeOut "--compile=$l"
        if ($LASTEXITCODE -ne 0) { throw "compile dictionary $l failed" }
    }
    Pop-Location

    Write-Host "[4/4] Staging native library and pruned espeak-ng-data into $ScriptDir..."
    $NativeOut = Join-Path $ScriptDir "runtimes\win-x64\native"
    New-Item -ItemType Directory -Force -Path $NativeOut | Out-Null
    Copy-Item $DllOut (Join-Path $NativeOut "libespeak-ng.dll") -Force

    $DataOut = Join-Path $ScriptDir "espeak-ng-data"
    if (Test-Path $DataOut) {
        Remove-Item -Recurse -Force $DataOut
    }
    New-Item -ItemType Directory -Force -Path $DataOut | Out-Null

    foreach ($coreFile in @("phontab", "phonindex", "phondata", "phondata-manifest", "intonations")) {
        Copy-Item "$EspeakSrc\espeak-ng-data\$coreFile" "$DataOut\$coreFile" -Force
    }
    Copy-Item "$EspeakSrc\espeak-ng-data\*_dict" $DataOut -Force
    Copy-Item "$EspeakSrc\espeak-ng-data\lang" "$DataOut\lang" -Recurse -Force
    if (Test-Path "$EspeakSrc\espeak-ng-data\voices\!v") {
        Copy-Item "$EspeakSrc\espeak-ng-data\voices\!v" "$DataOut\voices\!v" -Recurse -Force
    }
    Copy-Item "$EspeakSrc\COPYING" "$DataOut\LICENSE-espeak-ng.txt" -Force

    Write-Host "Done! Native library: $NativeOut\libespeak-ng.dll"
    Write-Host "Data directory: $DataOut"
}
finally {
    if (Test-Path $WorkDir) {
        Remove-Item -Recurse -Force $WorkDir -ErrorAction SilentlyContinue
    }
}
