Write-Output "Buiding CrossClip..."

$CSC_PATH="C:\Windows\Microsoft.NET\Framework64\v4.0.30319\"

$CSC=$(Join-Path $CSC_PATH csc.exe)

& $CSC /nologo /optimize /unsafe- /platform:anycpu /target:winexe CrossClip.cs