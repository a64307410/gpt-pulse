$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $refs = @('PresentationFramework','PresentationCore','WindowsBase','UIAutomationClient','UIAutomationTypes') | ForEach-Object { "/r:$fx\WPF\$_.dll" }
    $refs += @("/r:$fx\System.Xaml.dll","/r:$fx\System.Web.Extensions.dll")
    & "$fx\csc.exe" /nologo /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll /target:exe /main:Pulse.TestFollow /out:FollowTest.exe /resource:Shell.xaml,Shell.xaml @refs Main.cs CapabilityCheck.cs ProxyWireProbe.cs Capsule.cs WindowSession.cs UsageExtras.cs Stats.cs Reader.cs Icons.cs Details.cs Follow.cs Telemetry.cs HealthEngine.cs Updater.cs FollowTest.cs
    if ($LASTEXITCODE) { throw "Build failed" }
} finally { Pop-Location }
