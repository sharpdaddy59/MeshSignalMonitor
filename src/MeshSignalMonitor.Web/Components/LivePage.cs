using Microsoft.AspNetCore.Components;

namespace MeshSignalMonitor.Web.Components;

/// <summary>A page that redraws whenever the feed has news.</summary>
public abstract class LivePage : ComponentBase, IDisposable
{
    [Inject] protected Feed Feed { get; set; } = null!;
    protected MeshView View => Feed.View;

    protected override void OnInitialized() => Feed.Updated += Refresh;
    private void Refresh() => _ = InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        Feed.Updated -= Refresh;
        GC.SuppressFinalize(this);
    }
}
