using System.IO;
using System.Text;
using IPhoneMirror.App.Services;

namespace IPhoneMirror.App.Runtime.Tests;

internal static partial class Program
{
    private static void VerifyDTouchWorkflow(Action<bool, string> check)
    {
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
