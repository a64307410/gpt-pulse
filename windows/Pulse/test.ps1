$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $refs = @('PresentationFramework','PresentationCore','WindowsBase','UIAutomationClient','UIAutomationTypes') | ForEach-Object { "/r:$fx\WPF\$_.dll" }
    $refs += @("/r:$fx\System.Xaml.dll","/r:$fx\System.Web.Extensions.dll")
    & "$fx\csc.exe" /nologo /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll /target:exe /main:Pulse.CheckApp /out:TestPanel.exe /resource:Shell.xaml,Shell.xaml @refs Main.cs CapabilityCheck.cs ProxyWireProbe.cs Capsule.cs WindowSession.cs UsageExtras.cs Stats.cs Reader.cs Icons.cs Details.cs Host.cs Follow.cs Telemetry.cs HealthEngine.cs Updater.cs TestPanel.cs
    if ($LASTEXITCODE) { throw "Build failed" }
    & "$fx\csc.exe" /nologo /optimize+ /codepage:65001 /target:exe /out:ReaderTests.exe @refs Reader.cs WindowSession.cs Telemetry.cs HealthEngine.cs ReaderTests.cs Host.cs
    if ($LASTEXITCODE) { throw "Reader build failed" }
    & .\ReaderTests.exe
    if ($LASTEXITCODE) { throw "Reader test failed" }
    & .\TestPanel.exe
    if ($LASTEXITCODE) { throw "Panel test failed" }
    & .\build-tests.ps1
    & .\FollowTest.exe
    if ($LASTEXITCODE) { throw "Follow test failed" }
} finally {
    foreach ($tmp in @('TestPanel.exe','ReaderTests.exe','FollowTest.exe')) {
        $p = Join-Path $PSScriptRoot $tmp
        if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue }
    }
    Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.png' -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
    Pop-Location
}
