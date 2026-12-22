namespace Reeder.Core;

/// <summary>Something to open: a real file, or an item pulled out of another file into the temp folder.</summary>
public sealed record Source(string Path, string Name, Source? Parent = null)
{
    public static Source FromPath(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        var name = System.IO.Path.GetFileName(path.TrimEnd('\\'));
        return new Source(path, name.Length == 0 ? path : name);
    }
    public string Extension => System.IO.Path.GetExtension(Name).ToLowerInvariant();
    public string Trail => Parent is null ? Path : Parent.Trail + "  ›  " + Name;
}

public sealed class Report
{
    public required Source Source { get; init; }
    public string Kind { get; set; } = "Unknown file";
    public string Summary { get; set; } = "";
    public List<string> Notes { get; } = [];
    public List<View> Views { get; } = [];
    public AccessProblem? Problem { get; set; }
    public bool IsFolder { get; set; }
    public void Add(View v) => Views.Add(v);
}

public abstract record View(string Title);
public sealed record TextView(string Title, string Text, string? SyntaxExtension = null) : View(Title);
public sealed record TablesView(string Title, IReadOnlyList<Table> Tables) : View(Title);
public sealed record TreeView(string Title, Node Root) : View(Title);
public sealed record EntriesView(string Title, IReadOnlyList<Entry> Entries) : View(Title);
public sealed record ImageView(string Title, string Path) : View(Title);
public sealed record MediaView(string Title, string Path) : View(Title);
public sealed record PdfView(string Title, string Path) : View(Title);
public sealed record FontView(string Title, string Path) : View(Title);

/// <summary>A table whose rows are read on demand; Rows() may be called repeatedly and from any thread.</summary>
public sealed record Table(string Name, string[] Columns, long? Count, Func<IEnumerable<object?[]>> Rows)
{
    public static Table FromPairs(string name, IEnumerable<(string, object?)> pairs)
    {
        var rows = pairs.Select(p => new[] { p.Item1, p.Item2 }).ToList();
        return new Table(name, ["Property", "Value"], rows.Count, () => rows);
    }
    public static Table FromRows(string name, string[] columns, List<object?[]> rows) => new(name, columns, rows.Count, () => rows);
}

public sealed class Node(string name, object? value = null, Func<IEnumerable<Node>>? children = null)
{
    public string Name { get; } = name;
    public object? Value { get; } = value;
    public bool HasChildren => children is not null;
    public IEnumerable<Node> Children => children?.Invoke() ?? [];
    public string Display => Value is null ? Name : $"{Name}  =  {Decode.Cell(Value)}";
}

/// <summary>An item inside a container. Extract writes it to a temp path (or returns a real path for folders).</summary>
public sealed record Entry(string Name, long? Size, DateTime? Modified, string Info, Func<string>? Extract);
