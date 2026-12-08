# Windows PowerShell 5.1 STA: exercise the actual form without a player, input injection, or persisted user settings.
param([string]$PreviewDirectory)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
[void][Reflection.Assembly]::LoadFrom((Join-Path $root 'release\MusicBar.exe'))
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
    $form.StartPosition = 'Manual'; $form.Location = New-Object Drawing.Point(-12000,-12000)
    $form.Show(); [Windows.Forms.Application]::DoEvents()
    if ($form.Visible) { throw 'Autostart did not hide the settings window.' }
    $type = $form.GetType(); $tray = $type.GetField('tray',$flags).GetValue($form)
    # Same handler as WM_HOTKEY, no need to register F1 system-wide in this check.
    [void]$type.GetMethod('ToggleWindow',$flags).Invoke($form, @())
    [Windows.Forms.Application]::DoEvents()
    if (-not $form.Visible -or -not $form.ShowInTaskbar -or $tray.Visible) { throw 'Hotkey restore lost taskbar button or overrode hidden tray preference.' }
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
    'Window checks passed: tray startup, hotkey restore, seven navigation pages, update shortcut, close and restore; light/dark, synchronized settings and automatic day/night boundaries.'
} finally {
    if ($form) { $form.Dispose() }; $overlay.Dispose(); $controller.Dispose()
    $resolved = [IO.Path]::GetFullPath($testDir)
    if ([IO.Path]::GetDirectoryName($resolved) -eq ([IO.Path]::GetTempPath()).TrimEnd('\') -and [IO.Path]::GetFileName($resolved) -match '^MusicBar-window-[0-9a-f]{32}$' -and (Test-Path -LiteralPath $resolved)) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
