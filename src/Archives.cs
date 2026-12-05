using System.Formats.Tar;
using System.IO.Compression;

namespace TinyExplorer;

// Compress to ZIP or TAR and Extract All, as Windows Explorer offers them, built on the .NET archive classes.
internal static class Archives
{
    internal enum Kind { Zip, Tar }

    internal static bool CanExtract(string path) =>
        Path.GetExtension(path) is { } extension &&
        (extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) || extension.Equals(".tar", StringComparison.OrdinalIgnoreCase));

    // The archive is named after the item it was made from, next to it: report.docx → report.zip, and
    // report (2).zip when that name is taken.
    internal static string ArchivePathFor(string namedAfter, Kind kind)
    {
        string folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(namedAfter))!;
        string name = File.Exists(namedAfter) ? Path.GetFileNameWithoutExtension(namedAfter) : Path.GetFileName(Path.TrimEndingDirectorySeparator(namedAfter));
        string extension = kind == Kind.Zip ? ".zip" : ".tar";
        string path = Path.Combine(folder, name + extension);
        for (int number = 2; File.Exists(path) || Directory.Exists(path); number++)
            path = Path.Combine(folder, $"{name} ({number}){extension}");
        return path;
    }

    // Extracts into a new folder named after the archive, so nothing already there is overwritten.
    internal static string ExtractionFolderFor(string archive)
    {
        string folder = Path.GetDirectoryName(archive)!;
        string name = Path.GetFileNameWithoutExtension(archive);
        string path = Path.Combine(folder, name);
        for (int number = 2; File.Exists(path) || Directory.Exists(path); number++)
            path = Path.Combine(folder, $"{name} ({number})");
        return path;
    }

    // Each selected item goes in at the archive's top level, a folder with everything under it.
    internal static void Create(Kind kind, IReadOnlyList<string> sources, string archive)
    {
        try
        {
            if (kind == Kind.Zip)
                CreateZip(sources, archive);
            else
                CreateTar(sources, archive);
        }
        catch
        {
            // Leave no half-written archive behind.
            try { File.Delete(archive); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    internal static void Extract(string archive, string destination)
    {
        Directory.CreateDirectory(destination);
        try
        {
            // Both refuse entries that would land outside the destination folder.
            if (Path.GetExtension(archive).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                ZipFile.ExtractToDirectory(archive, destination, overwriteFiles: false);
            else
                TarFile.ExtractToDirectory(archive, destination, overwriteFiles: false);
        }
        catch
        {
            try { Directory.Delete(destination, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void CreateZip(IReadOnlyList<string> sources, string archive)
    {
        using ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create);
        foreach ((string path, string entryName, bool folder) in EnumerateEntries(sources))
        {
            if (folder)
                zip.CreateEntry(entryName + "/");
            else
                zip.CreateEntryFromFile(path, entryName, CompressionLevel.Optimal);
        }
    }

    private static void CreateTar(IReadOnlyList<string> sources, string archive)
    {
        using FileStream stream = File.Create(archive);
        using var writer = new TarWriter(stream, TarEntryFormat.Pax);
        foreach ((string path, string entryName, bool folder) in EnumerateEntries(sources))
            writer.WriteEntry(path, folder ? entryName + "/" : entryName);
    }

    private static IEnumerable<(string Path, string EntryName, bool Folder)> EnumerateEntries(IReadOnlyList<string> sources)
    {
        foreach (string source in sources)
        {
            string item = Path.TrimEndingDirectorySeparator(source);
            string parent = Path.GetDirectoryName(item)!;
            if (File.Exists(item))
            {
                yield return (item, EntryName(parent, item), false);
                continue;
            }

            yield return (item, EntryName(parent, item), true);
            foreach (string folder in Directory.EnumerateDirectories(item, "*", SearchOption.AllDirectories))
                yield return (folder, EntryName(parent, folder), true);
            foreach (string file in Directory.EnumerateFiles(item, "*", SearchOption.AllDirectories))
                yield return (file, EntryName(parent, file), false);
        }
    }

    private static string EntryName(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
}
