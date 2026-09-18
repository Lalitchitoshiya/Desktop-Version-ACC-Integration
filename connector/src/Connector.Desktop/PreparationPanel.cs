using System.IO;
using System.Text.Json;
using Connector.Desktop.Bridge;

namespace Connector.Desktop;

internal sealed class PreparationPanel(PublicationPreparation preparation, Action<object> send, CancellationToken lifetime)
{
    private CancellationTokenSource? active;
    public async Task HandleAsync(string command)
    {
        if (command == "cancel-preparation") { active?.Cancel(); return; }
        var parts = command.Split(':', 2);
        if (parts.Length != 2 || !Guid.TryParse(parts[1], out var requestId)) return;
        void Status(string message, bool busy) => send(new { type = "preparation-status", requestId, message, busy });
        try
        {
            if (parts[0] == "get-preparation")
            {
                var report = await preparation.LatestAsync(requestId, lifetime);
                send(new { type = "preparation-report", requestId, report });
                return;
            }
            if (active is not null) { Status("Another package is being prepared. Wait for it to finish.", false); return; }
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            active = operation;
            Status("Preparing locally. Nothing will be uploaded.", true);
            var progress = new Progress<string>(message => Status(message, true));
            try
            {
                var report = await Task.Run(() => preparation.PrepareAsync(requestId, operation.Token,
                    message => ((IProgress<string>)progress).Report(message)), operation.Token);
                send(new { type = "preparation-report", requestId, report });
            }
            finally { active = null; Status("Preparation finished. No cloud operation was performed.", false); }
        }
        catch (OperationCanceledException) { Status("Preparation cancelled. No cloud operation was performed.", false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Status("Could not read or save the local package. Check disk space and file access.", false); }
        catch (ExportRejectedException e) { Status(e.Message, false); }
        catch (InvalidOperationException e) { Status(e.Message, false); }
        catch (Exception e) when (e is JsonException or FormatException or ArgumentException)
        { Status("The saved receipt or source could not be converted. Inspect a fresh export and retry.", false); }
    }
}
