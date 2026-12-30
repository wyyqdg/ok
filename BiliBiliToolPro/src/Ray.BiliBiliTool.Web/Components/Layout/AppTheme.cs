using Microsoft.JSInterop;
using MudBlazor;

namespace Ray.BiliBiliTool.Web.Components.Layout;

public static class AppTheme
{
    public static async Task<bool> IsDarkModePreferredAsync(IJSRuntime jsRuntime)
    {
        try
        {
            var stored = await jsRuntime.InvokeAsync<string>("localStorage.getItem", "bilitool-dark");
            return stored is "1" or "true";
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException or InvalidOperationException or OperationCanceledException)
        {
            return false;
        }
    }

    public static async Task SaveDarkModePreferenceAsync(IJSRuntime jsRuntime, bool enabled)
    {
        try
        {
            await jsRuntime.InvokeVoidAsync("localStorage.setItem", "bilitool-dark", enabled ? "1" : "0");
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException or InvalidOperationException or OperationCanceledException)
        {
        }
    }

    public static MudTheme Create() =>
        new()
        {
            PaletteLight = new PaletteLight
            {
                Primary = "#C73869",
                Secondary = "#516278",
                AppbarBackground = "#ffffff",
                AppbarText = "#242638",
                Background = "#f7f8fb",
                Surface = "#ffffff",
                DrawerBackground = "#ffffff",
            },
            PaletteDark = new PaletteDark
            {
                Primary = "#FF8BAD",
                Secondary = "#AFBCD0",
                AppbarBackground = "#20232d",
                AppbarText = "#f5f5fa",
                Background = "#171923",
                Surface = "#242733",
                DrawerBackground = "#20232d",
            },
        };
}
