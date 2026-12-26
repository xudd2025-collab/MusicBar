using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Xml;

namespace MusicBar
{
    public static class Checks
    {
        private static int passed;
        [STAThread]
        public static int Main()
        {
            try
            {
                DiagnosticsLogChecks();
                EmbeddedCaptionChecks().GetAwaiter().GetResult();
                PersistentCacheChecks().GetAwaiter().GetResult();
                AutomaticRetryChecks().GetAwaiter().GetResult();
                PlatformIsolationChecks().GetAwaiter().GetResult();
                DesktopArtworkCatalogChecks().GetAwaiter().GetResult();
                MultilingualBodianChecks().GetAwaiter().GetResult();
                KuGouProgressChecks();
                KuGouTransportChecks();
                KuGouLyricChecks().GetAwaiter().GetResult();
                BodianTransportLayoutChecks();
                BodianFavoriteChecks();
                QQFavoriteTrackChecks();
                BodianSyncChecks();
                BodianBackgroundChecks();
                DisplayAnnotationChecks();
                string checkDirectory = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "scratch", "root-checks", Guid.NewGuid().ToString("N")));
                var store = new SettingsStore(checkDirectory);
                var defaults = store.Load();
                Check(defaults.InterfaceMode == "auto", "fresh installations use automatic interface colors");
                var clock = new DateTime(2026, 1, 1);
                foreach (var mode in new[] { "light", "dark", "auto" })
                {
                    defaults.InterfaceMode = mode;
                    Check(store.Save(defaults) && store.Load().InterfaceMode == mode, "theme mode survives restart: " + mode);
                    Check(defaults.UseDaylightAt(clock.AddHours(2)) == (mode == "light") && defaults.UseDaylightAt(clock.AddHours(13)) == (mode != "dark"), "manual themes override the clock; automatic follows it");
                }
                defaults.InterfaceMode = "invalid"; defaults.Normalize();
                Check(defaults.InterfaceMode == "auto", "invalid interface mode recovers to automatic");
                foreach (string style in new[] { "glass", "classic" })
                {
                    defaults.InterfaceStyle = style;
                    defaults.InterfaceMode = "dark";
                    Check(store.Save(defaults) && store.Load().InterfaceStyle == style && store.Load().InterfaceMode == "dark",
                        "interface style and day/night mode persist independently: " + style);
                }
                defaults.InterfaceStyle = "invalid"; defaults.Normalize();
                Check(defaults.InterfaceStyle == "glass", "invalid interface style recovers to glass");
                File.WriteAllText(Path.Combine(store.DataDirectory, "settings.json"), "{\"FontSize\":18,\"TextColor\":\"#123456\"}");
                var legacy = store.Load(); Check(legacy.InterfaceMode == "dark" && legacy.FontSize == 18 && legacy.TextColor == "#123456", "legacy settings keep night mode and personal lyric colors");
                Check(legacy.KuGouEnabled && legacy.PlayerEnabled(MusicPlayer.KuGou) && !legacy.PlayerEnabled(MusicPlayer.LrcLib),
                    "legacy settings enable KuGou and keep LRCLIB a lyric source only");
                legacy.PreferredPlayer = MusicPlayer.KuGou;
                legacy.KuGouEnabled = false;
                Check(store.Save(legacy) && !store.Load().KuGouEnabled && store.Load().PreferredPlayer == MusicPlayer.KuGou,
                    "KuGou toggle and priority survive restart independently");
                legacy.PreferredPlayer = MusicPlayer.LrcLib;
                legacy.Normalize();
                Check(legacy.PreferredPlayer == MusicPlayer.None && (int)MusicPlayer.LrcLib == 4 && (int)MusicPlayer.Bodian == 3,
                    "lyric provider cannot become preferred player and existing player ids are stable");
                Check(defaults.MaxCharactersPerLine == 0, "existing lyrics remain unlimited until a character limit is selected");
                defaults.MaxCharactersPerLine = 12; store.Save(defaults);
                Check(store.Load().MaxCharactersPerLine == 12, "per-line character limit survives restart");
                defaults.MaxCharactersPerLine = -1; defaults.Normalize();
                Check(defaults.MaxCharactersPerLine == 0, "invalid negative character limit returns to unlimited");
                defaults.MaxCharactersPerLine = 500; defaults.Normalize();
                Check(defaults.MaxCharactersPerLine == 200, "oversized character limit is bounded");
                defaults.MaxCharactersPerLine = 0;
                string segmentText = "甲😀e\u0301乙丁戊己庚";
                int[] segmentBoundaries = System.Globalization.StringInfo.ParseCombiningCharacters(segmentText);
                foreach (int limit in new[] { 1, 3, 7 })
                {
                    string restoredSegments = "";
                    for (int first = 0; first < segmentBoundaries.Length; first += limit)
                    {
                        var segment = LyricTextSegment.Select(segmentText, limit, (double)segmentBoundaries[first] / segmentText.Length);
                        Check(System.Globalization.StringInfo.ParseCombiningCharacters(segment.Text).Length <= limit, "character segments never exceed the chosen limit or split a Unicode text element");
                        Check(Math.Abs(segment.Progress) < .000001, "segment highlighting starts at the correct lyric offset");
                        restoredSegments += segment.Text;
                    }
                    Check(restoredSegments == segmentText, "all character segments preserve every original character in order");
                }
                var middleSegment = LyricTextSegment.Select("一二三四五六七八九十", 3, .45);
                Check(middleSegment.Text == "四五六" && Math.Abs(middleSegment.Progress - .5) < .000001, "segment highlighting follows the actual position within its own text");
                Check(LyricTextSegment.Select("一二三四五六七八九十", 3, 1).Text == "十", "finished lyrics retain their final segment");
                Check(LyricTextSegment.Select("一二三四五六七八九十", 3, .05).Text == "一二三", "seeking backward returns to the earlier segment");
                Check(LyricTextSegment.Select(segmentText, 0, .5).Text == segmentText, "zero limit leaves the complete lyric untouched");
                Check(LyricTextSegment.Select("一二三四", 2, double.NaN).Text == "一二", "invalid playback progress starts safely from the first segment");
                LyricTextSegment pairOriginal, pairTranslated;
                LyricTextSegment.SelectPair("一二三四五六七八九十", "甲乙丙丁戊己庚辛", 3, .45, .65, out pairOriginal, out pairTranslated);
                Check(pairOriginal.Text == "三四五" && pairTranslated.Text == "丙丁", "different-length lyric and translation share the same page despite different highlighting progress");
                LyricTextSegment.SelectPair("一二三四五六七八九十", "甲乙丙丁戊己庚辛", 3, .45, .05, out pairOriginal, out pairTranslated);
                Check(pairTranslated.Text == "丙丁", "translated word progress cannot switch the paired translated page");
                LyricTextSegment.SelectPair("一二三四五六七八九十", "甲乙丙丁戊己庚辛", 3, .05, .8, out pairOriginal, out pairTranslated);
                Check(pairOriginal.Text == "一二" && pairTranslated.Text == "甲乙", "seeking backward repositions both lyric rows together");
                LyricTextSegment.SelectPair("一二三四五六七八九十", "甲乙丙丁戊己庚辛", 3, 1, 1, out pairOriginal, out pairTranslated);
                Check(pairOriginal.Text == "八九十" && pairTranslated.Text == "庚辛", "both paired rows retain their final page at completion");
                foreach (int limit in new[] { 1, 3, 12 })
                    foreach (double progress in new[] { 0, .1, .49, .8, 1 })
                    {
                        LyricTextSegment.SelectPair(segmentText, "甲乙丙丁戊己庚辛壬癸甲乙丙丁戊己庚辛壬癸", limit, progress, .8, out pairOriginal, out pairTranslated);
                        Check(System.Globalization.StringInfo.ParseCombiningCharacters(pairOriginal.Text).Length <= limit &&
                            System.Globalization.StringInfo.ParseCombiningCharacters(pairTranslated.Text).Length <= limit &&
                            pairOriginal.Text.Length > 0 && pairTranslated.Text.Length > 0,
                            "paired Unicode rows stay nonempty and within the limit when the translation is longer");
                    }
                LyricTextSegment.SelectPair(segmentText, "译文", 0, .5, .8, out pairOriginal, out pairTranslated);
                Check(pairOriginal.Text == segmentText && pairTranslated.Text == "译文", "unlimited paired rows preserve the complete sentence");
                LyricTextSegment.SelectPair(new string('甲', 70000) + "乙", new string('丙', 70000) + "丁", 1, 1, 1, out pairOriginal, out pairTranslated);
                Check(pairOriginal.Text == "乙" && pairTranslated.Text == "丁", "long paired text cannot overflow page indexing at a one-character limit");
                Check(defaults.HideWhenPaused, "new settings hide lyrics while paused");
                Check(defaults.KaraokeEnabled && defaults.BoldLyrics && defaults.EnableHotkey && !defaults.HideTaskbarIcon, "usable karaoke, readability and hotkey defaults");
                defaults.TranslationColor = "#12AB34"; defaults.TranslationActiveColor = "#FE8721"; defaults.TranslationFontFamily = "等线"; defaults.HotkeyPreset = 2; defaults.HideTaskbarIcon = true;
                store.Save(defaults); var colorSettings = store.Load();
                Check(colorSettings.TranslationColor == "#12AB34" && colorSettings.TranslationActiveColor == "#FE8721" && colorSettings.HotkeyPreset == 2 && colorSettings.HideTaskbarIcon, "translation palette and application access settings survive restart");
                Check(colorSettings.TranslationFontFamily == "等线", "independent translation font survives restart");
                Check(colorSettings.EffectiveHotkeyKey == 0x4D && colorSettings.EffectiveHotkeyModifiers == 5, "existing Alt Shift M preset stays effective after upgrade");
                var customSettings = new AppSettings { UseCustomHotkey = true, HotkeyKey = 0x4B, HotkeyModifiers = 3 };
                Check(store.Save(customSettings), "custom hotkey settings saved");
                var customRestored = store.Load();
                Check(customRestored.UseCustomHotkey && customRestored.EffectiveHotkeyKey == 0x4B && customRestored.EffectiveHotkeyModifiers == 3, "Ctrl Alt K survives restart without becoming a preset");
                Check(AppSettings.ValidHotkey(0x77, 6) && AppSettings.ValidHotkey(0x35, 1) && AppSettings.ValidHotkey(0x4A, 7), "function keys, digits and all three modifiers are supported");
                Check(!AppSettings.ValidHotkey(0x41, 0) && !AppSettings.ValidHotkey(0x41, 4), "global hotkeys never capture plain or Shift-only typing");
                for (int functionKey = 0x70; functionKey <= 0x87; functionKey++)
                    Check(AppSettings.ValidHotkey(functionKey, 0) && AppSettings.ValidHotkey(functionKey, 4), "standalone and Shift function keys: " + functionKey);
                var singleKeySettings = new AppSettings { UseCustomHotkey = true, HotkeyKey = 0x70, HotkeyModifiers = 0 };
                Check(store.Save(singleKeySettings), "standalone F1 settings saved");
                var singleKeyRestored = store.Load();
                Check(singleKeyRestored.UseCustomHotkey && singleKeyRestored.EffectiveHotkeyKey == 0x70 && singleKeyRestored.EffectiveHotkeyModifiers == 0, "standalone F1 survives normalization and restart");
                Check(!AppSettings.ValidHotkey(0x11, 3) && !AppSettings.ValidHotkey(0x01, 3) && !AppSettings.ValidHotkey(0x10041, 3), "modifier-only, mouse and invalid key values rejected");
                Check(!AppSettings.ValidHotkey(0x41, 8) && !AppSettings.ValidHotkey(0x41, 0x4003), "unsupported persisted modifier flags rejected");
                customRestored.HotkeyKey = 0x11; customRestored.Normalize();
                Check(!customRestored.UseCustomHotkey && customRestored.EffectiveHotkeyKey == 0x4D && customRestored.EffectiveHotkeyModifiers == 3, "invalid custom settings restore the default shortcut");
                Check(defaults.QQEnabled && defaults.NetEaseEnabled && defaults.ClickThrough, "usable defaults");
                Check(defaults.LyricBrightness == 100, "new lyric palettes display at their selected brightness");
                defaults.Width = 700; defaults.TextColor = "#ABCDEF"; defaults.ActiveColor = "#29E89D";
                defaults.QQEnabled = false; defaults.OffsetSeconds = -1.5; defaults.PreviewEnabled = true;
                Check(store.Save(defaults), "settings saved atomically");
                var restored = store.Load();
                Check(restored.Width == 700 && restored.TextColor == "#ABCDEF" && !restored.QQEnabled && restored.OffsetSeconds == -1.5, "settings persist");
                Check(!restored.PreviewEnabled, "preview does not fake playback after restart");
                defaults.LyricBrightness = 145; store.Save(defaults);
                Check(store.Load().LyricBrightness == 145, "brightness persists across restart");
                defaults.ColorMode = "gradient"; defaults.GradientEndColor = "#C4A5FF"; defaults.TranslationGradientEndColor = "#FFB8D9";
                defaults.RecentColors = new System.Collections.Generic.List<string> { "#abcdef", "invalid", "#ABCDEF", "#123456" };
                defaults.AuthorNoticeShown = true; defaults.AuthorWatermarkDismissed = true;
                Check(store.Save(defaults), "gradient and author visit settings save atomically");
                var paletteRestored = store.Load();
                Check(paletteRestored.ColorMode == "gradient" && paletteRestored.GradientEndColor == "#C4A5FF" && paletteRestored.TranslationGradientEndColor == "#FFB8D9", "both gradient endpoints and selected mode survive restart");
                Check(paletteRestored.RecentColors.Count == 2 && paletteRestored.RecentColors[0] == "#ABCDEF" && paletteRestored.RecentColors[1] == "#123456", "recent colors normalize valid values without duplicates and preserve recency");
                Check(paletteRestored.AuthorNoticeShown && paletteRestored.AuthorWatermarkDismissed, "completed author visit keeps notice and watermark dismissed on restart");
                paletteRestored.ColorMode = "unknown"; paletteRestored.GradientEndColor = null; paletteRestored.TranslationGradientEndColor = "bad"; paletteRestored.RecentColors = null; paletteRestored.Normalize();
                Check(paletteRestored.ColorMode == "solid" && AppSettings.ValidColor(paletteRestored.GradientEndColor) && AppSettings.ValidColor(paletteRestored.TranslationGradientEndColor) && paletteRestored.RecentColors.Count == 0, "invalid new palette settings recover safely");
                File.WriteAllText(Path.Combine(store.DataDirectory, "settings.json"), "{\"Width\":410,\"FontSize\":19,\"HorizontalOffset\":410,\"ClickThrough\":true,\"QQEnabled\":true,\"OverlayEnabled\":true,\"OnlineLyrics\":true,\"FontFamily\":\"Microsoft YaHei UI\",\"TextColor\":\"#F8FAFC\",\"ActiveColor\":\"#DAD74E\",\"Alignment\":\"left\"}");
                var upgraded = store.Load();
                Check(upgraded.ColorMode == "solid" && upgraded.RecentColors.Count == 0 && !upgraded.AuthorNoticeShown && !upgraded.AuthorWatermarkDismissed, "old settings preserve solid colors and receive the initial author notice");
                Check(upgraded.KaraokeEnabled && upgraded.BoldLyrics && upgraded.EnableHotkey && upgraded.TranslationColor == upgraded.TextColor && upgraded.TranslationActiveColor == upgraded.ActiveColor, "old settings acquire karaoke and translation palette without replacing colors");
                Check(upgraded.TranslationFontFamily == "", "old settings follow the original font for translated text");
                Check(!upgraded.DesktopCardEnabled && upgraded.DesktopCardAutoLock && upgraded.DesktopCardTranslation &&
                    upgraded.DesktopCardWidth == 586 && upgraded.DesktopCardHeight == 216 && upgraded.DesktopCardAutoLockSeconds == 10,
                    "old settings receive desktop card defaults without enabling it");
                upgraded.DesktopCardAutoLockSeconds = 23;
                Check(upgraded.DesktopCardShowBackground && upgraded.DesktopCardBackgroundOpacity == 14, "older settings use light desktop glass");
                upgraded.DesktopCardBackgroundOpacity = 0;
                upgraded.DesktopCardShowBackground = false;
                Check(upgraded.DesktopCardShowCover && upgraded.DesktopCardWallpaperColors &&
                    upgraded.DesktopCardPlaybackOpacity == 100 && upgraded.DesktopCardCoverOpacity == 85, "desktop cover defaults are visible and wallpaper-aware");
                Check(upgraded.DesktopCardLyricOpacity == 100 &&
                    upgraded.DesktopCardFont == AppSettings.DefaultDesktopCardFont && upgraded.DesktopCardTranslationFont == "" &&
                    upgraded.DesktopCardFontSize == 28 && upgraded.DesktopCardTranslationFontSize == 22 &&
                    upgraded.DesktopCardLyricColor == "" && upgraded.DesktopCardTranslationColor == "", "old settings keep the desktop card appearance");
                Check(upgraded.DesktopCardColorMode == "inherit" && !upgraded.DesktopCardGradient &&
                    upgraded.DesktopCardGradientEndColor == "" && upgraded.DesktopCardTranslationGradientEndColor == "",
                    "older desktop settings follow the existing lyric mode");
                upgraded.DesktopCardShowCover = false;
                upgraded.DesktopCardCoverOpacity = 62;
                upgraded.DesktopCardWallpaperColors = false;
                upgraded.DesktopCardPlaybackOpacity = 74;
                Check(store.Save(upgraded), "hidden desktop cover saves successfully");
                var hidden = store.Load();
                Check(!hidden.DesktopCardShowCover && hidden.DesktopCardCoverOpacity == 62 && !hidden.DesktopCardWallpaperColors &&
                    hidden.DesktopCardPlaybackOpacity == 74, "hiding the cover preserves opacity, tint preference and playback opacity");
                upgraded.DesktopCardShowCover = true;
                upgraded.DesktopCardCoverOpacity = 0;
                upgraded.DesktopCardPlaybackOpacity = -1;
                upgraded.DesktopCardLyricOpacity = 42;
                upgraded.DesktopCardFont = "Georgia";
                upgraded.DesktopCardTranslationFont = "Segoe UI";
                upgraded.DesktopCardFontSize = 36;
                upgraded.DesktopCardTranslationFontSize = 15;
                upgraded.DesktopCardLyricColor = "#FFCCAA";
                upgraded.DesktopCardTranslationColor = "#AABBFF";
                upgraded.DesktopCardColorMode = "gradient";
                upgraded.DesktopCardGradientEndColor = "#FC5392";
                upgraded.DesktopCardTranslationGradientEndColor = "#9C26B8";
                Check(store.Save(upgraded), "desktop appearance settings are saved");
                var desktopRestored = store.Load();
                Check(!desktopRestored.DesktopCardShowCover && desktopRestored.DesktopCardPlaybackOpacity == 0,
                    "zero opacity hides the cover and negative playback opacity is clamped");
                desktopRestored.DesktopCardPlaybackOpacity = 102;
                Check(!desktopRestored.DesktopCardShowBackground && desktopRestored.DesktopCardBackgroundOpacity == 0, "desktop background switch and zero opacity survive restart");
                desktopRestored.DesktopCardBackgroundOpacity = 125;
                desktopRestored.Normalize();
                Check(desktopRestored.DesktopCardPlaybackOpacity == 100, "desktop playback opacity is bounded");
                Check(desktopRestored.DesktopCardBackgroundOpacity == 100, "desktop glass opacity is bounded");
                Check(desktopRestored.DesktopCardAutoLockSeconds == 23, "custom desktop lock time survives restart");
                desktopRestored.DesktopCardAutoLockSeconds = 0;
                desktopRestored.Normalize();
                Check(desktopRestored.DesktopCardAutoLockSeconds == AppSettings.MinimumDesktopCardAutoLockSeconds, "desktop lock time has a positive minimum");
                desktopRestored.DesktopCardAutoLockSeconds = int.MaxValue;
                desktopRestored.Normalize();
                Check(desktopRestored.DesktopCardAutoLockSeconds == AppSettings.MaximumDesktopCardAutoLockSeconds, "desktop lock time cannot overflow the timer");
                Check(desktopRestored.DesktopCardCoverOpacity == 0 && desktopRestored.DesktopCardLyricOpacity == 42 &&
                    desktopRestored.DesktopCardFont == "Georgia" && desktopRestored.DesktopCardTranslationFont == "Segoe UI" &&
                    desktopRestored.DesktopCardFontSize == 36 && desktopRestored.DesktopCardTranslationFontSize == 15 &&
                    desktopRestored.DesktopCardLyricColor == "#FFCCAA" && desktopRestored.DesktopCardTranslationColor == "#AABBFF",
                    "custom desktop settings survive restart independently");
                Check(desktopRestored.DesktopCardGradient && desktopRestored.ColorMode == "solid" &&
                    desktopRestored.DesktopCardGradientEndColor == "#FC5392" && desktopRestored.DesktopCardTranslationGradientEndColor == "#9C26B8",
                    "desktop gradient mode and endpoints survive restart independently");
                desktopRestored.DesktopCardColorMode = "unknown";
                desktopRestored.DesktopCardGradientEndColor = "invalid";
                desktopRestored.DesktopCardTranslationColor = "";
                desktopRestored.ColorMode = "gradient";
                desktopRestored.Normalize();
                Check(desktopRestored.DesktopCardGradient && desktopRestored.DesktopCardGradientEndColor == "" &&
                    desktopRestored.DesktopCardTranslationGradientEndColor == "", "invalid endpoints and endpoints without an origin are ignored");
                Check(!upgraded.UseCustomHotkey && upgraded.EffectiveHotkeyKey == 0x4D && upgraded.EffectiveHotkeyModifiers == 3, "older settings without custom fields retain Ctrl Alt M");
                Check(upgraded.LyricBrightness == 115 && upgraded.ActiveColor == "#DAD74E", "old settings brighten without replacing the selected lyric color");
                var brightColor = upgraded.Brightened(upgraded.Highlight);
                Check(brightColor.R > upgraded.Highlight.R && brightColor.G > upgraded.Highlight.G && brightColor.B > upgraded.Highlight.B && brightColor.A == upgraded.Highlight.A, "brightness raises all amber color channels");
                upgraded.LyricBrightness = 145;
                var pale = System.Drawing.ColorTranslator.FromHtml("#F8FCF8");
                var paleBright = upgraded.Brightened(pale);
                Check(paleBright.G == 255 && paleBright.R < 255 && paleBright.B < 255, "high brightness preserves a pale custom hue instead of flattening it to white");
                var blue = System.Drawing.ColorTranslator.FromHtml("#7CCEFF");
                Check(upgraded.Brightened(blue).ToArgb() == blue.ToArgb(), "a full-bright blue keeps its selected hue");
                upgraded.LyricBrightness = 100;
                Check(upgraded.Brightened(pale).ToArgb() == pale.ToArgb(), "100 percent renders exactly the selected color");
                upgraded.LyricBrightness = 999; upgraded.Normalize(); Check(upgraded.LyricBrightness == 160, "brightness maximum is bounded");
                upgraded.LyricBrightness = -1; upgraded.Normalize(); Check(upgraded.LyricBrightness == 30, "brightness minimum is bounded");
                string startupPath = Path.GetFullPath(Path.Combine(checkDirectory, "歌词工具", "MusicBar.exe"));
                Check(StartupRegistration.Command(startupPath) == "\"" + startupPath + "\" --autostart", "startup quotes paths with spaces and Chinese characters");
                foreach (string invalid in new[] { "", "MusicBar.exe", "C:\\bad\"path.exe" })
                {
                    bool rejected = false; try { StartupRegistration.Command(invalid); } catch (ArgumentException) { rejected = true; }
                    Check(rejected, "invalid startup path rejected");
                }
                Check(upgraded.ShowTranslation && upgraded.LongLineScroll && upgraded.Width == 410 && upgraded.FontSize == 19 && upgraded.HorizontalOffset == 410, "old portable settings enable new defaults without losing existing display choices");
                Check(upgraded.HideInstrumental && upgraded.InstrumentalHoldSeconds == 10, "older settings enable instrumental hiding with a conservative hold");
                upgraded.HideInstrumental = false; upgraded.InstrumentalHoldSeconds = 14; store.Save(upgraded);
                Check(!store.Load().HideInstrumental && store.Load().InstrumentalHoldSeconds == 14, "instrumental preference and long-note hold persist");
                upgraded.ShowTranslation = false; upgraded.LongLineScroll = false; store.Save(upgraded);
                var choices = store.Load();
                Check(!choices.ShowTranslation && !choices.LongLineScroll, "explicit translation and scrolling choices survive restart");
                var document = LrcParser.Parse("[00:01.00]第一行\n[00:03.50]第二行\n[00:05.00]\n[00:06.00]尾声");
                var creditsOnly = LrcParser.Parse("[00:00.00-1] 作词 : Test writer\n[00:00.00-1] 作曲 : Test composer");
                Check(!creditsOnly.HasTimedLyrics && string.IsNullOrWhiteSpace(creditsOnly.PlainText), "untimed platform production credits are not reported as missing lyric timestamps");
                var mixedCredits = LrcParser.Parse("[00:00.00-1] 作词 : Test writer\n[00:02]真实歌词\n[00:05]下一句");
                Check(mixedCredits.Lines.Count == 2 && mixedCredits.Lines[0].Text == "真实歌词" && !mixedCredits.PlainText.Contains("Test writer"), "credit cleanup preserves actual lyric text and time");
                Check(LrcParser.IsNonVocalCue("纯音乐，请欣赏") && LrcParser.IsNonVocalCue("此歌曲为没有填词的纯音乐，请欣赏。") && !LrcParser.IsNonVocalCue("我听着纯音乐想起你"), "instrumental platform placeholders are hidden without hiding real vocal sentences");
                var enhanced = LrcParser.Parse("[00:01]<00:01>你<00:02>好<00:04>\n[00:06]下一句");
                Check(enhanced.Lines[0].Text == "你好" && enhanced.Lines[0].Words.Count == 2 && enhanced.Lines[0].EndSeconds == 4, "enhanced LRC keeps real word times without painting timestamp tags");
                Check(Math.Abs(LrcParser.KaraokeProgress(enhanced.Lines[0], 1.5, 6) - .25) < .001, "native word timing overrides uniform line estimation");
                Check(Math.Abs(LrcParser.KaraokeProgress(enhanced.Lines[0], 3, 6) - .75) < .001, "second word has its own duration");
                Check(LrcParser.KaraokeProgress(enhanced.Lines[0], 4, 6) == 1 && LrcParser.KaraokeProgress(enhanced.Lines[0], 0, 6) == 0, "karaoke clamps before and after vocals");
                var plain = LrcParser.Parse("[00:01]你好\n[00:05]下一句");
                Check(Math.Abs(LrcParser.KaraokeProgress(plain.Lines[0], 3, 5) - .5) < .001, "plain LRC provides bounded sentence progress");
                string yrc = "[1000,3000](1000,1000,0)你(2000,2000,0)好";
                Check(LrcParser.ApplyWordTiming(plain, yrc, false) == 1 && Math.Abs(LrcParser.KaraokeProgress(plain.Lines[0], 1.5, 5) - .25) < .001, "NetEase YRC maps only identical lyric text and timing");
                var qrc = LrcParser.Parse("[00:01]你好");
                Check(LrcParser.ApplyWordTiming(qrc, "<QrcInfos><Lyric_1 LyricContent=\"[1000,3000]你(1000,1000)好(2000,2000)\" /></QrcInfos>", false) == 1, "QQ plaintext QRC uses the same word timing model");
                Check(LrcParser.ApplyWordTiming(qrc, "[1000,3000](1000,1000,0)错(2000,2000,0)词", false) == 0, "word timing from a different caption is rejected");
                string zeroDurationQrc = "[1000,3000]甲(1000,1000) (2000,0)乙(2000,2000)\n[5000,1000]丙(5000,1000)";
                var zeroDuration = LrcParser.ParseWordTiming(zeroDurationQrc);
                Check(zeroDuration.Lines.Count == 2 && zeroDuration.Lines[0].Text == "甲 乙" && zeroDuration.Lines[1].Text == "丙",
                    "a zero-duration QQ separator preserves its entire lyric line and the following line");
                Check(zeroDuration.Lines[0].Words.Count == 3 && zeroDuration.Lines[0].Words[1].StartSeconds == 2 && zeroDuration.Lines[0].Words[1].EndSeconds == 2,
                    "zero-duration words retain provider timestamps without inventing a duration");
                Check(zeroDuration.Lines[0].EndSeconds == 4 && zeroDuration.FindLine(3) == 0,
                    "a retained QQ sentence remains available during its supplied line interval");
                double previousZeroProgress = 0;
                foreach (double position in new[] { 1.0, 1.5, 2.0, 2.1, 3.0, 4.0 })
                {
                    double progress = LrcParser.KaraokeProgress(zeroDuration.Lines[0], position, 5);
                    Check(progress >= previousZeroProgress && progress <= 1, "zero-duration separators never reverse or overflow karaoke progress");
                    previousZeroProgress = progress;
                }
                var zeroDurationLrc = LrcParser.Parse("[00:01]甲 乙");
                Check(LrcParser.ApplyWordTiming(zeroDurationLrc, zeroDurationQrc, false) == 1 && zeroDurationLrc.Lines[0].Words.Count == 3,
                    "cached ordinary lyrics accept the same zero-duration native word map");
                var zeroDurationYrc = LrcParser.ParseWordTiming("[1000,3000](1000,1000,0)甲(2000,0,0) (2000,2000,0)乙");
                Check(zeroDurationYrc.Lines.Count == 1 && zeroDurationYrc.Lines[0].Text == "甲 乙",
                    "the shared native parser preserves zero-duration YRC text too");
                foreach (string malformed in new[] { "[1000,3000]甲(999,0)", "[1000,3000]甲(4400,0)",
                    "[1000,3000]甲(2000,500)乙(1500,0)", "[1000,3000]甲(1000,1000)unparsed", "[1000,0]甲(1000,0)" })
                    Check(!LrcParser.ParseWordTiming(malformed).HasTimedLyrics, "zero-duration support does not accept malformed or out-of-range native rows");
                qrc.Translation = "[00:01]<00:01>你<00:02>们<00:04>"; LrcParser.EnsureTranslation(qrc);
                Check(qrc.TranslationLines[0].Words.Count == 2 && Math.Abs(LrcParser.KaraokeProgress(qrc.TranslationLines[0], 3, 5) - .75) < .001, "translation has independent real word times");
                document.Source = "检查用本地歌词";
                document.Translation = "[00:01.012]第一句译文\n[00:03.512]第二句译文\n[00:06.012]末句译文";
                Check(document.FindLine(0) == -1 && document.FindLine(3.49) == 0 && document.FindLine(3.5) == 1, "lyric boundary lookup");
                Check(document.Lines[document.FindLine(5.2)].Text == "", "instrumental clears line");
                string trackKey = "QQMusic|测试歌曲|测试歌手";
                var bilingual = LrcParser.Parse("[01:26.376]Burn it all");
                bilingual.Translation = "[01:26.376]Burn it all\n[01:26.376]焚尽旧章";
                LrcParser.EnsureTranslation(bilingual);
                Check(LrcParser.GetTranslationForLine(bilingual, 0) == "焚尽旧章", "bilingual provider captions exclude the original");
                bilingual.TranslationLines[0].Text = "Burn it all / 焚尽旧章";
                LrcParser.EnsureTranslation(bilingual);
                Check(bilingual.TranslationLines[0].Text == "焚尽旧章", "old cached bilingual captions are cleaned locally");
                bilingual.Translation = "[01:26.376]Burn it all"; bilingual.TranslationLines.Clear();
                LrcParser.EnsureTranslation(bilingual);
                Check(!bilingual.HasTranslation, "an original-only caption is not a translation");
                bilingual.Translation = "[01:26.376]请唱出 Burn it all / 焚尽旧章";
                LrcParser.EnsureTranslation(bilingual);
                Check(LrcParser.GetTranslationForLine(bilingual, 0) == "请唱出 Burn it all / 焚尽旧章", "a phrase within a real translation is preserved");
                Check(store.SaveOverride(trackKey, document), "manual song binding saved");
                var loaded = store.LoadOverride(trackKey);
                Check(loaded != null && loaded.Lines.Count == 4 && loaded.Lines[1].Text == "第二行", "manual song binding restored");
                Check(store.LoadOverride("NetEase|其他歌|其他歌手") == null, "binding isolated by track and player");
                var settings = new AppSettings { ShowSongWhenMissing = false };
                using (var controller = new LyricController(settings, store))
                {
                    controller.Snapshot = new MusicSnapshot { Player = MusicPlayer.QQMusic, Title = "测试歌曲", Artist = "测试歌手", PositionSeconds = 2, DurationSeconds = 100, HasTimeline = true, IsPlaying = false };
                    controller.ApplyDocument(document);
                    Check(controller.Current == "第一行" && !controller.ManualMode, "paused player uses actual position");
                    settings.KaraokeEnabled = false; controller.SettingsChanged(false);
                    Check(controller.OriginalKaraokeProgress == 0 && Math.Abs(controller.OriginalLineProgress - .4) < .001, "character segments keep playback progress when karaoke coloring is disabled");
                    settings.KaraokeEnabled = true; controller.SettingsChanged(false);
                    Check(!controller.ShouldDisplay, "paused lyrics are retained internally and hidden with the default setting");
                    settings.HideWhenPaused = false;
                    Check(controller.ShouldDisplay, "users can keep the current lyric visible while paused");
                    settings.HideWhenPaused = true;
                    controller.Snapshot.IsPlaying = true;
                    Check(controller.ShouldDisplay, "resuming playback restores the retained lyric without another lookup");
                    controller.Snapshot.IsPlaying = false;
                    Check(!controller.IsSongInfo && controller.CurrentLineIndex == 0, "timed lyrics distinguished from song fallback");
                    Check(controller.CurrentTranslation == "第一句译文" && Math.Abs(controller.RemainingLineSeconds - 1.5) < 0.001, "same-line translation and actual line duration available for scrolling");
                    double pausedProgress = controller.OriginalKaraokeProgress;
                    Check(Math.Abs(pausedProgress - .4) < .001 && Math.Abs(controller.TranslationKaraokeProgress - .4) < .001, "both languages use the player's current sentence progress");
                    controller.UsePlayerClock();
                    Check(controller.OriginalKaraokeProgress == pausedProgress, "paused karaoke does not advance on repeated display updates");
                    controller.Snapshot.PositionSeconds = 2.8; controller.UsePlayerClock();
                    Check(controller.OriginalKaraokeProgress > pausedProgress && Math.Abs(controller.OriginalKaraokeProgress - .72) < .001, "seeking repositions karaoke within the same sentence");
                    controller.Snapshot.PositionSeconds = 2; controller.UsePlayerClock();
                    settings.OffsetSeconds = 2;
                    controller.SettingsChanged(false);
                    Check(controller.Current == "第二行", "positive display offset advances lyrics");
                    Check(controller.CurrentTranslation == "第二句译文", "translation follows the same calibrated player clock");
                    settings.ShowTranslation = false; controller.SettingsChanged(false);
                    Check(controller.CurrentTranslation == "" && controller.Current == "第二行" && controller.Next == "", "turning translation off clears only translated display state");
                    settings.OverlayEnabled = false; settings.DesktopCardEnabled = true; controller.SettingsChanged(false);
                    Check(!controller.ShouldDisplay && controller.CurrentTranslation == "第二句译文", "desktop-only translation follows the current line with taskbar lyrics disabled");
                    settings.DesktopCardTranslation = false; controller.SettingsChanged(false);
                    Check(controller.CurrentTranslation == "", "the desktop translation switch clears the translated line");
                    settings.DesktopCardEnabled = false; settings.DesktopCardTranslation = true; settings.OverlayEnabled = true;
                    settings.ShowTranslation = true; controller.SettingsChanged(false);
                    controller.SeekManual(3.2);
                    Check(controller.Current == "" && controller.CurrentTranslation == "", "instrumental blank clears both original and translation");
                    controller.UsePlayerClock();
                    settings.HideWhenPaused = true;
                    Check(!controller.ShouldDisplay, "pause hiding applied");
                    controller.SeekManual(1.6);
                    Check(controller.ManualMode && controller.Current == "第二行", "manual clock and offset");
                    controller.ToggleManual();
                    Check(controller.ManualPlaying && controller.ShouldDisplay, "manual playing controls visibility");
                    controller.ToggleManual();
                    Check(!controller.ManualPlaying, "manual pause");
                    controller.UsePlayerClock();
                    Check(!controller.ManualMode, "return to player clock");
                    settings.QQEnabled = false;
                    controller.SettingsChanged(false);
                    Check(!controller.Snapshot.HasTrack && controller.Document == null && controller.Current == "", "disabled plugin clears stale lyrics");
                    Check(!controller.IsSongInfo && controller.CurrentLineIndex == -1, "disabled state clears lyric role and index");
                    Check(controller.CurrentTranslation == "" && controller.RemainingLineSeconds == 0, "disabled player clears translation and animation clock");
                }
                using (var fallback = new LyricController(new AppSettings { HideInstrumental = false }, store))
                {
                    fallback.Snapshot = new MusicSnapshot { Player = MusicPlayer.QQMusic, Title = "没有歌词的歌", Artist = "歌手", HasTimeline = true, PositionSeconds = 10 };
                    fallback.SettingsChanged(false);
                    Check(fallback.IsSongInfo && fallback.CurrentLineIndex == -1, "song-only display explicitly marked");
                    fallback.ApplyDocument(LrcParser.Parse("[00:00]真实时间轴歌词\n[00:20]下一行"));
                    Check(!fallback.IsSongInfo && fallback.Current == "真实时间轴歌词", "successful lyrics replace song info");
                    fallback.Document.Translation = "[00:00.012]迟到的对应译文\n[00:20.012]下一句译文";
                    fallback.SettingsChanged(false);
                    Check(fallback.CurrentTranslation == "迟到的对应译文", "late translation replaces an already built empty mapping");
                }
                using (var instrumental = new LyricController(new AppSettings { TwoLines = true }, store))
                {
                    instrumental.Snapshot = new MusicSnapshot { Player = MusicPlayer.QQMusic, Title = "伴奏测试", HasTimeline = true, IsPlaying = true, InterpolateTimeline = false, DurationSeconds = 100 };
                    var rest = LrcParser.Parse("[00:01]作曲：测试\n[00:03]第一句\n[00:06]\n[00:09]第二句\n[00:13]（间奏）\n[00:16]长间隔前的歌词\n[00:46]再次开始演唱\n[00:54]尾声歌词");
                    rest.Translation = "[00:03]First\n[00:09]Second\n[00:16]Before the break\n[00:46]Singing again\n[00:54]Last line";
                    instrumental.ApplyDocument(rest);
                    Check(!instrumental.ShouldDisplay && instrumental.Current == "", "intro before the first lyric hides instead of showing the title");
                    instrumental.Snapshot.PositionSeconds = 2; instrumental.UsePlayerClock();
                    Check(!instrumental.ShouldDisplay && instrumental.Current == "" && instrumental.Next == "", "credits do not show upcoming vocals during intro");
                    instrumental.Snapshot.PositionSeconds = 4; instrumental.UsePlayerClock();
                    Check(instrumental.ShouldDisplay && instrumental.Current == "第一句" && instrumental.CurrentTranslation == "First", "vocals show both languages after intro");
                    instrumental.Snapshot.Title = "第一句"; instrumental.UsePlayerClock();
                    Check(instrumental.ShouldDisplay && instrumental.Current == "第一句", "a sung line identical to the song title remains visible");
                    instrumental.Snapshot.Title = "伴奏测试";
                    instrumental.Snapshot.PositionSeconds = 7; instrumental.UsePlayerClock();
                    Check(!instrumental.ShouldDisplay && instrumental.CurrentTranslation == "" && instrumental.Next == "", "explicit empty rest hides original, translation and second row");
                    instrumental.Snapshot.PositionSeconds = 14; instrumental.UsePlayerClock();
                    Check(!instrumental.ShouldDisplay && instrumental.Next == "", "bracketed interlude cue hides without displaying the next lyric");
                    instrumental.Snapshot.PositionSeconds = 25.99; instrumental.UsePlayerClock();
                    Check(instrumental.ShouldDisplay && instrumental.Current == "长间隔前的歌词", "conservative hold keeps the line until the selected deadline");
                    instrumental.Snapshot.PositionSeconds = 26; instrumental.UsePlayerClock();
                    Check(!instrumental.ShouldDisplay && instrumental.Current == "" && instrumental.CurrentTranslation == "" && instrumental.RemainingLineSeconds == 0, "unmarked long gap clears both languages at its display deadline");
                    instrumental.Settings.InstrumentalHoldSeconds = 15; instrumental.UsePlayerClock();
                    Check(instrumental.ShouldDisplay && instrumental.Current == "长间隔前的歌词", "long-note setting can extend a line that was hidden");
                    instrumental.Snapshot.PositionSeconds = 46; instrumental.UsePlayerClock();
                    Check(instrumental.ShouldDisplay && instrumental.Current == "再次开始演唱" && instrumental.CurrentTranslation == "Singing again", "next timestamp restores both languages without restarting playback");
                    instrumental.Snapshot.PositionSeconds = 80; instrumental.UsePlayerClock();
                    Check(!instrumental.ShouldDisplay, "long outro does not hold the final lyric until song end");
                    instrumental.Settings.HideInstrumental = false; instrumental.UsePlayerClock();
                    Check(instrumental.ShouldDisplay && instrumental.Current == "尾声歌词", "turning instrumental hiding off restores the original display policy");
                    Check(!LrcParser.IsNonVocalCue("Music is my life") && !LrcParser.IsNonVocalCue("这首歌的间奏很美"), "ordinary lyrics containing cue words remain vocals");
                }
                File.WriteAllText(Path.Combine(store.DataDirectory, "settings.json"), "invalid-json");
                var recovered = store.Load();
                Check(recovered.QQEnabled && recovered.NetEaseEnabled && !string.IsNullOrEmpty(store.LastError), "damaged settings recover visibly");
                Console.WriteLine("MusicBar state/settings checks passed: " + passed);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        private static void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException("Failed: " + name);
            passed++;
        }

        private static void DiagnosticsLogChecks()
        {
            string root = Path.Combine(Path.GetTempPath(), "MusicBarDiagnosticsChecks", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                DateTime logDate = new DateTime(2026, 11, 10, 23, 59, 58, DateTimeKind.Local);
                string dataDirectory = Path.Combine(root, "data");
                using (var log = new DiagnosticsLog(dataDirectory, () => logDate, 300, 512))
                {
                    var writers = new System.Threading.Tasks.Task[4];
                    for (int worker = 0; worker < writers.Length; worker++)
                    {
                        int workerId = worker;
                        writers[worker] = System.Threading.Tasks.Task.Run(() =>
                        {
                            for (int entry = 0; entry < 40; entry++)
                                log.Add("并发测试", "worker=" + workerId + " entry=" + entry + " detail=" + new string('x', 40));
                        });
                    }
                    System.Threading.Tasks.Task.WaitAll(writers);
                    log.Add("QQ歌词请求失败", "只记录简短元数据; authorization: Bearer PRIVATEVALUE");
                    Check(log.Flush(TimeSpan.FromSeconds(10)), "diagnostic logger flushes records asynchronously");
                    logDate = logDate.AddDays(1);
                    log.Add("重试", "次日事件");
                    Check(log.Flush(TimeSpan.FromSeconds(10)), "diagnostic logger handles a local date boundary");
                    Check(log.Stop(TimeSpan.FromSeconds(10)), "diagnostic logger shuts down after flushing pending records");
                    Check(log.DroppedCount == 0 && !log.HadWriteFailure, "diagnostic queue accepts concurrent records without logging failures");
                }

                string logs = Path.Combine(dataDirectory, "logs");
                string secondDay = Path.Combine(logs, "MusicBar-2026-11-11.log");
                string[] firstDayFiles = Directory.GetFiles(logs, "MusicBar-2026-11-10*.log");
                Check(firstDayFiles.Length > 1, "daily diagnostic files split into bounded-size segments");
                Check(File.Exists(secondDay), "diagnostic records are separated by local calendar day");
                int entries = 0;
                var content = new StringBuilder();
                foreach (string file in firstDayFiles)
                {
                    Check(new FileInfo(file).Length <= 300, "diagnostic segment respects the configured byte limit");
                    string text = File.ReadAllText(file, Encoding.UTF8);
                    content.Append(text);
                    entries += text.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries).Length;
                }
                Check(entries == 161, "concurrent diagnostic events and the failure event are all persisted");
                Check(content.ToString().Contains("authorization=[已隐藏]") && !content.ToString().Contains("PRIVATEVALUE"), "common credential fields are redacted before disk writes");
                Check(content.ToString().Contains("QQ歌词请求失败"), "diagnostic events retain a concise Chinese event summary");

                string blockedData = Path.Combine(root, "not-a-directory");
                File.WriteAllText(blockedData, "file blocks log directory creation");
                using (var failed = new DiagnosticsLog(blockedData, () => logDate, 300, 2))
                {
                    failed.Add("磁盘不可写时也不影响主程序", "记录失败不应抛异常");
                    Check(!failed.Flush(TimeSpan.FromSeconds(5)) && failed.HadWriteFailure, "unwritable log path is reported without throwing to the application");
                    failed.Stop(TimeSpan.FromSeconds(5));
                }
                DiagnosticsLog.Initialize(Path.Combine(root, "shared-data"));
                Check(DiagnosticsLog.Write("启动", "静态入口可用") && DiagnosticsLog.Shutdown(TimeSpan.FromSeconds(5)), "static initialize/write/shutdown facade persists entries with a bounded flush");
                Check(Directory.GetFiles(Path.Combine(root, "shared-data", "logs"), "MusicBar-????-??-??.log").Length == 1, "application logger uses the MusicBar daily filename under data/logs");
            }
            finally
            {
                string target = Path.GetFullPath(root);
                string allowed = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!target.StartsWith(allowed, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Invalid diagnostics test cleanup path.");
                if (Directory.Exists(target)) Directory.Delete(target, true);
            }
        }

        private sealed class DesktopArtworkFixture : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                string path = request.RequestUri.AbsolutePath;
                string body;
                if (path == "/api/song/detail/")
                    body = "{\"code\":200,\"songs\":[{\"id\":16,\"album\":{\"picUrl\":\"https://p1.music.126.net/wrong.jpg\"}}," +
                        "{\"id\":17,\"album\":{\"picUrl\":\"https://p1.music.126.net/right.jpg\"}}]}";
                else if (path.Contains("smartbox_new"))
                    body = "{\"code\":0,\"data\":{\"song\":{\"itemlist\":[{\"name\":\"夜の歌\",\"singer\":\"林\",\"mid\":\"TrackA\"}]}}}";
                else if (Uri.UnescapeDataString(request.RequestUri.Query).Contains("get_song_detail_yqq"))
                    body = "{\"code\":0,\"catalog\":{\"code\":0,\"data\":{\"track_info\":{\"mid\":\"TrackA\",\"title\":\"夜の歌\",\"interval\":200," +
                        "\"singer\":[{\"name\":\"林\"}],\"album\":{\"mid\":\"AlbumA\",\"title\":\"当夜\"}}}}}";
                else body = "{\"code\":0,\"request\":{\"code\":2001}}";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
            }
        }

        private static async Task DesktopArtworkCatalogChecks()
        {
            var track = new MusicSnapshot { Player = MusicPlayer.QQMusic, Title = "夜の歌", Artist = "林", Album = "当夜", DurationSeconds = 200 };
            using (var repository = new LyricRepository(Path.GetTempPath(), new DesktopArtworkFixture()))
            {
                string qq = await repository.FindDesktopArtworkUrlAsync(track, CancellationToken.None).ConfigureAwait(false);
                Check(qq.EndsWith("T002R300x300M000AlbumA.jpg", StringComparison.Ordinal), "QQ artwork uses the verified recording from the public catalog when search requires a login");
                track.DurationSeconds = 260;
                Check((await repository.FindDesktopArtworkUrlAsync(track, CancellationToken.None).ConfigureAwait(false)).Length == 0,
                    "QQ artwork ignores a recording with the wrong duration");
                track.Player = MusicPlayer.NetEase; track.PlatformTrackId = "17";
                string netease = await repository.FindDesktopArtworkUrlAsync(track, CancellationToken.None).ConfigureAwait(false);
                Check(netease == "https://p1.music.126.net/right.jpg", "NetEase artwork resolves only the active track ID");
                track.PlatformTrackId = "18";
                Check((await repository.FindDesktopArtworkUrlAsync(track, CancellationToken.None).ConfigureAwait(false)).Length == 0,
                    "NetEase artwork does not use an unrelated result");
            }
        }

        private static void KuGouProgressChecks()
        {
            foreach (string id in new[] { "kugou", "KuGou.exe", @"D:\KGMusic\KuGou.exe" })
                Check(MusicSessionReader.IdentifyPlayer(id) == MusicPlayer.KuGou, "KuGou media session: " + id);
            Check(MusicSessionReader.IdentifyPlayer("OtherKuGou.exe") == MusicPlayer.None &&
                MusicSessionReader.IdentifyPlayer("KuGouHelper") == MusicPlayer.None, "ignore unrelated helpers");
            DateTime start = new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc);
            const string hash = "abcdef1234567890abcdef1234567890";
            string ini = "[Other]\nLastPlayingSongPos=2\n[PlaybackState]\nLastPlayingTitleName=甲、乙 - 测试 - 原曲\n" +
                "LastPlayingSongHash=" + hash.ToUpperInvariant() + "\nLastPlayingSongPos=12500\n[Other]\nLastPlayingSongPos=9";
            KuGouProgress.Checkpoint sample;
            Encoding gbk = Encoding.GetEncoding(936);
            using (var input = new StreamReader(new MemoryStream(gbk.GetBytes(ini)), gbk, true))
                sample = KuGouProgress.Parse(input, start);
            var song = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "测试 - 原曲", Artist = "甲 / 乙",
                IsPlaying = true, TimestampUtc = start.AddSeconds(2) };
            Check(sample.Matches(song) && sample.SongHash == hash && sample.Milliseconds == 12500, "read GBK playback section and exact metadata");
            var lead = song.Copy(); lead.Artist = "甲";
            string caption = "甲、乙 - 测试 - 原曲 - 酷狗音乐 ";
            for (int i = 0; i < caption.Length; i++)
                Check(KuGouProgress.CaptionArtist(lead, caption.Substring(i) + caption.Substring(0, i)) == "甲、乙",
                    "recover both artists at caption rotation " + i);
            Check(KuGouProgress.CaptionArtist(lead, caption.Replace("甲、乙", "乙、甲")) == "" &&
                KuGouProgress.CaptionArtist(lead, caption.Replace("原曲", "现场")) == "" &&
                KuGouProgress.CaptionArtist(lead, "酷狗音乐") == "", "do not expand from unrelated, stale or placeholder titles");
            var blank = song.Copy(); blank.Artist = "";
            Check(KuGouProgress.CaptionArtist(blank, caption) == "甲、乙" &&
                KuGouProgress.CheckpointArtist(blank, sample, DateTime.MinValue) == "甲、乙",
                "missing KuGou artist can be recovered from the full window label or a fresh local title");
            Check(KuGouProgress.CheckpointArtist(blank, sample, start.AddSeconds(1)) == "" &&
                KuGouProgress.CheckpointArtist(lead, sample, DateTime.MinValue) == "",
                "a previous playback record cannot replace credits after a track change");
            blank.TimestampUtc = start.AddSeconds(40);
            Check(KuGouProgress.CheckpointArtist(blank, sample, DateTime.MinValue) == "", "ignore stale artist records");
            blank.Title = "原曲";
            Check(KuGouProgress.CaptionArtist(blank, caption) == "", "do not match just the trailing part of a longer title");
            blank.Title = "North Star";
            const string rotating = "Mira / Sol - North Star - 酷狗音乐 ";
            for (int i = 0; i < rotating.Length; i++)
                Check(KuGouProgress.CaptionArtist(blank, rotating.Substring(i) + rotating.Substring(0, i)) == "Mira / Sol",
                    "resolve missing artists throughout caption rotation " + i);
            blank.Title += " (Live)";
            Check(KuGouProgress.CaptionArtist(blank, rotating) == "" &&
                KuGouProgress.CaptionArtist(blank, rotating.Replace("Star", "Star (Live)")) == "Mira / Sol",
                "missing artist requires the full recording label");
            Check(KuGouProgress.SessionArtist("未知歌手") == "" && KuGouProgress.SessionArtist("Unknown Artist") == "" &&
                KuGouProgress.SessionArtist("Unknown") == "Unknown" && KuGouProgress.AlbumName("未知专辑", "《月光》") == "月光" &&
                KuGouProgress.AlbumName("", "《Unknown Album》") == "", "placeholder credits and albums cannot block recovery");
            Check(!sample.Matches(lead), "a partial artist alone is not sufficient for a duet checkpoint");
            lead.Artist = KuGouProgress.CaptionArtist(lead, caption);
            Check(sample.Matches(lead), "the verified window title resolves a duet checkpoint");
            Check(KuGouProgress.AlbumName("专辑", "《其他》") == "专辑" && KuGouProgress.AlbumName("", "《专辑》") == "专辑" &&
                KuGouProgress.AlbumName(null, "歌手") == "", "only a bracketed KuGou album is used as fallback");
            var other = song.Copy(); other.Artist = "乙";
            Check(!sample.Matches(other), "a different performer must not inherit the same title's position");
            other = song.Copy(); other.Title += " (Live)";
            Check(!sample.Matches(other), "preserve version labels");
            Check(KuGouProgress.Parse(new StringReader(ini.Replace("12500", "-1")), start) == null &&
                KuGouProgress.Parse(new StringReader(ini.Replace("12500", "86400001")), start) == null, "reject malformed playback positions");
            Check(KuGouProgress.Parse(new StringReader(ini.Replace(hash.ToUpperInvariant(), "invalid")), start).SongHash == "",
                "invalid identifiers cannot create offline bindings");
            using (var clock = new KuGouProgress())
            {
                Func<double, bool, MusicSnapshot> read = (seconds, playing) => {
                    var track = song.Copy(); track.TimestampUtc = start.AddSeconds(seconds); track.IsPlaying = playing;
                    clock.Apply(track, sample, DateTime.MinValue); return track;
                };
                var initial = read(2, true);
                Check(initial.HasTimeline && initial.EstimatedPosition && initial.PositionSeconds == 14.5 &&
                    initial.DurationSeconds == 0 && initial.KuGouSongHash == hash, "age a fresh checkpoint without manufacturing native duration");
                Check(initial.PositionAt(start.AddMinutes(10)) == 50.5, "limit extrapolation if the player stops reporting");
                Check(read(3, false).PositionSeconds == 15.5, "pause freezes estimated progress");
                for (int i = 4; i < 80; i++) read(i, false);
                Check(read(80, true).PositionSeconds == 15.5 && read(81, true).PositionSeconds == 16.5,
                    "a long pause cannot advance or expire a frozen clock");
                sample.WrittenUtc = start.AddSeconds(82);
                Check(read(82, true).PositionSeconds == 17.5, "an unrelated ini rewrite cannot rewind playback");
                sample.Milliseconds = 60000; sample.WrittenUtc = start.AddSeconds(83);
                Check(read(83, true).PositionSeconds == 60, "new checkpoint corrects a seek");
                var replay = song.Copy(); replay.TimestampUtc = start.AddSeconds(84);
                clock.Apply(replay, sample, replay.TimestampUtc.AddMilliseconds(-250));
                Check(replay.PositionSeconds == .25 && replay.KuGouSongHash == "", "loop resets the clock and ignores pre-loop checkpoint");
                song.Title = "新曲";
                var switched = read(85, true);
                Check(switched.HasTimeline && switched.PositionSeconds == 0 && switched.KuGouSongHash == "", "track change starts at zero without old identity");
                Check(read(86, true).PositionSeconds == 1, "fresh song advances while waiting for its first checkpoint");
                for (int i = 87; i < 124; i++) read(i, true);
                Check(!read(124, true).HasTimeline, "missing checkpoints stop prediction");
                clock.Reset();
                song.Title = "测试 - 原曲";
                Check(!read(125, true).HasTimeline, "stale checkpoint ignored on startup");
                sample.WrittenUtc = start.AddSeconds(127);
                Check(!read(126, true).HasTimeline && read(127, true).HasTimeline, "future checkpoint is usable only after its timestamp");
            }
        }

        private static void KuGouTransportChecks()
        {
            var live = new MusicSnapshot { Title = "星光 (Live)", Artist = "小林", Player = MusicPlayer.KuGou };
            Check(KuGouProgress.CaptionArtist(live, "星光 - 酷狗音乐 小林 - ") == "小林" &&
                KuGouProgress.CaptionArtist(live, "小林 - 星光 (Live) - 酷狗音乐") == "小林", "short and full KuGou live captions");
            Check(KuGouProgress.CaptionArtist(live, "星光 - 酷狗音乐 小林 - ", false) == "" &&
                KuGouProgress.CaptionArtist(live, "星光 (Live) - 酷狗音乐 小林 - ", false) == "小林",
                "a transport without a track link must include the full version in its rotating caption");
            Check(KuGouTransport.ClockMatchesSlider(80, 228, .35) && KuGouTransport.ClockMatchesSlider(0, 228, 0) &&
                KuGouTransport.ClockMatchesSlider(227, 228, 1), "KuGou clock and rounded slider agree across the recording");
            Check(!KuGouTransport.ClockMatchesSlider(80, 228, .6) && !KuGouTransport.ClockMatchesSlider(0, 0, 0) &&
                !KuGouTransport.ClockMatchesSlider(229, 228, 1) && !KuGouTransport.ClockMatchesSlider(0, 228, -1) &&
                !KuGouTransport.ClockMatchesSlider(0, 228, double.NaN), "reject stale or missing unlabelled playback clocks");
            Check(KuGouProgress.CaptionArtist(live, "小林 - 星光 (Remix) - 酷狗音乐") == "" &&
                KuGouProgress.CaptionArtist(live, "小李 - 星光 - 酷狗音乐") == "", "reject other versions and performers");
            Check(KuGouTransport.BarMatches(live, "星光 (Live) - 小林") &&
                !KuGouTransport.BarMatches(live, "星光 - 小林") && !KuGouTransport.BarMatches(live, "星光 (Live) - 小李"),
                "require the exact versioned song and artist on the playback bar");
            Check(KuGouTransport.BarArtist(live, "星光 (Live) - 小林、Mira", true) == "小林、Mira" &&
                !KuGouTransport.BarMatches(live, "星光 (Live) - 小林、Mira"), "only passive reads can complete leading credits");
            Check(KuGouTransport.BarArtist(live, "星光 - 小林、Mira", true) == "" &&
                KuGouTransport.BarArtist(live, "星光 (Live) - Mira、小林", true) == "" &&
                KuGouTransport.BarArtist(live, "星光 (Live) - 小林子、Mira", true) == "", "reject stale credits and partial artist names");
            Check(KuGouTransport.FavoriteFromButton("我喜欢", 1048576) == DesktopFavoriteState.NotFavorited &&
                KuGouTransport.FavoriteFromButton("设置喜欢程度", 1048580) == DesktopFavoriteState.Favorited,
                "logged-in KuGou heart before and after adding to favorites");
            Check(KuGouTransport.FavoriteFromButton("我喜欢", 1048592) == DesktopFavoriteState.Favorited &&
                KuGouTransport.FavoriteFromButton("取消喜欢", 0) == DesktopFavoriteState.Favorited, "checked or direct removal");
            Check(KuGouTransport.FavoriteFromButton("设置喜欢程度", 1) == DesktopFavoriteState.Unavailable &&
                KuGouTransport.FavoriteFromButton("我喜欢", 32768) == DesktopFavoriteState.Unavailable &&
                KuGouTransport.FavoriteFromButton("我喜欢的音乐", 0) == DesktopFavoriteState.Unavailable, "skip disabled and unrelated controls");
            var frame = new Rectangle(919, 316, 1060, 720);
            var shadow = Rectangle.Inflate(frame, 15, 15);
            Check(KuGouTransport.IsShadowFrame(frame, shadow, 0x08080000) &&
                !KuGouTransport.IsShadowFrame(frame, shadow, 0x80000) &&
                !KuGouTransport.IsShadowFrame(frame, new Rectangle(960, 480, 420, 443), 0x08080020),
                "only a layered nonactivating player frame is ignored");
            var menu = new Rectangle(-31919, -31407, 202, 63);
            var cancel = new Rectangle(-31902, -31372, 50, 13);
            var rating = new Rectangle(-31811, -31372, 85, 13);
            var remove = new Rectangle(-31891, -31398, 19, 19);
            Check(KuGouTransport.IsRemovalLayout(menu, remove, cancel, rating), "minimized favorite menu with labeled removal button");
            Check(!KuGouTransport.IsRemovalLayout(menu, remove, rating, cancel) &&
                !KuGouTransport.IsRemovalLayout(menu, remove, cancel, Rectangle.Empty) &&
                !KuGouTransport.IsRemovalLayout(menu, new Rectangle(-31818, -31394, 15, 14), cancel, rating),
                "never choose a rating or unknown menu button");
            double fraction;
            Check(KuGouTransport.TryFraction("25%", out fraction) && fraction == .25 &&
                KuGouTransport.TryFraction("0%", out fraction) && fraction == 0, "read KuGou progress including loop resets");
            foreach (string invalid in new[] { null, "", "-1%", "101%", "50", "NaN%", "abc%" })
                Check(!KuGouTransport.TryFraction(invalid, out fraction), "invalid slider ignored: " + invalid);
            Check(KuGouTransport.QueueDuration("星光", new[] { "星光 (Live)，时长:02:12", "星光，时长:02:48" }) == 168,
                "only accept the matching queue title and duration");
            Check(KuGouTransport.QueueDuration("星光", new[] { "星光，时长:02:48", "星光，时长:02:58" }) == 0,
                "reject conflicting queue recordings");
            Check(KuGouTransport.Clock("00:60") == 0 && KuGouTransport.Clock("1:02:03") == 3723 &&
                KuGouTransport.Clock("123:00:00") == 0, "clock limits and hour handling");
            Check(KuGouTransport.CanSeek(.25, 168, 60) && !KuGouTransport.CanSeek(.5, 168, 60) &&
                !KuGouTransport.CanSeek(double.NaN, 168, 0) && !KuGouTransport.CanSeek(.2, 0, 0) &&
                KuGouTransport.CanSeek(.75, 168, 0), "restrict preview seeks and disallow invalid positions");
            using (var clock = new KuGouProgress())
            {
                var start = new DateTime(2026, 1, 2, 1, 0, 0, DateTimeKind.Utc);
                Func<int, double, bool, MusicSnapshot> read = (ms, value, playing) => {
                    var song = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "星光", Artist = "小林",
                        KuGouFraction = value, DurationSeconds = 168, KuGouPreviewSeconds = 60,
                        IsPlaying = playing, TimestampUtc = start.AddMilliseconds(ms) };
                    var delayed = new KuGouProgress.Checkpoint { Name = "小林 - 星光", Milliseconds = ms, WrittenUtc = song.TimestampUtc };
                    clock.Apply(song, delayed, DateTime.MinValue);
                    return song;
                };
                var current = read(0, .25, true);
                Check(current.HasTimeline && current.EstimatedPosition && current.PositionSeconds == 42,
                    "first slider read takes precedence over stale checkpoint");
                Check(Math.Abs(current.LimitSeek(.9) * 168 - 59) < .000001 && current.LimitSeek(.1) == .1, "preview thumb respects the available interval");
                Check(read(500, .25, true).PositionSeconds == 42.5, "smooth progress within one percent");
                Check(read(800, .1, true).PositionSeconds == 16.8, "seek corrects on next read");
                var paused = read(1200, .1, false);
                Check(read(2400, .1, false).PositionSeconds == paused.PositionSeconds, "paused slider remains stationary");
                Check(read(2800, .35, true).PositionAt(start.AddSeconds(9)) == 60, "do not run beyond preview boundary");
                Check(read(3000, .36, true).PositionAt(start.AddSeconds(9)) == 60, "rounded slider value cannot overshoot the preview");
                Check(read(3100, 0, true).PositionSeconds == 0, "slider loop returns to zero");
            }
            using (var clock = new KuGouProgress())
            {
                var start = new DateTime(2026, 1, 2, 1, 0, 0, DateTimeKind.Utc);
                MusicSnapshot last = null;
                Func<int, double, int, bool, double> read = (ms, value, elapsed, playing) => {
                    var song = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "Sky", Artist = "Mira",
                        KuGouFraction = value, KuGouElapsedSeconds = elapsed, DurationSeconds = 300,
                        IsPlaying = playing, TimestampUtc = start.AddMilliseconds(ms) };
                    clock.Apply(song, null, DateTime.MinValue);
                    last = song;
                    return song.PositionSeconds;
                };
                Check(read(0, .25, 77, true) == 77, "a confirmed clock narrows the first three-second slider interval");
                var attached = last;
                read(300, -1, -1, true);
                var missing = last;
                Check(Math.Abs(read(600, .25, 77, true) - 77.6) < .001, "a missing bar sample does not rewind lyrics on recovery");
                Check(Math.Abs(attached.LyricPositionAt(missing.TimestampUtc) - missing.LyricPositionAt(missing.TimestampUtc)) < .001 &&
                    Math.Abs(missing.LyricPositionAt(last.TimestampUtc) - last.LyricPositionAt(last.TimestampUtc)) < .001,
                    "lyric movement remains continuous while the bar disappears and returns");
                Check(read(900, .26, 78, true) >= 78, "advance on clock and slider transition");
                Check(read(1200, .1, 78, true) == 30, "ignore a stale clock after a seek");
                double stopped = read(1500, .1, 31, false);
                Check(stopped == 31 && read(2700, .1, 31, false) == stopped, "use the new clock without drifting during pause");
                read(2900, -1, -1, false);
                Check(read(3200, .4, 122, false) == 122, "a seek during a bar dropout replaces the carried position");
            }
            KuGouLyricClockChecks();
        }

        private static void KuGouLyricClockChecks()
        {
            using (var clock = new KuGouProgress())
            {
                var start = new DateTime(2026, 1, 2, 1, 0, 0, DateTimeKind.Utc);
                Func<int, double, bool, MusicSnapshot> sample = (ms, position, playing) => {
                    var track = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "Sky", Artist = "Mira",
                        DurationSeconds = 273, KuGouFraction = Math.Floor(position * 100 / 273) / 100,
                        KuGouElapsedSeconds = (int)position, IsPlaying = playing, TimestampUtc = start.AddMilliseconds(ms) };
                    clock.Apply(track, null, DateTime.MinValue);
                    return track;
                };
                // Replay irregular whole-percent / whole-second observations.
                // Transport remains bounded; lyric frames cross a bucket edge
                // even if the following player read hasn't finished yet.
                var attached = sample(0, 198.8, true);
                var tick = sample(405, 199.2, true);
                Check(Math.Abs(attached.LyricPositionAt(tick.TimestampUtc) - tick.LyricPositionAt(tick.TimestampUtc)) < .001,
                    "attaching mid-song cannot skip nearly a second at the first clock tick");
                clock.Reset();
                var previous = sample(0, 199, true);
                int at = 0;
                double worstJump = 0, worstDrift = 0, shortest = 1, longest = 0;
                for (int i = 0; i < 50; i++)
                {
                    int gap = new[] { 330, 338, 355, 321, 366, 324 }[i % 6];
                    for (int frame = 16; frame <= gap; frame += 16)
                    {
                        DateTime t = start.AddMilliseconds(at + frame);
                        double step = previous.LyricPositionAt(t) - previous.LyricPositionAt(t.AddMilliseconds(-16));
                        shortest = Math.Min(shortest, step);
                        longest = Math.Max(longest, step);
                    }
                    at += gap;
                    double actual = 199 + at / 1000.0;
                    var current = sample(at, actual, true);
                    double shown = current.LyricPositionAt(current.TimestampUtc);
                    worstDrift = Math.Max(worstDrift, Math.Abs(shown - actual));
                    worstJump = Math.Max(worstJump, Math.Abs(shown - previous.LyricPositionAt(current.TimestampUtc)));
                    previous = current;
                }
                Check(worstJump < .001 && worstDrift < .20 && shortest > .012 && longest < .020,
                    "no lyric freezes or jumps on percentage edges, bounded drift: " + worstJump + "/" + worstDrift);
                var seek = sample(at + 350, 44, true);
                Check(seek.LyricPositionAt(seek.TimestampUtc) == 44, "a backwards seek snaps without easing");
                var paused = sample(at + 700, 44, false);
                Check(paused.LyricPositionAt(start.AddMinutes(5)) == paused.PositionSeconds, "pause freezes lyric clock");
                var stalled = sample(at + 1100, 44, true);
                Check(stalled.LyricPositionAt(start.AddMinutes(5)) <= 45.5, "a stalled player cannot advance indefinitely");
                var preview = sample(at + 1450, 59.6, true);
                preview.KuGouPreviewSeconds = 60;
                Check(preview.LyricPositionAt(start.AddMinutes(5)) == 60, "lyric grace period respects the preview limit");
                var loop = sample(at + 1800, 0, true);
                Check(loop.LyricPositionAt(loop.TimestampUtc) == 0, "a loop immediately returns to the first line");
            }
        }

        private sealed class InternationalFixture : HttpMessageHandler
        {
            internal string Title, Artist;
            internal string TimedText, Translation;
            internal object[] NetEaseSongs = new object[0];
            internal string NetEaseQuery;
            internal string DuplicateTimeline;
            internal bool SawQuery;
            internal Func<string, object[]> SearchResults;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                string path = request.RequestUri.AbsolutePath;
                string body;
                if (request.RequestUri.Host == "music.163.com" && path == "/api/song/lyric")
                    body = new JavaScriptSerializer().Serialize(new { code = 200, lrc = new { lyric = TimedText }, tlyric = new { lyric = Translation } });
                else if (request.RequestUri.Host == "music.163.com")
                {
                    bool matches = NetEaseQuery == null || Uri.UnescapeDataString(request.RequestUri.Query).StartsWith("?s=" + NetEaseQuery + "&", StringComparison.Ordinal);
                    body = new JavaScriptSerializer().Serialize(new { code = 200, result = new { songs = matches ? NetEaseSongs : new object[0] } });
                }
                else if (request.RequestUri.Host == "lrclib.net" && path == "/api/search")
                {
                    string query = Uri.UnescapeDataString(request.RequestUri.Query.Substring(3));
                    SawQuery |= query == Title;
                    var entries = new List<object> { new { id = 17, trackName = Title, artistName = Artist,
                        albumName = "Fixture", duration = 199, syncedLyrics = TimedText ?? "[00:03.00]First" } };
                    if (DuplicateTimeline != null) entries.Add(new { id = 18, trackName = Title, artistName = Artist,
                        albumName = "Fixture", duration = 242, syncedLyrics = DuplicateTimeline });
                    body = new JavaScriptSerializer().Serialize(SearchResults == null ? entries.ToArray() : SearchResults(query));
                }
                else if (request.RequestUri.Host == "lrclib.net" && path == "/api/get/17")
                    body = new JavaScriptSerializer().Serialize(new { id = 17, syncedLyrics = TimedText ?? "[00:01.00]" + Title + "\n[00:04.00]" + Artist });
                else throw new InvalidOperationException("Unexpected fixture endpoint.");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
            }
        }

        private static async Task KuGouLyricChecks()
        {
            string root = Path.Combine(Path.GetTempPath(), "MusicBar-KuGou-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new SettingsStore(root);
                var song = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "星光", Artist = "小林", EstimatedPosition = true,
                    HasTimeline = true, PositionSeconds = 2 };
                var fixture = new InternationalFixture { Title = song.Title, Artist = song.Artist };
                using (var repo = new LyricRepository(store.DataDirectory, fixture))
                {
                    var lyrics = await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false);
                    Check(lyrics != null && lyrics.HasTimedLyrics && lyrics.MatchedDurationSeconds == 199 && song.DurationSeconds == 0,
                        "unique match supplies a display duration only");
                    Check(repo.FindCached(song) == null, "do not bind by title and performer alone");
                    var identified = song.Copy(); identified.KuGouSongHash = new string('a', 32);
                    repo.BindKuGouCheckpoint(identified, lyrics);
                    var cached = repo.FindCached(identified);
                    Check(cached != null && cached.MatchedDurationSeconds == 199, "late checkpoint enables offline lookup without a second request");
                    var other = identified.Copy(); other.KuGouSongHash = new string('b', 32);
                    Check(repo.FindCached(other) == null && repo.FindCached(song) == null, "offline bindings are recording-specific");
                    using (var controller = new LyricController(new AppSettings { OnlineLyrics = false }, store, repo))
                    {
                        controller.ApplySnapshot(song, DateTime.UtcNow);
                        Check(controller.Document == null, "wait for a verified recording while offline");
                        controller.ApplySnapshot(identified, DateTime.UtcNow);
                        Check(controller.DisplayDuration == 199 && controller.Current == song.Title, "offline lyrics appear on the first verified checkpoint");
                        controller.ApplySnapshot(other, DateTime.UtcNow);
                        Check(controller.Document == null && controller.DisplayDuration == 0, "same title with changed recording clears stale lyrics");
                        controller.ApplySnapshot(identified, DateTime.UtcNow);
                        controller.Settings.KuGouEnabled = false;
                        controller.SettingsChanged(false);
                        controller.ApplySnapshot(identified, DateTime.UtcNow);
                        Check(!controller.Snapshot.HasTrack && controller.Document == null, "disabled plugin drops both current and in-flight media");
                    }
                }
                var duplicate = new InternationalFixture { Title = song.Title, Artist = song.Artist, DuplicateTimeline = "[00:05.00]First" };
                using (var repo = new LyricRepository(Path.Combine(root, "duplicate"), duplicate))
                {
                    song.KuGouSongHash = new string('c', 32);
                    Check(await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false) == null, "different timelines need manual choice");
                    duplicate.DuplicateTimeline = "[00:03.00]First";
                    var shared = await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false);
                    Check(shared != null && shared.Lines[0].Seconds == 3 && shared.MatchedDurationSeconds == 0 &&
                        repo.FindCached(song).MatchedDurationSeconds == 0, "identical timelines work online and offline without guessing a length");
                }
                await KuGouDeluxeChecks(root).ConfigureAwait(false);
                await KuGouEditionChecks(root).ConfigureAwait(false);
                await KuGouTranslationChecks(root).ConfigureAwait(false);
                await KuGouNativeLookupChecks(Path.Combine(root, "native")).ConfigureAwait(false);
                await KuGouLocalChecks(Path.Combine(root, "local")).ConfigureAwait(false);
                await KuGouCandidateChecks(Path.Combine(root, "candidates")).ConfigureAwait(false);
                await KuGouDisplayNameChecks(root).ConfigureAwait(false);
                await KuGouSpeedChecks(root).ConfigureAwait(false);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        private sealed class SlowProviderFixture : HttpMessageHandler
        {
            internal int Searches;
            internal readonly TaskCompletionSource<bool> Cancelled = new TaskCompletionSource<bool>();
            internal const string Text = "[00:03]First line\n[00:11]Second line\n[00:21]Third line\n[00:34]Fourth line\n[01:50]Fifth line\n[02:14]Last line";
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                if (request.RequestUri.Host == "music.163.com")
                {
                    try { await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false); }
                    finally { Cancelled.TrySetResult(true); }
                }
                if (request.RequestUri.Host != "lrclib.net" || request.RequestUri.AbsolutePath != "/api/search")
                    throw new InvalidOperationException("Unavailable provider");
                Interlocked.Increment(ref Searches);
                var rows = new[] {
                    new { id = 71, trackName = "Sky", artistName = "Mira feat. Sol", albumName = "Day", duration = 180.23, syncedLyrics = Text },
                    new { id = 72, trackName = "Sky", artistName = "Mira、Sol", albumName = "Day", duration = 180.25, syncedLyrics = Text }
                };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new JavaScriptSerializer().Serialize(rows)) };
            }
        }

        private static async Task KuGouSpeedChecks(string root)
        {
            var song = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "Sky", Artist = "Mira、Sol", Album = "Day", DurationSeconds = 180 };
            var slow = new SlowProviderFixture();
            using (var repo = new LyricRepository(Path.Combine(root, "parallel"), slow))
            {
                var lookup = repo.FindAsync(song, CancellationToken.None);
                Check(await Task.WhenAny(lookup, Task.Delay(2000)).ConfigureAwait(false) == lookup, "a slow source does not block another timed result");
                var doc = await lookup.ConfigureAwait(false);
                Check(doc != null && doc.HasTimedLyrics && slow.Searches == 1 && slow.Cancelled.Task.IsCompleted,
                    "verified first-page duplicates avoid another search and cancel the slow request");
                Check(repo.FindCached(song) != null && slow.Searches == 1, "first successful response is bound for replay");
            }
            Func<string, double, string, LyricSearchResult> row = (id, duration, lrc) => new LyricSearchResult {
                Player = MusicPlayer.LrcLib, Id = id, Title = song.Title, Artist = song.Artist, Album = song.Album,
                DurationSeconds = duration, SyncedLyrics = lrc };
            const string text = SlowProviderFixture.Text;
            var rows = new List<LyricSearchResult> { row("1", 180, text), row("2", 180.031, text) };
            Check(LyricRepository.CorroboratedKuGouTiming(song, rows) != null, "small duration rounding with identical timelines");
            rows.Add(row("3", 180, text.Replace("00:", "01:")));
            Check(LyricRepository.CorroboratedKuGouTiming(song, rows) == null, "a conflicting timeline blocks a fast match");
            rows[2] = row("3", 180.55, text);
            Check(LyricRepository.CorroboratedKuGouTiming(song, rows) == null, "do not combine different recording lengths");
            rows.RemoveAt(2);
            rows[1].Artist = "Mira";
            Check(LyricRepository.CorroboratedKuGouTiming(song, rows) == null, "a lead credit does not confirm a collaboration");
            var crossAlbum = new List<LyricSearchResult> {
                row("4", 180, text), row("5", 180.031, text) };
            crossAlbum[0].Album = "Take Me Hand";
            crossAlbum[1].Album = "Cherish";
            Check(LyricRepository.CorroboratedKuGouTiming(song, crossAlbum) != null,
                "matching timed copies can survive a provider album label change");
            crossAlbum[1].SyncedLyrics = text.Replace("00:", "01:");
            Check(LyricRepository.CorroboratedKuGouTiming(song, crossAlbum) == null,
                "cross album metadata cannot override conflicting timelines");
            var artistDrift = new List<LyricSearchResult> {
                new LyricSearchResult { Player = MusicPlayer.LrcLib, Id = "6", Title = "Take Me Hand",
                    Artist = "Daishi Dance feat. Cecile Corbel", Album = "Take Me Hand", DurationSeconds = 180, SyncedLyrics = text },
                new LyricSearchResult { Player = MusicPlayer.LrcLib, Id = "7", Title = "Take Me Hand",
                    Artist = "DAISHI DANCE、Cécile Corbel", Album = "Take Me Hand", DurationSeconds = 180.031, SyncedLyrics = text },
                new LyricSearchResult { Player = MusicPlayer.LrcLib, Id = "8", Title = "Take Me Hand",
                    Artist = "DAISHI DANCE、Cécile Corbel", Album = "Take Me Hand", DurationSeconds = 181, SyncedLyrics = text } };
            song.Title = "Take Me Hand";
            song.Artist = "Cécile Corbel、DAISHI DANCE";
            song.Album = "Cherish";
            Check(LyricRepository.CorroboratedKuGouTiming(song, artistDrift) != null,
                "artist accents and ordering do not hide a corroborated recording");
        }

        private static async Task KuGouDisplayNameChecks(string root)
        {
            var track = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "Night Sky（夜空）",
                Artist = "弦乐团、Mira", Album = "Night Sky", DurationSeconds = 210 };
            var candidate = new LyricSearchResult { Player = MusicPlayer.NetEase, Title = "Night Sky",
                Artist = "MIRA / 弦乐团", Album = "Night Sky", DurationSeconds = 210.055 };
            Check(LyricRepository.MatchesKuGouDisplayRecording(track, candidate), "translated song title with all credited artists");
            candidate.Title = "Night Sky 夜空";
            Check(LyricRepository.MatchesKuGouDisplayRecording(track, candidate), "same bilingual title without brackets");
            foreach (string wrong in new[] { "Night Sky (Instrumental)", "Night Sky (Remix)", "Night Sky 晴空", "Night" })
            {
                candidate.Title = wrong;
                Check(!LyricRepository.MatchesKuGouDisplayRecording(track, candidate), "wrong bilingual recording: " + wrong);
            }
            candidate.Title = "Night Sky";
            foreach (string wrong in new[] { "Night Sky (现场版)", "Night Sky (伴奏)", "Night Sky (Live) (夜空)", "Night Sky (夜空) (Remix)" })
            {
                var other = track.Copy(); other.Title = wrong;
                Check(!LyricRepository.MatchesKuGouDisplayRecording(other, candidate), "keep recording qualifiers: " + wrong);
            }
            var partial = track.Copy(); partial.Artist = "Mira";
            Check(!LyricRepository.MatchesKuGouDisplayRecording(partial, candidate), "all singers required");
            partial = track.Copy(); partial.Album = "Other";
            Check(!LyricRepository.MatchesKuGouDisplayRecording(partial, candidate), "album required");
            partial = track.Copy(); partial.DurationSeconds = 208;
            Check(!LyricRepository.MatchesKuGouDisplayRecording(partial, candidate), "recording length required");
            var artists = new[] { new { name = "Mira" }, new { name = "弦乐团" } };
            Func<int, string, object> row = (id, name) => new { id, name, duration = 210055, artists, album = new { name = track.Album } };
            string directory = Path.Combine(root, "display-name");
            foreach (bool ambiguous in new[] { true, false })
            {
                var fixture = new InternationalFixture { TimedText = "[00:04]Moonlight\n[00:12]Night sky", Translation = "[00:04]月光\n[00:12]夜空",
                    NetEaseQuery = candidate.Title, SearchResults = query => new object[0],
                    NetEaseSongs = new[] { row(18, candidate.Title), row(19, ambiguous ? candidate.Title : "Night Sky (Instrumental)") } };
                using (var repo = new LyricRepository(directory, fixture))
                {
                    var doc = await repo.FindAsync(track, CancellationToken.None).ConfigureAwait(false);
                    if (ambiguous) Check(doc == null && repo.FindCached(track) == null, "ambiguous aliases cannot bind by rank");
                    else Check(doc != null && doc.HasTranslation && doc.MatchedDurationSeconds == 210.055,
                        "retry original title and select the sole matching vocal recording");
                }
            }
            using (var repo = new LyricRepository(directory, new InternationalFixture()))
            {
                var cached = repo.FindCached(track);
                Check(cached != null && cached.HasTranslation && cached.Lines[1].Seconds == 12, "translated name binding survives restart");
            }
        }

        private static async Task KuGouTranslationChecks(string root)
        {
            KuGouNativeLyricChecks();
            string path = Path.Combine(root, "translated");
            var song = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "North Star", Artist = "Mira",
                Album = "Fixture", DurationSeconds = 199 };
            const string text = "[00:05]North wind\n[00:22]New dawn\n[00:41]Light above\n[01:15]Open sky\n[02:16]Long road\n[03:04]Almost home";
            var first = new InternationalFixture { Title = song.Title, Artist = song.Artist, TimedText = text };
            using (var repo = new LyricRepository(path, first))
            {
                var initial = await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false);
                Check(initial != null && !initial.HasTranslation && initial.HasTimedLyrics, "cache original foreign lyrics");
            }
            var translated = new InternationalFixture { TimedText = text, Translation = "[00:05]北风\n[00:22]黎明\n[00:41]星光\n[01:15]晴空\n[02:16]长路\n[03:04]归途",
                NetEaseSongs = new object[] { new { id = 51, name = song.Title, duration = 199500,
                    artists = new[] { new { name = song.Artist } }, album = new { name = song.Album } } } };
            using (var repo = new LyricRepository(path, translated, true))
            {
                var original = await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false);
                Check(original != null && original.Source == "LRCLIB · 缓存" && !original.HasTranslation &&
                    original.TranslationCompletion != null, "cached original appears before background enrichment");
                await original.TranslationCompletion.ConfigureAwait(false);
                Check(original.CompletedDocument != null && original.CompletedDocument.TranslationLines.Count == 6 &&
                    original.CompletedDocument.Lines[1].Text == "New dawn", "same recording publishes paired lyrics");
            }
            using (var repo = new LyricRepository(path, new InternationalFixture(), true))
            {
                var cached = repo.FindCached(song);
                Check(cached != null && cached.HasTranslation && cached.TranslationLines[1].Text == "黎明" &&
                    cached.TranslationCompletion == null, "offline lookup reuses bilingual lyrics without a request");
            }
            var candidate = new LyricSearchResult { Player = MusicPlayer.NetEase, Title = song.Title, Artist = song.Artist,
                Album = "Collection", DurationSeconds = 199.5, TitleAliases = new List<string> { "北极星" } };
            Check(!LyricRepository.KuGouTranslationCandidate(song, candidate), "reject unrelated albums");
            song.Album = "North Star"; song.Title = "North Star (北极星)";
            Check(LyricRepository.KuGouTranslationCandidate(song, candidate), "translated single on a compilation needs a published alias");
            candidate.TitleAliases.Clear();
            Check(!LyricRepository.KuGouTranslationCandidate(song, candidate), "reject a compilation without its alias");
            candidate.Album = song.Album; candidate.Artist = "Sol";
            Check(!LyricRepository.KuGouTranslationCandidate(song, candidate), "reject a different performer");
            candidate.Artist = song.Artist; candidate.DurationSeconds = 201;
            Check(!LyricRepository.KuGouTranslationCandidate(song, candidate), "reject a different recording length");
            candidate.DurationSeconds = 199; candidate.Title += " (Live)";
            Check(!LyricRepository.KuGouTranslationCandidate(song, candidate), "reject a live translation of the studio track");
            var refrain = LrcParser.Parse("[00:05]refrain\n[00:22]refrain\n[00:41]refrain\n[01:15]refrain\n[02:16]refrain");
            Check(!LyricRepository.KuGouTranslationTimings(refrain, refrain, 199) &&
                !LyricRepository.KuGouTranslationTimings(LrcParser.Parse(text), LrcParser.Parse(text.Replace("00:", "01:")), 199),
                "a single repeated phrase or shifted timeline cannot verify another provider's translation");
        }

        private static void KuGouNativeLyricChecks()
        {
            var language = new Dictionary<string, object>
            {
                { "version", 1 },
                { "content", new object[]
                    {
                        new Dictionary<string, object> { { "type", 0 }, { "lyricContent", new object[] { new[] { "Hello world" }, new[] { "Run away" } } } },
                        new Dictionary<string, object> { { "type", 1 }, { "lyricContent", new object[] { new[] { "你好世界" }, new[] { "别离开" } } } }
                    }
                }
            };
            string languageData = Convert.ToBase64String(Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(language)));
            string krc = "[language:" + languageData + "]\n" +
                "[0,1200]Hello(0,450) world(450,750)\n[1500,1000]Run(0,400) away(400,600)";
            var document = LyricRepository.ParseKuGouKrc(EncodeKuGouKrc(krc));
            Check(document.HasTimedLyrics && document.HasTranslation && document.Lines.Count == 2 &&
                document.TranslationLines[0].Text == "你好世界" && document.TranslationLines[1].Text == "别离开" &&
                document.Lines[0].Words.Count == 2 && document.Lines[1].Seconds == 1.5,
                "decode native KuGou word timing and aligned Chinese translations");

            // Real KRC prefixes precede the sung word. Preserve punctuation,
            // spaces and millisecond precision, even when rows arrive unsorted.
            var rows = new object[] { new { content = new[] { "天", "亮了" } }, new object[0], new[] { "心跳" } };
            string payload = new JavaScriptSerializer().Serialize(new { content = new[] { new { type = 1, lyricContent = rows } } });
            var native = LyricRepository.ParseKuGouKrc(EncodeKuGouKrc("[language:" +
                Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)) + "]\n" +
                "[12003,3000]<0,1992,0>Morning <1992,328,0>is <2320,680,1>here!\n" +
                "[0,800]<0,800,0>Intro\n[1012,900]<0,333,0>心<333,567,0>臓 (beat)"));
            Check(native.Lines[1].Text == "心臓 (beat)" && native.Lines[2].Text == "Morning is here!" &&
                native.Lines[2].Words.Count == 3 && native.Lines[2].Words[1].StartIndex == 8 &&
                Math.Abs(native.Lines[2].Words[1].StartSeconds - 13.995) < .00001 &&
                Math.Abs(native.Lines[2].Words[1].EndSeconds - 14.323) < .00001 && !native.PlainText.Contains("<"),
                "KRC prefix markers move to word timing with the correct line-relative offsets");
            Check(native.TranslationLines[0].Text == "" && native.TranslationLines[1].Text == "心跳" &&
                native.TranslationLines[2].Text == "天亮了", "translation fragments and empty rows follow the original row order");
            string withCredit = "[0,0]Lyrics: A\n[1500,900]Run away\n[0,1200]Hello world";
            var fullSlots = LyricRepository.ParseKuGouKrc(EncodeKuGouKrc(
                "[language:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)) + "]\n" + withCredit));
            Check(fullSlots.Lines.Count == 2 && LrcParser.GetTranslationForLine(fullSlots, 0) == "心跳" &&
                LrcParser.GetTranslationForLine(fullSlots, 1) == "", "a skipped credit still consumes its translation slot before sorting");
            var shortSlots = LyricRepository.ParseKuGouKrc(EncodeKuGouKrc("[language:" + languageData + "]\n" + withCredit));
            Check(LrcParser.GetTranslationForLine(shortSlots, 0) == "别离开" &&
                LrcParser.GetTranslationForLine(shortSlots, 1) == "你好世界", "compact translation tables omit zero-length rows");
            var mismatch = LyricRepository.ParseKuGouKrc(EncodeKuGouKrc("[language:" + languageData + "]\n" +
                withCredit + "\n[2800,800]Late"));
            Check(!mismatch.HasTranslation && mismatch.Lines.Count == 3, "keep originals instead of guessing unmatched slots");
            var damaged = LrcParser.Parse("[00:02]&lt;0,300,0&gt;Hello <999999999999,22,0>there <3\n[00:05]<0,150,0>  É<150,250,1>té");
            Check(damaged.Lines[0].Text == "Hello there <3" && damaged.Lines[0].Words.Count == 0 &&
                damaged.Lines[1].Text == "Été" && damaged.Lines[1].Words[1].StartIndex == 1,
                "invalid timing falls back to readable text without stripping ordinary angle brackets");

            var track = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "Normal No More (Explicit)",
                Artist = "TYSM", DurationSeconds = 199 };
            var candidate = new Dictionary<string, object>
            {
                { "id", "12345" }, { "accesskey", "sample" }, { "song", "Normal No More" },
                { "singer", "TYSM" }, { "duration", 199000 }
            };
            Check(LyricRepository.KuGouLyricCandidateMatches(track, candidate),
                "match KuGou native lyrics when only the Explicit label differs");
            candidate["duration"] = 204000;
            Check(!LyricRepository.KuGouLyricCandidateMatches(track, candidate),
                "reject KuGou lyrics with a different recording duration");
            track.Title = "Night Sky (夜空)(Remix)";
            candidate["duration"] = 199000;
            candidate["song"] = "Night Sky (Remix)";
            Check(LyricRepository.KuGouLyricCandidateMatches(track, candidate), "a translated title may precede Remix");
            foreach (string wrong in new[] { "Night Sky", "Night Sky (Live)", "Night Sky (星空)(Remix)" })
            {
                candidate["song"] = wrong;
                Check(!LyricRepository.KuGouLyricCandidateMatches(track, candidate), "keep the version and reject conflicting titles: " + wrong);
            }
        }

        private static async Task KuGouLocalChecks(string root)
        {
            string folder = Path.Combine(root, "歌词");
            Directory.CreateDirectory(folder);
            string ini = Path.Combine(root, "KuGou.ini");
            File.WriteAllText(ini, "[Other]\nLyricPath=bad\n[LyricConfigSection]\nLyricPath=" + folder + "\\\n", Encoding.Unicode);
            var track = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "Night Sky (夜空)(Remix)",
                Artist = "Mira(米拉) / Sol", Album = "Night Sky (Remix)", DurationSeconds = 214, PositionSeconds = 28.5,
                InterpolateTimeline = false, HasTimeline = true, KuGouSongHash = new string('f', 32) };
            string name = "Mira（米拉）、Sol - " + track.Title;
            string file = Path.Combine(folder, name + "-" + new string('a', 32) + "-123456-00000000.krc");
            var reader = new KuGouLyricsReader(ini);
            DateTime now = DateTime.UtcNow;
            string language = Convert.ToBase64String(Encoding.UTF8.GetBytes(
                "{\"content\":[{\"type\":1,\"lyricContent\":[[],[\"点点星光\"],[\"照亮夜空\"]]}]}"));
            string text = "[ti:Night Sky (Remix)]\n[total:214200]\n[language:" + language +
                "]\n[0,0]Lyrics: Mira\n[25013,3253]<0,3253,0>Starlight\n[28266,2200]<0,2200,0>In the night";
            byte[] bytes = Convert.FromBase64String(EncodeKuGouKrc(text));
            var fixture = new KuGouNativeFixture("");
            var store = new SettingsStore(root);
            using (var repo = new LyricRepository(store.DataDirectory, fixture, true))
            using (var controller = new LyricController(new AppSettings { OnlineLyrics = false, ShowTranslation = true }, store, repo))
            {
                controller.ApplySnapshot(track, now);
                File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
                Check(reader.Read(track, now) == null && controller.Document == null, "a partial local KRC cannot block other sources");
                File.WriteAllBytes(file, bytes);
                var later = track.Copy();
                later.KuGouLyrics = reader.Read(later, now.AddSeconds(1));
                controller.ApplySnapshot(later, now.AddSeconds(1));
                Check(controller.Current == "In the night" && controller.CurrentTranslation == "照亮夜空" &&
                    controller.Document.Lines[1].Words.Count == 1, "late local bilingual file updates the offline overlay");
                Check(reader.Read(later, now.AddSeconds(20)) == later.KuGouLyrics, "unchanged KRC does not reload on polling");
                var online = await repo.FindAsync(later, CancellationToken.None).ConfigureAwait(false);
                Check(online == later.KuGouLyrics && fixture.Searches == 0 && fixture.Downloads == 0, "bilingual KRC needs no network");
                var manual = LrcParser.Parse("[00:27.00]Personal lyrics");
                controller.ApplyDocument(manual);
                var updated = later.Copy();
                updated.KuGouLyrics = LyricRepository.ParseLocalKuGouKrc(bytes, updated);
                controller.ApplySnapshot(updated, now.AddSeconds(21));
                Check(controller.Document == manual && controller.Current == "Personal lyrics", "a player cache refresh preserves manual lyrics");
            }
            var wrong = track.Copy(); wrong.Title = "Night Sky (夜空)";
            Check(reader.Read(wrong, now) == null, "never reuse the local remix for a studio recording");
            wrong = track.Copy(); wrong.Artist = "Mira(米拉)";
            Check(reader.Read(wrong, now) == null, "the full artist list is required");
            wrong = track.Copy(); wrong.DurationSeconds = 195;
            Check(reader.Read(wrong, now) == null, "a conflicting KRC total rejects the file");
            File.WriteAllBytes(Path.Combine(folder, name + "-" + new string('b', 32) + "-123457-00000000.krc"), bytes);
            Check(reader.Read(track, now) == null, "ambiguous local recordings do not bind by directory order");
            track.KuGouSongHash = new string('a', 32);
            Check(reader.Read(track, now) != null, "a late exact recording hash resolves local ambiguity");
            File.WriteAllBytes(file, new byte[] { 107, 114, 99, 49, 0, 0, 0, 0, 0, 0 });
            Check(reader.Read(track, now.AddSeconds(30)) == null, "bad KRC data cannot break the player clock");
            File.WriteAllText(ini, "[LyricConfigSection]\nLyricPath=\\\\example.invalid\\music", Encoding.Unicode);
            reader.Reset();
            Check(reader.Read(track, now) == null, "player configuration cannot redirect lyric reads to a share");
        }

        private static string EncodeKuGouKrc(string text)
        {
            byte[] key = { 0x40, 0x47, 0x61, 0x77, 0x5e, 0x32, 0x74, 0x47, 0x51, 0x36, 0x31, 0x2d, 0xce, 0xd2, 0x6e, 0x69 };
            byte[] compressed;
            using (var output = new MemoryStream())
            {
                using (var compressor = new DeflateStream(output, CompressionMode.Compress, true))
                {
                    byte[] input = Encoding.UTF8.GetBytes(text);
                    compressor.Write(input, 0, input.Length);
                }
                compressed = output.ToArray();
            }
            byte[] encrypted = new byte[compressed.Length + 4];
            encrypted[0] = (byte)'k'; encrypted[1] = (byte)'r'; encrypted[2] = (byte)'c'; encrypted[3] = (byte)'1';
            for (int i = 0; i < compressed.Length; i++) encrypted[i + 4] = (byte)(compressed[i] ^ key[i % key.Length]);
            return Convert.ToBase64String(encrypted);
        }

        private sealed class KuGouCandidateFixture : HttpMessageHandler
        {
            internal int Searches, Downloads, EmptyResponses;
            internal bool Ranked, EmptyOnly;
            internal readonly TaskCompletionSource<bool> Continue = new TaskCompletionSource<bool>();
            private static HttpResponseMessage Json(object value)
            {
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new StringContent(new JavaScriptSerializer().Serialize(value), Encoding.UTF8, "application/json") };
            }
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                var uri = request.RequestUri;
                if (uri.Host == "music.163.com")
                {
                    if (uri.AbsolutePath != "/api/song/lyric")
                        return Json(new { code = 200, result = new { songs = new[] { new { id = 71, name = "Sky", duration = 199000,
                            artists = new[] { new { name = "Mira" } }, album = new { name = "Day" } } } } });
                    Interlocked.Increment(ref EmptyResponses);
                    return Json(new { code = 200, lrc = new { lyric = "[00:00]纯音乐，请欣赏\n[00:01]\n[00:02]作曲：Mira" } });
                }
                if (uri.Host == "lrclib.net") return Json(new object[0]);
                if (uri.Host != "lyrics.kugou.com") return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                if (uri.AbsolutePath == "/search")
                {
                    Interlocked.Increment(ref Searches);
                    var candidates = Enumerable.Range(1, 7).Select(i => new { id = i, accesskey = "sample", song = "Sky",
                        singer = i == 1 ? "Other" : "Mira", duration = 199000, content_format = i == 1 || Ranked && i == 7 ? 2 : 1,
                        score = 100 - i }).ToArray();
                    return Json(new { status = 200, candidates });
                }
                Interlocked.Increment(ref Downloads);
                if (EmptyOnly) return Json(new { content = EncodeKuGouKrc("[0,1000]Sky - Mira\n[1000,500]Composed by：Mira\n[2000,2000]暂无歌词") });
                bool paired = uri.Query.Contains(Ranked ? "id=7&" : "id=3&");
                if (paired && !Ranked) await Continue.Task.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                string language = Convert.ToBase64String(Encoding.UTF8.GetBytes(
                    "{\"content\":[{\"type\":1,\"lyricContent\":[\"北风\",\"黎明\"]}]}"));
                string text = (paired ? "[language:" + language + "]\n" : "") + "[1000,1500]North wind\n[4000,1500]New dawn";
                return Json(new { status = 200, content = EncodeKuGouKrc(text) });
            }
        }

        private static async Task KuGouCandidateChecks(string root)
        {
            var song = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "Sky", Artist = "Mira", Album = "Day", DurationSeconds = 199 };
            var ranked = new KuGouCandidateFixture { Ranked = true };
            using (var repo = new LyricRepository(Path.Combine(root, "rank"), ranked, true))
            {
                var doc = await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false);
                Check(ranked.EmptyResponses == 1 && doc != null && doc.HasTranslation && doc.Source.Contains("酷狗"),
                    "a timestamped instrumental notice cannot cancel native lyrics");
                Check(ranked.Downloads == 1 && ranked.Searches == 1 && repo.FindCached(song).HasTranslation,
                    "check identity and prefer a paired format beyond the first four rows before downloading");
            }
            var slow = new KuGouCandidateFixture();
            using (var repo = new LyricRepository(Path.Combine(root, "delayed"), slow, true))
            {
                var lookup = repo.FindAsync(song, CancellationToken.None);
                try
                {
                    Check(await Task.WhenAny(lookup, Task.Delay(1500)).ConfigureAwait(false) == lookup,
                        "the original is available while the next candidate is still pending");
                    var first = await lookup.ConfigureAwait(false);
                    Check(first != null && !first.HasTranslation && first.TranslationCompletion != null &&
                        !first.TranslationCompletion.IsCompleted && repo.FindCached(song).Lines[0].Text == "North wind",
                        "the usable original is cached before the background upgrade");
                    slow.Continue.TrySetResult(true);
                    await first.TranslationCompletion.ConfigureAwait(false);
                    Check(first.CompletedDocument != null && first.CompletedDocument.HasTranslation && repo.FindCached(song).HasTranslation &&
                        slow.Searches == 1 && slow.Downloads == 2, "upgrade with unused candidates without repeating the search or the first download");
                }
                finally { slow.Continue.TrySetResult(true); }
            }
            var empty = new KuGouCandidateFixture { EmptyOnly = true };
            using (var repo = new LyricRepository(Path.Combine(root, "empty"), empty, true))
            {
                var missing = await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false);
                Check(missing == null && repo.FindCached(song) == null && empty.Downloads == 4,
                    "headings, credits and placeholders alone cannot bind a song or prevent a later retry");
            }
        }

        private sealed class KuGouNativeFixture : HttpMessageHandler
        {
            private readonly string content;
            internal int Searches, Downloads;
            internal string SearchQuery;
            internal KuGouNativeFixture(string encodedContent) { content = encodedContent; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                if (request.RequestUri.Host == "lyrics.kugou.com" && request.RequestUri.AbsolutePath == "/search")
                {
                    Interlocked.Increment(ref Searches);
                    SearchQuery = request.RequestUri.Query;
                    string body = "{\"status\":200,\"candidates\":[{\"id\":\"12345\",\"accesskey\":\"sample\",\"song\":\"Normal No More\",\"singer\":\"TYSM\",\"duration\":199000}]}";
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
                }
                if (request.RequestUri.Host == "lyrics.kugou.com" && request.RequestUri.AbsolutePath == "/download")
                {
                    Interlocked.Increment(ref Downloads);
                    string body = new JavaScriptSerializer().Serialize(new { status = 200, content });
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
        }

        private static async Task KuGouNativeLookupChecks(string root)
        {
            string language = Convert.ToBase64String(Encoding.UTF8.GetBytes(
                "{\"version\":1,\"content\":[{\"type\":1,\"lyricContent\":[\"你好世界\",\"别离开\"]}]}" ));
            string krc = "[language:" + language + "]\n[0,1200]Hello(0,450) world(450,750)\n[1500,1000]Run(0,400) away(400,600)";
            var fixture = new KuGouNativeFixture(EncodeKuGouKrc(krc));
            var song = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "Normal No More (Explicit)",
                Artist = "TYSM", Album = "Day", DurationSeconds = 199, KuGouSongHash = new string('f', 32) };
            var local = song.Copy();
            local.KuGouLyrics = LyricRepository.ParseKuGouKrc(EncodeKuGouKrc(krc.Substring(krc.IndexOf('\n') + 1)));
            var supplement = new KuGouNativeFixture(EncodeKuGouKrc(krc));
            using (var repo = new LyricRepository(root + "-supplement", supplement, true))
            {
                var first = await repo.FindAsync(local, CancellationToken.None).ConfigureAwait(false);
                Check(!first.HasTranslation && first.TranslationCompletion != null && local.KuGouLyrics.TranslationCompletion == null,
                    "a monolingual player file displays immediately while the lookup owns its translation task");
                await first.TranslationCompletion.ConfigureAwait(false);
                Check(first.CompletedDocument != null && first.CompletedDocument.HasTranslation &&
                    repo.FindCached(local).HasTranslation && supplement.Searches == 1, "a verified translation supplements a local original offline");
                var different = local.Copy();
                different.KuGouLyrics = LrcParser.Parse("[00:00]Other words\n[00:01.50]Other recording");
                Check(repo.FindCached(different) == different.KuGouLyrics, "cached translations cannot replace conflicting native words");
            }
            using (var repo = new LyricRepository(root, fixture))
            {
                var document = await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false);
                Check(document != null && document.HasTranslation && document.TranslationLines[0].Text == "你好世界" &&
                    document.Source.Contains("原生歌词") && fixture.Searches == 1 && fixture.Downloads == 1,
                    "KuGou playback reads its paired native translation before other catalogs");
                Check(!fixture.SearchQuery.Contains(song.KuGouSongHash), "local recording IDs stay out of online lyric queries");
                Check(Uri.UnescapeDataString(fixture.SearchQuery).Contains("keyword=" + song.Artist + " - Normal No More&"),
                    "native search uses the artist and title in KuGou's filename format");
                var cached = repo.FindCached(song);
                Check(cached != null && cached.HasTranslation && cached.TranslationLines[1].Text == "别离开",
                    "KuGou native translations persist as a recording-specific local cache");
            }
            string cachePath = Directory.GetFiles(Path.Combine(root, "lyric-cache-v1"), "*.xml").Single();
            var cache = new XmlDocument { XmlResolver = null };
            cache.Load(cachePath);
            cache.SelectSingleNode("/lyrics/lrc").InnerText =
                "[00:00.00]<0,450,0>Hello <450,750,0>world\n[00:01.50]<0,400,0>Run <400,600,0>away";
            cache.SelectSingleNode("/lyrics/wordTiming").InnerText = "";
            cache.Save(cachePath);
            using (var repo = new LyricRepository(root, new InternationalFixture()))
            {
                var cached = repo.FindCached(song);
                Check(cached.Lines[1].Text == "Run away" && cached.Lines[1].Words.Count == 2 &&
                    Math.Abs(cached.Lines[1].Words[1].StartSeconds - 1.9) < .00001 &&
                    !cached.PlainText.Contains("<") && LrcParser.GetTranslationForLine(cached, 1) == "别离开",
                    "legacy tagged KuGou cache is readable offline without clearing, fetching or losing translation");
            }
            cache.SelectSingleNode("/lyrics/translation").InnerText = "";
            cache.Save(cachePath);
            var upgrade = new KuGouNativeFixture(EncodeKuGouKrc(krc));
            using (var repo = new LyricRepository(root, upgrade, true))
            {
                var cached = await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false);
                Check(!cached.HasTranslation && cached.TranslationCompletion != null, "short native cache starts a background translation check");
                await cached.TranslationCompletion.ConfigureAwait(false);
                Check(cached.CompletedDocument != null && cached.CompletedDocument.HasTranslation && repo.FindCached(song).HasTranslation &&
                    upgrade.Searches == 1 && upgrade.Downloads == 1, "one native lookup upgrades the old monolingual cache for offline use");
            }
        }

        private static async Task KuGouDeluxeChecks(string root)
        {
            var song = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "North Star", Artist = "Mira",
                Album = "Sky (Deluxe Version)", DurationSeconds = 228, HasTimeline = true, PositionSeconds = 2 };
            const string timeline = "[00:01.00]First\n[00:04.00]Second";
            Func<int, string, string, string, double, string, object> entry = (id, title, artist, album, seconds, lyrics) =>
                new { id, trackName = title, artistName = artist, albumName = album, duration = seconds, syncedLyrics = lyrics };
            object match = entry(18, song.Title, song.Artist, "Sky", 228.4, timeline);
            object other = entry(19, song.Title, song.Artist, "Sky", 228, "[00:03.00]Other");
            object exact = entry(17, song.Title, song.Artist, song.Album, 228, timeline);
            var fixture = new InternationalFixture { Title = song.Title, Artist = song.Artist,
                SearchResults = q => q == song.Title + " " + song.Artist ? new[] { match } : new object[0] };
            var store = new SettingsStore(Path.Combine(root, "deluxe"));
            using (var repo = new LyricRepository(store.DataDirectory, fixture))
            {
                var doc = await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false);
                Check(fixture.SawQuery && doc != null && doc.Lines.Count == 2 && doc.MatchedDurationSeconds == 228.4,
                    "KuGou finds the unique timed base album by title and artist while keeping the recording duration");
            }
            using (var repo = new LyricRepository(store.DataDirectory, new InternationalFixture()))
            using (var controller = new LyricController(new AppSettings { OnlineLyrics = false, ShowSongWhenMissing = true }, store, repo))
            {
                controller.ApplySnapshot(song, DateTime.UtcNow);
                Check(!controller.IsSongInfo && controller.Current == "First" && controller.DisplayDuration == 228,
                    "offline restart displays a lyric instead of song info and keeps the player clock");
                var later = song.Copy(); later.PositionSeconds = 5;
                controller.ApplySnapshot(later, DateTime.UtcNow);
                Check(controller.Current == "Second", "KuGou taskbar advances to the next cached lyric");
                later.DurationSeconds = 233;
                Check(repo.FindCached(later) == null, "do not reuse a binding for a changed duration");
            }
            var cases = new InternationalFixture { Title = song.Title, Artist = song.Artist };
            using (var repo = new LyricRepository(Path.Combine(root, "edition"), cases))
            {
                cases.SearchResults = q => q == song.Title ? new[] { match } : new[] { other };
                Check(await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false) == null,
                    "ambiguous recordings across two search pages stay unbound");
                cases.SearchResults = q => new[] { exact, entry(20, song.Title, song.Artist, song.Album, 228, timeline), match };
                Check(await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false) == null,
                    "a standard album cannot override ambiguous deluxe recordings");
                cases.SearchResults = q => new[] {
                    entry(21, "North Star (Live)", song.Artist, "Sky", 228, timeline),
                    entry(22, song.Title, "Mira / Guest", "Sky", 228, timeline),
                    entry(23, song.Title, song.Artist, "Sky (Remix)", 228, timeline),
                    entry(24, song.Title, song.Artist, "Sky", 229.1, timeline) };
                Check(await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false) == null,
                    "edition fallback preserves title, all artists, album and one second limit");
                cases.SearchResults = q => new[] { entry(25, song.Title, song.Artist, "Sky", 228, "plain text") };
                Check(await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false) == null && repo.FindCached(song) == null,
                    "untimed edition results are not bound");
                cases.SearchResults = q => new[] { match };
                var incomplete = song.Copy(); incomplete.DurationSeconds = 0;
                Check(await repo.FindAsync(incomplete, CancellationToken.None).ConfigureAwait(false) == null,
                    "no edition fallback without a duration");
                var live = song.Copy(); live.Album = "Sky (Live)";
                Check(await repo.FindAsync(live, CancellationToken.None).ConfigureAwait(false) == null,
                    "live albums cannot lose their version label");
                var edition = song.Copy(); edition.Album = "Sky (Deluxe Edition)";
                var unique = await repo.FindAsync(edition, CancellationToken.None).ConfigureAwait(false);
                Check(unique != null && unique.Lines[0].Text == "First", "deduplicate identical IDs across pages for deluxe editions");
                cases.SearchResults = q => q == song.Title ? new[] { match } : new[] { exact };
                var preferred = await repo.FindAsync(song, CancellationToken.None).ConfigureAwait(false);
                Check(preferred != null && preferred.Lines[0].Text == song.Title, "exact album wins even on the second page");
                var ordinary = song.Copy(); ordinary.Album = "Ordinary";
                cases.SearchResults = q => q == song.Title ? new object[0] :
                    new[] { entry(17, ordinary.Title, ordinary.Artist, ordinary.Album, 228, timeline) };
                var normal = await repo.FindAsync(ordinary, CancellationToken.None).ConfigureAwait(false);
                Check(normal != null && normal.HasTimedLyrics, "artist query also recovers ordinary albums outside the title-only results");
            }
        }

        private sealed class EditionFixture : HttpMessageHandler
        {
            internal int OtherDuration = 176796;
            internal bool DifferentLyrics;
            internal bool SplitLines;
            internal bool StaleFirst;
            internal string SecondAlbum = "Night (Expanded Edition)";
            internal int Fetches;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                object body;
                if (request.RequestUri.Host == "music.163.com" && request.RequestUri.AbsolutePath == "/api/search/get/web")
                {
                    var artists = new[] { new { name = "箐" } };
                    var songs = new List<object> {
                        new { id = 32, name = "光", duration = OtherDuration, album = new { name = SecondAlbum }, artists },
                        new { id = 31, name = "光", duration = 176796, album = new { name = "Night (Deluxe)" }, artists },
                        new { id = 33, name = "光 (Live)", duration = 176796, album = new { name = "Night" }, artists }
                    };
                    if (StaleFirst) songs.Add(new { id = 30, name = "光", duration = 176796, album = new { name = "Night (Deluxe)" }, artists });
                    body = new { code = 200, result = new { songs } };
                }
                else if (request.RequestUri.Host == "music.163.com" && request.RequestUri.AbsolutePath == "/api/song/lyric")
                {
                    Fetches++;
                    if (StaleFirst && request.RequestUri.Query.Contains("id=30")) throw new InvalidOperationException("Stale catalogue ID");
                    bool second = request.RequestUri.Query.Contains("id=32");
                    string lrc = "[00:03]one\n[00:09]two\n[00:14]three\n[00:18]four\n[00:25]five\n[00:31]six";
                    if (second)
                    {
                        if (SplitLines) lrc = "[00:03]o\n[00:05]ne\n[00:09]two\n[00:14]three\n[00:18]four\n[00:25]five\n[00:31]six";
                        else lrc = DifferentLyrics ? lrc.Replace("00:", "01:") : lrc.Replace("one", "One!");
                    }
                    body = new { code = 200, lrc = new { lyric = lrc }, tlyric = new { lyric = "[00:03]一\n[00:09]二" } };
                }
                else if (request.RequestUri.Host == "lrclib.net") body = new object[0];
                else throw new InvalidOperationException("No more test providers.");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new StringContent(new JavaScriptSerializer().Serialize(body), Encoding.UTF8, "application/json") });
            }
        }

        private static async Task KuGouEditionChecks(string root)
        {
            var track = new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "光", Album = "Night", DurationSeconds = 176,
                Artist = KuGouProgress.CaptionArtist(new MusicSnapshot { Player = MusicPlayer.KuGou, Title = "光" }, "箐 - 光 - 酷狗音乐") };
            var conflicting = new EditionFixture { OtherDuration = 176795 };
            using (var repo = new LyricRepository(Path.Combine(root, "conflict"), conflicting))
            {
                Check(await repo.FindAsync(track, CancellationToken.None).ConfigureAwait(false) == null && conflicting.Fetches == 0,
                    "different millisecond durations across editions require manual selection");
                conflicting.OtherDuration = 176796;
                conflicting.DifferentLyrics = true;
                Check(await repo.FindAsync(track, CancellationToken.None).ConfigureAwait(false) == null && repo.FindCached(track) == null,
                    "same duration cannot justify two conflicting timelines");
            }
            var editions = new EditionFixture();
            string directory = Path.Combine(root, "similar");
            using (var repo = new LyricRepository(directory, editions))
            {
                var doc = await repo.FindAsync(track, CancellationToken.None).ConfigureAwait(false);
                Check(doc != null && doc.HasTimedLyrics && doc.HasTranslation && editions.Fetches == 2,
                    "standard album can recover corroborated translated lyrics on deluxe and expanded editions");
            }
            using (var repo = new LyricRepository(directory, new EditionFixture()))
            {
                var cached = repo.FindCached(track);
                Check(cached != null && cached.HasTranslation && cached.MatchedDurationSeconds == 176.796,
                    "verified cross-edition lyrics retain translations and actual provider duration offline");
                var different = track.Copy(); different.Artist = "苏";
                Check(repo.FindCached(different) == null, "different artist with same title cannot inherit a cached edition");
                different = track.Copy(); different.Album = "Night (Remastered)";
                Check(await repo.FindAsync(different, CancellationToken.None).ConfigureAwait(false) == null,
                    "remastered releases are distinct recordings");
                different = track.Copy(); different.Player = MusicPlayer.Bodian;
                Check(await repo.FindAsync(different, CancellationToken.None).ConfigureAwait(false) == null,
                    "KuGou edition matching does not loosen other players' album checks");
            }
            var stale = new EditionFixture { StaleFirst = true };
            using (var repo = new LyricRepository(Path.Combine(root, "stale"), stale))
            {
                var doc = await repo.FindAsync(track, CancellationToken.None).ConfigureAwait(false);
                Check(doc != null && doc.HasTranslation && stale.Fetches == 3, "two valid recordings agree after a stale ID");
            }
            var split = new EditionFixture { SplitLines = true };
            using (var repo = new LyricRepository(Path.Combine(root, "split"), split))
            {
                var doc = await repo.FindAsync(track, CancellationToken.None).ConfigureAwait(false);
                Check(doc != null && doc.HasTimedLyrics && doc.HasTranslation && split.Fetches == 2,
                    "same lyric remains matched when one source splits a phrase into adjacent lines");
            }
        }

        private static async Task MultilingualBodianChecks()
        {
            Check(BodianReader.MetadataKey(" ｶﾞﾗｽ ＡＢＣ ") == "ガラス ABC" &&
                BodianReader.MetadataKey("Cafe\u0301") == "Café", "width and combining marks normalize only for metadata comparison");
            Check(BodianReader.ArtistKey("Ａ ／ さくら") == BodianReader.ArtistKey("A＆さくら"), "width variants and multiple performer separators agree");
            string root = Path.Combine(Path.GetTempPath(), "MusicBar-languages-" + Guid.NewGuid().ToString("N"));
            try
            {
                foreach (string title in new[] { "North Star", "夜のひかり", "별빛", "Cœur d’été", "Ночное небо", "ضوء القمر", "אור ירח", "चाँदनी", "แสงจันทร์", "雨と Moon 月" })
                {
                    var fixture = new InternationalFixture { Title = title, Artist = "Mira / 林" };
                    using (var repo = new LyricRepository(Path.Combine(root, title), fixture))
                    {
                        var track = new MusicSnapshot { Player = MusicPlayer.Bodian, Title = title, Artist = fixture.Artist, Album = "Fixture", DurationSeconds = 199 };
                        var lyrics = await repo.FindAsync(track, CancellationToken.None).ConfigureAwait(false);
                        Check(fixture.SawQuery && lyrics != null && lyrics.HasTimedLyrics && lyrics.Lines[0].Text == title,
                            "Unicode search and timed lyric preserve the original spelling: " + title);
                        var cached = repo.FindCached(track);
                        Check(cached != null && cached.Lines[0].Text == title, "foreign-language binding survives offline: " + title);
                    }
                }
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        private sealed class TransportNode
        {
            internal readonly int Role;
            internal readonly string Text;
            internal readonly List<TransportNode> Children;
            internal TransportNode(int role, string text, params TransportNode[] children)
            { Role = role; Text = text; Children = new List<TransportNode>(children); }
        }

        private static void BodianTransportLayoutChecks()
        {
            foreach (string title in new[] { "Northern Lights", "天の川", "노을", "L’été", "ليلة" })
            {
                var text = new TransportNode(41, title);
                var a = new TransportNode(30, "歌手 A");
                var b = new TransportNode(30, "Artist B");
                foreach (string separator in new[] { " & ", "／", "、", "・" })
                {
                    var byline = new TransportNode(20, "", a, new TransportNode(41, separator), b);
                    var caption = new TransportNode(20, "", new TransportNode(20, "", text, text));
                    string observed, artist;
                    BodianReader.ReadMetadata(new[] { byline, caption }, n => n.Role, n => n.Text, n => n.Children, out observed, out artist);
                    Check(observed == title && artist == "歌手 A / Artist B",
                        "An artist group before the title cannot supply an artist separator as the song name.");
                    BodianReader.ReadMetadata(new[] { new TransportNode(20, "", byline, caption) },
                        n => n.Role, n => n.Text, n => n.Children, out observed, out artist);
                    Check(observed == title && artist == "歌手 A / Artist B", "A shared metadata wrapper preserves the title and both artists.");
                    BodianReader.ReadMetadata(new[] { byline }, n => n.Role, n => n.Text, n => n.Children, out observed, out artist);
                    Check(observed == "", "A missing lyric-page title never starts a search for an artist separator.");
                }
                foreach (bool scrolling in new[] { false, true })
                {
                    var caption = scrolling ? new TransportNode(20, "", new TransportNode(20, "", new TransportNode(20, "", text, text))) : text;
                    foreach (bool missingLinks in new[] { false, true })
                    {
                        var byline = missingLinks ? new TransportNode(20, "") :
                            new TransportNode(20, "", new TransportNode(20, "", a, a), b);
                        string observed, artist;
                        BodianReader.ReadMetadata(new[] { caption, byline, new TransportNode(40, "暂停", new TransportNode(41, "control")),
                            new TransportNode(41, "unrelated later label"), new TransportNode(51, "32%") },
                            n => n.Role, n => n.Text, n => n.Children, out observed, out artist);
                        Check(observed == title && artist == (missingLinks ? "" : "歌手 A / Artist B"),
                            "Direct and nested marquee labels keep title, artist order and control isolation on every script.");
                        var row = new MusicSnapshot { Player = MusicPlayer.Bodian, Title = title, Artist = "歌手 A&Artist B",
                            PlatformTrackId = "912", Album = "Fixture", DurationSeconds = 211 };
                        MusicSnapshot found = BodianReader.MatchRecording(observed, artist, new[] { row });
                        Check(found != null && found.PlatformTrackId == "912" && found.DurationSeconds == 211 &&
                            found.Artist == "歌手 A / Artist B", "A missing artist field can recover the verified local timeline.");
                        var other = row.Copy(); other.Artist = "Another"; other.PlatformTrackId = "913";
                        Check(BodianReader.MatchRecording(observed, "", new[] { row, other }) == null,
                            "A missing artist must never select between distinct same-title recordings.");
                        Check(BodianReader.MatchRecording(observed, "Another", new[] { row, other }).PlatformTrackId == "913",
                            "A complete identity can locate a replayed recording below the newest entry.");
                        Check(BodianReader.MatchRecording(observed, "Mismatch", new[] { row }) == null,
                            "A conflicting artist cannot be replaced by a history entry.");
                        var unrelated = row.Copy(); unrelated.Title = "Unrelated recording";
                        Check(BodianReader.MatchRecording(observed, "", new[] { unrelated, row }) == null,
                            "Incomplete metadata never binds an arbitrary previous recording.");
                    }
                }
            }
            string symbolicTitle, symbolicArtist;
            BodianReader.ReadMetadata(new[] { new TransportNode(20, "", new TransportNode(41, "&")),
                new TransportNode(20, "", new TransportNode(30, "Artist A"), new TransportNode(41, "&"), new TransportNode(30, "Artist B")) },
                n => n.Role, n => n.Text, n => n.Children, out symbolicTitle, out symbolicArtist);
            Check(symbolicTitle == "&" && symbolicArtist == "Artist A / Artist B", "Punctuation alone can still be a real song title in its own label.");
        }

        private static void BodianSyncChecks()
        {
            var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            Func<double, bool, MusicSnapshot> frame = (time, playing) => new MusicSnapshot {
                Player = MusicPlayer.Bodian, Title = "Local fixture", Artist = "Artist", DurationSeconds = 244,
                TimestampUtc = start.AddSeconds(time), IsPlaying = playing };
            var first = frame(0, true); BodianReader.ApplyPercent(first, 0, null, 0);
            var repeated = frame(1.1, true); BodianReader.ApplyPercent(repeated, 0, first, 0);
            var next = frame(1.4, true); BodianReader.ApplyPercent(next, 1, repeated, 0);
            Check(Math.Abs(next.PositionSeconds - 1.37) < .001, "Rounded percentage transition timestamps the boundary, not the midpoint.");
            var frozen = frame(10, true); BodianReader.ApplyPercent(frozen, 1, next, 1);
            Check(Math.Abs(frozen.PositionAt(start.AddMinutes(1)) - 3.66) < .001, "A stalled slider cannot run beyond its reported range.");
            var paused = frame(11, false); BodianReader.ApplyPercent(paused, 1, frozen, 1);
            var resumed = frame(60, true); BodianReader.ApplyPercent(resumed, 1, paused, 1);
            Check(resumed.PositionSeconds == paused.PositionSeconds, "Paused time is excluded on resume.");
            var seek = frame(61, true); BodianReader.ApplyPercent(seek, 75, resumed, 1);
            var back = frame(62, true); BodianReader.ApplyPercent(back, 25, seek, 75);
            Check(seek.PositionSeconds == 183 && back.PositionSeconds == 61, "Large seeks in either direction re-anchor the clock.");
            var changed = frame(63, true); changed.Title = "Another song"; BodianReader.ApplyPercent(changed, 26, back, 25);
            var end = frame(64, false); BodianReader.ApplyPercent(end, 100, changed, 26);
            Check(Math.Abs(changed.PositionSeconds - 63.44) < .001 && end.PositionSeconds == 244, "Track change and end do not borrow the previous clock.");

            var staleSlider = frame(1.4, true); BodianReader.ApplyPercent(staleSlider, 3, null, 0);
            for (int i = 1; i <= 44; i++)
            {
                var elapsed = frame(1.4 + i * .25, true);
                BodianReader.ApplyPercent(elapsed, 3, staleSlider, 3, true);
                staleSlider = elapsed;
            }
            Check(Math.Abs(staleSlider.PositionSeconds - 18.32) < .001,
                "The clock advances at real time while the same audio is still playing at a frozen slider percentage.");
            var silent = frame(12.65, true); BodianReader.ApplyPercent(silent, 3, staleSlider, 3);
            var stillSilent = frame(14, true); BodianReader.ApplyPercent(stillSilent, 3, silent, 3);
            Check(stillSilent.PositionSeconds == silent.PositionSeconds && stillSilent.PositionAt(start.AddMinutes(1)) == silent.PositionSeconds,
                "Silence stops the fallback without rewinding to the frozen percentage.");
            var refreshed = frame(14.25, true); BodianReader.ApplyPercent(refreshed, 18, stillSilent, 3);
            Check(Math.Abs(refreshed.PositionSeconds - 43.92) < .001, "A refreshed slider reanchors the estimate.");
            var playingAgain = frame(15.25, true); BodianReader.ApplyPercent(playingAgain, 18, refreshed, 18, true);
            var overCap = frame(15.75, true); BodianReader.ApplyPercent(overCap, 18, playingAgain, 18, true);
            var stopped = frame(16, false); BodianReader.ApplyPercent(stopped, 18, overCap, 18, true);
            var continued = frame(32, true); BodianReader.ApplyPercent(continued, 18, stopped, 18, true);
            Check(stopped.PositionSeconds > 45.14 && continued.PositionSeconds == stopped.PositionSeconds,
                "Pausing at an estimated position and resuming cannot add paused time.");
            var recoveredPosition = frame(32.25, true); BodianReader.ApplyPercent(recoveredPosition, 19, continued, 18);
            Check(recoveredPosition.PositionSeconds == continued.PositionSeconds, "The slider catching up within its rounding interval does not jump.");
            var backwards = frame(32.5, true); BodianReader.ApplyPercent(backwards, 1, continued, 18, true);
            Check(Math.Abs(backwards.PositionSeconds - 2.44) < .001, "Seeking back takes priority over an audible fallback.");
            var nextRecording = frame(32.5, true); nextRecording.PlatformTrackId = "2";
            BodianReader.ApplyPercent(nextRecording, 18, continued, 18, true);
            Check(Math.Abs(nextRecording.PositionSeconds - 43.92) < .001, "A different recording never inherits the previous estimate.");
            var afterSleep = frame(90, true); BodianReader.ApplyPercent(afterSleep, 18, overCap, 18, true);
            Check(Math.Abs(afterSleep.PositionSeconds - overCap.PositionSeconds - .65) < .001,
                "A stalled reader or system sleep cannot add the whole gap to the estimate.");

            const string raw = "[ml:1.0]\n[kuwo:057]\n[00:36.180]<1750,-1750>Hold <9350,5850>on\n" +
                "[00:39.180]<0,0>等一等\n[00:39.180]<1750,-1750>次の行\n[00:42.000]<0,0>下一句\n[00:42.000]";
            var doc = BodianLyricsReader.Parse(raw);
            Check(doc.Lines.Count == 3 && doc.Lines[0].Words.Count == 2 && Math.Abs(doc.Lines[0].Words[1].StartSeconds - 38.08) < .0001,
                "Octal native factors give real word onsets and leave a rest between words.");
            Check(LrcParser.GetTranslationForLine(doc, 0) == "等一等" && LrcParser.GetTranslationForLine(doc, 1) == "下一句" &&
                LrcParser.GetTranslationForLine(doc, 2) == "", "Native translation belongs to the preceding original even at the next original's timestamp.");
            var store = new SettingsStore(Path.Combine(Path.GetTempPath(), "MusicBar-Bodian-" + Guid.NewGuid().ToString("N")));
            try
            {
                using (var controller = new LyricController(new AppSettings { OnlineLyrics = false, HideInstrumental = false }, store))
                {
                    var sample = frame(0, false); sample.HasTimeline = true; sample.PositionSeconds = 36.9;
                    controller.ApplySnapshot(sample, start);
                    sample = sample.Copy(); sample.BodianLyrics = doc;
                    controller.ApplySnapshot(sample, start);
                    double hold = controller.OriginalKaraokeProgress;
                    Check(controller.CurrentTranslation == "等一等" && hold > 0 && hold < 1 && hold == controller.TranslationKaraokeProgress,
                        "Native lyrics arriving after the first poll load offline and translate the active line.");
                    sample.PositionSeconds = 37.8; controller.UsePlayerClock();
                    Check(controller.OriginalKaraokeProgress == hold && controller.TranslationKaraokeProgress == hold,
                        "The translation remains stationary through the original's vocal rest.");
                    sample.PositionSeconds = 36.2; controller.UsePlayerClock();
                    Check(controller.TranslationKaraokeProgress < hold && controller.TranslationKaraokeProgress == controller.OriginalKaraokeProgress,
                        "Seeking backwards also rewinds translated highlighting.");
                    sample.PositionSeconds = 39.18; controller.UsePlayerClock();
                    Check(controller.Current == "次の行" && controller.CurrentTranslation == "下一句" && controller.TranslationKaraokeProgress == 0,
                        "A new original and its translation appear on the same frame.");

                    var unchangedPercent = frame(0, true);
                    unchangedPercent.TimestampUtc = DateTime.UtcNow.AddSeconds(-.3);
                    unchangedPercent.BodianLyrics = doc;
                    BodianReader.ApplyPercent(unchangedPercent, 15, null, 0);
                    unchangedPercent.PositionSeconds = 39.05;
                    unchangedPercent.MaximumInterpolationSeconds = 0;
                    var estimatedRow = unchangedPercent.Copy();
                    estimatedRow.TimestampUtc = DateTime.UtcNow;
                    BodianReader.ApplyPercent(estimatedRow, 15, unchangedPercent, 15, true);
                    controller.ApplySnapshot(estimatedRow, estimatedRow.TimestampUtc);
                    Check(controller.Current == "次の行" && controller.CurrentTranslation == "下一句" &&
                        controller.OriginalLineProgress == controller.TranslationLineProgress,
                        "When the frozen percentage is estimated past a lyric boundary, both languages switch together.");
                }
            }
            finally { if (Directory.Exists(store.DataDirectory)) Directory.Delete(store.DataDirectory, true); }
        }

        private static void QQFavoriteTrackChecks()
        {
            Check(QQDesktopSeek.MatchesWindowTrackTitle("不后悔 - 宝石Gem / 张碧晨   ", "不后悔", "宝石Gem/张碧晨"),
                "QQ playback controls recognize credits with differently spaced separators");
            Check(QQDesktopSeek.MatchesWindowTrackTitle("Song - Live - Artist A / Artist B", "Song - Live", "Artist A、Artist B"),
                "QQ playback controls preserve separators within the song title");
            Check(!QQDesktopSeek.MatchesWindowTrackTitle("A / B - Artist", "A/B", "Artist") &&
                !QQDesktopSeek.MatchesWindowTrackTitle("不后悔 - 宝石Gem / 张碧晨", "不后悔", "张碧晨"),
                "QQ playback controls reject different titles and incomplete artist credits");
        }

        private static void BodianFavoriteChecks()
        {
            var heart = new Rectangle(1130, 993, 40, 40);
            var previous = new Rectangle(1192, 993, 41, 40);
            var play = new Rectangle(1249, 990, 62, 46);
            var next = new Rectangle(1327, 993, 41, 40);
            var repeat = new Rectangle(1390, 993, 40, 40);
            Check(BodianReader.MatchesFavoriteRow(heart, previous, play, next, repeat), "Bodian finds the heart in its current transport row");
            heart.Offset(-50, 0);
            Check(!BodianReader.MatchesFavoriteRow(heart, previous, play, next, repeat), "Bodian rejects a different graphic outside the transport row");
            var track = new MusicSnapshot { Player = MusicPlayer.Bodian, Title = "Inner Light", Artist = "Elderbrook / Bob Moses", PlatformTrackId = "12" };
            var latest = track.Copy();
            Check(BodianReader.ControlMatches(track, latest, "Inner Light", "Elderbrook&Bob Moses"), "Bodian matches alternate separators in performer names");
            Check(!BodianReader.ControlMatches(track, latest, "Inner Light", "Elderbrook"), "Bodian rejects a different performer in the playback bar");
            latest.PlatformTrackId = "13";
            Check(!BodianReader.ControlMatches(track, latest, "Inner Light", "Elderbrook&Bob Moses"), "Bodian rejects a different recording with the same title and performer");
        }

        private static void BodianBackgroundChecks()
        {
            var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var track = new MusicSnapshot { Player = MusicPlayer.Bodian, Title = "Première", Artist = "A",
                PlatformTrackId = "1", DurationSeconds = 200, IsPlaying = true, TimestampUtc = start };
            var nextTrack = new MusicSnapshot { Player = MusicPlayer.Bodian, Title = "夜に駆ける", Artist = "B",
                PlatformTrackId = "2", DurationSeconds = 250 };
            var past = new BodianReader.PlaybackHistory { Track = track, StartedUtc = start.AddSeconds(-170) };
            var reader = new BodianReader();
            reader.UpdatePlayback(track, 99, true, true, past, start);
            var hidden = reader.UpdatePlayback(null, null, false, true, past, start.AddSeconds(.5));
            Check(hidden.IsPlaying && hidden.PositionSeconds == 198.5 && hidden.PlatformTrackId == "1",
                "Hiding the window preserves the current position even when old history has a different start time.");
            var ended = reader.UpdatePlayback(null, null, false, true, past, start.AddSeconds(2.2));
            Check(ended.PositionSeconds == 199.3, "A slow or interrupted poll has bounded interpolation.");
            ended = reader.UpdatePlayback(null, null, false, true, past, start.AddSeconds(3));
            Check(!ended.IsPlaying && ended.PositionSeconds == 200, "The finished track stops when there is no newer recording.");

            var history = new BodianReader.PlaybackHistory { Track = nextTrack, StartedUtc = start.AddSeconds(3.3) };
            var next = reader.UpdatePlayback(null, null, false, true, history, start.AddSeconds(3.7));
            Check(next.IsPlaying && next.PlatformTrackId == "2" && Math.Abs(next.PositionSeconds - .4) < .001,
                "Background auto-advance starts the next recording from its own start time.");
            var stale = reader.UpdatePlayback(track, 99, false, true, history, start.AddSeconds(4.4));
            Check(stale.PlatformTrackId == "2" && Math.Abs(stale.PositionSeconds - 1.1) < .001,
                "An old accessibility tree cannot replace the recording observed in history.");
            var paused = reader.UpdatePlayback(null, null, false, false, history, start.AddSeconds(4.9));
            var resumed = reader.UpdatePlayback(null, null, false, true, history, start.AddSeconds(20));
            Check(!paused.IsPlaying && resumed.IsPlaying && paused.PositionSeconds == resumed.PositionSeconds,
                "The estimated clock stops on pause and resumes without counting the paused time.");
            var visible = nextTrack.Copy();
            visible.TimestampUtc = start.AddSeconds(20.2);
            visible.IsPlaying = true;
            var aligned = reader.UpdatePlayback(visible, 14, true, true, history, visible.TimestampUtc);
            Check(aligned.PositionSeconds == 35 && aligned.Status.EndsWith("播放栏进度"),
                "A fresh foreground slider reanchors the playback position.");
            var replay = new BodianReader.PlaybackHistory { Track = nextTrack, StartedUtc = start.AddSeconds(22) };
            var restarted = reader.UpdatePlayback(null, null, false, true, replay, start.AddSeconds(22.5));
            Check(restarted.PositionSeconds == .5 && restarted.PlatformTrackId == aligned.PlatformTrackId,
                "A newly written playback event for the same recording can restart the clock in the background.");

            var expired = new BodianReader().UpdatePlayback(null, null, false, true, past, start.AddMinutes(2));
            Check(expired == null, "A background cold start ignores history for a track that should have already finished.");
            var cold = new BodianReader();
            Check(cold.UpdatePlayback(null, null, false, false, history, start.AddSeconds(4)) == null &&
                cold.UpdatePlayback(null, null, false, true, history, start.AddSeconds(4.5)).PlatformTrackId == "2",
                "Starting MusicBar while Bodian is minimized can recover the current song once its audio session is active.");

            var home = new BodianReader();
            home.UpdatePlayback(track, 99, true, true, past, start);
            var missingSlider = home.UpdatePlayback(visible, null, true, true, history, start.AddSeconds(3.8));
            Check(missingSlider.PlatformTrackId == "2" && missingSlider.HasTimeline && Math.Abs(missingSlider.PositionSeconds - .5) < .001,
                "The foreground home page can follow a new song when it does not expose a progress slider.");
            var frozenHome = new BodianReader();
            frozenHome.UpdatePlayback(track, 99, true, true, past, start);
            for (int i = 1; i <= 12; i++)
            {
                var bar = track.Copy();
                bar.TimestampUtc = start.AddSeconds(i * .35);
                var observed = frozenHome.UpdatePlayback(bar, 99, true, true, history, bar.TimestampUtc);
                if (i == 12) Check(observed.PlatformTrackId == "2" && observed.IsPlaying && observed.PositionSeconds > .8,
                    "A foreground player that keeps reporting a frozen bar follows the new playback record.");
            }
        }

        private static void DisplayAnnotationChecks()
        {
            const string displayed = "なんでもないや (没什么大不了) (Movie ver.)";
            const string canonical = "なんでもないや (Movie ver.)";
            const string album = "君の名は。 (《你的名字。》动画电影原声带)";
            Check(LyricRepository.QQSearchTitle(displayed) == canonical, "search removes a display translation before a preserved movie version");
            Check(LyricRepository.TrimTranslatedDisplaySuffix(displayed) == canonical, "Japanese display matching handles a translation before the version suffix");
            Check(LyricRepository.QQSearchTitle("なんでもないや (Movie ver.) (没什么大不了)") == canonical, "search also handles a translation after the movie version");
            Check(LyricRepository.QQSearchTitle("ねえ (再见) 君へ") == "ねえ (再见) 君へ", "parentheses inside the actual song title remain significant");
            Check(LyricRepository.QQSearchTitle("(无题)") == "(无题)", "a parenthesized title never becomes an empty search");
            Check(LyricRepository.QQCatalogDiscoveryTitle(displayed) == "なんでもないや", "catalog discovery accepts a bare smartbox name for a versioned song");
            Check(LyricRepository.QQCatalogDiscoveryTitle("なんでもないや (Movie edit.)") == "なんでもないや", "alternate versions can locate catalog details but cannot authorize a recording");
            Check(LyricRepository.QQCatalogDiscoveryTitle("ねえ (再见) 君へ") == "ねえ (再见) 君へ", "catalog discovery preserves internal title parentheses");
            Check(LyricRepository.QQCatalogDiscoveryTitle("(无题)") == "(无题)", "catalog discovery never produces an empty title from parentheses");
            Check(LyricRepository.TrimTranslatedDisplaySuffix("Small Song (小小的歌) (Movie ver.)") == "Small Song (小小的歌) (Movie ver.)",
                "English display translations still need explicit catalog aliases");
            foreach (string version in new[] { "Movie ver.", "Movie edit.", "Live", "TV size", "Instrumental", "Acoustic", "钢琴", "交响", "不插电", "重新录制", "再録" })
            {
                string title = "なんでもないや (" + version + ")";
                Check(LyricRepository.QQSearchTitle(title) == title, "search preserves recording qualifier " + version);
                Check(LyricRepository.TrimTranslatedDisplaySuffix(title) == title, "display matching preserves recording qualifier " + version);
            }
            var observed = new MusicSnapshot { Player = MusicPlayer.QQMusic, Title = displayed, Artist = "RADWIMPS", Album = album, DurationSeconds = 341.891 };
            var candidate = new LyricSearchResult { Player = MusicPlayer.QQMusic, Id = "displayfixture", Title = canonical, Artist = "RADWIMPS", Album = album, DurationSeconds = 341 };
            Check(LyricRepository.SelectAutomaticMatch(observed, new[] { candidate }) == candidate, "a full recording identity accepts the middle display translation");
            candidate.Title = "なんでもないや (Movie edit.)";
            Check(LyricRepository.SelectAutomaticMatch(observed, new[] { candidate }) == null, "the movie edit cannot replace the movie version");
            candidate.Title = "なんでもないや";
            Check(LyricRepository.SelectAutomaticMatch(observed, new[] { candidate }) == null, "a bare catalog discovery title cannot replace the full recording title");
            candidate.Title = canonical; candidate.Artist = "Another artist";
            Check(LyricRepository.SelectAutomaticMatch(observed, new[] { candidate }) == null, "display annotations do not weaken artist identity");
            candidate.Artist = "RADWIMPS"; candidate.Album = "Another album";
            Check(LyricRepository.SelectAutomaticMatch(observed, new[] { candidate }) == null, "a unique result from another album is not enough");
            candidate.Album = album; candidate.DurationSeconds = 300;
            Check(LyricRepository.SelectAutomaticMatch(observed, new[] { candidate }) == null, "display annotations do not weaken duration checks");
            candidate.DurationSeconds = 341;
            var second = new LyricSearchResult { Player = candidate.Player, Id = "secondfixture", Title = canonical, Artist = candidate.Artist, Album = album, DurationSeconds = 340 };
            Check(LyricRepository.SelectAutomaticMatch(observed, new[] { candidate, second }) == null, "ambiguous display variants are never selected by search order or a closer duration");
            observed.DurationSeconds = 0;
            Check(LyricRepository.SelectAutomaticMatch(observed, new[] { candidate }) == null, "display compensation requires a real duration");
            observed.DurationSeconds = 341.891; observed.Title = canonical;
            candidate.Title = "なんでもないや (钢琴) (Movie ver.)";
            Check(LyricRepository.SelectAutomaticMatch(observed, new[] { candidate }) == null, "candidate performance annotations cannot be stripped to force a match");
            var myAll = new MusicSnapshot { Player = MusicPlayer.QQMusic, Title = "MY ALL", Artist = "滨崎步", Album = "GUILTY", DurationSeconds = 327.453 };
            var catalog = new LyricSearchResult { Player = MusicPlayer.QQMusic, Id = "album-alias-fixture", Title = "MY ALL", Artist = "滨崎步", Album = "GUILTY (原罪)", DurationSeconds = 327 };
            catalog.AlbumAliases.Add("GUILTY");
            Check(LyricRepository.SelectAutomaticMatch(myAll, new[] { catalog }) == catalog, "a provider-declared album name resolves its translated album title");
            catalog.AlbumAliases.Clear();
            Check(LyricRepository.SelectAutomaticMatch(myAll, new[] { catalog }) == null, "an album translation without a provider-declared alias cannot authorize a recording");
            catalog.Album = "GUILTY (Deluxe Edition)"; catalog.AlbumAliases.Add("GUILTY");
            Check(LyricRepository.SelectAutomaticMatch(myAll, new[] { catalog }) == null, "an album alias cannot hide a deluxe recording qualifier");
            catalog.Album = "GUILTY (Movie ver.)";
            Check(LyricRepository.SelectAutomaticMatch(myAll, new[] { catalog }) == null, "an album alias cannot hide a movie version qualifier");

            var noAlbum = new MusicSnapshot { Player = MusicPlayer.QQMusic, Title = "青丝 (DJ版)", Artist = "邓寓君(等什么君)", DurationSeconds = 215.099 };
            var exactNoAlbum = new LyricSearchResult { Player = MusicPlayer.QQMusic, Id = "no-album-exact", Title = "青丝 (DJ版)",
                Artist = "邓寓君(等什么君) / 赵允哲", DurationSeconds = 215 };
            Check(LyricRepository.SelectQQMatchWithoutAlbum(noAlbum, new[] { exactNoAlbum }) == exactNoAlbum,
                "missing album metadata accepts one exact QQ recording with matching lead artist and duration");
            var closeNoAlbum = new LyricSearchResult { Player = MusicPlayer.QQMusic, Id = "no-album-close", Title = exactNoAlbum.Title,
                Artist = exactNoAlbum.Artist, DurationSeconds = 213.5 };
            Check(LyricRepository.SelectQQMatchWithoutAlbum(noAlbum, new[] { exactNoAlbum, closeNoAlbum }) == null,
                "missing album metadata rejects ambiguous duration-near recordings instead of selecting the closest");
            var wrongVersionNoAlbum = new LyricSearchResult { Player = MusicPlayer.QQMusic, Id = "no-album-version", Title = "青丝 (0.8XDJ版)",
                Artist = noAlbum.Artist, DurationSeconds = 215 };
            Check(LyricRepository.SelectQQMatchWithoutAlbum(noAlbum, new[] { wrongVersionNoAlbum }) == null,
                "missing album metadata never substitutes a different version title");
            var wrongArtistNoAlbum = new LyricSearchResult { Player = MusicPlayer.QQMusic, Id = "no-album-artist", Title = noAlbum.Title,
                Artist = "Different artist", DurationSeconds = 215 };
            Check(LyricRepository.SelectQQMatchWithoutAlbum(noAlbum, new[] { wrongArtistNoAlbum }) == null,
                "missing album metadata still requires matching artist identity");
            var wrongDurationNoAlbum = new LyricSearchResult { Player = MusicPlayer.QQMusic, Id = "no-album-duration", Title = noAlbum.Title,
                Artist = noAlbum.Artist, DurationSeconds = 220 };
            Check(LyricRepository.SelectQQMatchWithoutAlbum(noAlbum, new[] { wrongDurationNoAlbum }) == null,
                "missing album metadata still requires a matching recording duration");
            var duplicateNoAlbum = new LyricSearchResult { Player = exactNoAlbum.Player, Id = exactNoAlbum.Id, Title = exactNoAlbum.Title,
                Artist = exactNoAlbum.Artist, DurationSeconds = exactNoAlbum.DurationSeconds };
            Check(LyricRepository.SelectQQMatchWithoutAlbum(noAlbum, new[] { exactNoAlbum, duplicateNoAlbum }) == exactNoAlbum,
                "duplicate catalog details for one recording do not create false ambiguity");
        }

        private enum RetryReply { NoMatch, ServiceFailure, EmptyLyrics, PlainLyrics, TimedLyrics }

        // These controller checks use only an in-memory NetEase endpoint. No
        // provider races, public requests or long retry delays are involved.
        private sealed class RetryHandler : HttpMessageHandler
        {
            internal RetryReply Reply;
            internal int Calls, SearchCalls, LyricCalls;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Interlocked.Increment(ref Calls);
                if (request.RequestUri.Host != "music.163.com")
                    throw new InvalidOperationException("Retry fixture attempted an unexpected provider.");
                string body;
                if (request.RequestUri.AbsolutePath == "/api/search/get/web")
                {
                    Interlocked.Increment(ref SearchCalls);
                    body = Reply == RetryReply.NoMatch ? "{\"code\":200,\"result\":{\"songs\":[]}}" :
                        "{\"code\":200,\"result\":{\"songs\":[{\"id\":9876501,\"name\":\"Retry fixture\",\"duration\":10000,\"album\":{\"name\":\"Retry album\"},\"artists\":[{\"name\":\"Retry artist\"}]}]}}";
                }
                else if (request.RequestUri.AbsolutePath == "/api/song/lyric")
                {
                    Interlocked.Increment(ref LyricCalls);
                    string lyric = Reply == RetryReply.EmptyLyrics ? "" : Reply == RetryReply.PlainLyrics ? "Waiting for timeline" :
                        "[00:01]Recovered first\n[00:05]Recovered next";
                    body = new JavaScriptSerializer().Serialize(new { code = 200, lrc = new { lyric = lyric } });
                }
                else throw new InvalidOperationException("Unexpected retry fixture route: " + request.RequestUri.AbsolutePath);
                return Task.FromResult(new HttpResponseMessage(Reply == RetryReply.ServiceFailure ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
                    { Content = new StringContent(body, Encoding.UTF8, "application/json") });
            }
        }

        private static MusicSnapshot RetryTrack()
        {
            return new MusicSnapshot { Player = MusicPlayer.NetEase, Title = "Retry fixture", Artist = "Retry artist",
                Album = "Retry album", DurationSeconds = 10, HasTimeline = true, IsPlaying = true,
                PositionSeconds = 2, InterpolateTimeline = false };
        }

        private static async Task RetryIdle(LyricController controller)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (controller.Searching && DateTime.UtcNow < deadline) await Task.Delay(10).ConfigureAwait(false);
            Check(!controller.Searching, "the local retry fixture finishes without a real retry wait");
        }

        private static async Task RetryWhenDue(LyricController controller, MusicSnapshot track)
        {
            DateTime due = controller.NextLyricRetryUtc;
            Check(due != DateTime.MaxValue, "an unfinished automatic song retains a future recovery attempt");
            controller.ApplySnapshot(track.Copy(), due.AddMilliseconds(1));
            await RetryIdle(controller).ConfigureAwait(false);
        }

        private static async Task AutomaticRetryChecks()
        {
            string root = Path.GetFullPath(Path.GetTempPath());
            // Leave room for the cache's atomic-write suffix under legacy
            // .NET Framework MAX_PATH behavior on deeply nested checkouts.
            string directory = Path.Combine(root, "r-" + Guid.NewGuid().ToString("N"));
            try
            {
                foreach (RetryReply failure in new[] { RetryReply.NoMatch, RetryReply.ServiceFailure })
                {
                    var store = new SettingsStore(Path.Combine(directory, failure.ToString()));
                    var handler = new RetryHandler { Reply = failure };
                    using (var repository = new LyricRepository(store.DataDirectory, handler))
                    using (var controller = new LyricController(new AppSettings(), store, repository))
                    {
                        var track = RetryTrack();
                        controller.ApplySnapshot(track, DateTime.UtcNow);
                        await RetryIdle(controller).ConfigureAwait(false);
                        int attempts = failure == RetryReply.NoMatch ? 5 : 6;
                        for (int i = 1; i < attempts; i++) await RetryWhenDue(controller, track).ConfigureAwait(false);
                        Check(handler.SearchCalls == attempts && controller.Document == null,
                            "the same song keeps searching after repeated " + failure + " results");
                        int before = handler.Calls;
                        controller.ApplySnapshot(track.Copy(), controller.NextLyricRetryUtc.AddMilliseconds(-1));
                        Check(handler.Calls == before, "retry backoff prevents immediate request loops after " + failure);
                        handler.Reply = RetryReply.TimedLyrics;
                        await RetryWhenDue(controller, track).ConfigureAwait(false);
                        Check(controller.Document != null && controller.Document.HasTimedLyrics && controller.Current == "Recovered first",
                            "the same song displays recovered timed lyrics after more than three " + failure + " results");
                        before = handler.Calls;
                        controller.ApplySnapshot(track.Copy(), DateTime.UtcNow.AddDays(1));
                        Check(handler.Calls == before, "a recovered timed song stops automatic retry requests");
                    }
                }

                foreach (RetryReply initial in new[] { RetryReply.EmptyLyrics, RetryReply.PlainLyrics })
                {
                    var store = new SettingsStore(Path.Combine(directory, initial.ToString()));
                    var handler = new RetryHandler { Reply = initial };
                    using (var repository = new LyricRepository(store.DataDirectory, handler))
                    using (var controller = new LyricController(new AppSettings(), store, repository))
                    {
                        var track = RetryTrack();
                        controller.ApplySnapshot(track, DateTime.UtcNow);
                        await RetryIdle(controller).ConfigureAwait(false);
                        Check(controller.Document != null && !controller.Document.HasTimedLyrics,
                            "an automatic " + initial + " response is retained as an unfinished document");
                        if (initial == RetryReply.PlainLyrics)
                            Check(repository.GetCacheInfo().LyricCount == 1, "untimed provider text is present in the persistent cache");
                        int before = handler.LyricCalls;
                        handler.Reply = RetryReply.TimedLyrics;
                        await RetryWhenDue(controller, track).ConfigureAwait(false);
                        Check(handler.LyricCalls > before && controller.Document.HasTimedLyrics && controller.Current == "Recovered first",
                            "an automatic " + initial + " document does not block a fresh remote timeline");
                    }
                }

                // Seed a real persistent untimed cache, then restart both the
                // repository and controller before the platform supplies a timeline.
                var cachedStore = new SettingsStore(Path.Combine(directory, "restart"));
                using (var seed = new LyricRepository(cachedStore.DataDirectory, new RetryHandler { Reply = RetryReply.PlainLyrics }))
                    await seed.FetchAsync(new LyricSearchResult { Player = MusicPlayer.NetEase, Id = "9876501",
                        Title = "Retry fixture", Artist = "Retry artist", Album = "Retry album", DurationSeconds = 10 }, CancellationToken.None).ConfigureAwait(false);
                var restarted = new RetryHandler { Reply = RetryReply.TimedLyrics };
                using (var repository = new LyricRepository(cachedStore.DataDirectory, restarted))
                using (var controller = new LyricController(new AppSettings(), cachedStore, repository))
                {
                    var track = RetryTrack(); track.PlatformTrackId = "9876501";
                    controller.ApplySnapshot(track, DateTime.UtcNow);
                    await RetryIdle(controller).ConfigureAwait(false);
                    Check(restarted.LyricCalls == 1 && controller.Document.HasTimedLyrics && controller.Current == "Recovered first",
                        "a persistent untimed native-ID cache is refreshed after application restart");
                }

                var gatedStore = new SettingsStore(Path.Combine(directory, "gates"));
                var gatedHandler = new RetryHandler { Reply = RetryReply.NoMatch };
                var settings = new AppSettings();
                using (var repository = new LyricRepository(gatedStore.DataDirectory, gatedHandler))
                using (var controller = new LyricController(settings, gatedStore, repository))
                {
                    var track = RetryTrack();
                    controller.ApplySnapshot(track, DateTime.UtcNow);
                    await RetryIdle(controller).ConfigureAwait(false);
                    DateTime due = controller.NextLyricRetryUtc.AddSeconds(1);
                    int before = gatedHandler.Calls;
                    var paused = track.Copy(); paused.IsPlaying = false;
                    controller.ApplySnapshot(paused, due);
                    Check(gatedHandler.Calls == before, "an overdue retry sends no request while playback is paused");
                    settings.OnlineLyrics = false;
                    controller.SettingsChanged(false);
                    controller.ApplySnapshot(track.Copy(), due);
                    Check(gatedHandler.Calls == before, "an overdue retry sends no request while online lyrics are disabled");
                    settings.OnlineLyrics = true;
                    gatedHandler.Reply = RetryReply.TimedLyrics;
                    controller.ApplySnapshot(track.Copy(), due);
                    await RetryIdle(controller).ConfigureAwait(false);
                    Check(gatedHandler.Calls > before && controller.Document.HasTimedLyrics,
                        "resuming enabled online playback recovers the unfinished same song");
                    var manual = LrcParser.Parse("User-selected untimed words"); manual.Source = "Manual fixture";
                    controller.ApplyDocument(manual);
                    before = gatedHandler.Calls;
                    controller.ApplySnapshot(track.Copy(), DateTime.UtcNow.AddDays(1));
                    Check(gatedHandler.Calls == before && ReferenceEquals(controller.Document, manual),
                        "a user-selected untimed document is never overwritten by automatic retries");
                }
                var manualHandler = new RetryHandler { Reply = RetryReply.TimedLyrics };
                using (var repository = new LyricRepository(gatedStore.DataDirectory, manualHandler))
                using (var controller = new LyricController(new AppSettings(), gatedStore, repository))
                {
                    controller.ApplySnapshot(RetryTrack(), DateTime.UtcNow);
                    controller.ApplySnapshot(RetryTrack(), DateTime.UtcNow.AddDays(1));
                    Check(manualHandler.Calls == 0 && controller.Document != null && controller.Document.PlainText == "User-selected untimed words",
                        "a saved manual untimed binding remains authoritative after restart");
                }

                var clearStore = new SettingsStore(Path.Combine(directory, "clear"));
                var clearHandler = new RetryHandler { Reply = RetryReply.EmptyLyrics };
                using (var repository = new LyricRepository(clearStore.DataDirectory, clearHandler))
                using (var controller = new LyricController(new AppSettings(), clearStore, repository))
                {
                    var track = RetryTrack();
                    controller.ApplySnapshot(track, DateTime.UtcNow);
                    await RetryIdle(controller).ConfigureAwait(false);
                    controller.ClearLyricCache();
                    clearHandler.Reply = RetryReply.TimedLyrics;
                    await RetryWhenDue(controller, track).ConfigureAwait(false);
                    Check(controller.Document.HasTimedLyrics && controller.Current == "Recovered first",
                        "clearing cache while lyrics are unfinished does not strand the same song");
                }
            }
            finally
            {
                string target = Path.GetFullPath(directory);
                if (!target.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Invalid retry check cleanup path.");
                if (Directory.Exists(target)) Directory.Delete(target, true);
            }
        }

        // Small public-entry fixtures for provider isolation. Every response is
        // produced in memory; a request to the other platform is counted even if
        // the repository catches its error or returns a useful document later.
        private sealed class PlatformHandler : HttpMessageHandler
        {
            internal const string Title = "独立样例 (副标题)", Artist = "Fixture artist", Album = "Fixture album";
            internal int QQCalls, NetEaseCalls, FullTitleQueries, BareTitleQueries, DetailCalls, NativeCalls, AlbumTrackLists;
            internal bool NoQQMatch, WrongQQAlbum, FindQQAlbum, AmbiguousQQAlbumTracks, RejectRequests;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                bool netEase = request.RequestUri.Host == "music.163.com";
                if (netEase) Interlocked.Increment(ref NetEaseCalls);
                else if (request.RequestUri.Host == "c.y.qq.com" || request.RequestUri.Host == "u.y.qq.com") Interlocked.Increment(ref QQCalls);
                else throw new InvalidOperationException("Unexpected isolation fixture host.");
                if (RejectRequests) throw new InvalidOperationException("Offline isolation fixture received a request.");
                string path = request.RequestUri.AbsolutePath, query = Uri.UnescapeDataString(request.RequestUri.Query), body;
                var json = new JavaScriptSerializer();
                if (netEase && path == "/api/search/get/web")
                    body = json.Serialize(new { code = 200, result = new { songs = new[] { new { id = 7000123, name = Title,
                        duration = 20000, album = new { name = Album }, artists = new[] { new { name = Artist } } } } } });
                else if (netEase && path == "/api/song/lyric")
                    body = json.Serialize(new { code = 200, lrc = new { lyric = "[00:01]NetEase original\n[00:05]NetEase next" },
                        tlyric = new { lyric = "[00:01]网易译文\n[00:05]网易下一行" } });
                else if (!netEase && query.Contains("DoSearchForQQMusicDesktop"))
                    body = "{\"code\":0,\"request\":{\"code\":0,\"data\":{\"body\":{\"song\":{\"list\":[]}}}}}";
                else if (!netEase && path == "/soso/fcgi-bin/client_search_cp")
                    body = "{\"code\":0,\"data\":{\"song\":{\"list\":[]}}}";
                else if (!netEase && path == "/splcloud/fcgi-bin/smartbox_new.fcg")
                {
                    string key = query.Substring(query.IndexOf("key=", StringComparison.Ordinal) + 4);
                    bool complete = key == Title;
                    bool albumQuery = key == Album;
                    if (complete) Interlocked.Increment(ref FullTitleQueries);
                    else if (!albumQuery) Interlocked.Increment(ref BareTitleQueries);
                    object[] hints = NoQQMatch || albumQuery ? new object[0] : new object[] { new {
                        name = complete ? Title : "独立样例", singer = complete ? Artist : "Different artist", mid = "PlatformFixture" } };
                    object[] albums = albumQuery && FindQQAlbum ? new object[] { new {
                        name = Album, singer = "Various Artists", mid = "CompilationFixture" } } : new object[0];
                    body = json.Serialize(new { code = 0, data = new { song = new { itemlist = hints }, album = new { itemlist = albums } } });
                }
                else if (!netEase && query.Contains("get_song_detail_yqq"))
                {
                    Interlocked.Increment(ref DetailCalls);
                    body = json.Serialize(new { code = 0, catalog = new { code = 0, data = new { track_info = new {
                        mid = "PlatformFixture", title = Title, interval = 20,
                        album = new { title = WrongQQAlbum ? "Different album" : Album },
                        singer = new[] { new { name = Artist, mid = "PlatformSinger" } } } } } });
                }
                else if (!netEase && query.Contains("GetAlbumList"))
                    body = "{\"code\":0,\"catalog\":{\"code\":0,\"data\":{\"albumList\":[]}}}";
                else if (!netEase && query.Contains("GetAlbumSongList") && query.Contains("CompilationFixture"))
                {
                    Interlocked.Increment(ref AlbumTrackLists);
                    var songs = new[] { new { mid = "CompilationTrack", title = Title, artist = Artist },
                        new { mid = "OtherAlbumTrack", title = AmbiguousQQAlbumTracks ? Title : Title + " (Live)", artist = Artist },
                        new { mid = "AlbumCoverTrack", title = Title, artist = "Cover artist" } };
                    var tracks = songs.Select(song => new { songInfo = new { song.mid, song.title, interval = 20,
                        album = new { title = Album }, singer = new[] { new { name = song.artist } } } }).ToArray();
                    body = json.Serialize(new { code = 0, catalog = new { code = 0, data = new { songList = tracks } } });
                }
                else if (!netEase && path == "/lyric/fcgi-bin/fcg_query_lyric_new.fcg")
                    body = "{\"code\":0,\"lyric\":\"\",\"trans\":\"\"}";
                else if (!netEase && query.Contains("GetPlayLyricInfo"))
                {
                    Interlocked.Increment(ref NativeCalls);
                    body = json.Serialize(new { code = 0, lyrics = new { code = 0, data = new {
                        lyric = Convert.ToBase64String(Encoding.UTF8.GetBytes("[00:01]QQ original\n[00:05]QQ next")),
                        trans = Convert.ToBase64String(Encoding.UTF8.GetBytes("[00:01]QQ译文\n[00:05]QQ下一行")) } } });
                }
                else throw new InvalidOperationException("Unexpected isolation fixture route: " + path);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent(body, Encoding.UTF8, "application/json") });
            }
        }

        private static MusicSnapshot PlatformTrack(MusicPlayer player)
        {
            return new MusicSnapshot { Player = player, Title = PlatformHandler.Title, Artist = PlatformHandler.Artist,
                Album = PlatformHandler.Album, DurationSeconds = 20, HasTimeline = true, IsPlaying = true,
                PositionSeconds = 2, InterpolateTimeline = false };
        }

        private static async Task PlatformIsolationChecks()
        {
            string root = Path.GetFullPath(Path.GetTempPath());
            string directory = Path.Combine(root, "MusicBar-isolation-" + Guid.NewGuid().ToString("N"));
            using (var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            {
                CancellationToken token = cancellation.Token;
                try
                {
                    var qqTrack = PlatformTrack(MusicPlayer.QQMusic);
                    string qqDirectory = Path.Combine(directory, "qq");
                    var qqHandler = new PlatformHandler();
                    using (var repository = new LyricRepository(qqDirectory, qqHandler, true))
                    {
                        LyricDocument document = await repository.FindAsync(qqTrack, token).ConfigureAwait(false);
                        Check(document != null && document.HasTranslation && document.Lines[0].Text == "QQ original" &&
                            LrcParser.GetTranslationForLine(document, 0) == "QQ译文", "QQ native recording returns its original and translation together");
                        Check(qqHandler.FullTitleQueries == 1 && qqHandler.BareTitleQueries == 0 && qqHandler.DetailCalls == 1,
                            "complete parenthesized title discovers and verifies its own native record before bare suggestions");
                        Check(qqHandler.NativeCalls == 1 && qqHandler.NetEaseCalls == 0,
                            "QQ automatic lookup uses only QQ search, catalog and lyrics");
                    }
                    var offline = new PlatformHandler { RejectRequests = true };
                    using (var repository = new LyricRepository(qqDirectory, offline, true))
                    {
                        LyricDocument cached = repository.FindCached(qqTrack);
                        LyricDocument onlineCache = await repository.FindAsync(qqTrack, token).ConfigureAwait(false);
                        Check(cached != null && onlineCache != null && onlineCache.HasTranslation &&
                            onlineCache.Lines[0].Text == "QQ original" && LrcParser.GetTranslationForLine(onlineCache, 0) == "QQ译文" &&
                            offline.QQCalls == 0 && offline.NetEaseCalls == 0, "QQ original, translation and native binding survive an offline restart");
                    }
                    var netEaseHandler = new PlatformHandler();
                    using (var repository = new LyricRepository(Path.Combine(directory, "netease"), netEaseHandler, true))
                    {
                        LyricDocument document = await repository.FindAsync(PlatformTrack(MusicPlayer.NetEase), token).ConfigureAwait(false);
                        Check(document != null && document.Lines[0].Text == "NetEase original" && document.HasTranslation &&
                            netEaseHandler.NetEaseCalls == 2 && netEaseHandler.QQCalls == 0, "NetEase automatic lookup uses only NetEase search and lyrics");
                    }
                    var wrongAlbum = new PlatformHandler { WrongQQAlbum = true };
                    using (var repository = new LyricRepository(Path.Combine(directory, "wrong"), wrongAlbum, true))
                    {
                        LyricDocument document = await repository.FindAsync(qqTrack, token).ConfigureAwait(false);
                        Check(document == null && wrongAlbum.DetailCalls == 1 && wrongAlbum.NativeCalls == 0 && wrongAlbum.NetEaseCalls == 0,
                            "a same-title QQ record on another album cannot authorize lyric retrieval or another provider");
                    }
                    var compilation = new PlatformHandler { WrongQQAlbum = true, FindQQAlbum = true };
                    using (var repository = new LyricRepository(Path.Combine(directory, "compilation"), compilation, true))
                    {
                        LyricDocument document = await repository.FindAsync(qqTrack, token).ConfigureAwait(false);
                        Check(document != null && document.HasTranslation && compilation.AlbumTrackLists == 1 && compilation.NativeCalls == 1,
                            "QQ discovers a compilation credited to various artists and verifies the exact recording in its track list");
                        Check(repository.FindCached(qqTrack) != null, "QQ compilation tracks preserve the verified offline binding");
                    }
                    var ambiguous = new PlatformHandler { NoQQMatch = true, FindQQAlbum = true, AmbiguousQQAlbumTracks = true };
                    using (var repository = new LyricRepository(Path.Combine(directory, "ambiguous-compilation"), ambiguous, true))
                    {
                        LyricDocument document = await repository.FindAsync(qqTrack, token).ConfigureAwait(false);
                        Check(document == null && ambiguous.AlbumTrackLists == 1 && ambiguous.NativeCalls == 0,
                            "QQ does not pick between equally matching recordings in the discovered album");
                    }
                    // Represent an old release's cross-provider binding on disk.
                    // Seed the lyric through its own provider, then write only the
                    // historical match format so the production reader must reject it.
                    string legacyDirectory = Path.Combine(directory, "legacy");
                    using (var seed = new LyricRepository(legacyDirectory, new PlatformHandler()))
                        await seed.FetchAsync(new LyricSearchResult { Player = MusicPlayer.NetEase, Id = "7000123",
                            Title = PlatformHandler.Title, Artist = PlatformHandler.Artist, Album = PlatformHandler.Album,
                            DurationSeconds = 20 }, token).ConfigureAwait(false);
                    string matchDirectory = Path.Combine(legacyDirectory, "lyric-match-v1");
                    Directory.CreateDirectory(matchDirectory);
                    string matchName;
                    using (var hash = System.Security.Cryptography.SHA256.Create())
                        matchName = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(qqTrack.TrackKey))).Replace("-", "").ToLowerInvariant() + ".xml";
                    using (var writer = XmlWriter.Create(Path.Combine(matchDirectory, matchName), new XmlWriterSettings { Encoding = new UTF8Encoding(false) }))
                    {
                        writer.WriteStartElement("match"); writer.WriteAttributeString("version", "1"); writer.WriteAttributeString("trackKey", qqTrack.TrackKey);
                        writer.WriteAttributeString("observedDuration", "20"); writer.WriteAttributeString("player", "NetEase"); writer.WriteAttributeString("id", "7000123");
                        writer.WriteAttributeString("title", PlatformHandler.Title); writer.WriteAttributeString("artist", PlatformHandler.Artist);
                        writer.WriteAttributeString("album", PlatformHandler.Album); writer.WriteAttributeString("duration", "20"); writer.WriteEndElement();
                    }
                    var noMatch = new PlatformHandler { NoQQMatch = true };
                    using (var repository = new LyricRepository(legacyDirectory, noMatch, true))
                    {
                        Check(repository.FindCached(qqTrack) == null, "an old QQ-to-NetEase cache binding is ignored offline");
                        LyricDocument document = await repository.FindAsync(qqTrack, token).ConfigureAwait(false);
                        Check(document == null && noMatch.QQCalls > 0 && noMatch.NetEaseCalls == 0 && noMatch.NativeCalls == 0,
                            "QQ with no matching native record keeps searching QQ without using an old cross-provider cache or NetEase requests");
                    }
                }
                finally
                {
                    cancellation.Cancel();
                    string target = Path.GetFullPath(directory);
                    if (!target.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Invalid isolation fixture cleanup path.");
                    if (Directory.Exists(target)) Directory.Delete(target, true);
                }
            }
        }

        private sealed class CacheHandler : HttpMessageHandler
        {
            internal int Calls;
            internal bool RejectRequests, BlockLyrics;
            internal readonly TaskCompletionSource<bool> LyricsStarted = new TaskCompletionSource<bool>();
            internal readonly TaskCompletionSource<bool> ReleaseLyrics = new TaskCompletionSource<bool>();
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                Interlocked.Increment(ref Calls);
                if (RejectRequests) throw new InvalidOperationException("Offline cache attempted a network request.");
                string query = Uri.UnescapeDataString(request.RequestUri.Query), body;
                if (query.Contains("DoSearchForQQMusicDesktop"))
                    body = "{\"code\":0,\"request\":{\"code\":0,\"data\":{\"body\":{\"song\":{\"list\":[{\"mid\":\"PersistentFixture\",\"title\":\"Cache fixture\",\"interval\":10,\"album\":{\"title\":\"Cache album\"},\"singer\":[{\"name\":\"Cache artist\"}]}]}}}}}";
                else if (request.RequestUri.Host == "music.163.com" && request.RequestUri.AbsolutePath == "/api/search/get/web")
                    body = "{\"code\":200,\"result\":{\"songs\":[{\"id\":123455,\"name\":\"Cache fixture\",\"duration\":10000,\"album\":{\"name\":\"Cache album\"},\"artists\":[{\"name\":\"Cache artist\"}]}]}}";
                else
                {
                    bool netEaseLyric = request.RequestUri.Host == "music.163.com" && request.RequestUri.AbsolutePath == "/api/song/lyric";
                    bool qqOrdinaryLyric = request.RequestUri.Host == "c.y.qq.com" && request.RequestUri.AbsolutePath == "/lyric/fcgi-bin/fcg_query_lyric_new.fcg";
                    bool qqWordLyric = request.RequestUri.Host == "u.y.qq.com" && query.Contains("GetPlayLyricInfo");
                    if (!netEaseLyric && !qqOrdinaryLyric && !qqWordLyric)
                        throw new InvalidOperationException("Unexpected cache fixture request: " + request.RequestUri.AbsolutePath);
                    if (BlockLyrics)
                    {
                        LyricsStarted.TrySetResult(true);
                        var cancelled = new TaskCompletionSource<bool>();
                        using (token.Register(delegate { cancelled.TrySetCanceled(); }))
                        {
                            await Task.WhenAny(ReleaseLyrics.Task, cancelled.Task).ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                        }
                    }
                    if (netEaseLyric)
                        body = "{\"code\":200,\"lrc\":{\"lyric\":\"[00:01]First line\\n[00:05]Next line\"},\"tlyric\":{\"lyric\":\"[00:01]第一行\\n[00:05]下一行\"}}";
                    else if (qqWordLyric)
                        body = new JavaScriptSerializer().Serialize(new { code = 0, lyrics = new { code = 0, data = new {
                            lyric = Convert.ToBase64String(Encoding.UTF8.GetBytes("[1000,3000]First line(1000,3000)\n[5000,3000]Next line(5000,3000)")),
                            trans = Convert.ToBase64String(Encoding.UTF8.GetBytes("[00:01]第一行\n[00:05]下一行")) } } });
                    else body = new JavaScriptSerializer().Serialize(new { code = 0,
                        lyric = Convert.ToBase64String(Encoding.UTF8.GetBytes("[00:01]First line\n[00:05]Next line")),
                        trans = Convert.ToBase64String(Encoding.UTF8.GetBytes("[00:01]第一行\n[00:05]下一行")) });
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            }
        }

        private static async Task EmbeddedCaptionChecks()
        {
            const string lrc = "[00:01]Clear the sky\n[00:01.80]天空放晴\n[00:02]Wait for dawn\n[00:03.49]等待黎明\n" +
                "[00:03.50]Stay beside me\n[00:04.70]留在我的身边\n[00:05]We will go\n[00:06.90]我们会出发";
            const string translation = "[00:01.01]天空放晴\n[00:02.02]等待黎明\n[00:03.36]留在我的身边\n[00:05.01]我们会出发";
            const string words = "[1000,800]Clear the sky(1000,800)\n[1800,200]天空放晴(1800,200)\n" +
                "[2000,1490]Wait for dawn(2000,1490)\n[3490,10]等待黎明(3490,10)\n" +
                "[3500,1200]Stay beside (3500,650)me(4150,550)\n[4700,300]留在我的身边(4700,300)\n" +
                "[5000,1900]We will go(5000,1900)\n[6900,300]我们会出发(6900,300)";
            const string packed = "[00:00]作词：测试\n[00:01]最初のことば\n[00:01.70]最初的话\n[00:03]朝を待つ\n[00:04.22]等待清晨\n" +
                "[00:05]遠い街まで\n[00:05.90]到遥远的城市\n[00:08]道を歩いて\n[00:09.52]沿路而行\n" +
                "[00:11]もう迷わない\n[00:11.81]不再迷惘\n[00:14]ここで歌おう\n[00:15.16]就在此放歌\n[00:18]";
            var implicitLyrics = LrcParser.Parse(packed);
            LrcParser.EnsureTranslation(implicitLyrics);
            Check(implicitLyrics.HasEmbeddedTranslation && implicitLyrics.Lines.Count == 8 &&
                implicitLyrics.Lines[0].Text == "作词：测试" && implicitLyrics.Lines[7].Text == "" &&
                implicitLyrics.Lines[3].Text == "遠い街まで" &&
                LrcParser.GetTranslationForLine(implicitLyrics, 3) == "到遥远的城市",
                "packed Japanese and Chinese lines keep credits, breaks and original onsets");
            var duet = LrcParser.Parse(lrc);
            LrcParser.EnsureTranslation(duet);
            Check(duet.Lines.Count == 8 && !duet.HasTranslation, "a short bilingual duet remains on its original timeline");
            var sungDuet = LrcParser.Parse(lrc + "\n[00:08]I sing aloud\n[00:08.95]我放声歌唱\n[00:11]You sing again\n[00:12.60]你再次放声");
            LrcParser.ApplyWordTiming(sungDuet, words, false);
            LrcParser.EnsureTranslation(sungDuet);
            Check(sungDuet.Lines.Count == 12 && !sungDuet.HasTranslation, "independently timed bilingual singing preserves both parts");
            var sameScript = LrcParser.Parse("[00:01]Good morning\n[00:02]Bonjour\n[00:03]Good evening\n[00:04]Bonsoir\n[00:05]Take care\n[00:06]Prends soin de toi");
            sameScript.Translation = "[00:01]Bonjour\n[00:03]Bonsoir\n[00:05]Prends soin de toi";
            LrcParser.EnsureTranslation(sameScript);
            Check(sameScript.Lines.Count == 3 && LrcParser.GetTranslationForLine(sameScript, 2) == "Prends soin de toi",
                "separate translation confirms packed rows even when both languages share a writing system");

            string directory = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "scratch", "root-checks",
                "packed-" + Guid.NewGuid().ToString("N")));
            using (var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            {
                var store = new SettingsStore(directory);
                string networkResults = Path.Combine(directory, "qq");
                var fixture = new PackedCaptionHandler(lrc, translation, words);
                var track = new LyricSearchResult { Player = MusicPlayer.QQMusic, Id = "PackedCaptionFixture",
                    Title = "Packed fixture", Artist = "Fixture artist", DurationSeconds = 12 };
                using (var repository = new LyricRepository(networkResults, fixture, true))
                {
                    var original = await repository.FetchAsync(track, cancellation.Token).ConfigureAwait(false);
                    Check(original.Lines.Count == 8 && !original.HasTranslation,
                        "QQ ordinary lyrics can play while the native translation is pending");
                    fixture.Release.TrySetResult(true);
                    while (original.CompletedDocument == null)
                        await Task.Delay(20, cancellation.Token).ConfigureAwait(false);
                    var ready = original.CompletedDocument;
                    Check(ready.Lines.Count == 4 && ready.Lines[2].Words.Count == 2 && Math.Abs(ready.Lines[2].EndSeconds - 4.7) < .001 &&
                        LrcParser.GetTranslationForLine(ready, 2) == "留在我的身边",
                        "late QQ completion publishes the normalized timeline with the right line's original word marks");
                }

                // Recreate the previous release's mapping, with the caption
                // attached to the preceding packed row instead of its original.
                var cache = new XmlDocument { XmlResolver = null };
                cache.LoadXml("<lyrics version='1' player='QQMusic'><lrc/><translation/><wordTiming/><wordTimingChecked>true</wordTimingChecked></lyrics>");
                var root = cache.DocumentElement;
                root.SetAttribute("id", track.Id);
                root.SelectSingleNode("lrc").InnerText = lrc;
                root.SelectSingleNode("translation").InnerText = translation;
                root.SelectSingleNode("wordTiming").InnerText = words;
                var legacy = cache.CreateElement("translationAligned");
                foreach (var line in LrcParser.Parse(lrc).Lines)
                {
                    var row = cache.CreateElement("line");
                    row.SetAttribute("seconds", line.Seconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    if (Math.Abs(line.Seconds - 3.49) < .001) row.InnerText = "留在我的身边";
                    legacy.AppendChild(row);
                }
                root.AppendChild(legacy);
                string cacheFolder = Path.Combine(store.DataDirectory, "lyric-cache-v1");
                Directory.CreateDirectory(cacheFolder);
                string cacheName = Path.GetFileName(Directory.GetFiles(Path.Combine(networkResults, "lyric-cache-v1"), "*.xml")[0]);
                string cachePath = Path.Combine(cacheFolder, cacheName);
                File.WriteAllText(cachePath, cache.OuterXml, new UTF8Encoding(false));

                var offline = new CacheHandler { RejectRequests = true };
                using (var repository = new LyricRepository(store.DataDirectory, offline))
                {
                    var cached = await repository.FetchAsync(track, cancellation.Token).ConfigureAwait(false);
                    Check(cached.HasEmbeddedTranslation && cached.Lines.Count == 4 && cached.Lines[2].Words.Count == 2 && offline.Calls == 0,
                        "existing QQ cache is re-paired from raw lyrics without redownloading");
                    using (var controller = new LyricController(new AppSettings { OnlineLyrics = false, DesktopCardEnabled = true }, store, repository))
                    {
                        controller.ApplyDocument(cached);
                        foreach (double position in new[] { 3.51, 4.69, 4.71, 4.99 })
                        {
                            controller.SeekManual(position);
                            Check(controller.Current == "Stay beside me" && controller.CurrentTranslation == "留在我的身边",
                                "original and translation survive the old caption boundary at " + position);
                        }
                        controller.SeekManual(5);
                        Check(controller.Current == "We will go" && controller.CurrentTranslation == "我们会出发",
                            "the next original and translation advance together");
                    }
                }
                Check(store.SaveOverride("packed-manual", implicitLyrics), "save normalized lyrics with no separate translation field");
                var restored = store.LoadOverride("packed-manual");
                LrcParser.EnsureTranslation(restored);
                Check(restored != null && restored.Lines.Count == 8 && LrcParser.GetTranslationForLine(restored, 3) == "到遥远的城市",
                    "a normalized manual override keeps embedded translations when reopened");
            }
        }

        private sealed class PackedCaptionHandler : HttpMessageHandler
        {
            private readonly string lrc, translation, words;
            internal readonly TaskCompletionSource<bool> Release = new TaskCompletionSource<bool>();

            internal PackedCaptionHandler(string lrc, string translation, string words)
            { this.lrc = lrc; this.translation = translation; this.words = words; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                object response = new { code = 0, lyric = Encode(lrc), trans = "" };
                if (request.RequestUri.Host == "u.y.qq.com")
                {
                    using (token.Register(() => Release.TrySetCanceled()))
                        await Release.Task.ConfigureAwait(false);
                    response = new { code = 0, lyrics = new { code = 0, data = new { lyric = Encode(words), trans = Encode(translation) } } };
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent(new JavaScriptSerializer().Serialize(response), Encoding.UTF8, "application/json") };
            }

            private static string Encode(string text) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(text)); }
        }

        private static MusicSnapshot CacheTrack()
        {
            // Cache persistence is independent of QQ's short provider-race deadline.
            // Use the unbounded ordinary match path with an entirely local handler.
            return new MusicSnapshot { Player = MusicPlayer.NetEase, Title = "Cache fixture", Artist = "Cache artist",
                Album = "Cache album", DurationSeconds = 10, HasTimeline = true, IsPlaying = true,
                PositionSeconds = 2, InterpolateTimeline = false };
        }

        private static async Task PersistentCacheChecks()
        {
            string root = Path.GetFullPath(Path.GetTempPath());
            // Leave room for atomic-write suffixes under Framework MAX_PATH
            // even when a release checkout has a longer directory name.
            string directory = Path.Combine(root, "MusicBar-cache-" + Guid.NewGuid().ToString("N"));
            var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            CancellationToken token = cancellation.Token;
            try
            {
                var store = new SettingsStore(directory); var track = CacheTrack();
                var seed = new CacheHandler();
                using (var repository = new LyricRepository(store.DataDirectory, seed))
                {
                    var document = await repository.FindAsync(track, token).ConfigureAwait(false);
                    Check(document.HasTimedLyrics && document.HasTranslation, "successful original and translation are stored before exit");
                    await repository.FetchAsync(new LyricSearchResult { Player = MusicPlayer.NetEase, Id = "123456",
                        Title = "Exact cache", Artist = "Cache artist", Album = "Cache album", DurationSeconds = 10 }, token).ConfigureAwait(false);
                }
                // Keep QQ persistence coverage without involving automatic lookup's
                // production wall-clock budget in this filesystem/cache check.
                var qqTrack = new LyricSearchResult { Player = MusicPlayer.QQMusic, Id = "PersistentFixture",
                    Title = "Cache fixture", Artist = "Cache artist", Album = "Cache album", DurationSeconds = 10 };
                string qqDirectory = Path.Combine(directory, "qq");
                using (var repository = new LyricRepository(qqDirectory, new CacheHandler()))
                {
                    var document = await repository.FetchAsync(qqTrack, token).ConfigureAwait(false);
                    Check(document.HasTimedLyrics && document.HasTranslation, "QQ cache is seeded through its explicit lyric endpoint");
                }
                var qqOffline = new CacheHandler { RejectRequests = true };
                using (var repository = new LyricRepository(qqDirectory, qqOffline))
                {
                    var document = await repository.FetchAsync(qqTrack, token).ConfigureAwait(false);
                    Check(document.HasTimedLyrics && document.HasTranslation && document.Source.Contains("缓存") && qqOffline.Calls == 0,
                        "QQ original and translation survive restart without a network request");
                }
                foreach (string folder in new[] { "lyric-cache-v1", "lyric-match-v1" })
                    foreach (string file in Directory.GetFiles(Path.Combine(store.DataDirectory, folder), "*.xml"))
                    {
                        if (folder == "lyric-cache-v1")
                        {
                            var xml = new XmlDocument { XmlResolver = null }; xml.Load(file);
                            xml.DocumentElement.SetAttribute("translationCheckedUtc", "2000-01-01T00:00:00Z");
                            xml.DocumentElement.SelectSingleNode("wordTimingChecked").InnerText = "false"; xml.Save(file);
                        }
                        File.SetLastWriteTimeUtc(file, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
                    }
                var offline = new CacheHandler { RejectRequests = true };
                using (var repository = new LyricRepository(store.DataDirectory, offline, true))
                {
                    var cached = repository.FindCached(track);
                    Check(cached != null && cached.HasTimedLyrics && cached.HasTranslation && cached.Source.Contains("缓存") && offline.Calls == 0,
                        "cache and recording binding survive restart and age without any enrichment request");
                    var exact = repository.FindCached(new MusicSnapshot { Player = MusicPlayer.NetEase, Title = "Exact cache", PlatformTrackId = "123456" });
                    Check(exact != null && exact.HasTimedLyrics && offline.Calls == 0, "native NetEase ID reads persistent lyrics entirely offline");
                    foreach (int mismatch in new[] { 0, 1, 2 })
                    {
                        var changed = CacheTrack();
                        if (mismatch == 0) changed.DurationSeconds = 30;
                        else if (mismatch == 1) changed.Album = "Different album";
                        else changed.Artist = "Different artist";
                        Check(repository.FindCached(changed) == null, "persistent cache still rejects a different recording identity " + mismatch);
                    }
                    var settings = new AppSettings { OnlineLyrics = false, HideInstrumental = false };
                    using (var controller = new LyricController(settings, store, repository))
                    {
                        var incomplete = CacheTrack(); incomplete.DurationSeconds = 0; incomplete.HasTimeline = false;
                        controller.ApplySnapshot(incomplete, DateTime.UtcNow);
                        Check(controller.Document == null && offline.Calls == 0, "incomplete offline metadata does not guess a cached recording");
                        controller.ApplySnapshot(track, DateTime.UtcNow);
                        Check(controller.Current == "First line" && controller.CurrentTranslation == "第一行" && offline.Calls == 0,
                            "late reliable timeline enables cached original and translation while online lyrics are disabled");
                        store.Save(settings); store.SaveOverride("preserved-manual", LrcParser.Parse("[00:01]Imported lyric"));
                        string lyricDirectory = Path.Combine(store.DataDirectory, "lyric-cache-v1");
                        File.WriteAllText(Path.Combine(lyricDirectory, "unfinished.tmp"), "pending");
                        File.WriteAllText(Path.Combine(lyricDirectory, "keep.txt"), "unrelated");
                        Directory.CreateDirectory(Path.Combine(lyricDirectory, "nested"));
                        File.WriteAllText(Path.Combine(lyricDirectory, "nested", "keep.xml"), "nested unrelated file");
                        var info = repository.GetCacheInfo();
                        Check(info.LyricCount == 2 && info.MatchCount == 1 && info.TotalBytes > 0, "cache stats count stored lyrics, recording bindings and byte size");
                        var visible = controller.Document; string current = controller.Current;
                        var cleared = controller.ClearLyricCache();
                        Check(cleared.DeletedFiles == 4 && cleared.FailedFiles == 0 && repository.GetCacheInfo().LyricCount == 0 && repository.GetCacheInfo().MatchCount == 0,
                            "manual clear removes only cached XML and unfinished cache files");
                        Check(ReferenceEquals(controller.Document, visible) && controller.Current == current && controller.CurrentTranslation == "第一行",
                            "clearing disk cache preserves the current on-screen original and translation");
                        Check(store.LoadOverride("preserved-manual") != null && File.Exists(Path.Combine(store.DataDirectory, "settings.json")) &&
                            File.Exists(Path.Combine(lyricDirectory, "keep.txt")) && File.Exists(Path.Combine(lyricDirectory, "nested", "keep.xml")),
                            "clear preserves settings, manually saved/imported lyrics, unrelated files and nested folders");
                        var manual = LrcParser.Parse("[00:01]Manual first\n[00:05]Manual next");
                        controller.ApplyDocument(manual); controller.SeekManual(2); controller.ToggleManual();
                        controller.ClearLyricCache();
                        Check(controller.Document == manual && controller.ManualMode && controller.ManualPlaying && controller.Current == "Manual first",
                            "cache clear preserves a manually chosen document and its playback clock");
                    }
                }
                var blocked = new CacheHandler { BlockLyrics = true };
                using (var repository = new LyricRepository(Path.Combine(directory, "inflight"), blocked))
                {
                    var pending = repository.FindAsync(CacheTrack(), token);
                    Check(await Task.WhenAny(blocked.LyricsStarted.Task, Task.Delay(10000, token)).ConfigureAwait(false) == blocked.LyricsStarted.Task,
                        "in-flight cache fixture reaches the lyric request");
                    repository.ClearCache(); blocked.ReleaseLyrics.TrySetResult(true);
                    var document = await pending.ConfigureAwait(false);
                    Check(document.HasTimedLyrics && repository.GetCacheInfo().LyricCount == 0 && repository.GetCacheInfo().MatchCount == 0,
                        "a fetch begun before manual clear cannot recreate either lyric files or recording bindings");
                    blocked.BlockLyrics = false;
                    document = await repository.FindAsync(CacheTrack(), token).ConfigureAwait(false);
                    Check(document.HasTimedLyrics && repository.GetCacheInfo().LyricCount == 1 && repository.GetCacheInfo().MatchCount == 1,
                        "new online requests can cache normally after a clear");
                    string locked = Path.Combine(directory, "inflight", "lyric-cache-v1", "locked.xml");
                    File.WriteAllText(locked, "locked");
                    using (var held = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        var result = repository.ClearCache();
                        Check(result.FailedFiles == 1 && result.DeletedFiles == 2, "clear reports locked files while removing other cache entries");
                    }
                }
            }
            finally
            {
                cancellation.Cancel(); cancellation.Dispose();
                string target = Path.GetFullPath(directory);
                if (!target.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Invalid cache test cleanup path.");
                if (Directory.Exists(target)) Directory.Delete(target, true);
            }
        }
    }
}
