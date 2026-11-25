# Demo recording

`demo.gif` is currently a placeholder image. Replace it with a short recording (30 to 60 seconds, under 10 MB) of a real search.

## What to show

1. `serra doctor` in an elevated Windows Terminal.
2. `serra search ann-loader` against the test applications, so the audit prediction, the ddmin trials and the final summary scroll by.
3. `runs\ann-loader\report.html` open in a browser, scrolled to the CIG row and its evidence chain.
4. `serra export --out policy.xml` and the resulting XML.

## Setup

```powershell
cmake -S testapps -B build/testapps -A x64
cmake --build build/testapps --config Release
$env:SERRA_TESTAPPS = "$PWD\build\testapps\Release"
mkdir $env:TEMP\serra-demo\workloads -Force
Copy-Item testapps\workloads\ann-loader.yaml $env:TEMP\serra-demo\workloads\
cd $env:TEMP\serra-demo
serra baseline ann-loader
```

## Recording

Record at 1280×720 with a dark terminal theme and a font size of at least 16 pt, for example with [ScreenToGif](https://www.screentogif.com/). Trim idle time, then export as GIF at 10 to 15 frames per second and save it here as `demo.gif`.
