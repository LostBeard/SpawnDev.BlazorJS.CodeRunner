using MetadataReferenceService.Abstractions;
using MetadataReferenceService.Abstractions.Types;
using Microsoft.CodeAnalysis;
using System.Collections.Concurrent;

namespace SpawnDev.BlazorJS.CodeRunner
{
    /// <summary>
    /// An <see cref="IMetadataReferenceService"/> for desktop and server .NET: references come from the assembly image when one is given,
    /// otherwise from the assembly's file (<see cref="AssemblyDetails.Location"/>). In the browser use
    /// <see cref="MetadataReferenceService.BlazorWasm.BlazorWasmMetadataReferenceService"/>, which downloads the app's assemblies instead.
    /// </summary>
    public class FileMetadataReferenceService : IMetadataReferenceService
    {
        private readonly ConcurrentDictionary<int, MetadataReference> _cache = new();

        /// <inheritdoc />
        public Task<MetadataReference> CreateAsync(AssemblyDetails assemblyDetails, CancellationToken cancellationToken = default)
        {
            var key = assemblyDetails.GetHashCode();
            if (_cache.TryGetValue(key, out var cached)) return Task.FromResult(cached);
            MetadataReference reference;
            if (assemblyDetails.Image != null)
            {
                reference = MetadataReference.CreateFromImage(assemblyDetails.Image);
            }
            else if (!string.IsNullOrEmpty(assemblyDetails.Location) && File.Exists(assemblyDetails.Location))
            {
                reference = MetadataReference.CreateFromFile(assemblyDetails.Location);
            }
            else
            {
                throw new InvalidOperationException($"No image and no file for assembly '{assemblyDetails.Name}' (Location '{assemblyDetails.Location}'): cannot create a {nameof(MetadataReference)}.");
            }
            _cache[key] = reference;
            return Task.FromResult(reference);
        }
    }
}
