using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

namespace IPhoneMirror.App.Services;

internal enum DTouchFlowKind { Wait, WaitText, Manual, ConfirmText }
internal sealed record DTouchFlowRegion(double Left, double Top, double Right, double Bottom)
{
    internal bool IsValid => double.IsFinite(Left) && double.IsFinite(Top) &&
        double.IsFinite(Right) && double.IsFinite(Bottom) &&
        Left >= 0 && Top >= 0 && Right <= 1 && Bottom <= 1 &&
        Right - Left >= 0.01 && Bottom - Top >= 0.01;

    internal Rect ToPixels(int width, int height)
    {
        if (!IsValid || width <= 0 || height <= 0) throw new ArgumentException("Invalid OCR region.");
        return new Rect(new Point(Left * width, Top * height), new Point(Right * width, Bottom * height));
    }

    internal static DTouchFlowRegion FromPixels(Point first, Point last, double width, double height)
    {
        if (width <= 0 || height <= 0 || !double.IsFinite(width) || !double.IsFinite(height))
            throw new ArgumentException("Invalid preview dimensions.");
        double X(double x) => Math.Clamp(x / width, 0, 1);
        double Y(double y) => Math.Clamp(y / height, 0, 1);
        return new(Math.Min(X(first.X), X(last.X)), Math.Min(Y(first.Y), Y(last.Y)),
            Math.Max(X(first.X), X(last.X)), Math.Max(Y(first.Y), Y(last.Y)));
    }
}
internal sealed record DTouchFlowStep(DTouchFlowKind Kind, string Text, int Seconds, bool Exact = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DTouchFlowRegion? Region = null);
internal sealed record DTouchFlowDocument(int Version, DTouchFlowStep[] Steps);

internal static class DTouchFlow
{
    internal const int MaxSteps = 50;
    internal const int MaxBytes = 65536;
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<DTouchFlowKind>(allowIntegerValues: false) },
        MaxDepth = 8,
    };

    internal static void Validate(DTouchFlowDocument document)
    {
        if (document.Version != 1 || document.Steps is null || document.Steps.Length > MaxSteps)
            throw new InvalidDataException("DTouchFlowInvalid");
        foreach (var step in document.Steps)
            if (step is null || !Enum.IsDefined(step.Kind) || step.Text is null ||
                step.Text.Length > 256 || step.Seconds is < 1 or > 120 ||
                (step.Kind != DTouchFlowKind.Wait && string.IsNullOrWhiteSpace(step.Text)) ||
                (step.Region is not null && (!step.Region.IsValid ||
                    step.Kind is not (DTouchFlowKind.WaitText or DTouchFlowKind.ConfirmText))) ||
                (step.Kind is (DTouchFlowKind.WaitText or DTouchFlowKind.ConfirmText) && (step.Text.Contains('\r') || step.Text.Contains('\n'))))
                throw new InvalidDataException("DTouchFlowInvalid");
    }

    internal static DTouchFlowDocument Parse(byte[] data)
    {
        if (data.Length > MaxBytes) throw new InvalidDataException("DTouchFlowInvalid");
        var document = JsonSerializer.Deserialize<DTouchFlowDocument>(data, Json) ??
            throw new InvalidDataException("DTouchFlowInvalid");
        Validate(document);
        return document;
    }

    internal static byte[] Serialize(DTouchFlowDocument document)
    {
        Validate(document);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, Json);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("DTouchFlowInvalid");
        return bytes;
    }

    internal static DTouchFlowDocument Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxBytes) throw new InvalidDataException("DTouchFlowInvalid");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("DTouchFlowInvalid");
        return Parse(bytes);
    }

    internal static void Write(string path, DTouchFlowDocument document)
    {
        var bytes = Serialize(document);
        var fullPath = Path.GetFullPath(path);
        var temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static async Task RunAsync(DTouchFlowDocument document,
        Func<int, DTouchFlowStep, CancellationToken, Task> before,
        Func<DTouchFlowStep, CancellationToken, Task<bool>> readText,
        Func<DTouchFlowStep, CancellationToken, Task> manual,
        CancellationToken cancellation,
        Func<DTouchFlowStep, CancellationToken, Task>? confirmText = null,
        Action<int, DTouchFlowStep>? after = null)
    {
        Validate(document);
        if (document.Steps.Any(step => step.Kind == DTouchFlowKind.ConfirmText) && confirmText is null)
            throw new InvalidOperationException("DTouchFlowInvalid");
        for (var index = 0; index < document.Steps.Length; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var step = document.Steps[index];
            await before(index, step, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (step.Kind == DTouchFlowKind.Wait)
            {
                await Task.Delay(TimeSpan.FromSeconds(step.Seconds), cancellation);
                cancellation.ThrowIfCancellationRequested();
                after?.Invoke(index, step);
                continue;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(step.Seconds));
            try
            {
                if (step.Kind == DTouchFlowKind.Manual) await manual(step, timeout.Token);
                else if (step.Kind == DTouchFlowKind.ConfirmText) await confirmText!(step, timeout.Token);
                else
                {
                    while (true)
                    {
                        timeout.Token.ThrowIfCancellationRequested();
                        if (await readText(step, timeout.Token)) break;
                        await Task.Delay(TimeSpan.FromSeconds(1), timeout.Token);
                    }
                }
                timeout.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                throw new TimeoutException("DTouchFlowTimeout");
            }
            cancellation.ThrowIfCancellationRequested();
            after?.Invoke(index, step);
        }
    }
}
