using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Windows.Forms;

namespace MusicBar
{
    internal static class OverlayChecks
    {
        private static int _checks;

        private static void CharacterLimitRendering()
        {
            using (var overlay = new LyricOverlay())
            {
                var settings = new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false, ShowTranslation = true, MaxCharactersPerLine = 3, KaraokeEnabled = false };
                overlay.UpdateSettings(settings);
                overlay.SetLyrics("一二三四五六七八九十", "下一行较长歌词", "甲乙丙丁戊己庚辛", true);
                overlay.SetLineTiming("character-limit", 10, false);
                overlay.SetKaraokeProgress(.45, .65);
                using (var bitmap = CurrentBitmap(overlay, 420, 72))
                {
                    Check((string)PrivateField(PrivateField(overlay, "_currentLine"), "_text") == "三四五", "The rendered original obeys the paired character limit independently of karaoke coloring.");
                    Check((string)PrivateField(PrivateField(overlay, "_secondLine"), "_text") == "丙丁", "Different-length original and translation display the same paired page.");
                    SaveDark(bitmap, "overlay-character-limit.png");
                }
                overlay.SetKaraokeProgress(.45, .05);
                using (var bitmap = CurrentBitmap(overlay, 420, 72))
                    Check((string)PrivateField(PrivateField(overlay, "_secondLine"), "_text") == "丙丁", "Changing translated progress cannot advance its displayed page independently.");
                overlay.SetKaraokeProgress(.05, .05);
                using (var bitmap = CurrentBitmap(overlay, 420, 72))
                    Check((string)PrivateField(PrivateField(overlay, "_currentLine"), "_text") == "一二" &&
                        (string)PrivateField(PrivateField(overlay, "_secondLine"), "_text") == "甲乙", "Seeking backward updates both displayed rows without modifying source lyrics.");
                settings.MaxCharactersPerLine = 0; overlay.UpdateSettings(settings);
                using (var bitmap = CurrentBitmap(overlay, 420, 72))
                    Check((string)PrivateField(PrivateField(overlay, "_currentLine"), "_text") == "一二三四五六七八九十", "Turning off the limit restores the complete original lyric.");
                settings.MaxCharactersPerLine = 3; overlay.UpdateSettings(settings);
                overlay.SetLineTiming("", double.NaN, false);
                overlay.SetLyrics("Ref:rain · Aimer (エメ)", "", "", true);
                using (var bitmap = CurrentBitmap(overlay, 420, 72))
                    Check((string)PrivateField(PrivateField(overlay, "_currentLine"), "_text") == "Ref:rain · Aimer (エメ)", "Song information remains complete while lyrics are unavailable.");
                settings.MaxCharactersPerLine = 0; overlay.UpdateSettings(settings);
                foreach (string text in new[] { "Blue · 夜明け", "별빛", "Été", "Луна", "ضوء القمر", "אור ירח", "चाँदनी", "แสงจันทร์" })
                {
                    overlay.SetLyrics(text, "", "", true);
                    using (var bitmap = CurrentBitmap(overlay, 420, 72))
                    {
                        object drawing = PrivateField(overlay, "_currentLine");
                        bool rtl = text == "ضوء القمر" || text == "אור ירח";
                        Check((string)PrivateField(drawing, "_text") == text &&
                            ((SizeF)PrivateField(drawing, "_glyphSize")).Width > 0 && (bool)PrivateField(drawing, "_rightToLeft") == rtl,
                            "Multilingual overlay preserves the original and lays out the expected reading direction: " + text);
                    }
                }
            }
        }

        private static void VerifyTibetanRendering()
        {
            try { using (var family = new FontFamily("Microsoft Himalaya")) { } }
            catch (ArgumentException)
            {
                Console.WriteLine("Tibetan font comparison omitted: Microsoft Himalaya is not installed.");
                return;
            }
            const string original = "བོད་ཡིག་གི་ཚོད་ལྟ།";
            const string translation = "藏文原文与中文译文一起显示";
            foreach (bool bold in new[] { false, true })
            using (var overlay = new LyricOverlay())
            {
                var settings = new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false,
                    TwoLines = false, ShowTranslation = true, LongLineScroll = false, FontSize = 19,
                    FontFamily = "Microsoft YaHei UI", TranslationFontFamily = "Microsoft YaHei UI", BoldLyrics = bold };
                overlay.UpdateSettings(settings);
                overlay.SetLyrics(original, "", translation, true);
                overlay.SetLineTiming("tibetan-fixture", 10, false);
                overlay.SetKaraokeProgress(.4, .4);
                using (Bitmap fallback = CurrentBitmap(overlay, 600, 72))
                {
                    Check(VisiblePixelCount(fallback, new Rectangle(4, 2, 592, 32)) > 150 &&
                        VisiblePixelCount(fallback, new Rectangle(4, 38, 592, 32)) > 150,
                        "Tibetan original and Chinese translation both paint visible glyphs.");
                    settings.FontFamily = "Microsoft Himalaya"; overlay.UpdateSettings(settings);
                    using (Bitmap explicitTibetan = CurrentBitmap(overlay, 600, 72))
                    {
                        Check(PixelDifference(fallback, explicitTibetan, new Rectangle(0, 0, 600, 36)) == 0,
                            "A default font without Tibetan glyphs renders the same shaped text as the installed Tibetan font.");
                        Check(PixelDifference(fallback, explicitTibetan, new Rectangle(0, 36, 600, 36)) == 0,
                            "Choosing a Tibetan original font preserves the independently selected Chinese translation font.");
                    }
                    settings.FontFamily = "Mistral"; overlay.UpdateSettings(settings);
                    using (Bitmap latinFallback = CurrentBitmap(overlay, 600, 72))
                        Check(PixelDifference(fallback, latinFallback, new Rectangle(0, 0, 600, 72)) == 0,
                            "A Latin-only custom font also falls back for Tibetan without changing Chinese translation.");
                    Check(settings.FontFamily == "Mistral" && settings.TranslationFontFamily == "Microsoft YaHei UI" &&
                        (string)PrivateField(PrivateField(overlay, "_currentLine"), "_text") == original,
                        "Script fallback preserves the user's font choices and complete Tibetan source text.");
                    CheckMargins(fallback);
                    SaveDark(fallback, bold ? "overlay-tibetan-bilingual-bold.png" : "overlay-tibetan-bilingual.png");
                }
            }
        }

        [STAThread]
        public static int Main(string[] arguments)
        {
            try
            {
                bool renderOnly = Array.IndexOf(arguments, "--render-only") >= 0;
                bool animationOnly = Array.IndexOf(arguments, "--animation-only") >= 0;
                Run(!renderOnly && !animationOnly, !renderOnly);
                Console.WriteLine("Overlay geometry / alpha rendering: " + _checks + " checks passed.");
                return 0;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception.ToString());
                return 1;
            }
        }

        internal static void Run(bool includeMouseChecks = true, bool includeAnimationChecks = true)
        {
            VerifyTrayWeather();
            CharacterLimitRendering();
            VerifyTibetanRendering();
            AppSettings settings = new AppSettings { AuthorWatermarkDismissed = true };
            TaskbarSnapshot bar = BottomBar(1920, 1080, 48, 1);
            List<Rectangle> controls = new List<Rectangle>
            {
                new Rectangle(0, 1032, 180, 48),
                new Rectangle(700, 1032, 550, 48),
                new Rectangle(1600, 1032, 320, 48)
            };
            OverlayLayout left = TaskbarGeometry.Calculate(bar, settings, controls);
            Check(left.Bounds.X == 188 && left.Bounds.Width == 420, "Left lyrics must begin after weather and keep the requested width.");
            CheckSafe(bar, left, controls);
            settings.Alignment = "right";
            OverlayLayout right = TaskbarGeometry.Calculate(bar, settings, controls);
            Check(right.Bounds.X == 1258 && right.Bounds.Width == 334, "Right lyrics must use the right free gap and shrink before the tray.");
            CheckSafe(bar, right, controls);
            settings.Alignment = "center";
            CheckSafe(bar, TaskbarGeometry.Calculate(bar, settings, controls), controls);
            settings.Alignment = "left";
            settings.HorizontalOffset = 4000;
            OverlayLayout shifted = TaskbarGeometry.Calculate(bar, settings, controls);
            Check(shifted.Bounds.X == 1512 && shifted.Bounds.Width == 80 && shifted.PositionClamped, "A large offset must reach the last safe gap rather than remain locked in the first.");
            CheckSafe(bar, shifted, controls);
            VerifyDirectionalOffsets(bar, controls);
            VerifyButtonNudges(bar, controls);

            settings.HorizontalOffset = 0;
            TaskbarSnapshot narrow = BottomBar(1280, 720, 48, 1);
            List<Rectangle> crowded = new List<Rectangle>
            {
                new Rectangle(0, 672, 180, 48),
                new Rectangle(420, 672, 600, 48),
                new Rectangle(1050, 672, 230, 48)
            };
            OverlayLayout small = TaskbarGeometry.Calculate(narrow, settings, crowded);
            Check(small.Bounds.Width == 224, "A narrow screen should shorten lyrics within the remaining gap.");
            CheckSafe(narrow, small, crowded);
            Check(TaskbarGeometry.Calculate(narrow, settings, new List<Rectangle> { narrow.Bounds }).Bounds.IsEmpty, "A full taskbar must hide the lyrics.");

            TaskbarSnapshot scaled = BottomBar(2880, 1620, 72, 1.5f);
            List<Rectangle> scaledControls = new List<Rectangle>
            {
                new Rectangle(0, 1548, 270, 72),
                new Rectangle(1050, 1548, 825, 72),
                new Rectangle(2400, 1548, 480, 72)
            };
            OverlayLayout dpi = TaskbarGeometry.Calculate(scaled, settings, scaledControls);
            Check(dpi.Bounds.X == 282 && dpi.Bounds.Width == 630 && dpi.Bounds.Height == 72, "150% DPI should scale dimensions in physical pixels.");
            CheckSafe(scaled, dpi, scaledControls);

            TaskbarSnapshot secondary = BottomBar(1920, 1080, 48, 1);
            secondary.Bounds.Offset(-1920, -300);
            secondary.MonitorBounds.Offset(-1920, -300);
            secondary.WorkingArea.Offset(-1920, -300);
            List<Rectangle> secondaryControls = new List<Rectangle>();
            foreach (Rectangle rectangle in controls) { Rectangle moved = rectangle; moved.Offset(-1920, -300); secondaryControls.Add(moved); }
            CheckSafe(secondary, TaskbarGeometry.Calculate(secondary, settings, secondaryControls), secondaryControls);

            TaskbarSnapshot vertical = new TaskbarSnapshot { Bounds = new Rectangle(0, 0, 48, 1080), MonitorBounds = new Rectangle(0, 0, 1920, 1080), WorkingArea = new Rectangle(48, 0, 1872, 1080), Scale = 1, Horizontal = false, Edge = 0 };
            List<Rectangle> verticalControls = new List<Rectangle> { new Rectangle(0, 0, 48, 96), new Rectangle(0, 850, 48, 230) };
            OverlayLayout turned = TaskbarGeometry.Calculate(vertical, settings, verticalControls);
            Check(turned.Rotate && turned.Bounds.Width == 48 && turned.Bounds.Height == 420, "A vertical taskbar must rotate text within its width.");
            CheckSafe(vertical, turned, verticalControls);

            VerifyFullscreenGeometry();

            settings.FollowTaskbar = false;
            settings.VerticalOffset = 2000;
            OverlayLayout floating = TaskbarGeometry.Calculate(bar, settings, controls);
            Check(floating.Bounds.Bottom <= bar.Bounds.Top && bar.MonitorBounds.Contains(floating.Bounds), "The explicit floating mode must remain above a bottom taskbar.");
            VerifyPreview();
            VerifyGradientRendering();
            VerifyGradientScrollRendering();
            VerifyAuthorWatermarkRendering();
            VerifyScrollState();
            VerifyLongLineRendering();
            VerifyNearFitRendering();
            if (includeAnimationChecks) VerifyAnimationScheduler();
            if (includeMouseChecks)
            {
                VerifyMouseGestures();
                VerifyNativeCursorPolling();
            }
            else Console.WriteLine("Native mouse checks omitted.");
        }

        private static void VerifyScrollState()
        {
            LyricScrollState state = new LyricScrollState();
            state.Reset(0);
            state.Configure(200, 40, 0);
            state.Advance(.49, double.NaN);
            Check(state.Offset == 0 && !state.IsMoving, "A long line must hold its beginning for half a second.");
            state.Advance(3, double.NaN);
            Check(Math.Abs(state.Offset - 100) < .01 && state.IsMoving, "Unknown-duration lyrics must move smoothly at the default speed.");
            double paused = state.Offset;
            state.Advance(3, double.NaN);
            Check(state.Offset == paused, "Frozen playback time must freeze the scroll position.");
            state.Advance(5.5, double.NaN);
            Check(Math.Abs(state.Offset - 200) < .01 && !state.IsMoving, "The first traversal must reveal the complete tail.");
            state.Configure(200, 40, 5.5);
            state.Advance(6.5, double.NaN);
            Check(state.Offset == 200, "Reapplying identical geometry must not restart the final hold.");
            state.Advance(6.71, double.NaN);
            Check(state.Offset == 200 && !state.IsMoving && double.IsPositiveInfinity(state.NextWakeSeconds),
                "A completed line must stay at its ending without scheduling another traversal.");
            state.Advance(3600, double.NaN);
            Check(state.Offset == 200 && !state.IsMoving, "Even a long delayed tick must not repeat a completed line.");
            state.Reset(7);
            Check(state.Offset == 0 && state.LastTime == 7, "A new lyric must reset to its beginning.");
            state.Configure(400, 40, 7);
            state.Advance(9.8, 11);
            Check(Math.Abs(state.Offset - 400) < .01, "Timed lyrics must reach the tail early enough for the final 1.2-second hold.");
            state.Advance(10.9, 11);
            Check(state.Offset == 400, "The accelerated traversal must still keep the full final hold.");
            state.Configure(500, 40, 10.9);
            Check(state.Offset == 500, "Resizing at the tail must keep the final words visible.");
            state.Configure(0, 40, 10.9);
            Check(state.Offset == 0 && double.IsInfinity(state.NextWakeSeconds), "Short lines must require no animation wakeups.");
            state.Reset(0);
            state.Configure(200, 40, 0);
            state.Advance(1, 10);
            Check(Math.Abs(state.Offset - 20) < .01, "An ordinary line must begin scrolling at its chosen speed.");
            state.Advance(1.5, 5);
            Check(state.Offset > 40 && state.Offset < 200, "An earlier native deadline fits the remaining words into the shorter line.");
            state.Advance(2, 3);
            Check(state.Offset == 200, "A forward seek must reveal the tail before the corrected line ends.");
            state.Advance(2.1, 3);
            Check(state.Offset == 200 && !state.IsMoving, "Repeated corrected deadlines do not restart completed scrolling.");
            state.Reset(0); state.Configure(200, 40, 0); state.Advance(1, 5);
            double firstOffset = state.Offset;
            for(int i=1;i<=10;i++) state.Advance(1+i*.1,5+i*.1);
            Check(Math.Abs(state.Offset-firstOffset*3)<.01, "Repeated later notifications cannot accumulate faster scrolling.");
            state.Reset(0); state.Configure(200, 40, 0); state.Advance(1,double.NaN);
            state.Advance(1.2,2);
            Check(state.Offset==200,"A deadline arriving after movement begins still fits the full tail.");
            state.Reset(0);
            state.Configure(1000, 40, 0);
            for (double tick = .033; tick < .67; tick += .033) state.Advance(tick, 1);
            Check(Math.Abs(state.Offset - 1000) < .01, "Very short timed lyrics must reach the tail rather than asymptotically slow down before it.");
            state.Reset(0);
            state.Configure(1000, 40, 0);
            state.UpdateDeadline(.2);
            Check(state.NextWakeSeconds < .1, "Late-arriving lyrics must shorten their initial hold before the first timer wakeup.");
            for (double tick = .033; tick < .14; tick += .033) state.Advance(tick, .2);
            Check(Math.Abs(state.Offset - 1000) < .01, "A lyric with less than half a second remaining must still reveal its complete tail in time.");
        }

        private static void VerifyTrayWeather()
        {
            foreach (float scale in new[] { 1f, 1.5f })
            {
                var bar = BottomBar(1920, 1080, 48, scale);
                bar.Bounds.Offset(-1920, 0); bar.PrimaryTaskbar = true;
                var tray = new Rectangle(-280, bar.Bounds.Top, 280, 48); bar.TrayBounds = tray;
                var reserved = new List<Rectangle> { tray };
                TaskbarGeometry.AddShellReservations(bar, reserved, true, true, false);
                Check(reserved.Count == 2 && reserved[1].Right == tray.Left && reserved[1].Width == 200 * scale, "Unreported weather must be reserved before the tray at monitor DPI.");
                var settings = new AppSettings { Alignment = "right", Width = 420, FollowTaskbar = true };
                CheckSafe(bar, TaskbarGeometry.Calculate(bar, settings, reserved), reserved);
                reserved.Clear(); TaskbarGeometry.AddShellReservations(bar, reserved, false, true, false);
                Check(reserved.Count == 0, "Disabled weather must not consume the taskbar.");
                TaskbarGeometry.AddShellReservations(bar, reserved, true, false, false);
                Check(reserved.Count == 1 && reserved[0].Left == bar.Bounds.Left, "Centered Win11 reserves widgets on the opposite edge.");
                reserved.Clear(); TaskbarGeometry.AddShellReservations(bar, reserved, true, true, true);
                Check(reserved.Count == 0, "Measured weather must not reserve a second guessed area.");
                bar.PrimaryTaskbar = false; TaskbarGeometry.AddShellReservations(bar, reserved, true, true, false);
                Check(reserved.Count == 0, "Secondary displays must not inherit the primary weather fallback.");
                bar.PrimaryTaskbar = true; bar.TrayBounds = Rectangle.Empty;
                TaskbarGeometry.AddShellReservations(bar, reserved, true, true, false);
                Check(reserved.Count == 2 && reserved[1].Right == reserved[0].Left, "When the tray provider is missing both fallback reservations must abut.");
            }
        }

        private static void VerifyFullscreenGeometry()
        {
            AppSettings fullscreenSettings = new AppSettings { AuthorWatermarkDismissed = true, FollowTaskbar = true, Width = 420, FontSize = 16 };
            TaskbarSnapshot fullHd = TaskbarGeometry.CreateFullscreenSnapshot(
                new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1032), 1f, 3, 0, 40);
            Check(fullHd.Bounds == new Rectangle(0, 1032, 1920, 48) && fullHd.Horizontal && fullHd.Edge == 3,
                "Fullscreen placement on 1920x1080 should follow the 48px bottom work-area inset.");
            OverlayLayout fullHdLayout = TaskbarGeometry.Calculate(fullHd, fullscreenSettings, new List<Rectangle>());
            Check(fullHd.Bounds.Contains(fullHdLayout.Bounds) && fullHdLayout.Bounds.Bottom == 1080,
                "Fullscreen lyrics must occupy the same bottom edge as the real taskbar.");

            TaskbarSnapshot quadHd = TaskbarGeometry.CreateFullscreenSnapshot(
                new Rectangle(0, 0, 2560, 1440), new Rectangle(0, 0, 2560, 1384), 1.5f, 3, 0, 60);
            Check(quadHd.Bounds == new Rectangle(0, 1384, 2560, 56) && quadHd.Scale == 1.5f,
                "2560x1440 placement should use its own 56px work-area inset and 150% DPI.");
            OverlayLayout quadHdLayout = TaskbarGeometry.Calculate(quadHd, fullscreenSettings, new List<Rectangle>());
            Check(quadHd.Bounds.Contains(quadHdLayout.Bounds) && quadHdLayout.Bounds.Width == 630,
                "A high-DPI fullscreen layout should scale lyric width while staying on the detected taskbar edge.");

            TaskbarSnapshot portrait = TaskbarGeometry.CreateFullscreenSnapshot(
                new Rectangle(-1080, 0, 1080, 1920), new Rectangle(-1008, 0, 1008, 1920), 1.25f, 0, 0, 48);
            Check(portrait.Bounds == new Rectangle(-1080, 0, 72, 1920) && !portrait.Horizontal && portrait.Edge == 0,
                "A portrait display with a left taskbar should use the left-edge work-area inset.");
            OverlayLayout portraitLayout = TaskbarGeometry.Calculate(portrait, fullscreenSettings, new List<Rectangle>());
            Check(portraitLayout.Rotate && portrait.Bounds.Contains(portraitLayout.Bounds),
                "Portrait fullscreen lyrics should rotate and stay within the left taskbar region.");

            TaskbarSnapshot rightTaskbar = TaskbarGeometry.CreateFullscreenSnapshot(
                new Rectangle(-1440, 0, 2560, 1440), new Rectangle(-1440, 0, 2488, 1440), 1.5f, 2, 0, 60);
            Check(rightTaskbar.Bounds == new Rectangle(1048, 0, 72, 1440) && rightTaskbar.Edge == 2,
                "A right-side taskbar on a secondary monitor should retain its negative-origin monitor coordinates.");
            OverlayLayout rightTaskbarLayout = TaskbarGeometry.Calculate(rightTaskbar, fullscreenSettings, new List<Rectangle>());
            Check(rightTaskbarLayout.Rotate && rightTaskbar.Bounds.Contains(rightTaskbarLayout.Bounds),
                "Lyrics on a right-side taskbar should remain inside that edge at any monitor origin.");

            List<Rectangle> mapped = TaskbarGeometry.MapOccupied(
                BottomBar(1920, 1080, 48, 1f), quadHd,
                new List<Rectangle> { new Rectangle(700, 1032, 200, 48) });
            Check(mapped.Count == 1 && mapped[0] == new Rectangle(933, 1384, 267, 56),
                "Remembered occupied regions should scale by monitor ratios and clip to the destination taskbar edge.");

            Check(OverlayNative.SelectMonitorScale(1.5f, 1f, false) == 1.5f,
                "A window left on a 100% DPI screen must not override the selected 150% DPI monitor.");
            Check(OverlayNative.SelectMonitorScale(1.5f, 1.25f, true) == 1.25f,
                "The current window DPI should remain authoritative when it is on the target monitor.");

            int autoHideReveal = TaskbarGeometry.ReliableTaskbarThickness(2, 1.5f);
            Check(autoHideReveal == 0 && TaskbarGeometry.ReliableTaskbarThickness(56, 1.5f) == 56,
                "A thin auto-hide reveal must not be mistaken for the taskbar thickness, while a real bar remains unchanged.");
            TaskbarSnapshot autoHideFallback = TaskbarGeometry.CreateFullscreenSnapshot(
                new Rectangle(0, 0, 3840, 2160), new Rectangle(0, 0, 3840, 2160), 1.5f, 3, autoHideReveal, 58);
            Check(autoHideFallback.Bounds == new Rectangle(0, 2102, 3840, 58),
                "When only an auto-hide sliver is visible, fullscreen lyrics should use a scaled fallback surface instead of a 2px strip.");

            OverlayLayout rememberedSource = new OverlayLayout
            {
                Bounds = new Rectangle(600, 1032, 420, 48),
                Scale = 1f
            };
            OverlayLayout rememberedSame = new OverlayLayout
            {
                Bounds = new Rectangle(0, 1032, 420, 48),
                Scale = 1f
            };
            TaskbarGeometry.ApplyRememberedLocation(new Rectangle(0, 0, 1920, 1080), rememberedSource,
                new Rectangle(0, 0, 1920, 1080), rememberedSame);
            Check(rememberedSame.Bounds == rememberedSource.Bounds,
                "Fullscreen on the same monitor must preserve the exact normal lyric coordinates.");

            OverlayLayout rememberedScaled = new OverlayLayout
            {
                Bounds = new Rectangle(0, 1384, 630, 56),
                Scale = 1.5f
            };
            TaskbarGeometry.ApplyRememberedLocation(new Rectangle(0, 0, 1920, 1080), rememberedSource,
                new Rectangle(0, 0, 2560, 1440), rememberedScaled);
            Check(rememberedScaled.Bounds == new Rectangle(772, 1384, 630, 56),
                "Fullscreen on a resized monitor must map the remembered lyric position proportionally.");
        }

        private static void VerifyAnimationScheduler()
        {
            IntPtr foreground = OverlayNative.GetForegroundWindow();
            using (LyricOverlay overlay = new LyricOverlay())
            {
                AppSettings settings = new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false, FontSize = 18 };
                overlay.UpdateSettings(settings);
                overlay.SetLineTiming("", 1.6, true);
                const string lyric = "真实计时滚动 · 这是一句足够长的歌词，开头、中间和最后的文字都需要显示出来 · 完整结尾";
                overlay.SetLyrics(lyric, "", true);
                TaskbarSnapshot bar = OffscreenBar(true);
                List<Rectangle> controls = OffscreenControls(bar);
                typeof(LyricOverlay).GetMethod("ApplyLayout", InstancePrivate).Invoke(overlay,
                    new object[] { bar, controls, TaskbarGeometry.Calculate(bar, settings, controls) });
                ((Timer)PrivateField(overlay, "_layoutTimer")).Stop();
                Timer timer = (Timer)PrivateField(overlay, "_animationTimer");
                int ticks = 0;
                timer.Tick += delegate { ticks++; };
                Check(timer.Enabled && timer.Interval >= 160 && timer.Interval <= 300, "A short timed lyric reduces its initial hold without 30fps repainting.");
                System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
                double nextNotification = 0;
                while (clock.Elapsed.TotalSeconds < 1.05)
                {
                    if (clock.Elapsed.TotalSeconds >= nextNotification)
                    {
                        overlay.SetLineTiming("", 1.6 - clock.Elapsed.TotalSeconds, true);
                        overlay.SetLyrics(lyric, "", true);
                        overlay.SetPreview(false);
                        nextNotification += .1;
                    }
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(5);
                }
                LyricScrollState state = ScrollFor(overlay, "_currentLine");
                double painted = (double)PrivateField(overlay, "_currentLine").GetType().GetField("PaintedOffset", InstancePrivate).GetValue(PrivateField(overlay, "_currentLine"));
                Check(ticks > 2 && Math.Abs(state.Offset - state.MaximumOffset) < .01 && Math.Abs(painted - state.Offset) < .01,
                    "The real WinForms timer must paint the complete tail despite periodic player notifications.");
                Check(!timer.Enabled, "A completed lyric must stop animation wakeups until the next line.");
                overlay.SetLineTiming("", double.NaN, true);
                overlay.SetLyrics(lyric, "", true);
                Check(!timer.Enabled && state.Offset == state.MaximumOffset,
                    "Periodic notifications after the line deadline must not restart completed scrolling.");
                overlay.SetLineTiming("", double.NaN, false);
                Check(!timer.Enabled, "Pausing must stop animation wakeups.");
                overlay.SetLineTiming("", double.NaN, true);
                Check(!timer.Enabled && state.Offset == state.MaximumOffset, "Resuming a completed lyric must keep its ending.");
                const string translation = "TRANSLATION · Every word of this long translated sentence remains visible until its complete ending · FINAL WORDS";
                overlay.SetLineTiming("timer|0", 1.6, true);
                overlay.SetLyrics(lyric, "", translation, true);
                overlay.SetKaraokeProgress(.42, .42);
                typeof(LyricOverlay).GetMethod("ApplyLayout", InstancePrivate).Invoke(overlay,
                    new object[] { bar, controls, TaskbarGeometry.Calculate(bar, settings, controls) });
                ((Timer)PrivateField(overlay, "_layoutTimer")).Stop();
                LyricScrollState second = ScrollFor(overlay, "_secondLine");
                Check(state.MaximumOffset > 0 && second.MaximumOffset > 0 && !timer.Enabled,
                    "Timed bilingual lyrics repaint on playback frames without a separate marquee timer.");
                typeof(LyricOverlay).GetMethod("AnimateOverlay", InstancePrivate).Invoke(overlay, null);
                Check(Math.Abs(state.Offset / state.MaximumOffset - .42) < .001 && Math.Abs(second.Offset / second.MaximumOffset - .42) < .001,
                    "A redraw during a vocal rest keeps both rows at the same sung fraction.");
                overlay.SetLineTiming("timer|1", 1.6, true);
                Check(state.Offset == 0 && second.Offset == 0, "A new timed occurrence must restart both rows even with identical text.");
                Check(OverlayNative.GetForegroundWindow() == foreground, "Animated drawing must preserve native foreground focus.");
            }
        }

        private static BindingFlags InstancePrivate { get { return BindingFlags.Instance | BindingFlags.NonPublic; } }

        private static object PrivateField(object target, string name)
        {
            return target.GetType().GetField(name, InstancePrivate).GetValue(target);
        }

        private static LyricScrollState ScrollFor(LyricOverlay overlay, string name)
        {
            object drawing = PrivateField(overlay, name);
            return (LyricScrollState)drawing.GetType().GetField("Scroll", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(drawing);
        }

        private static Bitmap CurrentBitmap(LyricOverlay overlay, int width, int height)
        {
            return (Bitmap)typeof(LyricOverlay).GetMethod("DrawLyrics", InstancePrivate).Invoke(overlay, new object[] { width, height, 1f, false, false });
        }

        private static int PixelDifference(Bitmap first, Bitmap second, Rectangle area)
        {
            int changed = 0;
            for (int y = area.Top; y < area.Bottom; y++)
                for (int x = area.Left; x < area.Right; x++)
                    if (first.GetPixel(x, y).ToArgb() != second.GetPixel(x, y).ToArgb()) changed++;
            return changed;
        }

        private static void CheckMargins(Bitmap bitmap)
        {
            bool clear = true;
            for (int y = 0; y < bitmap.Height; y++)
                for (int x = 0; x < bitmap.Width; x++)
                    if ((x < 4 || x >= bitmap.Width - 4 || y < 2 || y >= bitmap.Height - 2) && bitmap.GetPixel(x, y).A != 0) clear = false;
            Check(clear, "Scrolling glyphs and outlines must stay inside the clipped safe window.");
        }

        private static void SaveDark(Bitmap bitmap, string path)
        {
            using (Bitmap dark = new Bitmap(bitmap.Width, bitmap.Height))
            using (Graphics graphics = Graphics.FromImage(dark))
            {
                graphics.Clear(Color.FromArgb(17, 24, 39));
                graphics.DrawImageUnscaled(bitmap, 0, 0);
                dark.Save(path, ImageFormat.Png);
            }
        }

        private static void VerifyNearFitRendering()
        {
            using (var overlay = new LyricOverlay())
            {
                overlay.UpdateSettings(new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false,
                    LongLineScroll = true, ClickThrough = true, ShowTranslation = true, FontSize = 14, BoldLyrics = true });
                overlay.SetLineTiming("width|0", 4, true);
                overlay.SetLyrics("Across the city, through the night", "", "穿过夜色中的城市", true);
                overlay.SetKaraokeProgress(.55, .55);
                using (Bitmap wide = CurrentBitmap(overlay, 600, 36)) { }
                object line = PrivateField(overlay, "_currentLine");
                float natural = ((SizeF)PrivateField(line, "_glyphSize")).Width;
                int width = (int)Math.Round(natural / 1.06) + 11;
                using (Bitmap fit = CurrentBitmap(overlay, width, 36))
                {
                    CheckMargins(fit);
                    Check(ScrollFor(overlay, "_currentLine").MaximumOffset < .1 &&
                        ((SizeF)PrivateField(line, "_glyphSize")).Width < natural,
                        "A small overflow after height fitting shows both ends, even in the middle of a line.");
                }
                overlay.SetSongCover(true, null);
                using (Bitmap narrow = CurrentBitmap(overlay, width, 36))
                    Check(ScrollFor(overlay, "_currentLine").MaximumOffset > 0,
                        "Showing a cover recomputes the available width and preserves long-line scrolling.");
                overlay.SetSongCover(false, null);
                using (Bitmap restored = CurrentBitmap(overlay, width, 36))
                    Check(ScrollFor(overlay, "_currentLine").MaximumOffset < .1,
                        "Hiding the cover restores full-sentence fitting without waiting for another lyric.");
            }
        }

        private static void VerifyLongLineRendering()
        {
            const string original = "开头 · 风吹过的地方，所有漫长的路都会抵达我们曾经约定的城市，继续听见这首歌最后的声音 · 完整结尾";
            const string translation = "START · When the wind crosses this long road, every word stays with you until the complete ending · FINAL WORDS";
            using (LyricOverlay overlay = new LyricOverlay())
            {
                AppSettings settings = new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false, TwoLines = false, ShowTranslation = true, LongLineScroll = true, FontSize = 18 };
                overlay.UpdateSettings(settings);
                overlay.SetLineTiming("track|0", 8, true);
                overlay.SetLyrics(original, "下一句不应代替译文", translation, true);
                using (Bitmap start = CurrentBitmap(overlay, 300, 60))
                {
                    LyricScrollState first = ScrollFor(overlay, "_currentLine"), second = ScrollFor(overlay, "_secondLine");
                    Check(first.MaximumOffset > 200 && second.MaximumOffset > 200, "Long original and translated lyrics must retain their natural width.");
                    Check(first.Offset == 0 && second.Offset == 0, "Both lyric rows must begin at the first word.");
                    Check((string)PrivateField(PrivateField(overlay, "_secondLine"), "_text") == translation, "Translation must display even when next-line display is off.");
                    CheckMargins(start);
                    SaveDark(start, "overlay-scroll-start.png");
                    object path = PrivateField(PrivateField(overlay, "_currentLine"), "_path");
                    overlay.SetKaraokeProgress(.5, .5);
                    using (Bitmap middle = CurrentBitmap(overlay, 300, 60))
                    {
                        Check(PixelDifference(start, middle, new Rectangle(0, 0, 300, 30)) > 500, "Advancing a long line must reveal a different middle section.");
                        Check(PixelDifference(start, middle, new Rectangle(0, 30, 300, 30)) > 500 &&
                            first.Offset == .5 * first.MaximumOffset && second.Offset == .5 * second.MaximumOffset,
                            "Different-width translations scroll at the same sung fraction as the original.");
                        Check(object.ReferenceEquals(path, PrivateField(PrivateField(overlay, "_currentLine"), "_path")), "Animation frames must reuse the complete glyph path.");
                        CheckMargins(middle);
                        SaveDark(middle, "overlay-scroll-middle.png");
                    }
                    overlay.SetKaraokeProgress(.15, .15);
                    using (Bitmap backward = CurrentBitmap(overlay, 300, 60))
                        Check(first.Offset == .15 * first.MaximumOffset && second.Offset == .15 * second.MaximumOffset,
                            "A seek within one line moves both rows back immediately.");
                    overlay.SetKaraokeProgress(1, 1);
                    using (Bitmap tail = CurrentBitmap(overlay, 300, 60))
                    {
                        Check(Math.Abs(first.Offset - first.MaximumOffset) < .01 && Math.Abs(second.Offset - second.MaximumOffset) < .01, "Both rows must be able to display their complete endings.");
                        Check(PixelDifference(start, tail, new Rectangle(0, 0, 300, 60)) > 1000, "The complete tail must produce a distinct rendered view.");
                        CheckMargins(tail);
                        SaveDark(tail, "overlay-scroll-end.png");
                    }
                    double before = first.Offset, beforeSecond = second.Offset;
                    typeof(LyricOverlay).GetField("_dirty", InstancePrivate).SetValue(overlay, false);
                    overlay.SetLyrics(original, "下一句不应代替译文", translation, true);
                    overlay.SetLineTiming("track|0", 4, true);
                    overlay.SetPreview(false);
                    overlay.UpdateSettings(settings);
                    Check(first.Offset == before && second.Offset == beforeSecond, "Repeated player and settings notifications must preserve scrolling.");
                    Check(!(bool)PrivateField(overlay, "_dirty"), "Unchanged lyrics, preview, and settings must avoid unnecessary repainting.");
                    overlay.SetLineTiming("track|0", 4, false);
                    overlay.SetLyrics(original, "下一句不应代替译文", translation, false);
                    Check(first.Offset == before && second.Offset == beforeSecond, "Hiding paused lyrics must retain each row's completed scroll.");
                    overlay.SetLineTiming("track|0", 4, true);
                    overlay.SetLyrics(original, "下一句不应代替译文", translation, true);
                    Check(first.Offset == before && second.Offset == beforeSecond, "Showing the same lyric after resume must not repeat its traversal.");
                    using (Bitmap preview = overlay.RenderPreview(420, 80)) { }
                    Check(first.Offset == before && second.Offset == beforeSecond, "A settings preview must not change live lyric animation.");
                    settings.HorizontalOffset = 20;
                    settings.TextColor = "#5484D1"; settings.TranslationColor = "#5484D1";
                    overlay.UpdateSettings(settings);
                    using (Bitmap originalBrightness = CurrentBitmap(overlay, 300, 60))
                    {
                        settings.LyricBrightness = 160;
                        overlay.UpdateSettings(settings);
                        Check((bool)PrivateField(overlay, "_dirty"), "A brightness change schedules an immediate repaint.");
                        Check(first.Offset == before && second.Offset == beforeSecond, "A brightness change preserves completed lyric scrolling.");
                        using (Bitmap increasedBrightness = CurrentBitmap(overlay, 300, 60))
                            Check(PixelDifference(originalBrightness, increasedBrightness, new Rectangle(0, 0, 300, 60)) > 100, "Increased brightness changes visible glyph pixels.");
                    }
                    overlay.UpdateSettings(settings);
                    Check(first.Offset == before, "Position changes must not restart a long lyric.");
                    using (Bitmap narrower = CurrentBitmap(overlay, 180, 60))
                        Check(first.Offset > 0, "Shrinking the safe gap during a drag must retain lyric progress.");
                    overlay.SetLineTiming("track|1", 8, true);
                    Check(first.Offset == 0 && second.Offset == 0, "Identical repeated lyric text must reset when its timed line key changes.");
                }

                overlay.SetLyrics(original, "下一句歌词", "", true);
                using (Bitmap oneRow = CurrentBitmap(overlay, 300, 60)) { }
                LyricScrollState current = ScrollFor(overlay, "_currentLine");
                overlay.SetKaraokeProgress(.6, .6);
                overlay.SetLyrics(original, "下一句歌词", translation, true);
                using (Bitmap arrivingTranslation = CurrentBitmap(overlay, 300, 60))
                    Check(current.Offset == current.MaximumOffset * .6 && ScrollFor(overlay, "_secondLine").Offset == ScrollFor(overlay, "_secondLine").MaximumOffset * .6,
                        "A late translation immediately joins the current singing position.");
                settings.TwoLines = true;
                overlay.UpdateSettings(settings);
                Check((string)typeof(LyricOverlay).GetMethod("SecondText", InstancePrivate).Invoke(overlay, new object[] { false }) == translation, "Translation must take precedence over next-line display.");
                settings.ShowTranslation = false;
                overlay.UpdateSettings(settings);
                Check((string)typeof(LyricOverlay).GetMethod("SecondText", InstancePrivate).Invoke(overlay, new object[] { false }) == "下一句歌词", "Turning translation off must restore the next line.");
                settings.ShowTranslation = true;
                settings.TwoLines = false;
                settings.FollowTaskbar = false;
                overlay.UpdateSettings(settings);
                AppSettings effective = (AppSettings)typeof(LyricOverlay).GetMethod("GeometrySettings", InstancePrivate).Invoke(overlay, null);
                TaskbarSnapshot bar = BottomBar(1920, 1080, 48, 1);
                Check(effective.TwoLines && TaskbarGeometry.Calculate(bar, effective, new List<Rectangle>()).Bounds.Height > TaskbarGeometry.Calculate(bar, settings, new List<Rectangle>()).Bounds.Height,
                    "Above-taskbar translation must get room for two full-height rows.");

                settings.FollowTaskbar = true;
                settings.LongLineScroll = false;
                overlay.UpdateSettings(settings);
                string veryLong = new string('A', 750) + " COMPLETE END";
                overlay.SetLyrics(veryLong, "", "", true);
                using (Bitmap fitted = CurrentBitmap(overlay, 300, 60))
                {
                    Check((string)PrivateField(overlay, "_current") == veryLong, "Long lyric input must remain complete beyond 700 characters.");
                    Check((string)PrivateField(PrivateField(overlay, "_currentLine"), "_text") == veryLong, "Disabling scrolling must retain the full text without an ellipsis.");
                    SizeF glyphs = (SizeF)PrivateField(PrivateField(overlay, "_currentLine"), "_glyphSize");
                    Check(glyphs.Width < 292 && ScrollFor(overlay, "_currentLine").MaximumOffset == 0, "Static long lines must fit completely inside the available width.");
                    CheckMargins(fitted);
                }
                Check(!((Timer)PrivateField(overlay, "_animationTimer")).Enabled, "Hidden or static lyrics must not keep an animation timer running.");

                settings.LongLineScroll = true;
                overlay.UpdateSettings(settings);
                overlay.SetLineTiming("pause|0", double.NaN, false);
                double frozenTime = (double)typeof(LyricOverlay).GetProperty("AnimationTime", InstancePrivate).GetValue(overlay, null);
                System.Threading.Thread.Sleep(25);
                double laterTime = (double)typeof(LyricOverlay).GetProperty("AnimationTime", InstancePrivate).GetValue(overlay, null);
                Check(frozenTime == laterTime, "Pausing playback must freeze the monotonic animation clock.");
                overlay.SetLineTiming("pause|0", double.NaN, true);
                double resumedTime = (double)typeof(LyricOverlay).GetProperty("AnimationTime", InstancePrivate).GetValue(overlay, null);
                Check(resumedTime - frozenTime < .02, "Resuming must exclude paused wall-clock time from lyric movement.");
            }
        }

        private static void VerifyDirectionalOffsets(TaskbarSnapshot bar, List<Rectangle> controls)
        {
            AppSettings settings = new AppSettings { AuthorWatermarkDismissed = true };
            int previous = int.MinValue;
            foreach (int offset in new int[] { 0, 5, 50, 100, 200, 420, 424, 425, 430, 500, 679 })
            {
                settings.HorizontalOffset = offset;
                OverlayLayout layout = TaskbarGeometry.Calculate(bar, settings, controls);
                Check(layout.Bounds.X > previous, "Every positive nudge with remaining space must actually move right.");
                CheckSafe(bar, layout, controls);
                previous = layout.Bounds.X;
            }
            foreach (int offset in new int[] { 678, 650, 500, 430, 425, 424, 420, 300, 100, 5, 0 })
            {
                settings.HorizontalOffset = offset;
                OverlayLayout layout = TaskbarGeometry.Calculate(bar, settings, controls);
                Check(layout.Bounds.X < previous, "Every negative nudge with remaining space must actually move left.");
                CheckSafe(bar, layout, controls);
                previous = layout.Bounds.X;
            }
            settings.HorizontalOffset = 20000;
            OverlayLayout boundary = TaskbarGeometry.Calculate(bar, settings, controls);
            settings.HorizontalOffset = boundary.ResolvedHorizontalOffset - 5;
            Check(TaskbarGeometry.Calculate(bar, settings, controls).Bounds.X < boundary.Bounds.X, "Normalizing an extreme value must allow the next left nudge to move immediately.");
            settings.HorizontalOffset = 0;
            settings.HorizontalOffset = TaskbarGeometry.OffsetForPosition(bar, settings, controls, 613, 1);
            Check(TaskbarGeometry.Calculate(bar, settings, controls).Bounds.X == 1258, "Dragging right out of the first safe gap must skip the button block.");
            settings.HorizontalOffset = TaskbarGeometry.OffsetForPosition(bar, settings, controls, 1257, -1);
            Check(TaskbarGeometry.Calculate(bar, settings, controls).Bounds.X == 612, "Dragging left out of the right safe gap must return before the button block.");
        }

        private static void VerifyButtonNudges(TaskbarSnapshot bar, List<Rectangle> controls)
        {
            foreach (bool locked in new[] { false, true })
            {
                var settings = new AppSettings { AuthorWatermarkDismissed = true, ClickThrough = locked };
                var initial = TaskbarGeometry.Calculate(bar, settings, controls);
                settings.HorizontalOffset = TaskbarGeometry.NudgeHorizontalOffset(bar, settings, controls, 20);
                var moved = TaskbarGeometry.Calculate(bar, settings, controls);
                Check(moved.Bounds.X == initial.Bounds.X + 20 && settings.ClickThrough == locked,
                    "Position buttons move independently of mouse lock without changing it.");
                CheckSafe(bar, moved, controls);
                settings.HorizontalOffset = TaskbarGeometry.NudgeHorizontalOffset(bar, settings, controls, -20);
                Check(TaskbarGeometry.Calculate(bar, settings, controls).Bounds.X == initial.Bounds.X,
                    "Opposite button nudges restore the original safe position.");
            }
            foreach (int extreme in new[] { -20000, 20000 })
            {
                var settings = new AppSettings { AuthorWatermarkDismissed = true, HorizontalOffset = extreme };
                var boundary = TaskbarGeometry.Calculate(bar, settings, controls);
                settings.HorizontalOffset = TaskbarGeometry.NudgeHorizontalOffset(bar, settings, controls, extreme < 0 ? 20 : -20);
                var moved = TaskbarGeometry.Calculate(bar, settings, controls);
                Check(extreme < 0 ? moved.Bounds.X > boundary.Bounds.X : moved.Bounds.X < boundary.Bounds.X,
                    "The first reverse button click moves immediately from a previously clamped offset.");
                CheckSafe(bar, moved, controls);
            }
            var crossing = new AppSettings { AuthorWatermarkDismissed = true, HorizontalOffset = 424 };
            crossing.HorizontalOffset = TaskbarGeometry.NudgeHorizontalOffset(bar, crossing, controls, 20);
            var crossed = TaskbarGeometry.Calculate(bar, crossing, controls);
            Check(crossed.Bounds.X >= 1258, "A button nudge crosses occupied taskbar controls into the next safe gap.");
            CheckSafe(bar, crossed, controls);
            var floating = new AppSettings { AuthorWatermarkDismissed = true, FollowTaskbar = false, HorizontalOffset = 20000 };
            var edge = TaskbarGeometry.Calculate(bar, floating, controls);
            floating.HorizontalOffset = TaskbarGeometry.NudgeHorizontalOffset(bar, floating, controls, -20);
            Check(TaskbarGeometry.Calculate(bar, floating, controls).Bounds.X == edge.Bounds.X - 20,
                "Floating lyrics also nudge from their visible clamped position.");
            using (var overlay = new LyricOverlay())
            {
                overlay.UpdateSettings(new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false });
                overlay.MoveHorizontally(20); overlay.MoveHorizontally(20);
                Check((int)PrivateField(overlay, "_pendingHorizontalNudge") == 40,
                    "Nudges requested before a taskbar layout is available remain queued instead of disappearing.");
            }
        }

        private static TaskbarSnapshot OffscreenBar(bool onLeft)
        {
            Rectangle desktop = SystemInformation.VirtualScreen;
            int x = onLeft ? desktop.Left - 10000 : desktop.Right + 10000;
            TaskbarSnapshot bar = BottomBar(1920, 1080, 48, 1);
            bar.Bounds.Offset(x, 0);
            bar.MonitorBounds.Offset(x, 0);
            bar.WorkingArea.Offset(x, 0);
            return bar;
        }

        private static List<Rectangle> OffscreenControls(TaskbarSnapshot bar)
        {
            int x = bar.Bounds.Left;
            return new List<Rectangle> { new Rectangle(x, 1032, 180, 48), new Rectangle(x + 700, 1032, 550, 48), new Rectangle(x + 1600, 1032, 320, 48) };
        }

        private static void PrepareWindow(LyricOverlay overlay, TaskbarSnapshot bar, List<Rectangle> controls, AppSettings settings)
        {
            overlay.UpdateSettings(settings);
            overlay.SetLyrics("左右拖动检查", "", true);
            MethodInfo apply = typeof(LyricOverlay).GetMethod("ApplyLayout", BindingFlags.Instance | BindingFlags.NonPublic);
            apply.Invoke(overlay, new object[] { bar, controls, TaskbarGeometry.Calculate(bar, settings, controls) });
        }

        private static void Mouse(LyricOverlay overlay, string method, MouseButtons button, Point point)
        {
            MethodInfo handler = typeof(LyricOverlay).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic);
            handler.Invoke(overlay, new object[] { new MouseEventArgs(button, 1, point.X, point.Y, 0) });
        }

        private static bool IsDragging(LyricOverlay overlay)
        {
            return (bool)typeof(LyricOverlay).GetField("_dragging", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(overlay);
        }

        private static Rectangle WindowBounds(LyricOverlay overlay)
        {
            OverlayNative.Rect rectangle;
            if (!OverlayNative.GetWindowRect(overlay.Handle, out rectangle)) throw new InvalidOperationException("The native overlay window no longer exists.");
            return rectangle.ToRectangle();
        }

        private static void VerifyMouseGestures()
        {
            IntPtr foreground = OverlayNative.GetForegroundWindow();
            using (LyricOverlay overlay = new LyricOverlay())
            {
                TaskbarSnapshot bar = OffscreenBar(true);
                List<Rectangle> controls = OffscreenControls(bar);
                AppSettings settings = new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false, ClickThrough = false };
                int changed = 0, completed = 0;
                OverlayPositionChangedEventArgs last = null;
                overlay.PositionChanged += delegate(object sender, OverlayPositionChangedEventArgs args) { changed++; last = args; };
                overlay.DragCompleted += delegate { completed++; };
                PrepareWindow(overlay, bar, controls, settings);
                long style = OverlayNative.GetExtendedStyle(overlay.Handle).ToInt64();
                Check((style & 0x08000000) != 0 && (style & 0x80) != 0 && (style & 0x20) == 0, "An unlocked strip must retain NOACTIVATE / TOOLWINDOW while accepting mouse input.");
                int start = WindowBounds(overlay).Left;
                Point down = overlay.PointToScreen(new Point(22, 24));
                Mouse(overlay, "OnMouseDown", MouseButtons.Left, new Point(22, 24));
                Check(IsDragging(overlay), "An unlocked left mouse-down must begin a drag.");
                Point target = new Point(down.X + 300, down.Y);
                Mouse(overlay, "OnMouseMove", MouseButtons.Left, overlay.PointToClient(target));
                Console.WriteLine("Native mouse right: " + start + " -> " + WindowBounds(overlay).Left);
                Check(WindowBounds(overlay).Left > start && changed == 0 && completed == 0, "A right drag must move immediately without saving on every mouse-move.");
                Mouse(overlay, "OnMouseUp", MouseButtons.Left, overlay.PointToClient(target));
                Check(!IsDragging(overlay) && changed == 1 && completed == 1 && last.HorizontalOffset == 300, "Releasing a right drag must publish one final position.");
                CheckSafe(bar, new OverlayLayout { Bounds = WindowBounds(overlay) }, controls);

                start = WindowBounds(overlay).Left;
                down = overlay.PointToScreen(new Point(22, 24));
                Mouse(overlay, "OnMouseDown", MouseButtons.Left, new Point(22, 24));
                target = new Point(down.X - 200, down.Y);
                Mouse(overlay, "OnMouseMove", MouseButtons.Left, overlay.PointToClient(target));
                Console.WriteLine("Native mouse left: " + start + " -> " + WindowBounds(overlay).Left);
                Check(WindowBounds(overlay).Left < start && changed == 1, "A left drag must move left without intermediate saves.");
                Mouse(overlay, "OnMouseUp", MouseButtons.Left, overlay.PointToClient(target));
                Check(changed == 2 && completed == 2 && last.HorizontalOffset == 100, "Releasing a left drag must publish its new offset exactly once.");
                CheckSafe(bar, new OverlayLayout { Bounds = WindowBounds(overlay) }, controls);
                Check(OverlayNative.GetForegroundWindow() == foreground, "Dragging must not change the native foreground window.");

                settings.ClickThrough = true;
                PrepareWindow(overlay, bar, controls, settings);
                Mouse(overlay, "OnMouseDown", MouseButtons.Left, new Point(22, 24));
                Check(!IsDragging(overlay) && changed == 2 && (OverlayNative.GetExtendedStyle(overlay.Handle).ToInt64() & 0x20) != 0, "Locking the strip must restore native click-through and reject drags.");
            }
        }

        private static void VerifyNativeCursorPolling()
        {
            if (OverlayNative.LeftMouseDown) { Console.WriteLine("Native cursor polling checks skipped: a real mouse button is currently down."); return; }
            IntPtr foreground = OverlayNative.GetForegroundWindow();
            foreach (bool right in new bool[] { true, false })
            using (LyricOverlay overlay = new LyricOverlay())
            {
                TaskbarSnapshot bar = OffscreenBar(right);
                List<Rectangle> controls = OffscreenControls(bar);
                AppSettings settings = new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false, ClickThrough = false, HorizontalOffset = 300 };
                int saved = 0;
                overlay.PositionChanged += delegate { saved++; };
                PrepareWindow(overlay, bar, controls, settings);
                int origin = WindowBounds(overlay).Left;
                Mouse(overlay, "OnMouseDown", MouseButtons.Left, new Point(22, 24));
                Timer timer = (Timer)typeof(LyricOverlay).GetField("_dragTimer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(overlay);
                typeof(Timer).GetMethod("OnTick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(timer, new object[] { EventArgs.Empty });
                Console.WriteLine("Native cursor polling " + (right ? "right: " : "left: ") + origin + " -> " + WindowBounds(overlay).Left);
                Check(right ? WindowBounds(overlay).Left > origin : WindowBounds(overlay).Left < origin, "The native cursor-polling path must track movement outside a nonactivated window in both directions.");
                Check(!IsDragging(overlay) && saved == 1, "Native released-button polling must finish and save the drag once.");
                CheckSafe(bar, new OverlayLayout { Bounds = WindowBounds(overlay) }, controls);
                Check(OverlayNative.GetForegroundWindow() == foreground, "Cursor polling must preserve foreground focus.");
            }
        }

        private static int VisiblePixelCount(Bitmap bitmap, Rectangle area)
        {
            int count = 0;
            for (int y = area.Top; y < area.Bottom; y++) for (int x = area.Left; x < area.Right; x++)
                if (bitmap.GetPixel(x, y).A > 0) count++;
            return count;
        }

        private static void VerifyAuthorWatermarkRendering()
        {
            foreach (int width in new[] { 180, 420 })
            foreach (bool translated in new[] { false, true })
            using (var overlay = new LyricOverlay())
            {
                var settings = new AppSettings { OverlayEnabled = false, ShowTranslation = translated, LyricBrightness = 100,
                    TextColor = "#FF3030", ActiveColor = "#FF3030", TranslationColor = "#3030FF", TranslationActiveColor = "#3030FF" };
                Check(!settings.AuthorWatermarkDismissed, "Fresh settings display the author watermark.");
                overlay.UpdateSettings(settings);
                overlay.SetLyrics(new string('M', 60), "", translated ? new string('M', 50) : "", true);
                overlay.SetLineTiming("author-watermark|0", 10, false);
                overlay.SetKaraokeProgress(.2, .2);
                float innerWidth = width - 8;
                float watermarkWidth = Math.Min(160, innerWidth * .35f);
                float watermarkLeft = width - 4 - watermarkWidth;
                Rectangle watermarkArea = new Rectangle((int)Math.Ceiling(watermarkLeft), 2,
                    width - 4 - (int)Math.Ceiling(watermarkLeft), 44);
                using (Bitmap before = CurrentBitmap(overlay, width, 48))
                {
                    float lyricWidth = (float)PrivateField(PrivateField(overlay, "_currentLine"), "_width");
                    Check(4 + lyricWidth < watermarkLeft && lyricWidth > innerWidth * .6f,
                        "The watermark reserves a separate right block while keeping most width for the lyric.");
                    if (translated)
                        Check((float)PrivateField(PrivateField(overlay, "_secondLine"), "_width") == lyricWidth,
                            "Original and translated lyrics share the same safe width beside the author block.");
                    Rectangle gap = new Rectangle((int)Math.Ceiling(4 + lyricWidth), 2,
                        Math.Max(0, (int)Math.Floor(watermarkLeft) - (int)Math.Ceiling(4 + lyricWidth)), 44);
                    Check(VisiblePixelCount(before, gap) == 0, "Neither lyric row nor author text paints over the space separating them.");
                    int authorPixels = VisiblePixelCount(before, watermarkArea);
                    int vividPixels = 0;
                    for (int y = watermarkArea.Top; y < watermarkArea.Bottom; y++)
                        for (int x = watermarkArea.Left; x < watermarkArea.Right; x++)
                        {
                            Color pixel = before.GetPixel(x, y);
                            if (pixel.A > 160 && (pixel.R > pixel.G + 70 || pixel.B > pixel.G + 70)) vividPixels++;
                        }
                    Check(authorPixels > 40 && vividPixels == 0, "The author mark is visible in neutral colors without either lyric row bleeding into it.");
                    CheckMargins(before); SaveDark(before, "overlay-author-" + width + (translated ? "-bilingual.png" : "-single.png"));
                    settings.LyricBrightness = 160; settings.ActiveColor = "#30FF30"; settings.TranslationActiveColor = "#FF30FF";
                    overlay.UpdateSettings(settings); overlay.SetKaraokeProgress(.8, .7);
                    using (Bitmap progressChanged = CurrentBitmap(overlay, width, 48))
                        Check(PixelDifference(before, progressChanged, watermarkArea) == 0,
                            "Author colors and position remain fixed when lyric palette, brightness and karaoke progress change.");
                    LyricScrollState scroll = ScrollFor(overlay, "_currentLine");
                    double maximum = scroll.MaximumOffset;
                    scroll.Reset(0); scroll.Configure(maximum, 40, 0); scroll.Advance(1.5, double.NaN);
                    using (Bitmap scrolled = CurrentBitmap(overlay, width, 48))
                        Check(PixelDifference(before, scrolled, watermarkArea) == 0, "Scrolling the lyric leaves the author watermark stationary.");
                    settings.AuthorWatermarkDismissed = true; overlay.UpdateSettings(settings);
                    using (Bitmap dismissed = CurrentBitmap(overlay, width, 48))
                        Check(ScrollFor(overlay, "_currentLine").MaximumOffset < maximum - watermarkWidth,
                            "Permanently dismissing the mark immediately restores its reserved width to the lyrics.");
                }
                overlay.SetLyrics("", "", "", false);
                using (Bitmap dismissedEmpty = CurrentBitmap(overlay, width, 48))
                    Check(VisiblePixelCount(dismissedEmpty, new Rectangle(0, 0, width, 48)) == 0,
                        "A dismissed author mark leaves no pixels or rectangular background behind.");
            }
            using (var overlay = new LyricOverlay())
            {
                var settings = new AppSettings { OverlayEnabled = false };
                overlay.UpdateSettings(settings);
                using (Bitmap enabled = overlay.RenderPreview(420, 48))
                {
                    settings.AuthorWatermarkDismissed = true; overlay.UpdateSettings(settings);
                    using (Bitmap dismissed = overlay.RenderPreview(420, 48))
                        Check(PixelDifference(enabled, dismissed, new Rectangle(270, 2, 146, 44)) > 100,
                            "The settings preview reflects the author watermark and its persistent dismissal.");
                }
            }
        }

        private static void VerifyGradientRendering()
        {
            using (var overlay = new LyricOverlay())
            {
                var settings = new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false, ShowTranslation = true, LongLineScroll = false,
                    LyricBrightness = 100, TextColor = "#C5C5C5", TranslationColor = "#A5A5A5",
                    ActiveColor = "#E84D66", GradientEndColor = "#4A84E8",
                    TranslationActiveColor = "#45D49B", TranslationGradientEndColor = "#C78AEF" };
                overlay.UpdateSettings(settings);
                overlay.SetLyrics("MMMMMMMMMMMMMM", "", "MMMMMMMMMMMMMM", true);
                overlay.SetLineTiming("gradient|0", 10, false);
                using (Bitmap solidUnsung = CurrentBitmap(overlay, 600, 72))
                {
                    settings.ColorMode = "gradient"; overlay.UpdateSettings(settings);
                    using (Bitmap gradientUnsung = CurrentBitmap(overlay, 600, 72))
                        Check(PixelDifference(solidUnsung, gradientUnsung, new Rectangle(0, 0, 600, 72)) == 0,
                            "Enabling gradients retains both neutral unsung colors before playback reaches the words.");
                }
                overlay.SetKaraokeProgress(.35, .35);
                using (Bitmap firstProgress = CurrentBitmap(overlay, 600, 72))
                {
                    int stableWidth = (int)(((SizeF)PrivateField(PrivateField(overlay, "_currentLine"), "_glyphSize")).Width * .25);
                    overlay.SetKaraokeProgress(.75, .75);
                    using (Bitmap laterProgress = CurrentBitmap(overlay, 600, 72))
                    {
                        Check(PixelDifference(firstProgress, laterProgress, new Rectangle(0, 0, stableWidth, 72)) == 0,
                            "Advancing karaoke keeps the colors of previously sung glyphs fixed to the complete lyric path.");
                        Check(PixelDifference(firstProgress, laterProgress, new Rectangle(0, 0, 600, 36)) > 100 &&
                            PixelDifference(firstProgress, laterProgress, new Rectangle(0, 36, 600, 36)) > 100,
                            "Karaoke advances the gradient highlight in both original and translation.");
                        settings.GradientEndColor = "#F5C869"; overlay.UpdateSettings(settings);
                        using (Bitmap changedOriginal = CurrentBitmap(overlay, 600, 72))
                        {
                            Check(PixelDifference(laterProgress, changedOriginal, new Rectangle(0, 0, 600, 36)) > 100,
                                "Changing the original gradient endpoint repaints the current original immediately.");
                            Check(PixelDifference(laterProgress, changedOriginal, new Rectangle(0, 36, 600, 36)) == 0,
                                "Changing the original gradient endpoint preserves the translated gradient.");
                            settings.TranslationGradientEndColor = "#F58B69"; overlay.UpdateSettings(settings);
                            using (Bitmap changedTranslation = CurrentBitmap(overlay, 600, 72))
                            {
                                Check(PixelDifference(changedOriginal, changedTranslation, new Rectangle(0, 36, 600, 36)) > 100,
                                    "Changing the translation gradient endpoint repaints its current line immediately.");
                                Check(PixelDifference(changedOriginal, changedTranslation, new Rectangle(0, 0, 600, 36)) == 0,
                                    "Changing the translation gradient endpoint preserves the original gradient.");
                                CheckMargins(changedTranslation); SaveDark(changedTranslation, "overlay-gradient-karaoke.png");
                            }
                        }
                    }
                }
                Check((double)PrivateField(overlay, "_originalProgress") == .75 && (double)PrivateField(overlay, "_translationProgress") == .75,
                    "Gradient edits preserve paused karaoke progress.");
                settings.KaraokeEnabled = false; overlay.UpdateSettings(settings);
                using (Bitmap staticGradient = CurrentBitmap(overlay, 600, 72))
                {
                    overlay.SetKaraokeProgress(.1, .2);
                    settings.TextColor = "#333333"; settings.TranslationColor = "#555555"; overlay.UpdateSettings(settings);
                    using (Bitmap sameStaticGradient = CurrentBitmap(overlay, 600, 72))
                        Check(PixelDifference(staticGradient, sameStaticGradient, new Rectangle(0, 0, 600, 72)) == 0,
                            "With karaoke disabled the whole lyric uses a stationary gradient independent of progress and unsung colors.");
                    settings.LyricBrightness = 60; overlay.UpdateSettings(settings);
                    using (Bitmap dimmed = CurrentBitmap(overlay, 600, 72))
                        Check(PixelDifference(staticGradient, dimmed, new Rectangle(0, 0, 600, 36)) > 100 &&
                            PixelDifference(staticGradient, dimmed, new Rectangle(0, 36, 600, 36)) > 100,
                            "Brightness applies to both complete gradient rows.");
                }
                using (Bitmap gradientPreview = overlay.RenderPreview(600, 72))
                {
                    CheckMargins(gradientPreview); SaveDark(gradientPreview, "overlay-gradient-static.png");
                    settings.ColorMode = "solid"; overlay.UpdateSettings(settings);
                    using (Bitmap solidPreview = overlay.RenderPreview(600, 72))
                        Check(PixelDifference(gradientPreview, solidPreview, new Rectangle(0, 0, 600, 36)) > 100 &&
                            PixelDifference(gradientPreview, solidPreview, new Rectangle(0, 36, 600, 36)) > 100,
                            "The settings preview uses the same switchable gradients as current lyrics.");
                }
            }
        }

        private static void VerifyGradientScrollRendering()
        {
            using (var overlay = new LyricOverlay())
            {
                overlay.UpdateSettings(new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false, ShowTranslation = false, LongLineScroll = true,
                    ColorMode = "gradient", KaraokeEnabled = false, ActiveColor = "#E84D66", GradientEndColor = "#4A84E8" });
                overlay.SetLyrics(new string('M', 60), "", "", true);
                overlay.SetLineTiming("gradient-scroll|0", double.NaN, false);
                using (Bitmap beforeScroll = CurrentBitmap(overlay, 240, 60))
                {
                    LyricScrollState scroll = ScrollFor(overlay, "_currentLine");
                    overlay.SetKaraokeProgress(40 / scroll.MaximumOffset, 0);
                    using (Bitmap afterScroll = CurrentBitmap(overlay, 240, 60))
                    {
                        Check(Math.Abs((double)PrivateField(PrivateField(overlay, "_currentLine"), "PaintedOffset") - 40) < .001,
                            "A long gradient lyric uses the existing scroll position.");
                        int changed = 0;
                        for (int y = 2; y < 58; y++) for (int x = 8; x < 192; x++)
                            if (beforeScroll.GetPixel(x + 40, y).ToArgb() != afterScroll.GetPixel(x, y).ToArgb()) changed++;
                        Check(changed == 0, "Scrolled glyphs keep their sentence-anchored gradient colors instead of adopting the viewport's colors.");
                    }
                }
            }
        }

        private static void VerifyPreview()
        {
            bool hasDengXian = false;
            try { using (var font = new FontFamily("等线")) hasDengXian = true; } catch (ArgumentException) { }
            using (LyricOverlay overlay = new LyricOverlay())
            {
                var settings = new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false, FontFamily = "Mistral", FontSize = 16, BoldLyrics = false };
                overlay.UpdateSettings(settings); overlay.SetLyrics("Flowers beside your window", "", "就不会开在你的窗前", true); overlay.SetLineTiming("font|0", 10, false); overlay.SetKaraokeProgress(.3, .3);
                using (Bitmap latinAndChinese = CurrentBitmap(overlay, 600, 72))
                {
                    settings.TranslationFontFamily = "Microsoft YaHei UI"; overlay.UpdateSettings(settings);
                    using (Bitmap explicitChinese = CurrentBitmap(overlay, 600, 72)) Check(PixelDifference(latinAndChinese, explicitChinese, new Rectangle(0, 36, 600, 36)) == 0, "A Latin font lacking CJK glyphs falls back to clear Chinese glyphs for translation.");
                    settings.TranslationFontFamily = "等线"; overlay.UpdateSettings(settings);
                    using (Bitmap independent = CurrentBitmap(overlay, 600, 72))
                    {
                        if (hasDengXian) Check(PixelDifference(latinAndChinese, independent, new Rectangle(0, 36, 600, 36)) > 100, "An independent translation font visibly changes Chinese glyphs.");
                        Check(PixelDifference(latinAndChinese, independent, new Rectangle(0, 0, 600, 36)) == 0, "Changing the translation font preserves original glyphs and karaoke progress.");
                        CheckMargins(independent); SaveDark(independent, "overlay-independent-translation-font.png");
                    }
                    settings.TranslationFontFamily = ""; settings.FontFamily = "等线"; overlay.UpdateSettings(settings);
                    using (Bitmap followed = CurrentBitmap(overlay, 600, 72)) if (hasDengXian) Check(PixelDifference(latinAndChinese, followed, new Rectangle(0, 36, 600, 36)) > 100, "Following a CJK-capable original font changes translated glyphs as well.");
                }
            }
            if (!hasDengXian) Console.WriteLine("Font shape comparison omitted: DengXian is not installed; fallback rendering remains checked.");
            using (LyricOverlay overlay = new LyricOverlay())
            {
                var settings = new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false, LyricBrightness = 145, TextColor = "#F9FDF7", TranslationColor = "#F8FCF8", ActiveColor = "#3D45EB", TranslationActiveColor = "#3D45EB" };
                overlay.UpdateSettings(settings); overlay.SetLyrics("就不会开在你的窗前", "", "The flowers beside your window", true); overlay.SetLineTiming("palette|0", 10, false); overlay.SetKaraokeProgress(.3, .3);
                using (Bitmap before = CurrentBitmap(overlay, 600, 72))
                {
                    settings.TextColor = "#AAC6EA"; overlay.UpdateSettings(settings);
                    using (Bitmap originalChange = CurrentBitmap(overlay, 600, 72))
                    {
                        Check(PixelDifference(before, originalChange, new Rectangle(0, 0, 600, 36)) > 100, "Changing the unsung original color repaints the current line immediately, including at 145 percent brightness.");
                        Check(PixelDifference(before, originalChange, new Rectangle(0, 36, 600, 36)) == 0, "Changing the original palette preserves translation colors.");
                        settings.TranslationColor = "#CEAEC8"; overlay.UpdateSettings(settings);
                        using (Bitmap translationChange = CurrentBitmap(overlay, 600, 72))
                        {
                            Check(PixelDifference(originalChange, translationChange, new Rectangle(0, 36, 600, 36)) > 100, "Changing the unsung translation color repaints its current line immediately.");
                            Check(PixelDifference(originalChange, translationChange, new Rectangle(0, 0, 600, 36)) == 0, "Changing translation colors preserves the original palette.");
                        }
                        Check((double)PrivateField(overlay, "_originalProgress") == .3 && (double)PrivateField(overlay, "_translationProgress") == .3, "Palette changes preserve paused karaoke progress.");
                    }
                    settings.KaraokeEnabled = false; settings.TextColor = "#EEAA66"; overlay.UpdateSettings(settings);
                    using (Bitmap noKaraoke = CurrentBitmap(overlay, 600, 72))
                    {
                        settings.ActiveColor = "#22FF88"; overlay.UpdateSettings(settings);
                        using (Bitmap newHighlight = CurrentBitmap(overlay, 600, 72)) Check(PixelDifference(noKaraoke, newHighlight, new Rectangle(0, 0, 600, 36)) == 0, "Disabling karaoke uses the original unsung color consistently.");
                    }
                }
            }
            foreach (string fontName in new[] { "Microsoft YaHei UI", "等线" })
            using (LyricOverlay overlay = new LyricOverlay())
            {
                overlay.UpdateSettings(new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false, FontFamily = fontName, FontSize = 16, BoldLyrics = fontName == "Microsoft YaHei UI" });
                using (Bitmap preview = overlay.RenderPreview(410, 48)) { CheckMargins(preview); SaveDark(preview, fontName == "等线" ? "overlay-font-light.png" : "overlay-font-clear.png"); }
            }
            using (var panel = new Panel { Width = 720, Height = 148, BackColor = Theme.Surface })
            {
                var progress = new DownloadProgress { Value = 64 }; progress.SetBounds(24, 30, 600, 20); panel.Controls.Add(progress);
                var percent = Theme.Label("64%", 9, Theme.Accent); percent.SetBounds(634, 26, 60, 28); panel.Controls.Add(percent);
                var action = Theme.Button("下载并安装", true); action.SetBounds(24, 80, 164, 40); panel.Controls.Add(action);
                var disabled = Theme.Button("下载并安装", true); disabled.Enabled = false; disabled.SetBounds(205, 80, 164, 40); panel.Controls.Add(disabled);
                using (var preview = new Bitmap(panel.Width, panel.Height)) { panel.DrawToBitmap(preview, panel.ClientRectangle); preview.Save("download-appearance.png", ImageFormat.Png); }
            }
            using (LyricOverlay overlay = new LyricOverlay())
            {
                overlay.UpdateSettings(new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false, KaraokeEnabled = true, LyricBrightness = 100,
                    ActiveColor = "#FF4433", TextColor = "#5484D1", TranslationColor = "#44CC66", TranslationActiveColor = "#CC44CC" });
                overlay.SetLyrics("Hello beautiful world", "", "你好，美丽的世界", true);
                overlay.SetLineTiming("karaoke|0", 10, true);
                using (Bitmap start = CurrentBitmap(overlay, 600, 72))
                {
                    overlay.SetKaraokeProgress(.5, .5);
                    using (Bitmap middle = CurrentBitmap(overlay, 600, 72))
                    {
                        Check(PixelDifference(start, middle, new Rectangle(0, 0, 600, 36)) > 60 && PixelDifference(start, middle, new Rectangle(0, 36, 600, 36)) > 60, "Playback progress changes glyph colors in both languages.");
                        overlay.SetLineTiming("karaoke|0", 5, false);
                        using (Bitmap paused = CurrentBitmap(overlay, 600, 72)) Check(PixelDifference(middle, paused, new Rectangle(0, 0, 600, 72)) == 0, "Pausing retains the current karaoke colors.");
                        overlay.SetKaraokeProgress(.2, .2);
                        using (Bitmap seek = CurrentBitmap(overlay, 600, 72)) Check(PixelDifference(middle, seek, new Rectangle(0, 0, 600, 72)) > 100, "Backward seek repositions the sung area without changing captions.");
                    }
                }
                using (Bitmap preview = overlay.RenderPreview(600, 72))
                {
                    int originalBase = 0, originalSung = 0, translatedBase = 0, translatedSung = 0;
                    for (int y = 0; y < preview.Height; y++) for (int x = 0; x < preview.Width; x++)
                    {
                        Color pixel = preview.GetPixel(x, y); if (pixel.A < 220) continue;
                        if (y < 36) { if (pixel.B > 170 && pixel.R < 120) originalBase++; if (pixel.R > 220 && pixel.G < 100) originalSung++; }
                        else { if (pixel.G > 170 && pixel.R < 120) translatedBase++; if (pixel.R > 170 && pixel.B > 170 && pixel.G < 110) translatedSung++; }
                    }
                    Check(originalBase > 60 && originalSung > 60 && translatedBase > 60 && translatedSung > 60, "Original and translation render their independent unsung and sung colors.");
                    CheckMargins(preview); SaveDark(preview, "overlay-karaoke-colors.png");
                }
            }
            using (LyricOverlay overlay = new LyricOverlay())
            {
                overlay.UpdateSettings(new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false, FontFamily = "細明體-ExtB", FontSize = 19, ShowTranslation = true });
                overlay.SetLyrics("Burn it all", "", "焚尽旧章", true);
                using (Bitmap taskbarCaption = CurrentBitmap(overlay, 410, 48))
                {
                    SizeF originalSize = (SizeF)PrivateField(PrivateField(overlay, "_currentLine"), "_glyphSize");
                    SizeF translatedSize = (SizeF)PrivateField(PrivateField(overlay, "_secondLine"), "_glyphSize");
                    Check(originalSize.Height >= 16 && translatedSize.Height >= 16, "A 48px taskbar must not shrink a 19pt bilingual caption before fitting its actual glyphs.");
                    CheckMargins(taskbarCaption);
                    SaveDark(taskbarCaption, "overlay-bilingual-taskbar.png");
                }
            }
            using (LyricOverlay overlay = new LyricOverlay())
            {
                AppSettings settings = new AppSettings { AuthorWatermarkDismissed = true, OverlayEnabled = false, ActiveColor = "#FF4433", TextColor = "#5484D1", TwoLines = true, FontSize = 18 };
                overlay.UpdateSettings(settings);
                using (Bitmap preview = overlay.RenderPreview(420, 60))
                {
                    int transparent = 0, colored = 0, active = 0, normal = 0;
                    for (int y = 0; y < preview.Height; y++)
                        for (int x = 0; x < preview.Width; x++)
                        {
                            Color pixel = preview.GetPixel(x, y);
                            if (pixel.A == 0) transparent++;
                            else colored++;
                            if (pixel.A > 200 && pixel.R > 180 && pixel.G < 120) active++;
                            if (pixel.A > 150 && pixel.B > 140 && pixel.R < 130) normal++;
                        }
                    Check(colored > 500 && transparent > preview.Width * preview.Height / 4, "A preview must contain visible glyphs on a genuinely transparent background.");
                    Check(active > 100 && normal > 100, "Two-line rendering must use both configured lyric colors.");
                    Check(preview.GetPixel(0, 0).A == 0 && preview.GetPixel(preview.Width - 1, preview.Height - 1).A == 0, "The overlay must not paint a rectangular background.");
                    preview.Save("overlay-preview.png", ImageFormat.Png);
                    using (Bitmap backdrop = new Bitmap(420, 60))
                    using (Graphics graphics = Graphics.FromImage(backdrop))
                    {
                        graphics.Clear(Color.FromArgb(17, 24, 39));
                        graphics.DrawImageUnscaled(preview, 0, 0);
                        backdrop.Save("overlay-preview-dark.png", ImageFormat.Png);
                    }
                }
                settings.ClickThrough = false;
                overlay.UpdateSettings(settings);
                using (Bitmap unlocked = overlay.RenderPreview(420, 60))
                {
                    Check(unlocked.GetPixel(200, 1).A > 0, "Unlocking must paint a continuous draggable strip, including empty pixels.");
                    unlocked.Save("overlay-preview-unlocked.png", ImageFormat.Png);
                }
            }
        }

        private static TaskbarSnapshot BottomBar(int width, int height, int thickness, float scale)
        {
            return new TaskbarSnapshot { Bounds = new Rectangle(0, height - thickness, width, thickness), MonitorBounds = new Rectangle(0, 0, width, height), WorkingArea = new Rectangle(0, 0, width, height - thickness), Scale = scale, Horizontal = true, Edge = 3 };
        }
        private static void CheckSafe(TaskbarSnapshot bar, OverlayLayout layout, IList<Rectangle> controls)
        {
            Check(bar.Bounds.Contains(layout.Bounds), "Lyrics must remain entirely within the visible taskbar.");
            foreach (Rectangle control in controls) Check(!layout.Bounds.IntersectsWith(control), "Lyrics must not overlap a reserved taskbar control.");
        }
        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
            _checks++;
        }
    }
}
