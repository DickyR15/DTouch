using System.IO;
using System.Text;
using IPhoneMirror.App.Services;

namespace IPhoneMirror.App.Runtime.Tests;

internal static partial class Program
{
    private static void VerifyDTouchWorkflow(Action<bool, string> check)
    {
        // Use an injected Windows power API; tests never alter machine power state.
        var powerCalls = new List<uint>();
        var power = new DTouchMirroringPower(flags => { powerCalls.Add(flags); return 1; });
        check(!power.SetActive(false) && powerCalls.Count == 0, "Idle mirroring must not request wake");
        check(power.SetActive(true) && power.SetActive(true) && powerCalls.SequenceEqual(new uint[] { 0x80000001 }),
            "Mirroring must request system wake only once");
        check(!power.SetActive(false) && powerCalls.SequenceEqual(new uint[] { 0x80000001, 0x80000000 }),
            "Stopping mirroring must release the Windows power request");
        check(!new DTouchMirroringPower(_ => 0).SetActive(true), "Failed power request must not report active");
        var powerSettings = new IPhoneMirror.App.Updater.UpdateSettings { DTouchKeepWindowsAwake = true };
        check(powerSettings.Clone().DTouchKeepWindowsAwake &&
            !IPhoneMirror.App.Updater.UpdateSettingsStore.DeserializeSettings("{}").DTouchKeepWindowsAwake,
            "Power preference must clone and default to opt-in");
        var document = new DTouchFlowDocument(1,
            [new(DTouchFlowKind.WaitText, "設定", 2, true), new(DTouchFlowKind.Manual, "Inspect phone", 2)]);
        var restored = DTouchFlow.Parse(DTouchFlow.Serialize(document));
        check(restored.Version == 1 && restored.Steps.SequenceEqual(document.Steps), "Workflow JSON round trip");
        void Invalid(string json)
        {
            try { DTouchFlow.Parse(Encoding.UTF8.GetBytes(json)); }
            catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException) { return; }
            throw new InvalidOperationException("Invalid workflow accepted");
        }
        Invalid("{\"Version\":2,\"Steps\":[]}");
        Invalid("{\"Version\":1,\"Steps\":[{\"Kind\":\"Tap\",\"Text\":\"x\",\"Seconds\":1}]}");
        Invalid("{\"Version\":1,\"Steps\":[{\"Kind\":\"Wait\",\"Text\":\"\",\"Seconds\":0}]}");
        Invalid("{\"Version\":1,\"Steps\":[],\"Command\":\"run\"}");
        var region = DTouchFlowRegion.FromPixels(new System.Windows.Point(80, 180), new System.Windows.Point(20, 100), 100, 200);
        check(region.IsValid && region.ToPixels(200, 400) == new System.Windows.Rect(40, 200, 120, 160),
            "Workflow region scales across resolutions and supports reverse drag");
        var scoped = new DTouchFlowDocument(1, [new(DTouchFlowKind.WaitText, "Wi-Fi", 2, true, region)]);
        check(DTouchFlow.Parse(DTouchFlow.Serialize(scoped)).Steps.SequenceEqual(scoped.Steps), "Workflow region JSON round trip");
        var page = new ScreenTextPage(new[]
        {
            ("Wi-Fi", (IEnumerable<(string Text, System.Windows.Rect Bounds)>)new[] { ("Wi-Fi", new System.Windows.Rect(5, 5, 30, 10)) }),
            ("Wi-Fi", (IEnumerable<(string Text, System.Windows.Rect Bounds)>)new[] { ("Wi-Fi", new System.Windows.Rect(25, 120, 30, 10)) }),
        });
        var pixels = region.ToPixels(100, 200);
        check(page.Find("Wi-Fi", true, limit: 2).Count == 2 &&
            page.Find("Wi-Fi", true, limit: 1, region: pixels).Single().Start > 0,
            "Region filtering must run before result cap");
        check(page.Find("Wi-Fi", true, region: new System.Windows.Rect(25, 120, 10, 10)).Count == 0,
            "Region must reject partially contained matches");
        check(page.TryLocateStableMatch("Wi-Fi", new System.Windows.Rect(25, 120, 30, 10), out var center, pixels) &&
            center == new System.Windows.Point(40, 125), "Region-specific stable match failed");
        try
        {
            DTouchFlow.Validate(new(1, [new(DTouchFlowKind.WaitText, "x", 2, false, new(0, 0, 1.1, 1))]));
            throw new Exception("Invalid region accepted");
        }
        catch (InvalidDataException) { }
        try
        {
            DTouchFlow.Validate(new(1, [new(DTouchFlowKind.Manual, "x", 2, false, region)]));
            throw new Exception("Region accepted for non-OCR step");
        }
        catch (InvalidDataException) { }
        var all = new DTouchFlowStep(DTouchFlowKind.WaitAllText, "Wi-Fi|設定", 2);
        var any = all with { Kind = DTouchFlowKind.WaitAnyText };
        check(!DTouchFlow.TextConditionMet(all, page, null) && DTouchFlow.TextConditionMet(any, page, null),
            "All/any conditions failed");
        check(!DTouchFlow.TextConditionMet(any, page, new System.Windows.Rect(80, 0, 20, 20)),
            "Conditions must respect region");
        check(DTouchFlow.Parse(DTouchFlow.Serialize(new(1, [all, any]))).Steps.SequenceEqual(new[] { all, any }),
            "Multi-condition JSON round trip");
        foreach (var invalid in new[] { "Wi-Fi", "Wi-Fi||設定", "Wi-Fi|wi-fi", "a|b|c|d|e|f|g|h|i" })
        {
            try
            {
                DTouchFlow.Validate(new(1, [all with { Text = invalid }]));
                throw new Exception("Invalid conditions accepted");
            }
            catch (InvalidDataException) { }
        }
        // Transcribed example lines, not an actual image OCR result.
        var review = DTouchAmountReview.ExtractLines("選擇優惠券\n8.8 折 最高折抵 $1,000\n低消 $3,000\n已使用 86%\n享 -$504 折扣\n總付款金額 $3,645\n付款方式");
        check(review.SequenceEqual(new[] { "8.8 折 最高折抵 $1,000", "低消 $3,000", "享 -$504 折扣", "總付款金額 $3,645" }),
            "Read-only amount extraction failed");
        // Transcribed example, including repeated coupon headings. No screenshots in the repo.
        var structured = DTouchAmountReview.Structure("選擇優惠券\n8.8 折 最高折抵 $1,000\n低消 $3,000\n8.9 折 最高折抵 $2,500\n低消 $2,000\n9 折 最高折抵 $2,000\n低消 $2,000\n9 折 最高折抵 $2,000\n低消 $2,000\n9 折 最高折抵 $1,000\n低消 $3,000\n總付款金額 $3,645");
        check(structured.Coupons.Count == 5 &&
            structured.Coupons[0] == new DTouchCouponText("8.8 折", "$1,000", "$3,000") &&
            structured.Coupons[1].Maximum == "$2,500" &&
            structured.Coupons[2] == structured.Coupons[3] &&
            structured.Total == "$3,645", "Structured review must retain visible order and duplicates");
        var incomplete = DTouchAmountReview.Structure("9 折 最高折抵 $2,000\n其他文字\n低消 $2,000\n總付款金額 $3,645\n總付款金額 $3,645");
        check(incomplete.Coupons.Single().Minimum is null && incomplete.Total is null,
            "Ambiguous fields must remain unknown");
        check(DTouchAmountReview.Structure("８．９折 最高折抵 ＄２，５００\n低消 ＄２，０００").Coupons.Single().Maximum == "$2,500",
            "Fullwidth amount review failed");
        check(DTouchAmountReview.Structure("總付款金額 $3,64\n低消 $2,000").Total is null,
            "Malformed amount must not be accepted");
        // Manually transcribed from the Windows OCR review screenshot.
        // Do not treat a bare negative discount or orphan minimum as a total.
        var spaced = DTouchAmountReview.Structure("9 · 4 折 最 高 折 抵 $ 1, 500\n低 消 $ 2, 000\n9 · 5 折 最 高 折 抵 $ 1, 500\n低 消 $ 2, 000\n商 城 95 折 券\n低 消 $ 0\n低 消 $ 0\n9 · 5 折 最 高 折 抵 $ 60\n低 消 $ 999\n- $ 252");
        check(spaced.Coupons.SequenceEqual(new[]
        {
            new DTouchCouponText("9.4 折", "$1,500", "$2,000"),
            new DTouchCouponText("9.5 折", "$1,500", "$2,000"),
            new DTouchCouponText("9.5 折", "$60", "$999")
        }) && spaced.Total is null && spaced.RawLines.Contains("- $ 252"),
            "Spaced Windows OCR transcript must retain only explicit complete cash headings");
        check(DTouchAmountReview.Structure("總 付 款 金 額：$ 3, 645").Total == "$3,645",
            "Spaced explicit payment label must parse");
        check(DTouchAmountReview.Structure("總 付 款 金 額 $ 3, 645\n總付款金額 $3,64").Total is null &&
            DTouchAmountReview.Structure("總付款金額 $ 3 645").Total is null &&
            DTouchAmountReview.Structure("9 4 折 最 高 折 抵 $1,500").Coupons.Count == 0,
            "Malformed totals and missing numeric punctuation must not be inferred");
        var points = DTouchAmountReview.Structure("5% 蝦 幣 回 饋 最 高 回 饋\n4,000 蝦 幣\n低 消 $ 0");
        check(points.Coupons.Count == 0 && points.Total is null &&
            points.RawLines.Contains("4,000 蝦 幣"),
            "Points text is retained for manual review, never treated as cash");
        // Synthetic BGRA controls: selected, empty gray ring, and ambiguous colors.
        static byte[] ControlPixels(int kind)
        {
            const int size = 68;
            var bytes = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var dx = (x + 0.5 - size / 2d) / (size / 2d);
                var dy = (y + 0.5 - size / 2d) / (size / 2d);
                var d = dx * dx + dy * dy;
                var i = (y * size + x) * 4;
                byte r = 255, g = 255, b = 255;
                if ((kind == 0 && d < 0.9 * 0.9 && !(Math.Abs(dx) < 0.12 && Math.Abs(dy) < 0.42)) || kind == 3)
                { r = 224; g = 85; b = 54; }
                else if (kind == 1 && d > 0.78 * 0.78 && d < 0.9 * 0.9)
                { r = g = b = 130; }
                bytes[i] = b; bytes[i + 1] = g; bytes[i + 2] = r; bytes[i + 3] = 255;
            }
            return bytes;
        }
        check(DTouchSelectionReview.ClassifyBgra(ControlPixels(0), 68, 68) == DTouchSelectionState.Selected,
            "Selected control color review failed");
        check(DTouchSelectionReview.ClassifyBgra(ControlPixels(1), 68, 68) == DTouchSelectionState.Unselected,
            "Unselected control color review failed");
        check(DTouchSelectionReview.ClassifyBgra(ControlPixels(2), 68, 68) == DTouchSelectionState.Unknown &&
            DTouchSelectionReview.ClassifyBgra(ControlPixels(3), 68, 68) == DTouchSelectionState.Unknown,
            "Ambiguous solid controls must not be classified");
        // Recreate the larger, slightly off-center framing reported by the
        // user, without storing any of their original screenshots.
        static byte[] PaddedControl(int kind)
        {
            const int width = 112, height = 104;
            var bytes = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var dx = (x + 0.5 - 61) / 24;
                var dy = (y + 0.5 - 48) / 24;
                var d = dx * dx + dy * dy;
                var i = (y * width + x) * 4;
                byte r = 255, g = 255, b = 255;
                var mark = (Math.Abs(dy - (dx + 0.12)) < 0.10 && dx is >= -0.48 and <= -0.12) ||
                    (Math.Abs(dy + 0.85 * dx - 0.15) < 0.10 && dx is > -0.12 and <= 0.48);
                if ((kind == 0 && d < 1 && !mark) ||
                    (kind == 2 && d < 1) ||
                    (kind == 3 && Math.Abs(dx) < 1 && Math.Abs(dy) < 1 && !mark) ||
                    (kind == 4 && ((d < 1 && !mark) || ((x - 10) * (x - 10) + (y - 10) * (y - 10) < 36))))
                { r = 238; g = 77; b = 45; }
                else if (kind == 1 && d is > 0.84 and < 1)
                { r = g = b = 150; }
                bytes[i] = b; bytes[i + 1] = g; bytes[i + 2] = r; bytes[i + 3] = 255;
            }
            return bytes;
        }
        check(DTouchSelectionReview.ClassifyBgra(PaddedControl(0), 112, 104) == DTouchSelectionState.Selected,
            "Selected review must tolerate manual padding and offset");
        check(DTouchSelectionReview.ClassifyBgra(PaddedControl(1), 112, 104) == DTouchSelectionState.Unselected,
            "Thin gray ring with padding must remain recognizable");
        foreach (var kind in new[] { 2, 3, 4 })
            check(DTouchSelectionReview.ClassifyBgra(PaddedControl(kind), 112, 104) == DTouchSelectionState.Unknown,
                "Ambiguous padded solid circle, square or multiple marks must remain unknown");
        // Antialiased neutral outlines: less than one percent of a padded
        // crop may be dark. Keep solid, partial and noncircular marks unknown.
        static byte[] ThinOutline(int kind, int diameter, int size)
        {
            var bytes = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var dx = x + 0.5 - (size / 2d + 4);
                var dy = y + 0.5 - (size / 2d - 6);
                var radius = diameter / 2d;
                var distance = kind == 1 ? Math.Max(Math.Abs(dx), Math.Abs(dy)) :
                    Math.Sqrt(dx * dx + dy * dy);
                var coverage = Math.Clamp(1 - Math.Abs(distance - radius), 0, 1);
                if (kind == 2 && dx > 0 || kind == 3) coverage = 0;
                if (kind == 4) coverage = distance <= radius ? 1 : 0;
                if (kind == 5)
                {
                    var other = Math.Sqrt((x - 10) * (x - 10) + (y - 10) * (y - 10));
                    coverage = Math.Max(coverage, Math.Clamp(1 - Math.Abs(other - 5), 0, 1));
                }
                var shade = (byte)(255 - (kind == 6 ? 15 : 115) * coverage);
                var i = (y * size + x) * 4;
                bytes[i] = bytes[i + 1] = bytes[i + 2] = shade;
                bytes[i + 3] = 255;
            }
            return bytes;
        }
        check(DTouchSelectionReview.ClassifyBgra(ThinOutline(0, 48, 120), 120, 120) == DTouchSelectionState.Unselected &&
            DTouchSelectionReview.ClassifyBgra(ThinOutline(0, 70, 120), 120, 120) == DTouchSelectionState.Unselected &&
            DTouchSelectionReview.ClassifyBgra(ThinOutline(0, 18, 64), 64, 64) == DTouchSelectionState.Unselected,
            "Antialiased thin gray rings must remain recognizable across scales");
        foreach (var kind in new[] { 1, 2, 3, 4, 5, 6 })
            check(DTouchSelectionReview.ClassifyBgra(ThinOutline(kind, 48, 120), 120, 120) == DTouchSelectionState.Unknown,
                "Thin outline fallback must reject squares, partial rings, blank, solid, multiple and low-contrast marks");
        // Synthetic OCR labels and an isolated circular control, not user screenshots.
        static ScreenTextPage CouponPage(bool duplicate = false, bool missingTitle = false, bool wrongOkay = false)
        {
            var lines = new List<(string Text, IEnumerable<(string Text, System.Windows.Rect Bounds)> Words)>();
            void Add(string text, System.Windows.Rect bounds) => lines.Add((text, new[] { (text, bounds) }));
            if (!missingTitle) Add("選 擇 優 惠 券", new(120, 45, 120, 20));
            Add("最 佳 首 選", new(302, 165, 42, 10));
            if (duplicate) Add("最佳首選", new(302, 360, 42, 10));
            Add(wrongOkay ? "下單" : "好 的", new(164, 735, 32, 18));
            return new ScreenTextPage(lines);
        }
        check(DTouchPreferredCoupon.TryLabels(CouponPage(), 360, 780, out _, out _) &&
            !DTouchPreferredCoupon.TryLabels(CouponPage(duplicate: true), 360, 780, out _, out _) &&
            !DTouchPreferredCoupon.TryLabels(CouponPage(missingTitle: true), 360, 780, out _, out _) &&
            !DTouchPreferredCoupon.TryLabels(CouponPage(wrongOkay: true), 360, 780, out _, out _) &&
            !DTouchPreferredCoupon.TryLabels(CouponPage(), 780, 360, out _, out _),
            "Preferred coupon assistance must require unique coupon page labels");
        var checkout = new ScreenTextPage(new[]
        {
            ("結 帳", (IEnumerable<(string Text, System.Windows.Rect Bounds)>)new[] { ("結 帳", new System.Windows.Rect(150, 40, 60, 20)) }),
            ("蝦 皮 優 惠 券", (IEnumerable<(string Text, System.Windows.Rect Bounds)>)new[] { ("蝦 皮 優 惠 券", new System.Windows.Rect(20, 550, 140, 20)) }),
            ("賣場優惠券", (IEnumerable<(string Text, System.Windows.Rect Bounds)>)new[] { ("賣場優惠券", new System.Windows.Rect(20, 250, 140, 20)) }),
            ("結帳", (IEnumerable<(string Text, System.Windows.Rect Bounds)>)new[] { ("結帳", new System.Windows.Rect(260, 730, 60, 20)) }),
        });
        check(DTouchPreferredCoupon.CheckoutEntry(checkout, 360, 780).Top == 550 &&
            DTouchPreferredCoupon.CheckoutEntry(CouponPage(), 360, 780).IsEmpty,
            "Only the Shopee coupon entry on checkout is a valid opening target");
        var now = new DateTime(2026, 12, 13, 8, 0, 0, DateTimeKind.Local);
        check(DTouchPreferredCoupon.TrySchedule("2026-12-13 08:00:01", now, out _) &&
            !DTouchPreferredCoupon.TrySchedule("2026-12-13 07:59:59", now, out _) &&
            !DTouchPreferredCoupon.TrySchedule("2026-12-15 08:00:00", now, out _) &&
            !DTouchPreferredCoupon.TrySchedule("08:00", now, out _),
            "Preferred coupon timer must require a future explicit local appointment");
        static System.Windows.Media.Imaging.BitmapSource CouponImage(bool ring)
        {
            const int width = 360, height = 780;
            var image = new byte[width * height * 4];
            Array.Fill(image, (byte)255);
            if (ring)
                for (int y = 195; y < 225; y++)
                for (int x = 308; x < 338; x++)
                {
                    var d = Math.Sqrt(Math.Pow(x + .5 - 323, 2) + Math.Pow(y + .5 - 210, 2));
                    if (d < 10 || d > 12) continue;
                    int i = (y * width + x) * 4;
                    image[i] = image[i + 1] = image[i + 2] = 150;
                }
            var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, image, width * 4);
            bitmap.Freeze();
            return bitmap;
        }
        check(DTouchPreferredCoupon.Locate(CouponPage(), CouponImage(true))?.State == DTouchSelectionState.Unselected &&
            DTouchPreferredCoupon.Locate(CouponPage(), CouponImage(false)) is null,
            "Preferred coupon must identify the isolated unchecked circle and reject blank area");
        var source = System.Windows.Media.Imaging.BitmapSource.Create(100, 200, 96, 96,
            System.Windows.Media.PixelFormats.Bgra32, null, new byte[100 * 200 * 4], 400);
        source.Freeze();
        var annotated = DTouchFlowPreview.Create(source, new System.Windows.Rect(10, 20, 30, 40));
        check(annotated.IsFrozen && annotated.PixelWidth == 100 && annotated.PixelHeight == 200,
            "Workflow preview dimensions or immutability changed");
        try
        {
            DTouchFlowPreview.Create(source, new System.Windows.Rect(101, 0, 1, 1));
            throw new Exception("Out-of-frame preview accepted");
        }
        catch (ArgumentException) { }
        // Run on worker thread; WPF test dispatcher must not be synchronously blocked by captured context.
        Task.Run(async () =>
        {
            var order = new List<string>();
            await DTouchFlow.RunAsync(document, (i, step, ct) => { order.Add(i.ToString()); return Task.CompletedTask; },
                (step, ct) => { order.Add(step.Text); return Task.FromResult(true); },
                (step, ct) => { order.Add(step.Text); return Task.CompletedTask; }, CancellationToken.None,
                after: (i, step) => order.Add("done:" + i));
            check(order.SequenceEqual(new[] { "0", "設定", "done:0", "1", "Inspect phone", "done:1" }), "Workflow execution order");
            var confirmed = new DTouchFlowDocument(1, [new(DTouchFlowKind.ConfirmText, "Wi-Fi", 2, true)]);
            check(DTouchFlow.Parse(DTouchFlow.Serialize(confirmed)).Steps.SequenceEqual(confirmed.Steps), "Confirmed OCR workflow round trip");
            var count = 0;
            await DTouchFlow.RunAsync(confirmed, (_, _, _) => Task.CompletedTask, (_, _) => throw new InvalidOperationException("Unexpected OCR wait"),
                (_, _) => throw new InvalidOperationException("Unexpected manual action"), CancellationToken.None,
                (step, token) => { check(step.Text == "Wi-Fi" && step.Exact, "Confirmed target changed"); count++; return Task.CompletedTask; });
            check(count == 1, "Confirmed step must dispatch once");
            try
            {
                await DTouchFlow.RunAsync(confirmed, (_, _, _) => Task.CompletedTask, (_, _) => Task.FromResult(true),
                    (_, _) => Task.CompletedTask, CancellationToken.None);
                throw new Exception("Missing confirmation handler accepted");
            }
            catch (InvalidOperationException) { }
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try
            {
                await DTouchFlow.RunAsync(document, (_, _, _) => throw new InvalidOperationException("Cancelled before start"),
                    (_, _) => Task.FromResult(true), (_, _) => Task.CompletedTask, cancelled.Token);
                throw new InvalidOperationException("Workflow ignored cancellation");
            }
            catch (OperationCanceledException) { }
            try
            {
                await DTouchFlow.RunAsync(new(1, [new(DTouchFlowKind.WaitText, "x", 1)]),
                    (_, _, _) => Task.CompletedTask, (_, _) => Task.FromResult(false), (_, _) => Task.CompletedTask, CancellationToken.None);
                throw new InvalidOperationException("Workflow ignored timeout");
            }
            catch (TimeoutException) { }
        }).GetAwaiter().GetResult();
    }
}
