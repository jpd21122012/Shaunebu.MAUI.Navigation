using Shaunebu.MAUI.Navigation.Abstractions;
using Shaunebu.MAUI.Navigation.Overlays;
using Shaunebu.MAUI.Navigation.Sample.Public.Pages.Overlays;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;

namespace Shaunebu.MAUI.Navigation.Sample.Public.Services;

/// <summary>
/// Sample-only adapter that presents the overlay service's loading and offline
/// states as modal pages above Shell. Modal operations are serialized on the UI
/// thread and a modal is removed only when the exact page owned by this host is
/// the top modal page.
/// </summary>
public sealed class OverlayHost : IDisposable
{
    private readonly IOverlayNavigationService _overlayService;
    private readonly IOverlayHostPlatform _platform;
    private readonly Func<string?, ContentPage> _loadingPageFactory;
    private readonly Func<string?, ContentPage> _noInternetPageFactory;
    private readonly SemaphoreSlim _sync = new(1, 1);
    private ContentPage? _loadingPage;
    private IOverlayHostNavigation? _loadingNavigation;
    private ContentPage? _noInternetPage;
    private IOverlayHostNavigation? _noInternetNavigation;
    private bool _disposed;

    public OverlayHost(IOverlayNavigationService overlayService)
        : this(overlayService, MauiOverlayHostPlatform.Instance, CreateLoadingPage, CreateNoInternetPage)
    {
    }

    internal OverlayHost(
        IOverlayNavigationService overlayService,
        IOverlayHostPlatform platform,
        Func<string?, ContentPage> loadingPageFactory,
        Func<string?, ContentPage> noInternetPageFactory)
    {
        _overlayService = overlayService ?? throw new ArgumentNullException(nameof(overlayService));
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _loadingPageFactory = loadingPageFactory ?? throw new ArgumentNullException(nameof(loadingPageFactory));
        _noInternetPageFactory = noInternetPageFactory ?? throw new ArgumentNullException(nameof(noInternetPageFactory));
        _overlayService.StateChanged += OnStateChanged;
    }

    private void OnStateChanged(object? sender, EventArgs e) => _ = ReconcileOnUiThreadAsync();

    internal Task ReconcileNowAsync() => ReconcileOnUiThreadAsync();

    private async Task ReconcileOnUiThreadAsync()
    {
        try
        {
            await _platform.InvokeOnMainThreadAsync(async () =>
            {
                await _sync.WaitAsync();
                try
                {
                    if (_disposed) return;
                    var snapshot = _overlayService.GetSnapshot();
                    await SyncLoadingAsync(snapshot.IsLoadingVisible);
                    await SyncNoInternetAsync(snapshot.IsNoInternetVisible);
                }
                finally
                {
                    _sync.Release();
                }
            });
        }
        catch
        {
            // A sample visual adapter must not leak an exception from an event callback.
            // The next StateChanged event retries reconciliation against current state.
        }
    }

    private async Task SyncLoadingAsync(bool visible)
    {
        if (visible)
        {
            var navigation = _platform.GetCurrentNavigation();
            if (navigation is null) return;
            if (_loadingPage is not null)
            {
                if (ReferenceEquals(_loadingNavigation?.RootIdentity, navigation.RootIdentity) && navigation.ModalStack.Contains(_loadingPage)) return;
                ClearLoading(); // Root changed or the page was dismissed outside this host.
            }
            var message = (_overlayService.GetParameter("Loading") as LoadingOverlayOptions)?.Message;
            var page = _loadingPageFactory(message);
            _loadingPage = page;
            _loadingNavigation = navigation;
            try
            {
                await navigation.PushModalAsync(page);
            }
            catch
            {
                if (!navigation.ModalStack.Contains(page)) ClearLoading();
                throw;
            }
            if (_disposed) await DismissOwnedAsync(page, navigation, ClearLoading);
            return;
        }

        await DismissOwnedAsync(_loadingPage, _loadingNavigation, ClearLoading);
    }

    private async Task SyncNoInternetAsync(bool visible)
    {
        if (visible)
        {
            var navigation = _platform.GetCurrentNavigation();
            if (navigation is null) return;
            if (_noInternetPage is not null)
            {
                if (ReferenceEquals(_noInternetNavigation?.RootIdentity, navigation.RootIdentity) && navigation.ModalStack.Contains(_noInternetPage)) return;
                ClearNoInternet(); // Root changed or the page was dismissed outside this host.
            }
            var message = (_overlayService.GetParameter("NoInternet") as NoInternetOverlayOptions)?.Message;
            var page = _noInternetPageFactory(message);
            _noInternetPage = page;
            _noInternetNavigation = navigation;
            try
            {
                await navigation.PushModalAsync(page);
            }
            catch
            {
                if (!navigation.ModalStack.Contains(page)) ClearNoInternet();
                throw;
            }
            if (_disposed) await DismissOwnedAsync(page, navigation, ClearNoInternet);
            return;
        }

        await DismissOwnedAsync(_noInternetPage, _noInternetNavigation, ClearNoInternet);
    }

    private static ContentPage CreateLoadingPage(string? message)
    {
        var page = new LoadingOverlayPage();
        page.SetMessage(message);
        return page;
    }

    private static ContentPage CreateNoInternetPage(string? message)
    {
        var page = new NoInternetOverlayPage();
        page.SetMessage(message);
        return page;
    }

    private async Task DismissOwnedAsync(ContentPage? page, IOverlayHostNavigation? ownerNavigation, Action clear)
    {
        if (page is null) return;
        var navigation = _platform.GetCurrentNavigation();
        // A root replacement means this host can no longer safely mutate its old navigator.
        if (navigation is null || ownerNavigation is null || !ReferenceEquals(navigation.RootIdentity, ownerNavigation.RootIdentity))
        {
            clear();
            return;
        }

        var stack = navigation.ModalStack;
        if (!stack.Contains(page))
        {
            clear(); // It was dismissed externally.
            return;
        }

        // PopModalAsync always removes the top entry. Never call it for a buried
        // owned page, because an unrelated app modal may now be above it.
        if (!ReferenceEquals(stack.LastOrDefault(), page)) return;
        await navigation.PopModalAsync();
        if (!navigation.ModalStack.Contains(page)) clear();
    }

    private void ClearLoading()
    {
        _loadingPage = null;
        _loadingNavigation = null;
    }

    private void ClearNoInternet()
    {
        _noInternetPage = null;
        _noInternetNavigation = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _overlayService.StateChanged -= OnStateChanged;
    }
}

internal interface IOverlayHostPlatform
{
    Task InvokeOnMainThreadAsync(Func<Task> action);
    IOverlayHostNavigation? GetCurrentNavigation();
}

internal interface IOverlayHostNavigation
{
    object RootIdentity { get; }
    IReadOnlyList<Page> ModalStack { get; }
    Task PushModalAsync(Page page);
    Task PopModalAsync();
}

internal sealed class MauiOverlayHostPlatform : IOverlayHostPlatform
{
    public static MauiOverlayHostPlatform Instance { get; } = new();

    public Task InvokeOnMainThreadAsync(Func<Task> action) => MainThread.InvokeOnMainThreadAsync(action);

    public IOverlayHostNavigation? GetCurrentNavigation()
    {
        var root = Application.Current?.Windows.FirstOrDefault()?.Page;
        return root is null ? null : new MauiOverlayHostNavigation(root);
    }

    private sealed class MauiOverlayHostNavigation(Page root) : IOverlayHostNavigation
    {
        public object RootIdentity => root;
        public IReadOnlyList<Page> ModalStack => root.Navigation.ModalStack;
        public Task PushModalAsync(Page page) => root.Navigation.PushModalAsync(page, animated: false);
        public Task PopModalAsync() => root.Navigation.PopModalAsync(animated: false);
    }
}
