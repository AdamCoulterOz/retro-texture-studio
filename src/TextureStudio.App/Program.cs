using Microsoft.FluentUI.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using TextureStudio.App;
using TextureStudio.App.Services;
using TextureStudio.Core.Games;
using TextureStudio.Core.Generation;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddScoped(_ => new HttpClient
{
    BaseAddress = new Uri(builder.HostEnvironment.BaseAddress),
    // No client-side deadline. The .NET default of 100s is shorter than a large
    // high-quality image generation takes, and a timed-out request is still finished and
    // billed by the provider — the old default abandoned slow runs and re-sent them. Each
    // generation job carries its own cancellation (the Cancel button) instead.
    Timeout = Timeout.InfiniteTimeSpan,
});
builder.Services.AddFluentUIComponents();
// The installed game plugins. Add a game by extending GameCatalog's built-in list, or
// register a catalog built from your own IGame set here.
builder.Services.AddSingleton<GameCatalog>();
builder.Services.AddScoped<GeminiImageClient>();
builder.Services.AddScoped<OpenAiImageClient>();
builder.Services.AddScoped<ImageCodec>();
builder.Services.AddScoped<WorkspaceService>();
builder.Services.AddScoped<ContentSearchService>();
builder.Services.AddScoped<BrowserSupport>();
builder.Services.AddScoped<AppUpdateService>();
builder.Services.AddScoped<StudioState>();

await builder.Build().RunAsync();
