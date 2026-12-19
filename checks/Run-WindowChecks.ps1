# Windows PowerShell 5.1 STA: exercise the actual form without a player, input injection, or persisted user settings.
param([string]$PreviewDirectory, [string]$ExecutablePath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (!$ExecutablePath) { $ExecutablePath = Join-Path $root 'release\MusicBar.exe' }
[void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $ExecutablePath).Path)
[Windows.Forms.Application]::EnableVisualStyles()
# Treat exceptions from timer ticks and posted callbacks as test failures, not interactive dialogs.
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::CatchException)
$script:windowErrors = [Collections.Generic.List[Exception]]::new()
$onWindowError = [Threading.ThreadExceptionEventHandler]{ param($sender,$eventArgs)
    $script:windowErrors.Add($eventArgs.Exception)
    [Console]::Error.WriteLine($eventArgs.Exception.ToString())
}
[Windows.Forms.Application]::add_ThreadException($onWindowError)
[Windows.Forms.Control]::CheckForIllegalCrossThreadCalls = $true
[MusicBar.Theme]::SetDaylight($false)
$settings = New-Object MusicBar.AppSettings
$settings.HideTaskbarIcon = $true; $settings.EnableHotkey = $false; $settings.AutoCheckUpdates = $false
$settings.OverlayEnabled = $false; $settings.AuthorNoticeShown = $true
# Simulate an older build with a selected desktop palette but no saved endpoints.
$settings.ColorMode = 'gradient'
$settings.DesktopCardLyricColor = '#52C8F5'; $settings.DesktopCardTranslationColor = '#9DEAFF'
$testDir = Join-Path ([IO.Path]::GetTempPath()) ('MusicBar-window-' + [guid]::NewGuid().ToString('N'))
$store = New-Object MusicBar.SettingsStore($testDir)
$controller = New-Object MusicBar.LyricController($settings, $store)
$overlay = New-Object MusicBar.LyricOverlay
$flags = [Reflection.BindingFlags]'NonPublic, Instance'
try {
    $form = New-Object MusicBar.MainForm($controller, $overlay, $true)
    if ($settings.DesktopCardGradientEndColor -ne '#F45DAB' -or $settings.DesktopCardTranslationGradientEndColor -ne '#FFB1D5' -or
        $settings.DesktopCardColorMode -ne 'inherit') { throw 'Existing desktop palette lost its gradient on upgrade.' }
    $form.StartPosition = 'Manual'; $form.Location = New-Object Drawing.Point(-32000,-32000)
    $form.Show(); [Windows.Forms.Application]::DoEvents()
    if ($form.Visible) { throw 'Autostart did not hide the settings window.' }
    $type = $form.GetType(); $tray = $type.GetField('tray',$flags).GetValue($form)
    $resizeBegin = $type.GetMethod('OnResizeBegin',$flags)
    $resizeEnd = $type.GetMethod('OnResizeEnd',$flags)
    $previewField = $type.GetField('resizePreview',$flags)
    $shell = $type.GetField('shellBackdrop',$flags).GetValue($form)
    $pagesForResize = $type.GetField('pages',$flags).GetValue($form)
    $originalClientSize = $form.ClientSize
    $form.RestoreWindow(); [Windows.Forms.Application]::DoEvents()
    if (!$form.Visible) { throw 'Could not show the isolated form for resize checks.' }

    # Moving the title bar also enters the Windows sizing loop.
    $resizeBegin.Invoke($form, @([EventArgs]::Empty))
    $form.Left += 1
    if ($previewField.GetValue($form)) { throw 'Moving the window paused the settings UI.' }
    $form.Left -= 1
    $resizeEnd.Invoke($form, @([EventArgs]::Empty))

    $shellSize = $shell.Size
    $overview = $pagesForResize[0]
    $flow = $overview.Controls[0]
    $flowSize = $flow.Size
    $resizeBegin.Invoke($form, @([EventArgs]::Empty))
    foreach ($step in @(1,16,48,80,50,1,-10,26,48)) {
        $form.ClientSize = [Drawing.Size]::new($originalClientSize.Width + $step,$originalClientSize.Height + $step)
        $form.Update(); [Windows.Forms.Application]::DoEvents()
        if (!$previewField.GetValue($form) -or $shell.Size -ne $shellSize -or $flow.Size -ne $flowSize) {
            throw 'Dragging the border caused repeated layout of the real controls.'
        }
    }
    $resizeEnd.Invoke($form, @([EventArgs]::Empty))
    [Windows.Forms.Application]::DoEvents()
    $expectedWidth = $overview.ClientSize.Width - [Windows.Forms.SystemInformation]::VerticalScrollBarWidth
    if ($previewField.GetValue($form) -or $type.GetField('resizingClient',$flags).GetValue($form) -or
        !$shell.Visible -or $shell.Size -ne $form.ClientSize -or $flow.Width -ne $expectedWidth -or
        $flow.Controls[1].Width -ne $expectedWidth -or !$overview.Visible) {
        throw 'Release did not restore the overview at its final width.'
    }
    $form.ClientSize = $originalClientSize
    [Windows.Forms.Application]::DoEvents()
    if ($shell.Size -ne $shellSize -or $flow.Size -ne $flowSize) { throw 'Programmatic resize left stale dimensions.' }
    $form.WindowState = 'Maximized'; [Windows.Forms.Application]::DoEvents()
    if ($previewField.GetValue($form) -or $shell.Size -ne $form.ClientSize) { throw 'Maximize left a stale resize preview.' }
    $form.WindowState = 'Normal'; [Windows.Forms.Application]::DoEvents()
    if ($shell.Size -ne $shellSize) { throw 'Restore after maximize did not restore the shell.' }
    $resizeBegin.Invoke($form, @([EventArgs]::Empty))
    $form.Width += 36
    $form.Hide()
    $resizeEnd.Invoke($form, @([EventArgs]::Empty))
    if ($previewField.GetValue($form) -or $shell.Width -ne $form.ClientSize.Width) { throw 'Interrupted resize left the layout suspended.' }
    $form.ClientSize = $originalClientSize
    'Resize checks passed: move, live preview, reversal, release, programmatic sizing, maximize, restore and hide during drag.'
    # Same handler as WM_HOTKEY, no need to register F1 system-wide in this check.
    [void]$type.GetMethod('ToggleWindow',$flags).Invoke($form, @())
    [Windows.Forms.Application]::DoEvents()
    if (-not $form.Visible -or -not $form.ShowInTaskbar -or $tray.Visible) { throw 'Hotkey restore lost taskbar button or overrode hidden tray preference.' }
    $title = [Drawing.Rectangle]::new($form.Left, $form.Top, $form.Width, [Windows.Forms.SystemInformation]::CaptionHeight)
    if (!([Windows.Forms.Screen]::AllScreens | Where-Object { $_.WorkingArea.IntersectsWith($title) })) {
        throw 'Hotkey left the restored window outside every screen.'
    }
    $normalBounds = $form.Bounds
    $form.WindowState = 'Minimized'; [Windows.Forms.Application]::DoEvents()
    if ($form.Visible) { throw 'Minimizing did not return the settings window to the background.' }
    [void]$type.GetMethod('ToggleWindow',$flags).Invoke($form, @())
    [Windows.Forms.Application]::DoEvents()
    if (!$form.Visible -or $form.WindowState -ne 'Normal' -or $form.Bounds -ne $normalBounds) {
        throw "Hotkey restore after minimize produced visible=$($form.Visible), state=$($form.WindowState), bounds=$($form.Bounds). Expected bounds=$normalBounds."
    }
    $nav = $type.GetField('navigation',$flags).GetValue($form); $pages = $type.GetField('pages',$flags).GetValue($form)
    $expected = @('播放概览','歌词管理','歌词外观','位置与行为','常规设置','软件更新','关于')
    if ($nav.Count -ne $expected.Count -or $pages.Count -ne $expected.Count) { throw 'Incorrect number of navigation pages.' }
    for ($i=0; $i -lt $expected.Count; $i++) {
        $nav[$i].PerformClick(); [Windows.Forms.Application]::DoEvents()
        if ($nav[$i].Text -ne $expected[$i] -or -not $pages[$i].Visible -or -not $nav[$i].Selected) { throw "Incorrect navigation: $i" }
        if ($i -eq 0) {
            $kuGou = $type.GetField('kuGouSwitch',$flags).GetValue($form)
            $status = $type.GetField('kuGouStatus',$flags).GetValue($form)
            $priority = $type.GetField('preferred',$flags).GetValue($form)
            $row = $kuGou.Parent.Parent
            if (!$kuGou.Visible -or !$kuGou.Checked -or $row.ColumnCount -ne 4 -or $row.GetColumn($kuGou.Parent) -ne 3 -or
                $kuGou.AccessibleName -ne '启用酷狗音乐' -or $kuGou.Right -gt $kuGou.Parent.ClientSize.Width) {
                throw 'KuGou control is missing or clipped on the overview.'
            }
            if ($priority.Items.Count -ne 5 -or $priority.Items[4] -ne '优先酷狗音乐') { throw 'Incorrect KuGou priority entry.' }
            $priority.SelectedIndex = 4
            $kuGou.Checked = $false
            if ($store.Load().PreferredPlayer -ne [MusicBar.MusicPlayer]::KuGou -or $store.Load().KuGouEnabled -or
                !$status.Text.Contains('插件已关闭')) { throw 'KuGou priority or toggle was not applied.' }
            $kuGou.Checked = $true
            $priority.SelectedIndex = 0
            if (!$store.Load().KuGouEnabled -or $store.Load().PreferredPlayer -ne [MusicBar.MusicPlayer]::None) {
                throw 'KuGou re-enable or automatic selection was not saved.'
            }
        }
        if ($i -eq 2) {
            $appearance = $pages[$i]
            $appearance.AutoScrollPosition = [Drawing.Point]::new(0,75)
            [Windows.Forms.Application]::DoEvents()
            $scrollY = $appearance.AutoScrollPosition.Y
            $resizeBegin.Invoke($form, @([EventArgs]::Empty))
            $form.Width += 55
            $form.Update(); [Windows.Forms.Application]::DoEvents()
            $resizeEnd.Invoke($form, @([EventArgs]::Empty))
            [Windows.Forms.Application]::DoEvents()
            $sample = $type.GetField('previewImage',$flags).GetValue($form)
            if ($appearance.AutoScrollPosition.Y -ne $scrollY -or $sample.Image.Width -ne ($sample.ClientSize.Width - 24)) {
                throw 'Resizing the appearance page lost its scroll position or left the lyric preview at its old width.'
            }
            $appearance.AutoScrollPosition = [Drawing.Point]::Empty
            $form.ClientSize = $originalClientSize
            [Windows.Forms.Application]::DoEvents()
            $colors = $type.GetField('paletteButtons',$flags).GetValue($form)
            if ($colors.Count -ne 32 -or $colors[8].Visible) { throw 'Compact palette layout failed.' }
            $more = $colors[0].Parent.Parent.Controls | Where-Object AccessibleName -eq '展开或收起配色库'
            $more.PerformClick(); if (-not $colors[31].Visible) { throw 'Palette expansion failed.' }
            $more.PerformClick(); if ($colors[31].Visible) { throw 'Palette collapse failed.' }
        }
        if ($PreviewDirectory -and $i -in 0,2,3) {
            $bitmap = New-Object Drawing.Bitmap($form.ClientSize.Width,$form.ClientSize.Height)
            try { $surface = $form.Controls[0]; $surface.DrawToBitmap($bitmap, (New-Object Drawing.Rectangle(0,0,$surface.Width,$surface.Height))); $bitmap.Save((Join-Path $PreviewDirectory ("page-$i.png"))) } finally { $bitmap.Dispose() }
        }
    }
    # Verify live theme changes on the actual form, both pickers, separate menus and saved settings.
    $pick = $type.GetField('themePickers',$flags).GetValue($form)
    $refresh = $type.GetMethod('RefreshTheme',$flags)
    $lyrics = $settings.TextColor, $settings.ActiveColor, $settings.ColorMode
    $nav[2].PerformClick()
    foreach ($entry in @(@(2,'dark','night'), @(1,'light','day'))) {
        $pick[0].SelectedIndex = [int]$entry[0]; [Windows.Forms.Application]::DoEvents()
        if ($pick[1].SelectedIndex -ne $pick[0].SelectedIndex -or $store.Load().InterfaceMode -ne $entry[1]) { throw 'Theme choice was not synchronized or saved.' }
        $isLight = $entry[1] -eq 'light'
        if ([MusicBar.Theme]::IsDaylight -ne $isLight -or ($form.BackColor.GetBrightness() -gt 0.5) -ne $isLight -or
            $form.ForeColor.ToArgb() -ne [MusicBar.Theme]::Text.ToArgb() -or $pick[1].BackColor.ToArgb() -ne [MusicBar.Theme]::Input.ToArgb() -or
            $tray.ContextMenuStrip.BackColor.ToArgb() -ne [MusicBar.Theme]::Surface.ToArgb() -or $overlay.ContextMenuStrip.BackColor.ToArgb() -ne [MusicBar.Theme]::Surface.ToArgb()) { throw 'Theme not applied to window or menu.' }
        if ($PreviewDirectory) {
            $surface = $form.Controls[0]; $bitmap = New-Object Drawing.Bitmap($surface.Width,$surface.Height)
            try { $surface.DrawToBitmap($bitmap,$surface.ClientRectangle); $bitmap.Save((Join-Path $PreviewDirectory ("theme-" + $entry[2] + '.png'))) } finally { $bitmap.Dispose() }
        }
    }
    $nav[4].PerformClick(); $pick[1].SelectedIndex = 0
    if ($pick[0].SelectedIndex -ne 0 -or $store.Load().InterfaceMode -ne 'auto') { throw 'Automatic choice not saved.' }
    foreach ($sample in @(@('06:59:59',$false), @('07:00:00',$true), @('18:59:59',$true), @('19:00:00',$false), @('00:00:00',$false))) {
        $refresh.Invoke($form, @([datetime]("2026-12-07 " + $sample[0])))
        if ([MusicBar.Theme]::IsDaylight -ne $sample[1] -or ($form.BackColor.GetBrightness() -gt 0.5) -ne $sample[1]) { throw "Automatic boundary failed: $($sample[0])" }
    }
    if (($lyrics -join '|') -ne (($settings.TextColor, $settings.ActiveColor, $settings.ColorMode) -join '|')) { throw 'Theme switch altered lyric colors.' }
    $type.GetField('versionButton',$flags).GetValue($form).PerformClick()
    if (-not $pages[5].Visible) { throw 'Header version button did not select Updates.' }
    $header = $type.GetField('updateVersion',$flags).GetValue($form)
    $kernelVersion = [MusicBar.MainForm].Assembly.GetName().Version.ToString(4)
    if (!$header.Text.Contains("内核版本 $kernelVersion") -or $header.Text.Contains('构建')) { throw 'Update page omitted the full application version.' }
    if ($PreviewDirectory) {
        $image = [Drawing.Bitmap]::new($header.Parent.Width,$header.Parent.Height)
        try {
            $header.Parent.DrawToBitmap($image,$header.Parent.ClientRectangle)
            $image.Save((Join-Path $PreviewDirectory 'version.png'))
        } finally { $image.Dispose() }
    }
    $releaseCard = $pages[5].Controls[0].Controls | Where-Object {
        $_.Controls | Where-Object AccessibleName -like '本次版本更新*'
    }
    $releaseNotes = $releaseCard.Controls | Where-Object AccessibleName -like '本次版本更新*'
    if ($kernelVersion -like '1.0.35.*' -and ([version]$kernelVersion).Revision -ge 12) {
        $lastIndex = -1
        foreach ($heading in @('内核版本 1.0.35.11','新增功能','内核版本 1.0.35.12',"内核版本 $kernelVersion",'安装方式') | Select-Object -Unique) {
            $index = $releaseNotes.Text.IndexOf($heading)
            if ($index -le $lastIndex) {
                throw "Missing or misplaced release note heading: $heading"
            }
            $lastIndex = $index
        }
    }
    if (-not $releaseNotes -or -not $releaseNotes.Visible -or -not $releaseNotes.ReadOnly -or
        $releaseNotes.ScrollBars -ne 'Vertical' -or $releaseNotes.Text.Contains('###') -or
        $releaseNotes.Text.Contains('**') -or $releaseNotes.Text.IndexOf('新增功能') -lt 0 -or
        $releaseNotes.Text.IndexOf('安装方式') -le $releaseNotes.Text.IndexOf('新增功能') -or
        ($releaseNotes.Text.Contains('Bug 修复') -and $releaseNotes.Text.IndexOf('Bug 修复') -ge $releaseNotes.Text.IndexOf('安装方式')) -or
        ($kernelVersion -eq '1.0.35.10' -and (!$releaseNotes.Text.Contains('接入酷狗音乐') -or $releaseNotes.Text.Contains('本地测试') -or $releaseNotes.Text.Contains('Bug 修复'))) -or
        -not $releaseNotes.Text.TrimEnd().EndsWith('SmartScreen 仍可能提示。')) { throw 'Complete, ordered release notes were not displayed.' }
    $nav[0].PerformClick()
    $marker = Join-Path $store.DataDirectory 'installed-update.txt'
    New-Item -ItemType Directory -Path $store.DataDirectory -Force | Out-Null
    '0.0.0' | Set-Content -LiteralPath $marker -Encoding Ascii
    $form.RestoreWindow()
    if ($pages[5].Visible) { throw 'A different version marker opened release notes.' }
    [MusicBar.MainForm].Assembly.GetName().Version.ToString(4) | Set-Content -LiteralPath $marker -Encoding Ascii
    $form.RestoreWindow()
    if (-not $pages[5].Visible -or (Test-Path -LiteralPath $marker)) { throw 'Upgrade did not show current release notes once.' }
    $nav[0].PerformClick(); $form.RestoreWindow()
    if ($pages[5].Visible) { throw 'Release notes opened again after the update was acknowledged.' }
    $form.Close(); if ($form.Visible -or $tray.Visible) { throw 'Close did not return to hidden tray mode.' }
    [void]$type.GetMethod('ToggleWindow',$flags).Invoke($form, @()); if (-not $form.ShowInTaskbar -or -not $form.Visible) { throw 'Second restore failed.' }

    $overview = @($pages[0].Controls[0].Controls | ForEach-Object { $_.Controls })
    $quickDesktop = $overview | Where-Object AccessibleName -eq '桌面歌词'
    $quickCover = $overview | Where-Object AccessibleName -eq '桌面封面'
    $desktopInputs = @($pages[3].Controls[0].Controls | ForEach-Object { $_.Controls })
    $desktopPalette = $desktopInputs | Where-Object AccessibleName -eq '桌面配色库'
    $nav[3].PerformClick()
    $desktopPalette.Controls[1].PerformClick()
    if ($settings.DesktopCardLyricColor -or $settings.DesktopCardTranslationColor -or $settings.DesktopCardGradientEndColor -or
        $settings.DesktopCardTranslationGradientEndColor) { throw 'Reset left desktop palette colors behind.' }
    $nav[0].PerformClick()
    $desktopEnabled = $desktopInputs | Where-Object AccessibleName -eq '桌面显示'
    $showCover = $desktopInputs | Where-Object AccessibleName -eq '专辑封面'
    if (!$quickDesktop.Visible -or !$quickCover.Visible -or $quickDesktop.Checked -or $quickCover.Enabled -or
        !$quickCover.Checked -or $quickDesktop.Bounds.IntersectsWith($quickCover.Bounds) -or
        !$quickCover.Parent.ClientRectangle.Contains($quickCover.Bounds)) { throw 'Incorrect overview switches or layout.' }
    $quickDesktop.Checked = $true
    if (!$quickCover.Enabled -or !$desktopEnabled.Checked -or !$store.Load().DesktopCardEnabled) { throw 'Overview did not enable desktop lyrics.' }
    $desktopEnabled.Checked = $false
    if ($quickDesktop.Checked -or $quickCover.Enabled -or !$quickCover.Checked) { throw 'Disabling the card lost the cover preference.' }
    $desktopEnabled.Checked = $true
    if (!$quickDesktop.Checked -or !$quickCover.Enabled) { throw 'Placement did not restore the overview controls.' }
    if ($PreviewDirectory) {
        $image = [Drawing.Bitmap]::new($quickCover.Parent.Width,$quickCover.Parent.Height)
        try {
            $quickCover.Parent.DrawToBitmap($image,$quickCover.Parent.ClientRectangle)
            $image.Save((Join-Path $PreviewDirectory 'overview-switches.png'))
        } finally { $image.Dispose() }
    }

    $track = New-Object MusicBar.MusicSnapshot
    $track.Player = 'NetEase'; $track.Title = 'Card interaction check'; $track.Artist = 'MusicBar'
    $track.IsPlaying = $true; $track.HasTimeline = $true; $track.InterpolateTimeline = $false; $track.DurationSeconds = 120
    $controller.Snapshot = $track
    $card = $type.GetField('desktopCard',$flags).GetValue($form)
    $cardType = $card.GetType()
    $settings.DesktopCardAutoLock = $false
    $cardType.GetMethod('ResetTrack',$flags).Invoke($card, @($track.PlaybackKey))
    $cardType.GetMethod('ApplySettings',$flags).Invoke($card, @())
    $commands = $cardType.GetField('commands',$flags)
    $commands.SetValue($card, [Enum]::Parse($commands.FieldType, 'Seek, Play, Pause'))
    $layout = $cardType.GetMethod('GetLayout',$flags).Invoke($card, @())
    $progress = $layout.GetType().GetField('Progress',$flags).GetValue($layout)
    $play = $layout.GetType().GetField('Play',$flags).GetValue($layout)
    $hovered = $cardType.GetField('hoveredPlayback',$flags)
    $pressed = $cardType.GetField('pressedTransport',$flags)
    $motion = $cardType.GetField('previousTransportMotion',$flags)
    $paintedButton = $cardType.GetField('previousPlayButton',$flags)
    $sending = $cardType.GetField('sending',$flags)
    function Move-CardPointer([int]$x, [int]$y) {
        $cardType.GetMethod('OnMouseMove',$flags).Invoke($card, @([Windows.Forms.MouseEventArgs]::new('None', 0, $x, $y, 0)))
    }
    $playX = $play.Left + 8
    $playY = $play.Top - 2
    $playClick = [Windows.Forms.MouseEventArgs]::new('Left', 1, $playX, $playY, 0)
    Move-CardPointer $playX $playY
    if ($hovered.GetValue($card).ToString() -ne 'Pause') { throw 'The available playback button did not highlight.' }
    $cardType.GetMethod('OnMouseDown',$flags).Invoke($card, @($playClick))
    if ($pressed.GetValue($card).ToString() -ne 'Pause' -or $motion.GetValue($card) -ne 1) { throw 'Mouse-down did not paint the pressed state on the expanded target.' }
    Move-CardPointer ($play.Left - 2) $playY
    if ($motion.GetValue($card) -ne 0) { throw 'Dragging off the pressed button did not clear its visual state.' }
    $cardType.GetMethod('OnMouseUp',$flags).Invoke($card, @([Windows.Forms.MouseEventArgs]::new('Left', 1, ($play.Left - 2), $playY, 0)))
    if ($sending.GetValue($card)) { throw 'Releasing outside the pressed target sent a command.' }
    $cardType.GetMethod('OnMouseDown',$flags).Invoke($card, @($playClick))
    $cardType.GetMethod('OnMouseUp',$flags).Invoke($card, @($playClick))
    if (!$cardType.GetField('animationTimer',$flags).GetValue($card).Enabled) { throw 'Playback release did not start the feedback animation.' }
    $deadline = [DateTime]::UtcNow.AddSeconds(2)
    while ($sending.GetValue($card) -and [DateTime]::UtcNow -lt $deadline) {
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 10
    }
    if ($paintedButton.GetValue($card).ToString() -ne 'Pause') { throw 'A rejected playback command did not restore the actual state.' }
    $requestedPlayback = $cardType.GetField('requestedPlayback',$flags)
    $requestedUntil = $cardType.GetField('requestedPlaybackUntil',$flags)
    $requestedPlayback.SetValue($card, [Enum]::Parse($requestedPlayback.FieldType, 'Pause'))
    $requestedUntil.SetValue($card, [long]::MaxValue)
    $renderCard = $cardType.GetMethod('Render',$flags)
    $renderCard.Invoke($card, @($false))
    if ($paintedButton.GetValue($card).ToString() -ne 'Play') { throw 'A pending pause did not paint the requested playback state.' }
    $requestedUntil.SetValue($card, [long]0)
    $renderCard.Invoke($card, @($false))
    Move-CardPointer ($progress.Left - 2) $progress.Top
    if ($hovered.GetValue($card).ToString() -ne 'Seek') { throw 'The seekable progress bar did not highlight.' }
    $cardType.GetMethod('OnMouseDown',$flags).Invoke($card, @([Windows.Forms.MouseEventArgs]::new('Left', 1, $progress.Left + 20, $progress.Top, 0)))
    Move-CardPointer ($progress.Right - 10) $progress.Top
    $dragTimer = $cardType.GetField('interactionTimer',$flags).GetValue($card)
    if (!$dragTimer.Enabled) { throw 'Dragging did not schedule a redraw.' }
    $dragTimer.GetType().GetMethod('OnTick',$flags).Invoke($dragTimer, @([EventArgs]::Empty))
    $shownProgress = $cardType.GetField('previousProgress',$flags).GetValue($card)
    if ($shownProgress -lt $progress.Width - 12) { throw 'Dragging did not redraw the preview independently of the player ticker.' }
    $cardType.GetMethod('CancelSeek',$flags).Invoke($card, @())

    function Get-CardField([string]$name) {
        $cardType.GetField($name,$flags).GetValue($card)
    }
    function Get-CardBox([string]$name) {
        $currentLayout = $cardType.GetMethod('GetLayout',$flags).Invoke($card, @())
        $currentLayout.GetType().GetField($name,$flags).GetValue($currentLayout)
    }
    function Invoke-CardMessage([int]$number, [int]$x, [int]$y) {
        $packed = [IntPtr](($x -band 65535) -bor (($y -band 65535) -shl 16))
        $message = [Windows.Forms.Message]::Create($card.Handle, $number, [IntPtr]::Zero, $packed)
        $arguments = [object[]]@($message)
        $cardType.GetMethod('WndProc',$flags).Invoke($card,$arguments)
        $arguments[0].Result.ToInt32()
    }
    function Invoke-CardMouse([string]$method,[int]$x,[int]$y) {
        $cardType.GetMethod($method,$flags).Invoke($card, @([Windows.Forms.MouseEventArgs]::new('Left', 1, $x, $y, 0)))
    }
    function Switch-CardLock {
        $badge = Get-CardBox 'LockBadge'
        $x = $badge.Left + [int]($badge.Width / 2)
        $y = $badge.Top + [int]($badge.Height / 2)
        $wasLocked = Get-CardField 'locked'
        $before = $card.Bounds
        Invoke-CardMouse 'OnMouseDown' $x $y
        Invoke-CardMouse 'OnMouseUp' $x $y
        if ((Get-CardField 'locked') -eq $wasLocked) { throw 'Single click on lock badge did not toggle position lock.' }
        [void](Invoke-CardMessage 0x203 $x $y)
        Invoke-CardMouse 'OnMouseUp' $x $y
        if ((Get-CardField 'locked') -eq $wasLocked -or $card.Bounds -ne $before) { throw 'Second press on the badge moved the card or undid the toggle.' }
    }
    function Save-CardPreview([string]$name) {
        if ($PreviewDirectory) {
            (Get-CardField 'surface').Save((Join-Path $PreviewDirectory ($name + '.png')), [Drawing.Imaging.ImageFormat]::Png)
        }
    }
    if ($card.Height -ge $settings.DesktopCardHeight -or (Get-CardBox 'Times').Bottom -gt $card.Height) {
        throw 'The no-lyrics layout retained blank space or clipped the timeline.'
    }
    $commands.SetValue($card, [Enum]::Parse($commands.FieldType, 'Seek, Play, Pause, Previous, Next'))
    $favorite = $cardType.GetField('favoriteState',$flags)
    $favorite.SetValue($card, [Enum]::Parse($favorite.FieldType, 'NotFavorited'))
    $settings.InterfaceMode = 'dark'
    $renderCard.Invoke($card, @($true))
    Save-CardPreview 'desktop-compact'
    $settings.DesktopCardShowBackground = $false
    Switch-CardLock
    $fixedBounds = $card.Bounds
    foreach ($part in 'Play','Previous','Next','Favorite','Progress') {
        $box = Get-CardBox $part
        $x = $box.Left + 4
        $y = $box.Top + [int]($box.Height / 2)
        if ((Invoke-CardMessage 0x84 ($card.Left + $x) ($card.Top + $y)) -ne 1 -or !$card.Region.IsVisible($x,$y)) {
            throw "Locked transparent control failed hit-testing: $part"
        }
        Invoke-CardMouse 'OnMouseDown' $x $y
        if ($part -eq 'Progress') {
            Move-CardPointer ($box.Right - 1) $y
            if (!(Get-CardField 'seeking') -or (Get-CardField 'seekFraction') -lt .95) { throw 'Seek while locked failed.' }
            $cardType.GetMethod('CancelSeek',$flags).Invoke($card, @())
        } else {
            $expectedCommand = if ($part -eq 'Play') { 'Pause' } else { $part }
            if ($pressed.GetValue($card).ToString() -ne $expectedCommand) { throw "Locked click missed $part." }
            # Release outside so the test never changes a real player's favorites or queue.
            Invoke-CardMouse 'OnMouseUp' 1 1
        }
    }
    foreach ($p in @(@(2,2),@(($card.Width - 2),2),@(2,($card.Height - 2)),@(($card.Width - 2),($card.Height - 2)),@(140,20))) {
        Invoke-CardMouse 'OnMouseDown' $p[0] $p[1]
        Move-CardPointer ($p[0] + 20) ($p[1] + 15)
        Invoke-CardMouse 'OnMouseUp' $p[0] $p[1]
        if ((Get-CardField 'dragging') -or $card.Bounds -ne $fixedBounds) { throw 'Position or size changed while locked.' }
    }
    Switch-CardLock
    if (!$card.Region.IsVisible(2,2) -or !$card.Region.IsVisible((Get-CardBox 'Cover').Location) -or
        $card.Region.IsVisible(140,20)) { throw 'Unlock did not restrict dragging to the cover and corners.' }
    $dragPoint = (Get-CardBox 'Cover').Location
    Invoke-CardMouse 'OnMouseDown' ($dragPoint.X + 12) ($dragPoint.Y + 12)
    Move-CardPointer ($dragPoint.X + 22) ($dragPoint.Y + 2)
    Invoke-CardMouse 'OnMouseUp' ($dragPoint.X + 22) ($dragPoint.Y + 2)
    if ($card.Location -eq $fixedBounds.Location) { throw 'Unlock did not allow movement.' }
    $beforeResize = $card.Bounds
    Invoke-CardMouse 'OnMouseDown' ($card.Width - 2) ($card.Height - 2)
    Move-CardPointer ($beforeResize.Width + 10) ($beforeResize.Height + 8)
    Invoke-CardMouse 'OnMouseUp' ($beforeResize.Width - 2) ($beforeResize.Height - 2)
    if ($card.Width -le $beforeResize.Width -or [Math]::Abs($card.Height - $beforeResize.Height - 10) -gt 1 -or
        $store.Load().DesktopCardWidth -ne $card.Width) { throw 'Compact resizing failed to track the pointer or persist.' }
    $settings.DesktopCardShowBackground = $true
    $settings.DesktopCardLyricColor = $settings.ActiveColor = '#52C4F7'
    $settings.DesktopCardTranslation = $settings.KaraokeEnabled = $settings.LongLineScroll = $settings.HideInstrumental = $true
    $doc = New-Object MusicBar.LyricDocument
    $doc.Lines.Add([MusicBar.LyricLine]::new(0,'穿过晨雾沿着海岸一直向前走直到看见远方的灯塔亮起'))
    $doc.Lines.Add([MusicBar.LyricLine]::new(10,'[Interlude]'))
    $doc.Lines.Add([MusicBar.LyricLine]::new(20,'風の音を聞く'))
    $doc.Translation = "[00:00.00]Walk along the shore until the distant lighthouse comes into view`n[00:20.00]听风声"
    $updateLine = $controller.GetType().GetMethod('UpdateLine',$flags)
    function Show-LyricPosition([double]$seconds) {
        $track.PositionSeconds = $seconds
        $updateLine.Invoke($controller,@())
        $renderCard.Invoke($card,@($false))
    }
    $intro = New-Object MusicBar.LyricDocument
    $intro.Lines.Add([MusicBar.LyricLine]::new(12,'First sung line'))
    $controller.Document = $intro
    Show-LyricPosition 2
    $introBottom = $card.Bottom
    $introButton = $card.PointToScreen((Get-CardBox 'Play').Location)
    $introCover = $card.PointToScreen((Get-CardBox 'Cover').Location)
    if ($card.Height -ge $settings.DesktopCardHeight -or !(Get-CardBox 'Original').IsEmpty) { throw 'Intro reserved room for a placeholder.' }
    Save-CardPreview 'desktop-intro'
    Show-LyricPosition 13
    if ((Get-CardBox 'Original').IsEmpty -or $card.Bottom -ne $introBottom -or $card.PointToScreen((Get-CardBox 'Play').Location) -ne $introButton -or
        $card.PointToScreen((Get-CardBox 'Cover').Location) -ne $introCover) {
        throw 'First lyric moved the transport controls or failed to expand.'
    }
    $singleLine = Get-CardBox 'Original'
    if (!(Get-CardBox 'Translation').IsEmpty -or (Get-CardBox 'Cover').Top - $singleLine.Bottom -gt 16) {
        throw 'A song without translation reserved an empty line above playback.'
    }
    Save-CardPreview 'desktop-single'
    $controller.Document = $doc
    Show-LyricPosition 1
    $bilingualLine = Get-CardBox 'Original'
    if ((Get-CardBox 'Translation').IsEmpty -or $bilingualLine.Top -ge $singleLine.Top) { throw 'Bilingual layout did not expand.' }
    $settings.DesktopCardTranslation = $false
    $renderCard.Invoke($card,@($false))
    if ((Get-CardBox 'Original') -ne $singleLine -or !(Get-CardBox 'Translation').IsEmpty -or
        $card.PointToScreen((Get-CardBox 'Play').Location) -ne $introButton) { throw 'Hiding the translation left a gap or moved playback.' }
    $settings.DesktopCardTranslation = $true
    $settings.DesktopCardAutoLock = $true
    $settings.DesktopCardAutoLockSeconds = 1
    $cardType.GetMethod('ApplySettings',$flags).Invoke($card, @())
    $unlockedBounds = $card.Bounds
    Start-Sleep -Milliseconds 1050
    $idleTimer = Get-CardField 'lockTimer'
    $idleTimer.GetType().GetMethod('OnTick',$flags).Invoke($idleTimer, @([EventArgs]::Empty))
    if (!(Get-CardField 'locked') -or $card.Bounds -ne $unlockedBounds -or (Get-CardField 'desktopSuppressed')) { throw 'Idle lock collapsed the desktop card.' }
    $settings.DesktopCardAutoLock = $false
    $cardType.GetMethod('ApplySettings',$flags).Invoke($card, @())
    $firstBounds = $card.Bounds
    $firstX = Get-CardField 'previousOriginalX'
    $firstTranslation = Get-CardField 'previousTranslationX'
    $firstSung = Get-CardField 'previousOriginalSung'
    $firstTranslatedSung = Get-CardField 'previousTranslationSung'
    $visual = Get-CardField 'desktopVisual'
    if (!$visual.Visible -or $visual.Bounds -ne $card.Bounds -or !$card.Region.IsVisible((Get-CardBox 'LockBadge').Location) -or
        $card.Region.IsVisible((Get-CardBox 'Cover').Location) -or $card.Region.IsVisible(2,2) -or
        $card.Region.IsVisible((Get-CardBox 'Original').Location) -or $card.Region.IsVisible((Get-CardBox 'Title').Location) -or
        $card.Region.IsVisible([int]($card.Width / 2),[int]($card.Height / 2))) { throw 'Locked native input region overlaps the desktop.' }
    $glassAlpha = (Get-CardField 'surface').GetPixel(32,(Get-CardBox 'Translation').Top).A
    if ($glassAlpha -lt 1 -or $glassAlpha -gt 36) { throw "Unexpected default glass opacity: $glassAlpha" }
    $settings.DesktopCardBackgroundOpacity = 0
    $renderCard.Invoke($card,@($false))
    if ((Get-CardField 'surface').GetPixel(32,(Get-CardBox 'Translation').Top).A -ne 0) { throw 'Glass opacity did not reach zero.' }
    $settings.DesktopCardBackgroundOpacity = 14
    $renderCard.Invoke($card,@($false))
    Save-CardPreview 'desktop-start'

    # Simulate a split wallpaper without changing any desktop settings. Check the painted glyphs,
    # so a single average color across the entire card cannot accidentally pass.
    $wallField = $cardType.GetField('wallpaper',$flags)
    $savedWall = $wallField.GetValue($card)
    $wallCtor = $wallField.FieldType.GetConstructor($flags,$null,[type[]]@([Drawing.Image],[string]),$null)
    $screen = [Windows.Forms.Screen]::FromRectangle($card.Bounds).Bounds
    $split = $card.Left + (Get-CardBox 'Favorite').Left - $screen.Left
    $sample = [Drawing.Bitmap]::new($screen.Width,$screen.Height)
    $paint = [Drawing.Graphics]::FromImage($sample)
    function Measure-CardInk([string]$part) {
        $box = Get-CardBox $part
        $pixels = Get-CardField 'surface'
        $maximum = 0
        for ($y = $box.Top; $y -lt $box.Bottom; $y++) {
            for ($x = $box.Left; $x -lt $box.Right; $x++) {
                $pixel = $pixels.GetPixel($x,$y)
                if ($pixel.A -ge 240) { $maximum = [Math]::Max($maximum,[int]$pixel.R) }
            }
        }
        return $maximum
    }
    try {
        foreach ($brightLeft in $true,$false) {
            $paint.Clear($(if ($brightLeft) { [Drawing.Color]::Black } else { [Drawing.Color]::White }))
            $brush = if ($brightLeft) { [Drawing.Brushes]::White } else { [Drawing.Brushes]::Black }
            $paint.FillRectangle($brush,0,0,$split,$sample.Height)
            $paint.Flush()
            $wallField.SetValue($card,$wallCtor.Invoke(@($sample,'2')))
            $cardType.GetField('sampledBounds',$flags).SetValue($card,[Drawing.Rectangle]::Empty)
            $renderCard.Invoke($card,@($false))
            $titleInk = Measure-CardInk 'Title'
            $buttonInk = Measure-CardInk 'Play'
            if (!$titleInk -or !$buttonInk -or ($titleInk -lt 128) -ne $brightLeft -or ($buttonInk -gt 128) -ne $brightLeft) {
                throw "Local contrast failed: brightLeft=$brightLeft title=$titleInk button=$buttonInk"
            }
        }
    } finally {
        $paint.Dispose()
        $sample.Dispose()
        $wallField.SetValue($card,$savedWall)
        $cardType.GetField('sampledBounds',$flags).SetValue($card,[Drawing.Rectangle]::Empty)
        $renderCard.Invoke($card,@($false))
    }
    Show-LyricPosition 6
    if ((Get-CardField 'previousOriginalX') -le $firstX -or (Get-CardField 'previousTranslationX') -le $firstTranslation -or
        (Get-CardField 'previousOriginalSung') -le $firstSung -or (Get-CardField 'previousTranslationSung') -le $firstTranslatedSung) {
        throw 'Locked lyrics and translation failed to scroll and advance karaoke together.'
    }
    Save-CardPreview 'desktop-progress'
    Show-LyricPosition 1
    if ((Get-CardField 'previousOriginalX') -ne $firstX -or (Get-CardField 'previousOriginalSung') -ne $firstSung) { throw 'Seek did not rewind lyrics.' }
    $settings.InterfaceMode = 'light'
    Show-LyricPosition 13
    $row = Get-CardField 'originalRow'
    $translated = Get-CardField 'translationRow'
    $rowValue = $row.GetType().GetField('value',$flags)
    if ($controller.Current -ne '' -or $rowValue.GetValue($row) -ne $doc.Lines[0].Text -or !$rowValue.GetValue($translated) -or
        $card.Bounds -ne $firstBounds) { throw 'Interlude hid the desktop line, dropped translation or moved the card.' }
    Save-CardPreview 'desktop-interlude'
    Show-LyricPosition 22
    if ($rowValue.GetValue($row) -ne $doc.Lines[2].Text -or $rowValue.GetValue($translated) -ne '听风声') { throw 'The next bilingual line did not resume.' }
    $shortProgress = Get-CardField 'previousOriginalSung'
    Show-LyricPosition 24
    if ((Get-CardField 'previousOriginalX') -ne 0 -or (Get-CardField 'previousOriginalSung') -le $shortProgress) { throw 'Short lyric did not advance its highlight.' }
    $settings.KaraokeEnabled = $false
    Show-LyricPosition 22
    if ((Get-CardField 'previousOriginalSung') -ne 0) { throw 'Desktop karaoke ignored the appearance setting.' }
    $settings.KaraokeEnabled = $true
    $settings.DesktopCardShowBackground = $false
    Show-LyricPosition 23
    Save-CardPreview 'desktop-transparent'

    # Inspect actual glyph pixels on short lines. Stretching the gradient over the viewport
    # instead of the lyric would never reach the right-hand color.
    function Test-DesktopGradient($line, [string]$layer, [int]$startRed, [int]$endRed) {
        $pixels = $line.GetType().GetField($layer,$flags).GetValue($line)
        if (!$pixels) { throw "Missing lyric layer $layer" }
        $left = $pixels.Width; $right = -1
        $firstRed = $lastRed = -1
        for ($y=0; $y -lt $pixels.Height; $y++) {
            for ($x=0; $x -lt $pixels.Width; $x++) {
                $pixel = $pixels.GetPixel($x,$y)
                if ($pixel.A -lt 255) { continue }
                if ($x -lt $left) { $left = $x; $firstRed = $pixel.R }
                if ($x -gt $right) { $right = $x; $lastRed = $pixel.R }
            }
        }
        if ($right -le $left -or [Math]::Abs($firstRed - $startRed) -gt 25 -or [Math]::Abs($lastRed - $endRed) -gt 25) {
            throw "Incorrect $layer gradient. Expected red $startRed to $endRed, observed $firstRed to $lastRed."
        }
    }
    $dialog = $type.GetMethod('CreateDesktopPaletteDialog',$flags).Invoke($form,@())
    try {
        $dialog.StartPosition = 'Manual'; $dialog.Location = [Drawing.Point]::new(-32000,-32000)
        $dialog.Show(); [Windows.Forms.Application]::DoEvents()
        $modes = $dialog.Controls | Where-Object { $_ -is [Windows.Forms.FlowLayoutPanel] }
        $tiles = ($dialog.Controls | Where-Object Dock -eq 'Fill').Controls[0]
        $candy = $tiles.Controls | Where-Object Text -eq '彩虹糖'
        $preview = $candy.GetType().GetField('Gradient',$flags)
        if ($tiles.Controls.Count -ne 32 -or !$preview.GetValue($candy)) { throw 'Inherited gradient not shown in desktop library.' }
        $paletteField = $candy.GetType().GetField('Palette',$flags)
        $paletteType = $paletteField.FieldType
        $purple = $paletteField.GetValue(($tiles.Controls | Where-Object Text -eq '紫雾星河'))
        $upgrade = $paletteType.GetMethod('RestoreDesktopEndpoints',[Reflection.BindingFlags]'NonPublic,Static')
        foreach ($tile in $tiles.Controls) {
            $preset = $paletteField.GetValue($tile)
            $old = New-Object MusicBar.AppSettings
            $old.DesktopCardLyricColor = $paletteType.GetField('Start',$flags).GetValue($preset)
            $old.DesktopCardTranslationColor = $paletteType.GetField('TranslationStart',$flags).GetValue($preset)
            $upgrade.Invoke($null,@($old.PSObject.BaseObject))
            if ($old.DesktopCardGradientEndColor -ne $paletteType.GetField('End',$flags).GetValue($preset) -or
                $old.DesktopCardTranslationGradientEndColor -ne $paletteType.GetField('TranslationEnd',$flags).GetValue($preset)) {
                throw "Incorrect desktop palette upgrade for $($tile.Text)"
            }
        }
        ($modes.Controls | Where-Object Text -eq '纯色').PerformClick()
        if ($preview.GetValue($candy) -or $settings.ColorMode -ne 'gradient') { throw 'Desktop mode changed taskbar colors or failed to switch.' }
        ($modes.Controls | Where-Object Text -eq '跟随歌词外观').PerformClick()
        if (!$preview.GetValue($candy)) { throw 'Cannot resume following the main palette mode.' }
        ($modes.Controls | Where-Object Text -eq '渐变').PerformClick()
        if ($PreviewDirectory) {
            $image = [Drawing.Bitmap]::new($dialog.Width,$dialog.Height)
            try {
                $dialog.DrawToBitmap($image,[Drawing.Rectangle]::new(0,0,$image.Width,$image.Height))
                $image.Save((Join-Path $PreviewDirectory 'desktop-palette.png'))
            } finally { $image.Dispose() }
        }
        $candy.PerformClick()
        if ($dialog.DialogResult -ne 'OK') { throw 'Desktop palette selection failed.' }
    } finally { $dialog.Dispose() }
    $type.GetMethod('SaveDesktopAppearance',$flags).Invoke($form,@())
    $savedPalette = $store.Load()
    if ($savedPalette.DesktopCardColorMode -ne 'gradient' -or $savedPalette.DesktopCardLyricColor -ne '#52C8F5' -or
        $savedPalette.DesktopCardGradientEndColor -ne '#F45DAB' -or $savedPalette.DesktopCardTranslationColor -ne '#9DEAFF' -or
        $savedPalette.DesktopCardTranslationGradientEndColor -ne '#FFB1D5') { throw 'Desktop palette did not save both pairs of colors.' }
    $settings.LongLineScroll = $false
    $settings.KaraokeEnabled = $false
    Show-LyricPosition 23
    Test-DesktopGradient $row 'strip' 82 244
    Test-DesktopGradient $translated 'strip' 157 255
    Save-CardPreview 'desktop-gradient'
    $settings.DesktopCardColorMode = 'solid'
    Show-LyricPosition 23
    Test-DesktopGradient $row 'strip' 82 82
    Test-DesktopGradient $translated 'strip' 157 157
    $settings.DesktopCardColorMode = 'inherit'
    $settings.KaraokeEnabled = $settings.LongLineScroll = $true
    Show-LyricPosition 23
    Test-DesktopGradient $row 'highlightStrip' 82 244
    Test-DesktopGradient $translated 'highlightStrip' 157 255
    Show-LyricPosition 6
    Test-DesktopGradient $row 'highlightStrip' 82 244
    Test-DesktopGradient $translated 'highlightStrip' 157 255
    # The interlude keeps the fully sung gradient, even with the desktop cover off.
    $demo = New-Object MusicBar.LyricDocument
    $demo.Lines.Add([MusicBar.LyricLine]::new(0,'风从海面吹来'))
    $demo.Lines.Add([MusicBar.LyricLine]::new(10,'[Interlude]'))
    $demo.Translation = '[00:00.00]A breeze from the sea'
    $controller.Document = $demo
    $testTitle = $track.Title
    $track.Title = '配色预览 · 紫雾星河'
    $settings.DesktopCardShowCover = $false
    $paletteType.GetMethod('ApplyDesktop',$flags).Invoke($purple,@($settings.PSObject.BaseObject))
    Show-LyricPosition 11
    Test-DesktopGradient $row 'highlightStrip' 192 255
    if ((Get-CardField 'previousOriginalSung') -lt 120 -or !(Get-CardBox 'Cover').IsEmpty) { throw 'Hidden-cover interlude lost the full gradient.' }
    Save-CardPreview 'desktop-purple'
    $settings.DesktopCardShowCover = $true
    $track.Title = $testTitle
    $controller.Document = $doc
    Show-LyricPosition 23
    'Desktop palette checks passed: upgrade, preview, mode selection, persistence, bilingual gradients, scrolling and karaoke.'

    # Exercise the actual settings controls without changing the user's configuration.
    $matchWall = $desktopInputs | Where-Object AccessibleName -eq '壁纸配色'
    $coverSlider = ($desktopInputs | Where-Object AccessibleName -eq '封面不透明度').Controls[0]
    $playerSlider = ($desktopInputs | Where-Object AccessibleName -eq '播放栏不透明度').Controls[0]
    if (!$showCover.Checked -or !$matchWall.Checked -or $coverSlider.Value -ne 85 -or $playerSlider.Value -ne 100) {
        throw 'Cover and player settings are missing or have incorrect defaults.'
    }
    if ($PreviewDirectory) {
        $nav[3].PerformClick()
        $pages[3].Controls[0].ScrollControlIntoView($playerSlider.Parent)
        [Windows.Forms.Application]::DoEvents()
        $grid = $showCover.Parent
        $image = [Drawing.Bitmap]::new($grid.Width,$grid.Height)
        try {
            $grid.DrawToBitmap($image,$grid.ClientRectangle)
            $image.Save((Join-Path $PreviewDirectory 'desktop-settings.png'))
        } finally { $image.Dispose() }
        $nav[0].PerformClick()
    }
    $album = [Drawing.Bitmap]::new(64,64)
    $brush = [Drawing.Graphics]::FromImage($album)
    $brush.Clear([Drawing.Color]::FromArgb(225,122,43))
    $brush.Dispose()
    $cardType.GetMethod('SetArtwork',$flags).Invoke($card,@($album))
    $art = Get-CardBox 'Cover'
    $lyricBox = Get-CardBox 'Original'
    $lane = Get-CardBox 'Progress'
    $artX = $art.Left + 15
    $artY = $art.Top + 15
    $coverSlider.Value = 50
    $matchWall.Checked = $false
    $renderCard.Invoke($card,@($false))
    $untinted = (Get-CardField 'surface').GetPixel($artX,$artY)
    if ([Math]::Abs($untinted.A - 128) -gt 2 -or [Math]::Abs($untinted.R - 225) -gt 3) {
        throw "Unexpected alpha or color on the unmodified cover: $untinted"
    }
    $cardType.GetField('coverTint',$flags).SetValue($card,[Drawing.Color]::Blue)
    $matchWall.Checked = $true
    $renderCard.Invoke($card,@($false))
    $tinted = (Get-CardField 'surface').GetPixel($artX,$artY)
    if ($tinted.B -le $untinted.B -or $tinted.A -ne $untinted.A -or $album.GetPixel(15,15).B -ne 43) {
        throw 'Wallpaper tint failed, changed opacity or altered the original album bitmap.'
    }
    $quickCover.Checked = $false
    Start-Sleep -Milliseconds 350
    [Windows.Forms.Application]::DoEvents()
    $saved = $store.Load()
    if ($showCover.Checked -or $saved.DesktopCardShowCover -or $saved.DesktopCardCoverOpacity -ne 50 -or
        !$saved.DesktopCardEnabled -or !(Get-CardField 'locked')) { throw 'Overview did not save just the desktop cover preference.' }
    if (!(Get-CardBox 'Cover').IsEmpty -or (Get-CardBox 'Original').Width -le $lyricBox.Width -or
        (Get-CardBox 'Progress').Width -le $lane.Width -or $card.Region.IsVisible($artX,$art.Bottom - 5) -or
        !$card.Region.IsVisible((Get-CardBox 'LockBadge').Location) -or $coverSlider.Enabled) {
        throw 'Hiding the cover left an empty column, stale input region or missing lock.'
    }
    Switch-CardLock
    $grip = Get-CardBox 'MoveTarget'
    $gripX = $grip.Left + 7
    $gripY = $grip.Top + 7
    if (!$card.Region.IsVisible($gripX,$gripY) -or $card.Region.IsVisible((Get-CardBox 'Title').Location)) {
        throw 'The move grip does not have an independent input region.'
    }
    Invoke-CardMouse 'OnMouseDown' $gripX $gripY
    if (!(Get-CardField 'dragging')) { throw 'Hidden artwork disabled card movement.' }
    Invoke-CardMouse 'OnMouseUp' $gripX $gripY
    Switch-CardLock
    $showCover.Checked = $true
    $renderCard.Invoke($card,@($false))
    if (!$quickCover.Checked -or (Get-CardBox 'Cover') -ne $art -or !$coverSlider.Enabled -or $coverSlider.Value -ne 50) { throw 'Restoring the cover lost opacity.' }
    $coverSlider.Value = 0
    $renderCard.Invoke($card,@($false))
    if ($showCover.Checked -or $quickCover.Checked -or !(Get-CardBox 'Cover').IsEmpty -or !$coverSlider.Enabled) { throw 'Zero opacity left artwork visible or trapped the slider.' }
    $quickCover.Checked = $true
    if (!$showCover.Checked -or $coverSlider.Value -ne 85 -or (Get-CardBox 'Cover') -ne $art) { throw 'Overview could not restore a zero-opacity cover.' }
    # Exercise background wallpaper work while the overview repeatedly changes the card layout.
    $refreshWallpaper = $cardType.GetMethod('RefreshWallpaper',$flags)
    for ($i=0; $i -lt 24; $i++) {
        if (($i % 8) -eq 0) { $refreshWallpaper.Invoke($card,@()) }
        $quickCover.Checked = ($i % 2) -eq 1
        $renderCard.Invoke($card,@($true))
        [Windows.Forms.Application]::DoEvents()
        if ($showCover.Checked -ne $quickCover.Checked -or (Get-CardBox 'Cover').IsEmpty -eq $quickCover.Checked -or
            !(Get-CardField 'locked') -or $coverSlider.Value -ne 85) { throw "Cover switch failed at iteration $i." }
    }
    $playerSlider.Value = 50
    $renderCard.Invoke($card,@($false))
    $railAlpha = (Get-CardField 'surface').GetPixel($lane.Left + 12,$lane.Top + 1).A
    if ([Math]::Abs($railAlpha - 128) -gt 3 -or !$card.Region.IsVisible($lane.Location)) {
        throw "Playback opacity should fade the assembled controls once: $railAlpha"
    }
    $playerSlider.Value = 0
    $renderCard.Invoke($card,@($false))
    if ($card.Region.IsVisible((Get-CardBox 'Play').Location) -or $card.Region.IsVisible($lane.Location) -or
        (Get-CardField 'surface').GetPixel($lane.Left + 12,$lane.Top + 1).A -ne 0) { throw 'Hidden playback controls remained visible or interactive.' }
    $playerSlider.Value = 100
    $renderCard.Invoke($card,@($false))
    if (!$card.Region.IsVisible((Get-CardBox 'Play').Location)) { throw 'Playback did not restore its input region.' }
    'Cover checks passed: visibility, opacity, tint, layout, move grip, playback hit testing and restoration.'
    $track.IsPlaying = $false
    $renderCard.Invoke($card,@($false))
    if (!(Get-CardField 'desktopSuppressed') -or !(Get-CardField 'lockHit').IsEmpty -or $visual.Visible -or $null -ne $card.Region) { throw 'Paused desktop remained interactive.' }
    $track.IsPlaying = $true
    Show-LyricPosition 24
    if ((Get-CardField 'desktopSuppressed') -or (Get-CardField 'lockHit').IsEmpty -or !(Get-CardField 'locked') -or !$visual.Visible -or !$card.Region.IsVisible((Get-CardBox 'Play').Location)) { throw 'Resuming lost the locked desktop card.' }
    # Starting a player after no track was available re-shows only the owned
    # visual. Compare both native windows with an ordinary application window.
    $nativeType = $cardType.Assembly.GetType('MusicBar.OverlayNative')
    $getWindow = $nativeType.GetMethod('GetWindow',[Reflection.BindingFlags]'NonPublic,Static')
    $getStyle = $nativeType.GetMethod('GetExtendedStyle',[Reflection.BindingFlags]'NonPublic,Static')
    function Test-WindowAbove([IntPtr]$upper,[IntPtr]$lower) {
        for ($i=0; $i -lt 1024 -and $lower -ne [IntPtr]::Zero; $i++) {
            $lower = $getWindow.Invoke($null,@($lower,[uint32]3))
            if ($lower -eq $upper) { return $true }
        }
        return $false
    }
    $ordinary = New-Object Windows.Forms.Form
    $ordinary.StartPosition = 'Manual'
    $ordinary.ShowInTaskbar = $false
    $ordinary.Bounds = $card.Bounds
    $placements = [Collections.Generic.List[bool]]::new()
    $onShow = [EventHandler]{
        if ($visual.Visible -and !$settings.DesktopCardTopMost) {
            $placements.Add((Test-WindowAbove $ordinary.Handle $visual.Handle))
        }
    }
    $visual.add_VisibleChanged($onShow)
    try {
        $ordinary.Show()
        $settings.HideWhenPaused = $false
        $sampleQQ = New-Object MusicBar.MusicSnapshot
        $sampleQQ.Player = 'QQMusic'; $sampleQQ.Title = 'Desktop layer'; $sampleQQ.IsPlaying = $true
        foreach ($pinned in @($false,$true,$false)) {
            $settings.DesktopCardTopMost = $pinned
            $cardType.GetMethod('ApplySettings',$flags).Invoke($card,@())
            $controller.Snapshot = New-Object MusicBar.MusicSnapshot
            $renderCard.Invoke($card,@($false))
            if ($visual.Visible) { throw 'Desktop should hide when disconnected.' }
            $controller.Snapshot = $sampleQQ
            $renderCard.Invoke($card,@($false))
            foreach ($layer in @($card,$visual)) {
                $nativePinned = ($getStyle.Invoke($null,@($layer.Handle)).ToInt64() -band 8) -ne 0
                $behind = Test-WindowAbove $ordinary.Handle $layer.Handle
                if (!$layer.Visible -or $nativePinned -ne $pinned -or $behind -eq $pinned) {
                    throw "Desktop $($layer.GetType().Name) pinning failed (pinned=$pinned, visible=$($layer.Visible), form=$($layer.TopMost), native=$nativePinned, behind=$behind)."
                }
            }
        }
        if ($placements.Count -ne 2 -or $placements.Contains($false)) { throw 'Desktop visual briefly appeared above an application on playback start.' }
        'Desktop z-order checks passed: QQ Music start, reconnect, pinned and unpinned.'
    } finally {
        $visual.remove_VisibleChanged($onShow)
        $ordinary.Dispose()
        $controller.Snapshot = $track
        $settings.HideWhenPaused = $true
    }
    $controller.Document = $null
    $settings.DesktopCardShowBackground = $true
    $settings.InterfaceMode = 'auto'
    Show-LyricPosition 0
    'Desktop checks passed: intro, single line, compact resize, lock, native input region, glass opacity, local contrast, transparent controls, bilingual scrolling, seek, interlude, pause and resume.'

    $script:artworkReads = [Collections.Generic.List[object]]::new()
    $readArtwork = [Func[MusicBar.MusicSnapshot,bool,Threading.CancellationToken,Threading.Tasks.Task[Drawing.Bitmap]]]{
        param($song,$localOnly,$token)
        $pending = [Threading.Tasks.TaskCompletionSource[Drawing.Bitmap]]::new()
        $script:artworkReads.Add([pscustomobject]@{ Title=$song.Title; Local=$localOnly; Token=$token; Pending=$pending })
        return $pending.Task
    }
    $cardType.GetField('readArtwork',$flags).SetValue($card,$readArtwork)
    $cardType.GetMethod('ResetTrack',$flags).Invoke($card,@($track.PlaybackKey))
    $cardType.GetField('nextFrame',$flags).SetValue($card,[long]0)
    $nextCommands = $cardType.GetField('nextCommands',$flags)
    $nextCommands.SetValue($card, [long]0)
    $cardType.GetMethod('OnPlaybackFrame',$flags).Invoke($card, @($null, [EventArgs]::Empty))
    if ($nextCommands.GetValue($card) -eq 0 -or $script:artworkReads.Count -ne 1) { throw 'A pending cover still prevented the playback controls from refreshing.' }
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    while (((Get-CardField 'readingCommands') -or (Get-CardField 'readingFavorite')) -and [DateTime]::UtcNow -lt $deadline) {
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 10
    }
    if ((Get-CardField 'readingCommands') -or (Get-CardField 'readingFavorite')) { throw 'Playback callbacks did not finish on the card thread.' }

    $pauseControl = @($pages[3].Controls[0].Controls | ForEach-Object {
        $_.Controls | Where-Object AccessibleName -eq '任务栏暂停等待（秒）'
    })
    if ($settings.TaskbarPauseHideSeconds -ne 3 -or $pauseControl.Count -ne 1 -or $pauseControl[0].Value -ne 3) {
        throw 'The pause countdown is missing its three-second default.'
    }
    $pauseControl[0].Value = 1
    if ($store.Load().TaskbarPauseHideSeconds -ne 1) { throw 'The pause countdown setting did not persist.' }
    $settings.OverlayEnabled = $true
    $settings.OnlineLyrics = $false
    $applySnapshot = $controller.GetType().GetMethod('ApplySnapshot',$flags)
    $coverShown = $overlay.GetType().GetField('_showSongCover',$flags)
    $updateCover = $type.GetMethod('PlaybackFrameChanged',$flags)
    $updateCard = $cardType.GetMethod('OnPlaybackFrame',$flags)
    $popupConstructor = $cardType.GetConstructor($flags, $null, [type[]]@($controller.GetType(), [bool]), $null)
    $popup = $popupConstructor.Invoke([object[]]@($controller.PSObject.BaseObject, $true))
    try {
        $togglePopup = $cardType.GetMethod('ToggleTaskbarPopup',$flags)
        $anchor = [Drawing.Rectangle]::new(25, [Windows.Forms.Screen]::PrimaryScreen.WorkingArea.Bottom - 30, 30, 30)
        $paused = New-Object MusicBar.MusicSnapshot
        $paused.Player = $track.Player; $paused.Title = $track.Title; $paused.Artist = $track.Artist
        $coverSlider.Value = 0
        $playerSlider.Value = 0
        $togglePopup.Invoke($popup, @($anchor, $null))
        $popupLayout = $cardType.GetMethod('GetLayout',$flags).Invoke($popup,@())
        if ($popupLayout.GetType().GetField('Cover',$flags).GetValue($popupLayout).IsEmpty -or
            !$cardType.GetProperty('ShowPlayback',$flags).GetValue($popup,$null)) { throw 'Desktop visibility settings affected the taskbar popup.' }
        # Exercise the real animation and a direction change without moving the mouse.
        $popupBounds = $popup.Bounds
        $openness = $cardType.GetField('popupOpenness',$flags)
        $animating = $cardType.GetField('lockAnimating',$flags)
        $interactive = $cardType.GetProperty('ControlsInteractive',$flags)
        $popupFrame = $cardType.GetField('popupFrame',$flags)
        function Wait-PopupMotion([bool]$opening, [bool]$untilMiddle) {
            $last = $openness.GetValue($popup)
            $limit = [Diagnostics.Stopwatch]::StartNew()
            while ($animating.GetValue($popup)) {
                if ($limit.ElapsedMilliseconds -gt 1500) { throw 'Popup animation did not stop.' }
                if ($interactive.GetValue($popup,$null)) { throw 'Controls accepted clicks during a transition.' }
                [Windows.Forms.Application]::DoEvents()
                $now = $openness.GetValue($popup)
                if ($now -lt 0 -or $now -gt 1 -or ($opening -and $now -lt $last) -or (!$opening -and $now -gt $last)) {
                    throw "Unexpected popup motion $last -> $now."
                }
                if ($popup.Visible -and $popup.Bounds -ne $popupBounds) { throw 'Popup moved its native window during scaling.' }
                if ($untilMiddle -and $now -gt 0.15 -and $now -lt 0.85) { break }
                $last = $now
                Start-Sleep -Milliseconds 2
            }
        }
        Wait-PopupMotion $true $false
        if (!$popup.Visible -or $openness.GetValue($popup) -ne 1 -or !$interactive.GetValue($popup,$null)) { throw 'Popup did not finish opening.' }
        $beforeHeartCheck = $controller.Snapshot
        $testSong = New-Object MusicBar.MusicSnapshot
        $testSong.Player = 'KuGou'; $testSong.Title = 'Fresh'; $testSong.Artist = 'Fixture'; $testSong.IsPlaying = $true
        $heartProperty = $testSong.GetType().GetProperty('KuGouFavorite',$flags)
        $controller.Snapshot = $testSong
        function Assert-KuGouHeart([string]$value,[string]$expected) {
            $heartProperty.SetValue($testSong,[Enum]::Parse($heartProperty.PropertyType,$value),$null)
            $testSong.TimestampUtc = [DateTime]::UtcNow
            $cardType.GetField('nextFrame',$flags).SetValue($popup,[long]0)
            $updateCard.Invoke($popup,@($null,[EventArgs]::Empty))
            if ($favorite.GetValue($popup).ToString() -ne $expected) { throw "Unexpected KuGou heart for $value, wanted $expected." }
            $heartBox = $popupLayout.GetType().GetField('Favorite',$flags).GetValue($popupLayout)
            $x = $heartBox.Left + [int]($heartBox.Width / 2)
            $y = $heartBox.Top + [int]($heartBox.Height / 2)
            $down = [Windows.Forms.MouseEventArgs]::new([Windows.Forms.MouseButtons]::Left,1,$x,$y,0)
            $cardType.GetMethod('OnMouseDown',$flags).Invoke($popup,@($down))
            $hit = $pressed.GetValue($popup).ToString() -eq 'Favorite'
            # Release away from the heart. This fixture must never change a user's library.
            $up = [Windows.Forms.MouseEventArgs]::new([Windows.Forms.MouseButtons]::Left,1,1,1,0)
            $cardType.GetMethod('OnMouseUp',$flags).Invoke($popup,@($up))
            if ($hit -ne ($expected -ne 'Unavailable')) { throw "Popup heart hit test failed for $expected." }
        }
        Assert-KuGouHeart 'NotFavorited' 'NotFavorited'
        Assert-KuGouHeart 'Favorited' 'Favorited'
        Assert-KuGouHeart 'Unavailable' 'Favorited'
        $testSong.Title = 'Next'
        Assert-KuGouHeart 'Unavailable' 'Unavailable'
        Assert-KuGouHeart 'NotFavorited' 'NotFavorited'
        $controller.Snapshot = $beforeHeartCheck
        'KuGou heart checks passed: popup click target, slider unavailable, add, brief dropout, track reset and immediate refresh.'
        $togglePopup.Invoke($popup, @($anchor, $null))
        Wait-PopupMotion $false $true
        $before = $openness.GetValue($popup)
        $togglePopup.Invoke($popup, @($anchor, $null))
        if ($openness.GetValue($popup) -ne $before) { throw 'Reversing the popup animation caused a jump.' }
        Wait-PopupMotion $true $false
        $togglePopup.Invoke($popup, @($anchor, $null))
        Wait-PopupMotion $false $false
        if ($popup.Visible -or $popupFrame.GetValue($popup) -or $openness.GetValue($popup) -ne 0) {
            throw 'Closed popup retained its animation surface.'
        }
        'Popup checks passed: fixed bounds, click protection, reverse, full open, close and cleanup.'
        $togglePopup.Invoke($popup, @($anchor, $null))
        $applySnapshot.Invoke($controller, @($paused.PSObject.BaseObject, [DateTime]::UtcNow))
        $updateCover.Invoke($form, @($null, [EventArgs]::Empty))
        $updateCard.Invoke($popup, @($null, [EventArgs]::Empty))
        if (!$popup.Visible -or !$coverShown.GetValue($overlay)) { throw 'Pause hid the popup or single cover before the countdown.' }
        $applySnapshot.Invoke($controller, @($track.PSObject.BaseObject, [DateTime]::UtcNow))
        Start-Sleep -Milliseconds 1050
        $updateCover.Invoke($form, @($null, [EventArgs]::Empty))
        $updateCard.Invoke($popup, @($null, [EventArgs]::Empty))
        if (!$popup.Visible -or !$coverShown.GetValue($overlay)) { throw 'Resuming did not cancel the pause countdown.' }
        $applySnapshot.Invoke($controller, @($paused.PSObject.BaseObject, [DateTime]::UtcNow))
        Start-Sleep -Milliseconds 650
        $applySnapshot.Invoke($controller, @($paused.PSObject.BaseObject, [DateTime]::UtcNow))
        Start-Sleep -Milliseconds 400
        $updateCover.Invoke($form, @($null, [EventArgs]::Empty))
        $updateCard.Invoke($popup, @($null, [EventArgs]::Empty))
        if ($popup.Visible -or $coverShown.GetValue($overlay)) { throw 'The popup and standalone cover did not hide at the same deadline.' }

        $pauseControl[0].Value = 0
        $applySnapshot.Invoke($controller, @($track.PSObject.BaseObject, [DateTime]::UtcNow))
        $togglePopup.Invoke($popup, @($anchor, $null))
        $applySnapshot.Invoke($controller, @($paused.PSObject.BaseObject, [DateTime]::UtcNow))
        $updateCover.Invoke($form, @($null, [EventArgs]::Empty))
        $updateCard.Invoke($popup, @($null, [EventArgs]::Empty))
        if ($popup.Visible -or $coverShown.GetValue($overlay)) { throw 'A zero-second countdown did not hide both surfaces immediately.' }

        $settings.HideWhenPaused = $false
        $togglePopup.Invoke($popup, @($anchor, $null))
        $updateCover.Invoke($form, @($null, [EventArgs]::Empty))
        $updateCard.Invoke($popup, @($null, [EventArgs]::Empty))
        if (!$popup.Visible -or !$coverShown.GetValue($overlay)) { throw 'The countdown overrode the keep-visible setting.' }
        $disconnected = New-Object MusicBar.MusicSnapshot
        $applySnapshot.Invoke($controller, @($disconnected.PSObject.BaseObject, [DateTime]::UtcNow))
        $updateCover.Invoke($form, @($null, [EventArgs]::Empty))
        $updateCard.Invoke($popup, @($null, [EventArgs]::Empty))
        if ($popup.Visible -or $coverShown.GetValue($overlay)) { throw 'Disconnect did not clear the pause display.' }
    } finally { $popup.Dispose() }
    # Deliver thumbnails out of order without a real player, mouse clicks or lyric changes.
    $desktopEnabled.Checked = $false
    $icon = $overlay.GetType().GetField('_songCover',$flags).GetValue($overlay)
    $iconImage = $icon.GetType().GetField('artwork',$flags)
    $iconDirty = $icon.GetType().GetField('dirty',$flags)
    # Keep this hover sample independent of the live overlay's no-track hide timer.
    $hoverIcon = [Activator]::CreateInstance($icon.GetType(), $true)
    $setIcon = $icon.GetType().GetMethod('SetArtwork',$flags)
    $thumb = $icon.GetType().GetField('thumbnail',$flags)
    $changeHover = $icon.GetType().GetMethod('ChangeHover',$flags)
    $testArtwork = [Drawing.Bitmap]::new(384,256)
    try {
        $setIcon.Invoke($hoverIcon,@($testArtwork))
        $icon.GetType().GetMethod('Present',$flags).Invoke($hoverIcon,@([Drawing.Rectangle]::new(-32000,-32000,40,40)))
        $small = $thumb.GetValue($hoverIcon)
        $changeHover.Invoke($hoverIcon,@($true,$true))
        $limit = [Diagnostics.Stopwatch]::StartNew()
        while ($limit.ElapsedMilliseconds -lt 180) {
            [Windows.Forms.Application]::DoEvents()
            Start-Sleep -Milliseconds 3
        }
        if (!$small -or $small.Width -ne $small.Height -or $small.Width -gt 2 * $hoverIcon.Width -or
            ![object]::ReferenceEquals($small,$thumb.GetValue($hoverIcon))) { throw 'Hover animation lost its cached album crop.' }
        if ($icon.GetType().GetField('press',$flags).GetValue($hoverIcon) -ne 1) { throw 'Press animation did not finish.' }
        $changeHover.Invoke($hoverIcon,@($false,$false))
        $setIcon.Invoke($hoverIcon,@($null))
        if ($thumb.GetValue($hoverIcon)) { throw 'Previous album retained by hover animation.' }
    } finally { $testArtwork.Dispose(); $hoverIcon.Dispose() }
    $icon.GetType().GetMethod('Present',$flags).Invoke($icon,@([Drawing.Rectangle]::new(-32000,-32000,40,40)))
    function Send-AlbumFrame([string]$title,[int]$duration) {
        $sample = New-Object MusicBar.MusicSnapshot
        $sample.Player = 'QQMusic'; $sample.Title = $title; $sample.Artist = 'Test'
        $sample.DurationSeconds = $duration; $sample.HasTimeline = $duration -gt 0; $sample.IsPlaying = $true
        $controller.Snapshot = $sample
        $cardType.GetField('nextFrame',$flags).SetValue($card,[long]0)
        $updateCard.Invoke($card,@($null,[EventArgs]::Empty))
        $updateCover.Invoke($form,@($null,[EventArgs]::Empty))
    }
    function Complete-AlbumRead([int]$index,[Drawing.Color]$color) {
        $artwork = [Drawing.Bitmap]::new(20,20)
        $graphics = [Drawing.Graphics]::FromImage($artwork)
        try { $graphics.Clear($color) } finally { $graphics.Dispose() }
        $script:artworkReads[$index].Pending.SetResult($artwork)
        [Windows.Forms.Application]::DoEvents()
    }
    function Assert-AlbumColor([Drawing.Color]$expected) {
        $current = $iconImage.GetValue($icon)
        if (!$current -or $current.GetPixel(5,5).ToArgb() -ne $expected.ToArgb() -or ($icon.Visible -and $iconDirty.GetValue($icon))) {
            throw "Taskbar thumbnail did not automatically redraw to $expected."
        }
    }
    Send-AlbumFrame 'A' 0
    if (!$script:artworkReads[0].Token.IsCancellationRequested) { throw 'Song change did not cancel previous artwork.' }
    Complete-AlbumRead 1 ([Drawing.Color]::Red)
    Assert-AlbumColor ([Drawing.Color]::Red)
    Send-AlbumFrame 'A' 240
    Complete-AlbumRead 2 ([Drawing.Color]::Blue)
    Assert-AlbumColor ([Drawing.Color]::Blue)
    Complete-AlbumRead 0 ([Drawing.Color]::Yellow)
    Assert-AlbumColor ([Drawing.Color]::Blue)
    Send-AlbumFrame 'B' 210
    $script:artworkReads[3].Pending.SetResult($null)
    [Windows.Forms.Application]::DoEvents()
    if ($iconImage.GetValue($icon)) { throw 'Previous album survived a missing thumbnail.' }
    Start-Sleep -Milliseconds 550
    Send-AlbumFrame 'B' 210
    Complete-AlbumRead 4 ([Drawing.Color]::Green)
    Assert-AlbumColor ([Drawing.Color]::Green)
    Send-AlbumFrame 'C' 195
    Complete-AlbumRead 5 ([Drawing.Color]::Green)
    Start-Sleep -Milliseconds 550
    Send-AlbumFrame 'C' 195
    Complete-AlbumRead 6 ([Drawing.Color]::Purple)
    Assert-AlbumColor ([Drawing.Color]::Purple)
    if (!$script:artworkReads[4].Local -or !$script:artworkReads[6].Local -or $card.Visible) {
        throw 'Automatic thumbnail verification used the network or required the desktop card.'
    }
    Send-AlbumFrame 'D' 180
    Send-AlbumFrame 'E' 180
    Send-AlbumFrame 'D' 180
    Complete-AlbumRead 7 ([Drawing.Color]::Red)
    if ($iconImage.GetValue($icon)) { throw 'Obsolete request survived a rapid return to the same song.' }
    Complete-AlbumRead 9 ([Drawing.Color]::Orange)
    Complete-AlbumRead 8 ([Drawing.Color]::Blue)
    Assert-AlbumColor ([Drawing.Color]::Orange)
    'Taskbar artwork checks passed: late timeline, empty thumbnail, stale thumbnail, delayed responses, rapid switching and hidden desktop.'
    [Windows.Forms.Application]::DoEvents()
    if ($script:windowErrors.Count) { throw $script:windowErrors[0] }
    'Window checks passed: F1 restore, navigation, update notes, themes, overview switches and card playback feedback.'
} finally {
    if ($form) { $form.Dispose() }; $overlay.Dispose(); $controller.Dispose()
    [Windows.Forms.Application]::remove_ThreadException($onWindowError)
    $resolved = [IO.Path]::GetFullPath($testDir)
    if ([IO.Path]::GetDirectoryName($resolved) -eq ([IO.Path]::GetTempPath()).TrimEnd('\') -and [IO.Path]::GetFileName($resolved) -match '^MusicBar-window-[0-9a-f]{32}$' -and (Test-Path -LiteralPath $resolved)) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
