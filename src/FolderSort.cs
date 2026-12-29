namespace TinyExplorer;

internal enum EntryColumn
{
    Name,
    Size,
    Modified,
    Type,
    Created
}

internal readonly record struct FolderSort(EntryColumn Column, bool Descending)
{
    internal static FolderSort Default => new(EntryColumn.Name, false);

    internal FolderSort SelectColumn(EntryColumn selected) =>
        new(selected, selected == Column ? !Descending : selected is EntryColumn.Modified or EntryColumn.Created);

    internal int Compare(FileSystemInfo left, FileSystemInfo right)
    {
        int group = (left is FileInfo).CompareTo(right is FileInfo);
        if (group != 0)
            return group;

        int byName = CompareNames(left.Name, right.Name);
        int byColumn = Column switch
        {
            EntryColumn.Name => byName,
            EntryColumn.Size when left is FileInfo leftFile && right is FileInfo rightFile =>
                leftFile.Length.CompareTo(rightFile.Length),
            EntryColumn.Modified => left.LastWriteTimeUtc.CompareTo(right.LastWriteTimeUtc),
            EntryColumn.Type => StringComparer.CurrentCultureIgnoreCase.Compare(ShellIcons.TypeName(left), ShellIcons.TypeName(right)),
            EntryColumn.Created => left.CreationTimeUtc.CompareTo(right.CreationTimeUtc),
            _ => 0
        };
        return byColumn == 0 ? byName : Descending ? -Math.Sign(byColumn) : byColumn;
    }

    internal static int CompareNames(string left, string right)
    {
        int result = StringComparer.CurrentCultureIgnoreCase.Compare(left, right);
        return result == 0 ? StringComparer.Ordinal.Compare(left, right) : result;
    }
}
