using Docker.DotNet;
using Docker.DotNet.Models;

namespace Foundry.IntegrationTests.Shared.Infrastructure.Docker.TestImagesTests;

internal sealed class FakeImageOperations : IImageOperations
{
    public HashSet<string> Present { get; } = [];

    public List<string> Pulls { get; } = [];

    public List<TimeSpan> Delays { get; } = [];

    public Func<string, IProgress<JSONMessage>, CancellationToken, Task> OnPull { get; set; } = (_, _, _) => Task.CompletedTask;

    public Task Delay(TimeSpan wait, CancellationToken ct)
    {
        Delays.Add(wait);
        return Task.CompletedTask;
    }

    public Task<ImageInspectResponse> InspectImageAsync(string name, CancellationToken cancellationToken)
        => Present.Contains(name)
            ? Task.FromResult(new ImageInspectResponse { ID = name })
            : throw new DockerImageNotFoundException(System.Net.HttpStatusCode.NotFound, "not found");

    public Task CreateImageAsync(ImagesCreateParameters parameters, AuthConfig authConfig, IProgress<JSONMessage> progress, CancellationToken cancellationToken)
    {
        string reference = $"{parameters.FromImage}:{parameters.Tag}";
        Pulls.Add(reference);
        return OnPull(reference, progress, cancellationToken);
    }

#pragma warning disable CS0618 // Required for interface compliance
    public Task<Stream> BuildImageFromDockerfileAsync(Stream contents, ImageBuildParameters parameters, CancellationToken cancellationToken)
        => throw new NotSupportedException();
#pragma warning restore CS0618
    public Task<IList<ImagesListResponse>> ListImagesAsync(ImagesListParameters parameters, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task BuildImageFromDockerfileAsync(ImageBuildParameters parameters, Stream contents, IEnumerable<AuthConfig> authConfigs, IDictionary<string, string> headers, IProgress<JSONMessage> progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IList<IDictionary<string, string>>> DeleteImageAsync(string name, ImageDeleteParameters parameters, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IList<ImageSearchResponse>> SearchImagesAsync(ImagesSearchParameters parameters, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task CreateImageAsync(ImagesCreateParameters parameters, AuthConfig authConfig, IDictionary<string, string> headers, IProgress<JSONMessage> progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task CreateImageAsync(ImagesCreateParameters parameters, Stream imageStream, AuthConfig authConfig, IProgress<JSONMessage> progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task CreateImageAsync(ImagesCreateParameters parameters, Stream imageStream, AuthConfig authConfig, IDictionary<string, string> headers, IProgress<JSONMessage> progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task LoadImageAsync(ImageLoadParameters parameters, Stream imageStream, IProgress<JSONMessage> progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<Stream> SaveImageAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<Stream> SaveImagesAsync(string[] names, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task TagImageAsync(string name, ImageTagParameters parameters, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task PushImageAsync(string name, ImagePushParameters parameters, AuthConfig authConfig, IProgress<JSONMessage> progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<ImagesPruneResponse> PruneImagesAsync(ImagesPruneParameters parameters, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<CommitContainerChangesResponse> CommitContainerChangesAsync(CommitContainerChangesParameters parameters, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IList<ImageHistoryResponse>> GetImageHistoryAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();
}
