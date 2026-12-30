#nullable enable
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;

namespace jellyfin_ani_sync {
    /// <summary>
    /// Registers an index.html transformation with the File Transformation plugin
    /// (https://github.com/IAmParadox27/jellyfin-plugin-file-transformation) so the AniList
    /// panel script is loaded by the Jellyfin web client without touching files on disk.
    /// </summary>
    public class ClientScriptInjector : IHostedService {
        private static readonly Guid TransformationId = Guid.Parse("5f0a9a43-5d0f-4b63-9a51-3f6a3c0c7a11");
        private const string ScriptTag = "<script defer src=\"../AniSync/AniList/ClientScript\"></script>";
        private readonly ILogger<ClientScriptInjector> _logger;

        public ClientScriptInjector(ILoggerFactory loggerFactory) {
            _logger = loggerFactory.CreateLogger<ClientScriptInjector>();
        }

        public Task StartAsync(CancellationToken cancellationToken) {
            try {
                Assembly? fileTransformationAssembly = AssemblyLoadContext.All
                    .SelectMany(context => context.Assemblies)
                    .FirstOrDefault(assembly => assembly.FullName?.Contains(".FileTransformation") ?? false);

                Type? pluginInterface = fileTransformationAssembly?.GetType("Jellyfin.Plugin.FileTransformation.PluginInterface");
                if (pluginInterface == null) {
                    _logger.LogInformation("(AniList) File Transformation plugin not found; load /AniSync/AniList/ClientScript with a JavaScript injector to enable the AniList panel in the web client");
                    return Task.CompletedTask;
                }

                var payload = new JObject {
                    { "id", TransformationId.ToString() },
                    { "fileNamePattern", "index.html" },
                    { "callbackAssembly", GetType().Assembly.FullName },
                    { "callbackClass", typeof(ClientScriptInjector).FullName },
                    { "callbackMethod", nameof(TransformIndex) }
                };
                pluginInterface.GetMethod("RegisterTransformation")?.Invoke(null, new object?[] { payload });
                _logger.LogInformation("(AniList) Registered web client script injection with File Transformation");
            } catch (Exception e) {
                _logger.LogWarning(e, "(AniList) Could not register web client script injection");
            }

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public class TransformationPayload {
            [JsonPropertyName("contents")] public string? Contents { get; set; }
        }

        /// <summary>
        /// Callback invoked by the File Transformation plugin with the contents of index.html.
        /// </summary>
        public static string TransformIndex(TransformationPayload payload) {
            string contents = payload.Contents ?? string.Empty;
            if (Plugin.Instance?.PluginConfiguration.enableAniListWebUi == false || contents.Contains("AniSync/AniList/ClientScript")) {
                return contents;
            }

            // Only touch real HTML documents; never append to anything else (e.g. JS chunks).
            if (!contents.Contains("<html", StringComparison.OrdinalIgnoreCase)) return contents;
            int bodyEnd = contents.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            return bodyEnd >= 0 ? contents.Insert(bodyEnd, ScriptTag) : contents;
        }
    }
}
