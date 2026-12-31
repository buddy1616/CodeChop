# Project graph QA

App calls Graphics, Metrics and MathTools. Graphics and Metrics both reference
MathTools. App has no direct MathTools reference. Demo.codesln lists App
first and omits MathTools. Graphics embeds the static MathTools archive.
App links Metrics statically and uses the same MathTools implementation
through Graphics.

## Windows x64

Run from the checkout root in Command Prompt with .NET 10 and LLVM on PATH.

```bat
dotnet build CodeChop.sln -c Release
set "CODEC=%CD%\CODE.CLI\bin\Release\net10.0\codec.exe"
cd examples\Projects
"%CODEC%" dependencies Demo.codesln
"%CODEC%" clean Demo.codesln
"%CODEC%" build Demo.codesln
"%CODEC%" build App\App.codeproj
"%CODEC%" run Demo.codesln
"%CODEC%" rebuild App\App.codeproj
"%CODEC%" run App\App.codeproj
dir App\bin\win-x64
```

Expect four builds with MathTools first and App last. The next build
reports all four projects up to date. Both runs print
`pixels 21, width 8, unit 7`. The application directory includes App.exe
and Graphics.dll. To test a change, edit MathTools/Main.code and replace
`return 7;` with `return 11;`. Run these commands.

```bat
"%CODEC%" build Demo.codesln
"%CODEC%" run Demo.codesln
"%CODEC%" clean App\App.codeproj
```

Expect `pixels 33, width 12, unit 11`. Restore 7 after the test.
Change the version requirement in Graphics to 1.3.0 to test an exact
version mismatch, then restore 1.2.0.

## Linux x64

From this directory run `codec dependencies Demo.codesln`, then
`codec run App/App.codeproj`. For isolated automated checks run
`python3 scripts/test-projects.py` from the checkout root. The tests
use temporary directories, a Linux C compiler and GNU nm.
