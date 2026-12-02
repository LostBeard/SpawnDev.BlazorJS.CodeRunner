using MetadataReferenceService.Abstractions;
using MetadataReferenceService.Abstractions.Types;
using MetadataReferenceService.BlazorWasm.Models;
using MetadataReferenceService.BlazorWasm.Types;
using MetadataReferenceService.BlazorWasm.WasmWebcil;
using Microsoft.AspNetCore.Components;
using Microsoft.CodeAnalysis;
using Microsoft.JSInterop;
using Stef.Validation;
using System.Collections.Concurrent;

namespace MetadataReferenceService.BlazorWasm;

/// <summary>
/// Represents a single entry if the Javascript value: Blazor.runtime.config.assets[]
/// </summary>
public class BlazorRuntimeConfigAsset
{
    /// <summary>
    /// "Microsoft.AspNetCore.Components.wasm"
    /// "System.Runtime.InteropServices.JavaScript.yzg2xf6fe9.wasm"
    /// </summary>
    public string? Name { get; set; }
    /// <summary>
    /// "https://lostbeard.github.io/SpawnDev.BlazorJS.TransformersJS/_framework/Microsoft.AspNetCore.Components.wasm"
    /// "https://lostbeard.github.io/SharedWebWorkerExample/_framework/System.Runtime.InteropServices.JavaScript.yzg2xf6fe9.wasm"
    /// </summary>
    public string? ResolvedUrl { get; set; }
    /// <summary>
    /// undefined
    /// "System.Runtime.InteropServices.JavaScript.wasm"
    /// </summary>
    public string? VirtualPath { get; set; }
}
/// <summary>
/// A Blazor Wasm Implementation of <see cref="IMetadataReferenceService"/>.
/// - https://github.com/LostBeard/BlazorWASMScriptLoader
/// - https://learn.microsoft.com/en-us/aspnet/core/blazor/host-and-deploy/webassembly?view=aspnetcore-8.0#webcil-packaging-format-for-net-assemblies
/// </summary>
public class BlazorWasmMetadataReferenceService : IMetadataReferenceService
{
    private readonly HttpClient _httpClient = new();
    IJSRuntime JSR;

    private readonly ConcurrentDictionary<int, MetadataReference> _cachedMetadataReferences = new();

    // Logical file name ("System.Console.wasm") -> file name served in _framework/ ("System.Console.abc123xyz.wasm").
    // Empty when the app's assets are not fingerprinted (.NET 8, or WasmFingerprintAssets=false).
    private Task<IReadOnlyDictionary<string, string>>? _frameworkFileNames;
    private Task<IReadOnlyDictionary<string, string>> FrameworkFileNames => _frameworkFileNames ??= LoadFrameworkFileNamesAsync();

    /// <summary>
    /// Initializes a new instance of the BlazorWasmMetadataReferenceService class.
    /// </summary>
    /// <remarks>
    /// This constructor sets the base address of the internal HTTP client
    /// to the base URI of the application, as provided by the NavigationManager.
    /// </remarks>
    /// <param name="navigationManager">
    /// An instance of NavigationManager used to obtain the application's base URI.
    /// The navigation manager is validated to ensure it's not null before use.
    /// </param>
    /// <param name="jsr">
    /// IJSRuntime used to get asset resolved path tp work with .Net 10 asset fingerprinting
    /// </param>
    public BlazorWasmMetadataReferenceService(NavigationManager navigationManager, IJSRuntime jsr)
    {
        _httpClient.BaseAddress = new Uri(Guard.NotNull(navigationManager).BaseUri);
        JSR = jsr;
    }
    /// <summary>
    /// Reads the app's boot config to map logical assembly file names to the names they are served under.
    /// .NET 9+ publishes fingerprinted names (System.Console.abc123xyz.wasm), so "_framework/System.Console.wasm" is a 404.
    /// - .NET 10: the boot config is embedded in _framework/dotnet.js between /*json-start*/ and /*json-end*/;
    ///   resources.assembly / resources.coreAssembly entries are { virtualPath: "X.wasm", name: "X.hash.wasm" }.
    /// - .NET 9: _framework/blazor.boot.json; resources.fingerprinting maps "X.hash.wasm" -> "X.wasm".
    /// - .NET 8: names are not fingerprinted; the map stays empty and the plain name is used.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> LoadFrameworkFileNamesAsync()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dotnetJs = await TryGetStringAsync("./_framework/dotnet.js");
        if (dotnetJs != null)
        {
            const string start = "/*json-start*/", end = "/*json-end*/";
            var i = dotnetJs.IndexOf(start, StringComparison.Ordinal);
            var j = i < 0 ? -1 : dotnetJs.IndexOf(end, i + start.Length, StringComparison.Ordinal);
            if (j > i) AddBootConfigNames(dotnetJs.Substring(i + start.Length, j - i - start.Length), map);
        }
        if (map.Count == 0)
        {
            var bootJson = await TryGetStringAsync("./_framework/blazor.boot.json");
            if (bootJson != null) AddBootConfigNames(bootJson, map);
        }
        return map;
    }

    private static void AddBootConfigNames(string bootConfigJson, Dictionary<string, string> map)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(bootConfigJson);
        if (!doc.RootElement.TryGetProperty("resources", out var resources) || resources.ValueKind != System.Text.Json.JsonValueKind.Object) return;
        foreach (var group in resources.EnumerateObject())
        {
            if (group.NameEquals("fingerprinting") && group.Value.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                // .NET 9: { "X.hash.wasm": "X.wasm" }
                foreach (var entry in group.Value.EnumerateObject())
                {
                    if (entry.Value.ValueKind == System.Text.Json.JsonValueKind.String) map[entry.Value.GetString()!] = entry.Name;
                }
            }
            else if (group.Value.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                // .NET 10: [ { "virtualPath": "X.wasm", "name": "X.hash.wasm", ... } ]
                foreach (var entry in group.Value.EnumerateArray())
                {
                    if (entry.ValueKind == System.Text.Json.JsonValueKind.Object
                        && entry.TryGetProperty("virtualPath", out var virtualPath) && virtualPath.ValueKind == System.Text.Json.JsonValueKind.String
                        && entry.TryGetProperty("name", out var name) && name.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        map[virtualPath.GetString()!] = name.GetString()!;
                    }
                }
            }
        }
    }

    private async Task<string?> TryGetStringAsync(string url)
    {
        using var response = await _httpClient.GetAsync(url);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : null;
    }

    /// <inheritdoc />
    public async Task<MetadataReference> CreateAsync(AssemblyDetails assemblyDetails, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(assemblyDetails.Name);

        var key = assemblyDetails.GetHashCode();
        if (_cachedMetadataReferences.TryGetValue(key, out var metadataReference))
        {
            return metadataReference;
        }

        var downloadFileResult = await DownloadFileAsync(assemblyDetails.Name, cancellationToken);
        if (downloadFileResult.Success)
        {
            if (downloadFileResult.FileType == FileType.Dll)
            {
                metadataReference = MetadataReference.CreateFromStream(downloadFileResult.Stream!);
            }
            else
            {
                var dllBytes = WebcilConverterUtil.ConvertFromWebcil(downloadFileResult.Stream!);
                metadataReference = MetadataReference.CreateFromImage(dllBytes);
            }

            _cachedMetadataReferences[key] = metadataReference;
            return metadataReference;
        }

        throw new InvalidOperationException($"Unable to download '{assemblyDetails.Name}' and create a {nameof(MetadataReference)}.");
    }

    private async Task<DownloadFileResult> DownloadFileAsync(string assemblyName, CancellationToken cancellationToken)
    {
#if NET8_0_OR_GREATER
        // For .NET 8: First try to download the .wasm file ("<WasmEnableWebcil>true</WasmEnableWebcil>" --> default value)
        var wasm = await TryDownloadFileAsync(assemblyName, FileType.Wasm, cancellationToken);
        if (wasm.Success)
        {
            return wasm;
        }

        // For .NET 8: In case "<WasmEnableWebcil>false</WasmEnableWebcil>", download the .dll file
        var dll = await TryDownloadFileAsync(assemblyName, FileType.Dll, cancellationToken);
        if (dll.Success)
        {
            return dll;
        }
#else
        // For .NET 7 or lower, download the .dll file
        var dll = await TryDownloadFileAsync(assemblyName, FileType.Dll, cancellationToken);
        if (dll.Success)
        {
            return dll;
        }
#endif

        throw new FileNotFoundException("File not found.", BuildFilename(assemblyName));
    }

    private async Task<DownloadFileResult> TryDownloadFileAsync(string assemblyName, FileType fileType, CancellationToken cancellationToken)
    {
        var fileName = BuildFilename(assemblyName, fileType);
        if ((await FrameworkFileNames).TryGetValue(fileName, out var servedName)) fileName = servedName;
        var assemblyDownloadUrl = $"./_framework/{fileName}";
        var httpResponseMessage = await _httpClient.GetAsync(assemblyDownloadUrl, cancellationToken);
        if (httpResponseMessage.IsSuccessStatusCode)
        {
            var bytes = await httpResponseMessage.Content.ReadAsStreamAsync(cancellationToken);
            return new(fileType, bytes);
        }

        return new(fileType);
    }

    private static string BuildFilename(string assemblyName, FileType fileType = FileType.Both)
    {
        return fileType != FileType.Both ?
            $"{assemblyName}.{fileType.ToString().ToLowerInvariant()}" :
            $"{assemblyName}.{FileType.Dll.ToString().ToLowerInvariant()} or {assemblyName}.{FileType.Wasm.ToString().ToLowerInvariant()}";
    }
}