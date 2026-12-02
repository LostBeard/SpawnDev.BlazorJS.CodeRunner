using MetadataReferenceService.Abstractions;
using MetadataReferenceService.BlazorWasm;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace SpawnDev.BlazorJS.CodeRunner
{
    /// <summary>
    /// IServiceCollection extension methods
    /// </summary>
    public static class IServiceCollectionExtensions
    {
        /// <summary>
        /// Adds the <see cref="CompilationService"/> for a Blazor WebAssembly app: metadata references are downloaded from the app's _framework folder
        /// (<see cref="BlazorWasmMetadataReferenceService"/>).
        /// </summary>
        public static IServiceCollection AddCompilerService(this IServiceCollection services) => services.AddCompilerService<BlazorWasmMetadataReferenceService>();

        /// <summary>
        /// Adds the <see cref="CompilationService"/> with the given metadata reference source, e.g. <see cref="FileMetadataReferenceService"/> on desktop
        /// or server .NET.
        /// </summary>
        public static IServiceCollection AddCompilerService<TMetadataReferenceService>(this IServiceCollection services)
            where TMetadataReferenceService : class, IMetadataReferenceService
        {
            services.TryAddScoped<TMetadataReferenceService>();
            services.TryAddScoped<IMetadataReferenceService>(sp => sp.GetRequiredService<TMetadataReferenceService>());
            services.TryAddScoped<CompilationService>();
            return services;
        }
    }
}
