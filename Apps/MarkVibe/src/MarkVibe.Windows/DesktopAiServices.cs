/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native assistant dependency registration
 * Human guidance: inject all AI services and keep the window responsible for presentation
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using System.Net.Http;
using MarkVibe.Core;
using Microsoft.Extensions.DependencyInjection;

namespace MarkVibe.Windows;

/// <summary>Composes native AI providers for the profile and a separate assistant session for each window.</summary>
internal static class DesktopAiServices
{
    /// <summary>Registers credential verification, provider model access and the window's document conversation.</summary>
    internal static void AddDesktopAi(this IServiceCollection services, DesktopOptions options)
    {
        var requestTimeout = TimeSpan.FromSeconds(MarkdownAi.RequestTimeoutSeconds);
        const int responseLimit = 8 * 1024 * 1024;
        AddHttpProvider(services, (_, client) => new OpenAiKeySettings(client), Timeout.InfiniteTimeSpan);
        AddHttpProvider(services, (provider, client) => new MarkdownAiClient(client,
            provider.GetRequiredService<OpenAiKeySettings>()), requestTimeout, responseLimit);
        AddHttpProvider(services, (_, client) => new OpenRouterAiClient(client), requestTimeout, responseLimit);
        services.AddSingleton(_ => new CodexCliClient(options.DataDirectory));
        services.AddSingleton<AiConnectionService>();
        services.AddScoped<WindowsAiSession>();
    }

    /// <summary>Gives each provider its own connection pool and lets DI release its transport at application exit.</summary>
    private static void AddHttpProvider<T>(IServiceCollection services, Func<IServiceProvider, HttpClient, T> create,
        TimeSpan timeout, long? responseLimit = null) where T : class
    {
        services.AddKeyedSingleton<HttpClient>(typeof(T), (_, _) =>
        {
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = timeout };
            if (responseLimit is { } limit)
            {
                client.MaxResponseContentBufferSize = limit;
            }
            return client;
        });
        services.AddSingleton(provider => create(provider, provider.GetRequiredKeyedService<HttpClient>(typeof(T))));
    }
}
