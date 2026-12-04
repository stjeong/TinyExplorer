using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace TinyExplorer;

// Carries folder paths from a later launch (--add <path>) to the running instance.
internal static class InstanceChannel
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private static readonly string PipeName =
        $"TinyExplorer.stjeong.{Environment.UserName}.{Process.GetCurrentProcess().SessionId}";

    // One line per request: the tab index (empty when none), a tab, then the path. Paths cannot hold tabs.
    internal static bool TrySend(string path, int? tabIndex)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            // The running instance may still be starting up and not listening yet.
            client.Connect(5000);
            using var writer = new StreamWriter(client, Utf8);
            writer.WriteLine($"{tabIndex}\t{path}");
            writer.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static async Task ListenAsync(Action<string, int?> received, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                using var reader = new StreamReader(server, Utf8);
                if (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line &&
                    line.Split('\t', 2) is [var index, { Length: > 0 } path])
                    received(path, int.TryParse(index, out int tabIndex) ? tabIndex : null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // A client that disconnects early must not stop the listener.
                Debug.WriteLine(ex);
            }
        }
    }
}
