# Windows package QA

From the CodeChop root in PowerShell with codec and LLVM on PATH, use a
fresh copy of this directory. Libraries.codesln lists Display before Numbers.
Pack must build Numbers first. The App directory is a separate consumer.

```powershell
cd examples\Packages
$env:CODE_PACKAGE_CACHE = Join-Path $env:TEMP ("code-qa-" + [guid]::NewGuid())
codec pack --target win-x64 --output out
codec package publish out\buddy.numbers.1.0.0.win-x64.codepkg --repository Repository
codec package publish out\buddy.display.1.0.0.win-x64.codepkg --repository Repository
cd App
codec package search numbers --source local
codec package remove buddy.display
codec package add buddy.display --version ">=1.0.0 <2.0.0" --source local
codec package list
codec restore
codec restore --locked
codec dependencies
codec run
```

Expect both packages in App.codelock, Display.dll beside App.exe, and
`value 42 / 17` on stdout. Check that neither repository access nor producer
sources are needed by copying just the application to an isolated directory.

```powershell
$test = Join-Path $env:TEMP ("consumer-" + [guid]::NewGuid())
New-Item -ItemType Directory $test
Copy-Item App.codeproj,App.codelock,Main.code $test
Push-Location $test
codec restore --offline --locked
codec rebuild
codec clean
codec run
Pop-Location
```

The output must be unchanged. To test a missing cache, set CODE_PACKAGE_CACHE
to another empty directory. A run from App should ask for restore. Use
`codec restore --locked --offline` from App with the local Repository present
to refill it. Use `codec restore --update` after publishing a compatible release.
