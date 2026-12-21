using System.Security;
using System.Text;

namespace TinyExplorer;

// Looks for a piece of text inside a file, ignoring case. Text is read as its byte order mark says, otherwise as
// UTF-8, or as Korean ANSI (code page 949) when it is not valid UTF-8. Binary files never match.
internal static class FileContentSearch
{
    private const int BufferSize = 64 * 1024;
    private const int BinaryProbeSize = 8 * 1024;
    // Files whose contents are in the cloud only: reading one would download it.
    private const FileAttributes NotOnThisPc = FileAttributes.Offline |
        (FileAttributes)0x00040000 /* RECALL_ON_OPEN */ | (FileAttributes)0x00400000 /* RECALL_ON_DATA_ACCESS */;

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private static readonly Encoding KoreanAnsi = CodePagesEncodingProvider.Instance.GetEncoding(949)!;

    internal static bool CanRead(FileInfo file) => file.Length > 0 && (file.Attributes & NotOnThisPc) == 0;

    // False also for a file that cannot be read.
    internal static bool Contains(string path, string text, CancellationToken token)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.SequentialScan);
            var head = new byte[BinaryProbeSize];
            ReadOnlySpan<byte> start = head.AsSpan(0, stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false));
            bool marked = start.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ||
                start.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || start.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]);
            if (!marked && start.Contains((byte)0))
                return false;

            try
            {
                return Contains(stream, StrictUtf8, text, token);
            }
            catch (DecoderFallbackException)
            {
                return Contains(stream, KoreanAnsi, text, token);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    private static bool Contains(Stream stream, Encoding encoding, string text, CancellationToken token)
    {
        stream.Position = 0;
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true, BufferSize, leaveOpen: true);
        // The end of each block is kept before the next, for text lying across the two.
        int overlap = text.Length - 1;
        var buffer = new char[overlap + BufferSize];
        int kept = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int read = reader.Read(buffer, kept, buffer.Length - kept);
            if (read == 0)
                return false;
            int length = kept + read;
            if (((ReadOnlySpan<char>)buffer.AsSpan(0, length)).Contains(text, StringComparison.OrdinalIgnoreCase))
                return true;
            kept = Math.Min(overlap, length);
            Array.Copy(buffer, length - kept, buffer, 0, kept);
        }
    }
}
