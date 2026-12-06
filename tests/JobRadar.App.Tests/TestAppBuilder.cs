using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(JobRadar.App.Tests.TestAppBuilder))]

namespace JobRadar.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseHarfBuzz()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
