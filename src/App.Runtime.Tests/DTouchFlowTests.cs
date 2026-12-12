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
        // Run on worker thread; WPF test dispatcher must not be synchronously blocked by captured context.
        Task.Run(async () =>
        {
            var order = new List<string>();
            await DTouchFlow.RunAsync(document, (i, step, ct) => { order.Add(i.ToString()); return Task.CompletedTask; },
                (step, ct) => { order.Add(step.Text); return Task.FromResult(true); },
                (step, ct) => { order.Add(step.Text); return Task.CompletedTask; }, CancellationToken.None);
            check(order.SequenceEqual(new[] { "0", "設定", "1", "Inspect phone" }), "Workflow execution order");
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
