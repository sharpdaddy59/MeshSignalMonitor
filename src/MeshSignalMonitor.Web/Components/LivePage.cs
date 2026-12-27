using Microsoft.AspNetCore.Components;

namespace MeshSignalMonitor.Web.Components;

/// <summary>A page that redraws whenever the feed has news.</summary>
public abstract class LivePage : ComponentBase, IDisposable
{
    [Inject] protected Feed Feed { get; set; } = null!;
    [Inject] protected Selection Selection { get; set; } = null!;

    /// <summary>Radios worth showing: in use, or with something recorded.</summary>
    protected IReadOnlyList<RadioPicture> Available =>
        Feed.Picture.Radios.Where(r => r.Wanted || r.View.Data.Receptions.Count > 0).ToList();

    /// <summary>The chosen radio, or all of them.</summary>
    protected IReadOnlyList<RadioPicture> Radios =>
        Available.Where(r => r.Name == Selection.Radio).ToList() is { Count: 1 } one ? one : Available;

    protected MeshView View => Radios is [var only] ? only.View : Feed.Picture.All;

    protected override void OnInitialized() => Feed.Updated += Refresh;
    private void Refresh() => _ = InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        Feed.Updated -= Refresh;
        GC.SuppressFinalize(this);
    }
}
