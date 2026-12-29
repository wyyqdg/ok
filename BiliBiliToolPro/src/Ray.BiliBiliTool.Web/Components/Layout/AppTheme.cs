using Microsoft.JSInterop;
using MudBlazor;

namespace Ray.BiliBiliTool.Web.Components.Layout;

public static class AppTheme
{
    public static async Task<bool> IsDarkModePreferredAsync(IJSRuntime jsRuntime)
    {
        var stored = await jsRuntime.InvokeAsync<string>("localStorage.getItem", "bilitool-dark");
        return stored is "1" or "true";
    }

    public static MudTheme Create() =>
        new()
        {
            LayoutProperties = new LayoutProperties { DefaultBorderRadius = "10px" },
            Typography = new Typography
            {
                Default = new DefaultTypography
                {
                    FontFamily = ["system-ui", "-apple-system", "Segoe UI", "PingFang SC", "Microsoft YaHei", "sans-serif"],
                },
            },
            PaletteLight = new PaletteLight
            {
                Primary = "#C52F63",
                Success = "#11724F",
                Info = "#235FAB",
                Warning = "#924B08",
                Error = "#B6243D",
                Secondary = "#516278",
                AppbarBackground = "#ffffff",
                AppbarText = "#242638",
                Background = "#f6f7fa",
                Surface = "#ffffff",
                TextPrimary = "#202433",
                TextSecondary = "#606879",
                LinesDefault = "#e4e7ee",
            },
            PaletteDark = new PaletteDark
            {
                Primary = "#FF8BAD",
                PrimaryContrastText = "#321324",
                Success = "#70D7AC",
                SuccessContrastText = "#0A3427",
                Info = "#84BEFF",
                InfoContrastText = "#122C47",
                Warning = "#F9BA70",
                WarningContrastText = "#442602",
                Error = "#FF96A3",
                ErrorContrastText = "#45121B",
                Secondary = "#AFBCD0",
                AppbarBackground = "#20232d",
                AppbarText = "#f5f5fa",
                Background = "#171923",
                Surface = "#242733",
                TextPrimary = "#f3f4f8",
                TextSecondary = "#b6bfd1",
                LinesDefault = "#393e50",
            },
        };
}
