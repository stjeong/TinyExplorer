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

    internal static bool TrySend(string path)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            // The running instance may still be starting up and not listening yet.
            client.Connect(5000);
            using var writer = new StreamWriter(client, Utf8);
            writer.WriteLine(path);
            writer.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static async Task ListenAsync(Action<string> received, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                using var reader = new StreamReader(server, Utf8);
                if (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { Length: > 0 } path)
                    received(path);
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
