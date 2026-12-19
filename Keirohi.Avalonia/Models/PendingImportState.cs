using Keirohi_App.Models;

namespace Keirohi.Avalonia.Models;

public sealed class PendingImportRowState
{
    public TripEntry Entry { get; set; } = new();

    public string Line { get; set; } = "";

    public bool IsChecked { get; set; } = true;
}

public sealed class PendingImportState
{
    public List<PendingImportRowState> Rows { get; set; } = [];

    public int SkippedLines { get; set; }

    public string StatusText { get; set; } = "";
}
