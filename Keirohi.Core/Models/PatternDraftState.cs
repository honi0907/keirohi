namespace Keirohi_App.Models;

public sealed class PatternDraftState
{
    public List<RoutePattern> Draft { get; set; } = [];

    public string? SelectedId { get; set; }

    public RoutePattern? EditorWorking { get; set; }
}
