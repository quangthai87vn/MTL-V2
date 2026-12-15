param([ValidateSet('Install','Check','Status','Pair','Uninstall')][string]$Action='Install')
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$service = 'MTLPrintAgent'
$homeDir = Join-Path $env:ProgramFiles 'MTL Print Agent'
$exe = Join-Path $homeDir 'MTL.PrintService.exe'
$binary = '"' + $exe + '" --service'
$state = Join-Path $homeDir 'state'
$report = Join-Path $state 'printers.txt'
$status = Join-Path $state 'status.txt'
$keyFile = Join-Path $homeDir 'device.bin'
$config = Join-Path $homeDir 'printers.json'
$payload = 'MTL.PrintService.exe','libSkiaSharp.dll'
if (![Environment]::Is64BitProcess) { throw 'Cần Windows x64 và PowerShell 64-bit.' }

function Invoke-ServiceControl {
    & "$env:SystemRoot\System32\sc.exe" @args
    if ($LASTEXITCODE) { throw "Lỗi Service Control $LASTEXITCODE" }
}
function Set-AgentAccess([string]$Folder, [string]$Access) {
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true,$false)
    foreach ($id in 'S-1-5-18','S-1-5-32-544',$serviceSid) {
        $rights = if ($id -eq $serviceSid) { $Access } else { 'FullControl' }
        $sid = [Security.Principal.SecurityIdentifier]::new($id)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,$rights,'ContainerInherit,ObjectInherit','None','Allow'))
    }
    Set-Acl -LiteralPath $Folder -AclObject $acl
}
function Select-Queue([string]$Title, [string]$Pattern) {
    $found = @($queues | Where-Object { ($_.Name + ' ' + $_.DriverName) -match $Pattern })
    if ($found.Count -eq 1) { return $found[0].Name }
    $choice = Read-Host "Nhập số thứ tự máy in $Title"
    if ($choice -notmatch '^[1-9][0-9]?$' -or [int]$choice -gt $queues.Count) { throw 'Số thứ tự không hợp lệ.' }
    return $queues[([int]$choice - 1)].Name
}
function Test-Queues {
    $queues = @(Get-Printer | Where-Object {
        $_.Type -eq 'Local' -and $_.PortName -notmatch '[:,\\]' -and $_.Name -notmatch 'PDF|OneNote|AnyDesk|Microsoft |^Fax$'
    } | Sort-Object Name)
    for ($i=0; $i -lt $queues.Count; $i++) {
        Write-Host "[$($i+1)] $($queues[$i].Name) ($($queues[$i].PortName))"
    }
    if ($queues.Count -lt 3) { throw 'Hãy cài đủ 3 máy in bằng driver cục bộ qua TCP/IP hoặc USB.' }
    $selected = [ordered]@{
        a4 = Select-Queue 'A4' 'M130|M129-M134'
        bill = Select-Queue 'bill' 'POS[ -]?80'
        label = Select-Queue 'tem' '420B|2054L'
    }
    if (@($selected.Values | Sort-Object -Unique).Count -ne 3) { throw 'Cần chọn ba hàng đợi khác nhau.' }
    & (Join-Path $PSScriptRoot 'MTL.PrintService.exe') --check $selected.a4 $selected.bill $selected.label | Out-Host
    if ($LASTEXITCODE) { throw 'Kiểm tra driver hoặc Printing Defaults của máy báo ERROR.' }
    return $selected
}
function Wait-Report([string]$Path, [datetime]$Since) {
    for ($i=0; $i -lt 45; $i++) {
        Start-Sleep 1
        if ((Get-Service $service).Status -ne 'Running') { throw 'Dịch vụ đã dừng. Kiểm tra quyền và Windows Event Viewer.' }
        if ((Test-Path -LiteralPath $Path) -and (Get-Item -LiteralPath $Path).LastWriteTimeUtc -ge $Since) {
            return Get-Content -LiteralPath $Path -Raw -Encoding UTF8
        }
    }
    throw "Chưa có báo cáo mới. Xem $state"
}
function Show-State {
    Get-Service $service | Format-Table Name,Status,StartType
    foreach ($path in $report,$status) {
        if (Test-Path -LiteralPath $path) { Get-Content -LiteralPath $path -Encoding UTF8 }
    }
}
function Stop-Station {
    if (Get-Printer | Where-Object JobCount -gt 0) { throw 'Hãy chờ Windows in xong trước khi tiếp tục.' }
    Stop-Service -Name $service
    (Get-Service $service).WaitForStatus('Stopped',[TimeSpan]::FromSeconds(50))
}
function Connect-Station {
    Write-Host 'Chỉ tạo khóa mới khi đã sẵn sàng chuyển máy. Khóa mới ngắt Agent cũ, xóa lựa chọn máy in và hủy các lệnh chưa nhận.' -ForegroundColor Yellow
    Write-Host 'Mở https://admin.mtl.vn/settings?tab=print → Ghép nối máy tính Windows → Tạo khóa kết nối mới.'
    $secret = Read-Host 'Dán khóa kết nối (ẩn khi nhập), Enter để bỏ qua' -AsSecureString
    try {
        if (!$secret.Length) { Write-Host 'Chưa đổi khóa. Chạy Ghep-noi.cmd khi sẵn sàng.'; return }
        $plain = [Net.NetworkCredential]::new('', $secret).Password.Trim()
        if ($plain -notmatch '^[0-9a-f]{32}\.[0-9a-f]{64}$') { throw 'Khóa sai định dạng. Chạy lại Ghep-noi.cmd.' }
        Stop-Station
        try {
            $plain | & $exe --pair
            if ($LASTEXITCODE) { throw 'Không thể lưu khóa.' }
        } finally {
            $started = [DateTime]::UtcNow
            Start-Service $service
        }
    } finally { $plain = $null; $secret.Dispose() }
    $message = Wait-Report $status $started
    Write-Host $message
    if ($message -notmatch 'Đã kết nối') { throw 'Chưa xác nhận kết nối. Xem Trang-thai.cmd trước khi tạo lại khóa.' }
    Write-Host 'Mở Cấu hình → Máy in, chọn đúng A4, bill và tem như trên rồi lưu. In thử từng loại.' -ForegroundColor Green
}

if ($Action -in 'Check','Install') {
    foreach ($file in $payload) {
        $hash = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $file)).Hash
        if (!(Select-String -LiteralPath (Join-Path $PSScriptRoot 'SHA256.txt') -SimpleMatch "$hash  $file" -Quiet)) {
            throw "Tệp bị lỗi: $file. Hãy giải nén lại."
        }
    }
    $routes = Test-Queues
    if ($Action -eq 'Check') { Write-Host 'Đã kiểm tra driver. Không gửi lệnh in.'; exit 0 }
}
if (![Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Nhấn chuột phải vào tệp .cmd và chọn Run as administrator.'
}
$existing = Get-CimInstance Win32_Service -Filter "Name='$service'"
if ($existing -and $existing.PathName -ne $binary) { throw 'Tên dịch vụ đã được chương trình khác sử dụng.' }
if (!$existing -and $Action -ne 'Install') { throw 'Chưa cài MTL Print Agent Service.' }
if ($Action -eq 'Status') { Show-State; exit 0 }
if ($Action -eq 'Uninstall') {
    if ((Read-Host 'Nhập GO để gỡ dịch vụ và xóa khóa trên máy này') -ne 'GO') { exit 0 }
    Stop-Station
    Invoke-ServiceControl delete $service
    foreach ($name in ($payload + @('device.bin','device.bin.new','printers.json','state\printers.txt','state\status.txt','state\printers.txt.tmp','state\status.txt.tmp'))) {
        $path = Join-Path $homeDir $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path -Force }
    }
    foreach ($dir in $state,$homeDir) { if (!(Get-ChildItem -LiteralPath $dir -Force)) { [IO.Directory]::Delete($dir) } }
    exit 0
}
if ($Action -eq 'Install') {
    if ((Read-Host 'Đúng ba máy trên? Nhập OK để cài hoặc cập nhật dịch vụ') -ne 'OK') { exit 0 }
    if ($existing) {
        Stop-Station
    } else {
        if (Test-Path -LiteralPath $homeDir) { throw "Thư mục đã tồn tại, cần kiểm tra trước: $homeDir" }
        New-Item -ItemType Directory -Path $homeDir | Out-Null
        New-Service -Name $service -DisplayName 'MTL Print Agent' -BinaryPathName $binary -StartupType Manual -DependsOn Spooler | Out-Null
    }
    Invoke-ServiceControl config $service obj= 'NT AUTHORITY\LocalService'
    Invoke-ServiceControl sidtype $service unrestricted
    $serviceSid = [Security.Principal.NTAccount]::new("NT SERVICE\$service").Translate([Security.Principal.SecurityIdentifier]).Value
    Set-AgentAccess $homeDir 'ReadAndExecute'
    New-Item -ItemType Directory -Path $state -Force | Out-Null
    Set-AgentAccess $state 'Modify'
    foreach ($file in $payload) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $homeDir -Force }
    [IO.File]::WriteAllText($config,($routes | ConvertTo-Json),[Text.UTF8Encoding]::new($false))
    Invoke-ServiceControl failure $service reset= 86400 actions= restart/5000/restart/15000/restart/60000
    Set-Service -Name $service -StartupType Automatic
}
$since = [DateTime]::UtcNow
if ($Action -eq 'Pair') { Stop-Station }
Start-Service $service
$check = Wait-Report $report $since
Write-Host $check
if (($check -split '\r?\n' | Where-Object { $_ -match '^OK ' } | Measure-Object).Count -ne 3) {
    throw 'Dịch vụ chưa nhận đủ ba máy. Kiểm tra quyền Print và Printing Defaults, rồi chạy lại Cai-dat.cmd. Chưa cần đổi khóa.'
}
if ($Action -eq 'Pair' -or !(Test-Path -LiteralPath $keyFile)) { Connect-Station }
else { Write-Host 'Đã cập nhật và giữ nguyên khóa.'; Show-State }
