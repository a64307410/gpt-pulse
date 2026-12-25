$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $refs = @('PresentationFramework','PresentationCore','WindowsBase','UIAutomationClient','UIAutomationTypes') | ForEach-Object { "/r:$fx\WPF\$_.dll" }
    $refs += @("/r:$fx\System.Xaml.dll","/r:$fx\System.Web.Extensions.dll")
    $src = @('Main.cs','CapabilityCheck.cs','ProxyWireProbe.cs','Capsule.cs','WindowSession.cs','UsageExtras.cs','Stats.cs','Reader.cs','Icons.cs','Details.cs','Host.cs','Follow.cs','Telemetry.cs','HealthEngine.cs','Updater.cs')
    & "$fx\csc.exe" /nologo /optimize+ /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll /target:winexe /out:ChatGPTPulse.exe /resource:Shell.xaml,Shell.xaml @refs @src
    if ($LASTEXITCODE) { throw "Build failed" }
    & "$fx\csc.exe" /nologo /optimize+ /codepage:65001 /target:winexe /out:PulseWatch.exe Host.cs Watch.cs
    if ($LASTEXITCODE) { throw "Watcher build failed" }
    $manifestPath = Join-Path $PSScriptRoot '..\..\release-manifest.json'
    if (Test-Path -LiteralPath $manifestPath) {
        $m = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $m.files.'ChatGPTPulse.exe'.sha256 = (Get-FileHash -LiteralPath '.\ChatGPTPulse.exe' -Algorithm SHA256).Hash.ToLower()
        $m.files.'PulseWatch.exe'.sha256 = (Get-FileHash -LiteralPath '.\PulseWatch.exe' -Algorithm SHA256).Hash.ToLower()
        $jsonOut = ($m | ConvertTo-Json -Depth 6).Replace('\u003c', '<').Replace('\u003e', '>')
        [System.IO.File]::WriteAllText($manifestPath, $jsonOut, (New-Object System.Text.UTF8Encoding($false)))
    }
} finally { Pop-Location }
