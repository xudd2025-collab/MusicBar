# Windows PowerShell 5.1 STA: exercise the actual form without a player, input injection, or persisted user settings.
param([string]$PreviewDirectory, [string]$ExecutablePath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (!$ExecutablePath) { $ExecutablePath = Join-Path $root 'release\MusicBar.exe' }
[void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $ExecutablePath).Path)
[Windows.Forms.Application]::EnableVisualStyles()
[MusicBar.Theme]::SetDaylight($false)
$settings = New-Object MusicBar.AppSettings
$settings.HideTaskbarIcon = $true; $settings.EnableHotkey = $false; $settings.AutoCheckUpdates = $false
$settings.OverlayEnabled = $false; $settings.AuthorNoticeShown = $true
$testDir = Join-Path ([IO.Path]::GetTempPath()) ('MusicBar-window-' + [guid]::NewGuid().ToString('N'))
$store = New-Object MusicBar.SettingsStore($testDir)
$controller = New-Object MusicBar.LyricController($settings, $store)
$overlay = New-Object MusicBar.LyricOverlay
$flags = [Reflection.BindingFlags]'NonPublic, Instance'
try {
    $form = New-Object MusicBar.MainForm($controller, $overlay, $true)
    $form.StartPosition = 'Manual'; $form.Location = New-Object Drawing.Point(-32000,-32000)
    $form.Show(); [Windows.Forms.Application]::DoEvents()
    if ($form.Visible) { throw 'Autostart did not hide the settings window.' }
    $type = $form.GetType(); $tray = $type.GetField('tray',$flags).GetValue($form)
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
        if ($i -eq 2) {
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
    $releaseCard = $pages[5].Controls[0].Controls | Where-Object {
        $_.Controls | Where-Object AccessibleName -like '本次版本更新*'
    }
    $releaseNotes = $releaseCard.Controls | Where-Object AccessibleName -like '本次版本更新*'
    if (-not $releaseNotes -or -not $releaseNotes.Visible -or -not $releaseNotes.ReadOnly -or
        $releaseNotes.ScrollBars -ne 'Vertical' -or $releaseNotes.Text.Contains('###') -or
        $releaseNotes.Text.Contains('**') -or $releaseNotes.Text.IndexOf('新增功能') -lt 0 -or
        $releaseNotes.Text.IndexOf('Bug 修复') -le $releaseNotes.Text.IndexOf('新增功能') -or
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

    $track = New-Object MusicBar.MusicSnapshot
    $track.Player = 'NetEase'; $track.Title = 'Card interaction check'
    $track.IsPlaying = $true; $track.HasTimeline = $true; $track.InterpolateTimeline = $false; $track.DurationSeconds = 120
    $controller.Snapshot = $track
    $card = $type.GetField('desktopCard',$flags).GetValue($form)
    $cardType = $card.GetType()
    $settings.DesktopCardEnabled = $true; $settings.DesktopCardAutoLock = $false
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

    $cardType.GetField('readingArtwork',$flags).SetValue($card, $true)
    $nextCommands = $cardType.GetField('nextCommands',$flags)
    $nextCommands.SetValue($card, [long]0)
    $cardType.GetMethod('OnPlaybackFrame',$flags).Invoke($card, @($null, [EventArgs]::Empty))
    if ($nextCommands.GetValue($card) -eq 0) { throw 'A pending cover still prevented the playback controls from refreshing.' }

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
        $paused.Player = $track.Player; $paused.Title = $track.Title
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
    'Window checks passed: F1 restore, navigation, update notes, themes, and card playback feedback.'
} finally {
    if ($form) { $form.Dispose() }; $overlay.Dispose(); $controller.Dispose()
    $resolved = [IO.Path]::GetFullPath($testDir)
    if ([IO.Path]::GetDirectoryName($resolved) -eq ([IO.Path]::GetTempPath()).TrimEnd('\') -and [IO.Path]::GetFileName($resolved) -match '^MusicBar-window-[0-9a-f]{32}$' -and (Test-Path -LiteralPath $resolved)) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
