param(
    [string]$Apk = "$PSScriptRoot\..\samples\debug.apk",
    [string]$UnsignedApk = "$PSScriptRoot\..\samples\unsigned.apk"
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
$exe = (Resolve-Path "$PSScriptRoot\..\AndroidTool.exe").Path
[Windows.Application]::ResourceAssembly = [Reflection.Assembly]::LoadFrom($exe)
$app = [Windows.Application]::new()
$app.ShutdownMode = 'OnExplicitShutdown'
$window = [AndroidTool.MainWindow]::new([string[]]@())
$window.WindowStartupLocation = 'Manual'
$window.Left = -20000
$window.Top = -20000
$window.ShowInTaskbar = $false
$window.ShowActivated = $false
$window.Show()
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($window.Dispatcher))

function Wait-Analysis {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $window.Dispatcher.Invoke([Action]{}, [Windows.Threading.DispatcherPriority]::ApplicationIdle)
        if ($timer.Elapsed.TotalSeconds -gt 120) { throw '等待分析窗口超时。' }
        Start-Sleep -Milliseconds 25
    } while ($window.FindName('Progress').IsIndeterminate)
    $window.UpdateLayout()
}

function Send-ApkDrop([string[]]$Paths) {
    # 使用真实 WPF 文件拖放数据和窗口事件，测试时不占用鼠标和剪贴板。
    $data = [Windows.DataObject]::new([Windows.DataFormats]::FileDrop, $Paths)
    $constructor = [Windows.DragEventArgs].GetConstructors([Reflection.BindingFlags]'Instance,NonPublic')[0]
    $eventArgs = $constructor.Invoke(@($data, [Windows.DragDropKeyStates]::None, [Windows.DragDropEffects]::Copy, $window, [Windows.Point]::new(10,10)))
    $eventArgs.RoutedEvent = [Windows.DragDrop]::PreviewDropEvent
    $window.RaiseEvent($eventArgs)
    if (!$eventArgs.Handled) { throw '窗口没有处理拖放事件。' }
}

function Set-ToolTab([string]$Name) {
    $tab = $window.FindName('Nav').Children | Where-Object Tag -eq $Name
    $tab.IsChecked = $true
}

$copy = Join-Path ([IO.Path]::GetTempPath()) ("中文测试 (1) & ! " + [Guid]::NewGuid() + '.APK')
try {
    Wait-Analysis
    Copy-Item -LiteralPath $Apk -Destination $copy
    $digest = (Get-FileHash -LiteralPath $Apk -Algorithm SHA256).Hash
    Send-ApkDrop @($copy, (Resolve-Path $Apk).Path)
    Wait-Analysis
    if ($window.FindName('Switch').Visibility -ne 'Visible' -or $window.FindName('FilePath').Text -ne $copy) {
        throw '多文件拖放识别错误。'
    }
    $changeFile = $window.GetType().GetMethod('ChangeFile', [Reflection.BindingFlags]'NonPublic,Instance')
    $changeFile.Invoke($window, @(1))
    Wait-Analysis
    if ($window.FindName('FilePath').Text -ne (Resolve-Path $Apk).Path) { throw '切换 APK 失败。' }
    $changeFile.Invoke($window, @(0))
    Wait-Analysis
    $cases = [ordered]@{
        info = '应用包名'
        permissions = '申请权限共'
        manifest = 'E: manifest'
        contents = '包内文件'
        hash = $digest
        align = '对齐检查通过'
        cert = '签名证书|签名验证通过'
        verify = 'APK 签名验证通过'
    }
    foreach ($case in $cases.GetEnumerator()) {
        Set-ToolTab $case.Key
        Wait-Analysis
        $text = $window.FindName('Output').Text
        if ($text -notmatch $case.Value) { throw "结果不符合预期 $($case.Key) $text" }
        if ($case.Key -eq 'manifest') {
            $window.FindName('SearchButton').RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
            $window.FindName('SearchText').Text = 'manifest'
            $window.FindName('SearchBar').Children[1].RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
            if ($window.FindName('Output').SelectedText -ne 'manifest') { throw 'Manifest 查找失败。' }
        }
        Write-Host "$($case.Key) 通过"
    }
    if ($UnsignedApk -and (Test-Path -LiteralPath $UnsignedApk)) {
        Send-ApkDrop @((Resolve-Path $UnsignedApk).Path)
        Wait-Analysis
        if ($window.FindName('Output').Text -notmatch '签名验证未通过') { throw '未签名 APK 未被识别。' }
        Write-Host '未签名 APK 验证通过'
    }
    Send-ApkDrop @($copy)
    Set-ToolTab 'hash'
    Wait-Analysis
    if ($window.FindName('Output').Text -notmatch $digest) { throw '快速换页后结果被覆盖。' }
    Send-ApkDrop @($exe)
    if (!$window.FindName('Notice').IsVisible -or $window.FindName('FilePath').Text -ne $copy) {
        throw '未拒绝无效文件。'
    }
    if ((Get-FileHash -LiteralPath $copy).Hash -ne $digest) { throw '输入文件被修改。' }
    Write-Host '窗口拖放、文件校验及快速换页通过。未调用 ADB。'
} finally {
    $window.Close()
    [IO.File]::Delete($copy)
}
