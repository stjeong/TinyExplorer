namespace TinyExplorer;

// The search box's "종류" choice: each word names a kind of entry (symlink, hidden, 폴더, image…), and an entry is
// listed when it is of every kind named. A word that is only the start of names (sym, hid) stands for any of them,
// so the list follows the typing.
internal static class FileKinds
{
    private sealed record Kind(string[] Names, string Description, Func<FileSystemInfo, bool> Matches);

    private const uint SymbolicLinkTag = 0xA000000C; // IO_REPARSE_TAG_SYMLINK
    private const uint MountPointTag = 0xA0000003; // IO_REPARSE_TAG_MOUNT_POINT
    // FILE_ATTRIBUTE_RECALL_ON_OPEN and FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS: placeholders of cloud files.
    private const FileAttributes CloudAttributes = (FileAttributes)0x40000 | (FileAttributes)0x400000 | FileAttributes.Offline;

    private static readonly Kind[] All =
    [
        new(["symlink", "심볼릭링크", "심볼릭"], "심볼릭 링크", entry => ReparseTag(entry) == SymbolicLinkTag),
        new(["junction", "정션"], "정션", entry => entry is DirectoryInfo && ReparseTag(entry) == MountPointTag),
        new(["link", "링크"], "심볼릭 링크 또는 정션", entry => ReparseTag(entry) is SymbolicLinkTag or MountPointTag),
        new(["reparse"], "재분석 지점", entry => Has(entry, FileAttributes.ReparsePoint)),
        new(["shortcut", "바로가기"], "바로 가기", entry => entry is FileInfo && HasExtension(entry, ".lnk", ".url")),
        new(["hidden", "숨김"], "숨김", entry => Has(entry, FileAttributes.Hidden)),
        new(["system", "시스템"], "시스템", entry => Has(entry, FileAttributes.System)),
        new(["readonly", "읽기전용"], "읽기 전용", entry => Has(entry, FileAttributes.ReadOnly)),
        new(["encrypted", "암호화"], "암호화", entry => Has(entry, FileAttributes.Encrypted)),
        new(["compressed", "압축됨"], "압축됨 (NTFS)", entry => Has(entry, FileAttributes.Compressed)),
        new(["sparse"], "스파스 파일", entry => Has(entry, FileAttributes.SparseFile)),
        new(["offline", "오프라인"], "오프라인", entry => Has(entry, FileAttributes.Offline)),
        new(["cloud", "클라우드"], "클라우드 (내려받지 않음)", entry => Attributes(entry) is { } attributes && (attributes & CloudAttributes) != 0),
        new(["temporary", "임시"], "임시", entry => Has(entry, FileAttributes.Temporary)),
        new(["empty", "빈"], "빈 파일·폴더", IsEmpty),
        new(["file", "파일"], "파일", entry => entry is FileInfo),
        new(["folder", "directory", "dir", "폴더", "디렉터리"], "폴더", entry => entry is DirectoryInfo),
        new(["image", "이미지", "사진"], "이미지", entry => entry is FileInfo && HasExtension(entry,
            ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".heic", ".heif", ".avif", ".svg", ".jxl")),
        new(["video", "동영상", "비디오"], "동영상", entry => entry is FileInfo && HasExtension(entry,
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".flv", ".mpg", ".mpeg", ".m2ts", ".3gp")),
        new(["audio", "음악", "오디오"], "음악", entry => entry is FileInfo && HasExtension(entry,
            ".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a", ".wma", ".opus", ".aiff", ".ape")),
        new(["document", "문서"], "문서", entry => entry is FileInfo && HasExtension(entry,
            ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".hwp", ".hwpx", ".txt", ".md", ".rtf", ".odt",
            ".ods", ".odp", ".csv")),
        new(["archive", "압축파일"], "압축 파일", entry => entry is FileInfo && HasExtension(entry,
            ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".cab")),
        new(["executable", "exe", "실행파일"], "실행 파일", entry => entry is FileInfo && HasExtension(entry,
            ".exe", ".msi", ".bat", ".cmd", ".ps1", ".com", ".scr", ".msix", ".appx")),
    ];

    // The search box's list: each kind's name, with what it is.
    internal static IEnumerable<(string Name, string Description)> List =>
        All.Select(kind => (kind.Names[0], kind.Description));

    // The names shown when a word is not known.
    internal static string Help => string.Join(", ", All.Select(kind => kind.Names[0]));

    // Null with the first unknown word when a word starts no kind's name.
    internal static Func<FileSystemInfo, bool>? Parse(string term, out string? unknown)
    {
        unknown = null;
        var all = new List<Kind[]>();
        foreach (string word in term.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            Kind[] exact = All.Where(kind => kind.Names.Contains(word, StringComparer.OrdinalIgnoreCase)).ToArray();
            Kind[] kinds = exact.Length > 0 ? exact
                : All.Where(kind => kind.Names.Any(name => name.StartsWith(word, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (kinds.Length == 0)
            {
                unknown = word;
                return null;
            }
            all.Add(kinds);
        }
        return entry => all.All(kinds => kinds.Any(kind => Matches(kind, entry)));
    }

    private static bool Matches(Kind kind, FileSystemInfo entry)
    {
        try
        {
            return kind.Matches(entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static FileAttributes? Attributes(FileSystemInfo entry)
    {
        try
        {
            return entry.Attributes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool Has(FileSystemInfo entry, FileAttributes attribute) =>
        Attributes(entry) is { } attributes && attributes.HasFlag(attribute);

    private static uint ReparseTag(FileSystemInfo entry) =>
        Has(entry, FileAttributes.ReparsePoint) ? LinkTransfer.ReparseTag(entry.FullName) : 0;

    private static bool HasExtension(FileSystemInfo entry, params string[] extensions) =>
        extensions.Contains(entry.Extension, StringComparer.OrdinalIgnoreCase);

    private static bool IsEmpty(FileSystemInfo entry) => entry switch
    {
        // A link is not empty: its size is that of the link, not of what it points to.
        _ when Has(entry, FileAttributes.ReparsePoint) => false,
        FileInfo file => file.Length == 0,
        DirectoryInfo directory => !directory.EnumerateFileSystemInfos().Any(),
        _ => false
    };
}
